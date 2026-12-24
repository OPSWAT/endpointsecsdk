//! Downloads the OESIS SDK and the Analog catalogue data on demand.
//!
//! The same source the repository's SDK downloader uses: the descriptor OesisPackageLinks.xml
//! names the latest SDK archive for each platform, and compliance.zip and analog.zip hold
//! libwaresource and the data files (v2mod.dat, patch.dat, ...). Only this platform's archive
//! is fetched, only the client files are taken out of each archive, and an archive whose size
//! has not changed since the last update is skipped.
//!
//! Every request carries the download token from download_token.txt. The token is never
//! logged, shown or saved.

use std::collections::BTreeMap;
use std::fs::File;
use std::io::{Read, Write};
use std::path::{Path, PathBuf};
use std::time::{Duration, Instant};

use sha2::{Digest, Sha256};

const SERVER: &str = "https://vcr.opswat.com/gw/file/download";
const DESCRIPTOR: &str = "OesisPackageLinks.xml";
/// New files wait here, inside the SDK folder, until they can replace the ones in use.
pub const PENDING: &str = ".update";
const STATUS: &str = "update_status.json";

pub enum Progress {
    Step(String),
    Bytes {
        file: String,
        done: u64,
        total: Option<u64>,
    },
    /// Finished. `files` is how many client files were updated; `pending` says they wait for a
    /// restart because the SDK was in use.
    Done {
        files: usize,
        pending: bool,
    },
    Failed(String),
}

pub struct Plan {
    /// The SDK client folder to update (created if missing).
    pub target: PathBuf,
    /// The folder that holds download_token.txt.
    pub license_dir: PathBuf,
    /// True when libwaapi from `target` is loaded, so its files cannot be replaced now.
    pub in_use: bool,
}

/// Runs the update, reporting through `report`. Call it on a thread of its own.
pub fn run(plan: Plan, report: impl Fn(Progress)) {
    let token = match read_token(&plan.license_dir) {
        Ok(token) => token,
        Err(message) => return report(Progress::Failed(message)),
    };
    match update(&plan, &token, &report) {
        Ok((files, pending)) => report(Progress::Done { files, pending }),
        // An error can quote a link, and the link carries the token.
        Err(message) => report(Progress::Failed(message.replace(&token, "<token>"))),
    }
}

pub fn has_token(license_dir: &Path) -> bool {
    read_token(license_dir).is_ok()
}

fn read_token(license_dir: &Path) -> Result<String, String> {
    let file = license_dir.join("download_token.txt");
    let token = std::fs::read_to_string(&file)
        .map_err(|_| format!("download_token.txt was not found in {}.", license_dir.display()))?
        .trim_start_matches('\u{feff}')
        .trim()
        .to_string();
    if token.is_empty() || !token.chars().all(|c| c.is_ascii_alphanumeric() || "-_.~".contains(c)) {
        return Err(format!("{} does not hold a valid download token.", file.display()));
    }
    Ok(token)
}

struct Platform {
    /// The platform's name in the descriptor.
    descriptor: &'static str,
    cpu: &'static str,
}

fn platform() -> Platform {
    let cpu = if cfg!(target_arch = "aarch64") {
        "arm64"
    } else if cfg!(target_arch = "x86") {
        if cfg!(windows) {
            "win32"
        } else {
            "x86"
        }
    } else {
        "x64"
    };
    let descriptor = if cfg!(windows) {
        "Windows"
    } else if cfg!(target_os = "macos") {
        "Mac"
    } else {
        "Linux"
    };
    Platform { descriptor, cpu }
}

#[derive(Clone, Copy, PartialEq)]
enum Kind {
    Sdk,
    Compliance,
    Analog,
}

/// The client file name an archive entry should be saved as, or None to leave it in the archive.
fn wanted(kind: Kind, entry: &str, platform: &Platform) -> Option<String> {
    let entry = entry.replace('\\', "/");
    let name = entry.rsplit('/').next()?.to_string();
    if name.is_empty() {
        return None;
    }
    // True when the entry is a file directly inside `folder` (wherever the archive roots it).
    let directly_in = |folder: &str| {
        let folder = format!("{folder}/{name}");
        entry == folder || entry.ends_with(&format!("/{folder}"))
    };
    let cpu = platform.cpu;
    let keep = match (kind, platform.descriptor) {
        (Kind::Sdk, "Windows") => {
            ["detection", "manageability", "vulnerability", "deviceinfo", "removal"]
                .iter()
                .any(|module| directly_in(&format!("bin/{module}/{cpu}/release")))
                // The libraries and their helper processes; not the tools shipped beside them.
                && (name.ends_with(".dll") || name.starts_with("wa_3rd_party_host"))
        }
        (Kind::Sdk, "Mac") => {
            ["detection", "manageability", "vulnerability", "deviceinfo", "removal"]
                .iter()
                .any(|module| directly_in(&format!("bin/{module}/release")))
                && name.ends_with(".dylib")
        }
        (Kind::Sdk, _) => ["detection", "deviceinfo", "infection", "manageability", "vulnerability"]
            .iter()
            .filter(|module| !(cpu == "arm64" && **module == "vulnerability"))
            .any(|module| directly_in(&format!("bin/{module}/{cpu}/release"))),
        (Kind::Compliance, "Windows") => entry.ends_with("compliance/windows/bin/libwaresource.dll"),
        (Kind::Compliance, "Mac") => entry.ends_with("compliance/mac/bin/libwaresource.dylib"),
        (Kind::Compliance, _) => entry.ends_with(&format!("compliance/linux/bin/{cpu}/libwaresource.so")),
        (Kind::Analog, os) => {
            let names: &[&str] = match os {
                "Windows" => &["ap_checksum.dat", "patch.dat", "v2mod.dat", "wiv-lite.dat", "wuov2.dat"],
                "Mac" => &["ap_checksum_mac.dat", "patch_mac.dat", "v2mod.dat", "mav.dat"],
                _ => &["ap_checksum.dat", "patch_linux.dat", "v2mod.dat", "liv.dat"],
            };
            (names.contains(&name.as_str()) && directly_in("analog/client"))
                // The Windows offline update delta sits in a dated subfolder.
                || (os == "Windows" && name == "wuov2_delta.dat" && entry.contains("analog/client/"))
        }
    };
    keep.then_some(name)
}

struct Download {
    /// The name the size is recorded under, e.g. "analog.zip".
    key: String,
    url: String,
    sha256: Option<String>,
    kind: Kind,
}

fn update(plan: &Plan, token: &str, report: &impl Fn(Progress)) -> Result<(usize, bool), String> {
    let platform = platform();
    let agent = ureq::AgentBuilder::new().timeout_connect(Duration::from_secs(30)).timeout_read(Duration::from_secs(120)).build();
    let link = |file: &str| format!("{SERVER}/{file}?type=1&token={token}");

    report(Progress::Step("Asking the download server for the latest SDK release".into()));
    let descriptor = agent
        .get(&link(DESCRIPTOR))
        .call()
        .map_err(|e| format!("The download server refused the request: {}", describe(&e)))?
        .into_string()
        .map_err(|e| format!("Could not read the release list: {e}"))?;

    let mut downloads = sdk_archives(&descriptor, &platform)?;
    downloads.push(Download {
        key: "compliance.zip".into(),
        url: link("compliance.zip"),
        sha256: None,
        kind: Kind::Compliance,
    });
    downloads.push(Download {
        key: "analog.zip".into(),
        url: link("analog.zip"),
        sha256: None,
        kind: Kind::Analog,
    });

    std::fs::create_dir_all(&plan.target).map_err(|e| format!("Cannot create {}: {e}", plan.target.display()))?;
    let pending = plan.target.join(PENDING);
    let archives = plan.target.join(".download");
    std::fs::create_dir_all(&pending).map_err(|e| format!("Cannot create {}: {e}", pending.display()))?;
    std::fs::create_dir_all(&archives).map_err(|e| format!("Cannot create {}: {e}", archives.display()))?;

    let status_file = plan.target.join(STATUS);
    let mut sizes: BTreeMap<String, u64> = std::fs::read_to_string(&status_file).ok().and_then(|text| serde_json::from_str(&text).ok()).unwrap_or_default();
    // A folder that lost its library is refilled whatever the record says.
    let complete = plan.target.join(crate::sdk::LIBRARY_NAME).is_file();

    let mut files = 0;
    for download in &downloads {
        let remote = remote_size(&agent, &download.url);
        if complete && remote.is_some() && remote == sizes.get(&download.key).copied() {
            report(Progress::Step(format!("{} has not changed", download.key)));
            continue;
        }
        let archive = archives.join(download.key.replace('/', "_"));
        fetch(&agent, download, &archive, remote, report)?;
        let size = std::fs::metadata(&archive).map(|m| m.len()).unwrap_or(0);

        report(Progress::Step(format!("Unpacking {}", download.key)));
        let unpacked = unpack(&archive, download.kind, &platform, &pending)?;
        let _ = std::fs::remove_file(&archive);
        if unpacked == 0 {
            return Err(format!("{} held none of the expected client files.", download.key));
        }
        files += unpacked;
        sizes.insert(download.key.clone(), size);
        // An older SDK archive's record is no longer needed.
        if download.kind == Kind::Sdk {
            let newest = download.key.clone();
            sizes.retain(|key, _| !key.contains('/') || *key == newest);
        }
    }
    let _ = std::fs::remove_dir(&archives);

    let mut waiting = false;
    if files > 0 {
        if plan.in_use {
            waiting = true;
        } else {
            apply_pending(&plan.target, Duration::from_secs(2))?;
        }
    } else {
        let _ = std::fs::remove_dir(&pending);
    }
    if let Ok(text) = serde_json::to_string_pretty(&sizes) {
        let _ = std::fs::write(&status_file, text);
    }
    Ok((files, waiting))
}

/// The latest "OESIS Local V4" archive for this platform, from the descriptor.
fn sdk_archives(descriptor: &str, platform: &Platform) -> Result<Vec<Download>, String> {
    let document = roxmltree::Document::parse(descriptor).map_err(|_| "The release list from the server could not be read. Check the download token.".to_string())?;
    let mut found = Vec::new();
    for os in document.root_element().children().filter(|n| n.attribute("Name") == Some(platform.descriptor)) {
        for releases in os.children().filter(|n| n.has_tag_name("Releases") && n.attribute("Name") == Some("OESIS Local V4")) {
            let Some(latest) = releases.children().find(|n| n.has_tag_name("LatestRelease")) else { continue };
            for package in latest.children().filter(|n| n.has_tag_name("Package")) {
                let Some(url) = package.attribute("Link") else { continue };
                let name = url.split('?').next().unwrap_or(url).rsplit('/').next().unwrap_or("").to_string();
                let archive = name.ends_with(".zip") || name.ends_with(".tar");
                if !archive || name.contains("Adapter") || name.contains("offline") {
                    continue;
                }
                found.push(Download {
                    key: format!("{}/{name}", platform.descriptor.to_lowercase()),
                    url: url.to_string(),
                    sha256: package.attribute("sha256").filter(|h| !h.is_empty()).map(str::to_lowercase),
                    kind: Kind::Sdk,
                });
            }
        }
    }
    if found.is_empty() {
        return Err(format!("The release list has no SDK archive for {}.", platform.descriptor));
    }
    Ok(found)
}

/// The size of the file behind `url`, asked for without downloading it.
fn remote_size(agent: &ureq::Agent, url: &str) -> Option<u64> {
    let response = agent.get(url).set("Range", "bytes=0-0").call().ok()?;
    match response.header("Content-Range") {
        // "bytes 0-0/858822610"
        Some(range) => range.rsplit('/').next()?.trim().parse().ok(),
        None => response.header("Content-Length")?.trim().parse().ok(),
    }
}

fn fetch(agent: &ureq::Agent, download: &Download, archive: &Path, expected: Option<u64>, report: &impl Fn(Progress)) -> Result<(), String> {
    let response = agent.get(&download.url).call().map_err(|e| format!("Downloading {} failed: {}", download.key, describe(&e)))?;
    let total = response.header("Content-Length").and_then(|v| v.trim().parse().ok()).or(expected);
    let mut reader = response.into_reader();
    let mut file = File::create(archive).map_err(|e| format!("Cannot write {}: {e}", archive.display()))?;
    let mut hasher = Sha256::new();
    let mut buffer = vec![0u8; 256 * 1024];
    let mut done = 0u64;
    let mut reported = Instant::now() - Duration::from_secs(1);
    loop {
        let read = reader.read(&mut buffer).map_err(|e| format!("Downloading {} stopped: {e}", download.key))?;
        if read == 0 {
            break;
        }
        file.write_all(&buffer[..read]).map_err(|e| format!("Cannot write {}: {e}", archive.display()))?;
        hasher.update(&buffer[..read]);
        done += read as u64;
        if reported.elapsed() >= Duration::from_millis(250) {
            reported = Instant::now();
            report(Progress::Bytes {
                file: download.key.clone(),
                done,
                total,
            });
        }
    }
    report(Progress::Bytes {
        file: download.key.clone(),
        done,
        total,
    });
    if let Some(total) = total {
        if done != total {
            return Err(format!("Downloading {} stopped early ({done} of {total} bytes).", download.key));
        }
    }
    if let Some(expected) = &download.sha256 {
        let actual: String = hasher.finalize().iter().map(|b| format!("{b:02x}")).collect();
        if &actual != expected {
            return Err(format!("{} does not match its published SHA-256, so it was not used.", download.key));
        }
    }
    Ok(())
}

/// Copies the client files out of an archive into `into`. Returns how many.
fn unpack(archive: &Path, kind: Kind, platform: &Platform, into: &Path) -> Result<usize, String> {
    let broken = |e: &dyn std::fmt::Display| format!("{} could not be unpacked: {e}", archive.display());
    let mut count = 0;
    let save = |name: &str, reader: &mut dyn Read| -> Result<(), String> {
        let path = into.join(name);
        let mut out = File::create(&path).map_err(|e| format!("Cannot write {}: {e}", path.display()))?;
        std::io::copy(reader, &mut out).map_err(|e| format!("Cannot write {}: {e}", path.display()))?;
        Ok(())
    };
    let file = File::open(archive).map_err(|e| broken(&e))?;
    if archive.extension().is_some_and(|e| e == "tar") {
        let mut tar = tar::Archive::new(file);
        for entry in tar.entries().map_err(|e| broken(&e))? {
            let mut entry = entry.map_err(|e| broken(&e))?;
            if !entry.header().entry_type().is_file() {
                continue;
            }
            let path = entry.path().map_err(|e| broken(&e))?.to_string_lossy().into_owned();
            if let Some(name) = wanted(kind, &path, platform) {
                save(&name, &mut entry)?;
                #[cfg(unix)]
                if let Ok(mode) = entry.header().mode() {
                    use std::os::unix::fs::PermissionsExt;
                    let _ = std::fs::set_permissions(into.join(&name), std::fs::Permissions::from_mode(mode));
                }
                count += 1;
            }
        }
    } else {
        let mut zip = zip::ZipArchive::new(file).map_err(|e| broken(&e))?;
        for index in 0..zip.len() {
            let mut entry = zip.by_index(index).map_err(|e| broken(&e))?;
            if entry.is_dir() {
                continue;
            }
            if let Some(name) = wanted(kind, entry.name(), platform) {
                save(&name, &mut entry)?;
                count += 1;
            }
        }
    }
    Ok(count)
}

/// Moves downloaded files waiting in `<sdk>/.update` into the SDK folder. Files still in use
/// are retried until `patience` runs out. Does nothing when no update is waiting.
pub fn apply_pending(sdk_dir: &Path, patience: Duration) -> Result<(), String> {
    let pending = sdk_dir.join(PENDING);
    let Ok(entries) = std::fs::read_dir(&pending) else { return Ok(()) };
    let started = Instant::now();
    for entry in entries.flatten() {
        let from = entry.path();
        if !from.is_file() {
            continue;
        }
        let to = sdk_dir.join(entry.file_name());
        loop {
            match std::fs::copy(&from, &to) {
                Ok(_) => {
                    let _ = std::fs::remove_file(&from);
                    break;
                }
                Err(_) if started.elapsed() < patience => std::thread::sleep(Duration::from_millis(300)),
                Err(error) => return Err(format!("Cannot replace {}: {error}", to.display())),
            }
        }
    }
    let _ = std::fs::remove_dir(&pending);
    Ok(())
}

/// An error from the HTTP client without the link (the link carries the token).
fn describe(error: &ureq::Error) -> String {
    match error {
        ureq::Error::Status(403, _) | ureq::Error::Status(401, _) => "the download token was not accepted".into(),
        ureq::Error::Status(code, _) => format!("HTTP {code}"),
        ureq::Error::Transport(transport) => match transport.message() {
            Some(message) => format!("{} ({message})", transport.kind()),
            None => transport.kind().to_string(),
        },
    }
}
