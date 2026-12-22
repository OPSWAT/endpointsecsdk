//! The native surface of the OESIS SDK: four C functions exported by libwaapi.
//!
//!   int wa_api_setup   (const wchar_t* json_config, wchar_t** json_out);
//!   int wa_api_invoke  (const wchar_t* json_in,     wchar_t** json_out);
//!   int wa_api_free    (wchar_t* json_data);
//!   int wa_api_teardown();
//!
//! Everything else is a JSON request passed to wa_api_invoke.

use std::cell::Cell;
use std::ffi::c_int;
use std::mem::ManuallyDrop;
use std::path::{Path, PathBuf};
use std::time::{Duration, Instant};

use libloading::Library;
use serde_json::{json, Value};

// wchar_t is UTF-16 on Windows and UTF-32 on macOS and Linux.
#[cfg(windows)]
type WChar = u16;
#[cfg(not(windows))]
type WChar = u32;

// "system" is stdcall on 32-bit Windows and the C convention everywhere else.
type JsonCall = unsafe extern "system" fn(*const WChar, *mut *mut WChar) -> c_int;
type FreeCall = unsafe extern "system" fn(*mut WChar) -> c_int;
type TeardownCall = unsafe extern "system" fn() -> c_int;

pub const LIBRARY_NAME: &str = if cfg!(windows) {
    "libwaapi.dll"
} else if cfg!(target_os = "macos") {
    "libwaapi.dylib"
} else {
    "libwaapi.so"
};

/// One request to the SDK and its reply.
#[derive(Clone, Debug)]
pub struct Call {
    pub request: String,
    pub response: String,
    pub code: i32,
    pub elapsed: Duration,
}

impl Call {
    pub fn json(&self) -> Option<Value> {
        serde_json::from_str(&self.response).ok()
    }

    /// The "result" object of a successful reply.
    pub fn result(&self) -> Option<Value> {
        self.json().and_then(|v| v.get("result").cloned())
    }

    pub fn ok(&self) -> bool {
        self.code >= 0
    }

    /// The reply re-indented, or as received if it is not JSON.
    pub fn pretty_response(&self) -> String {
        match self.json() {
            Some(v) => serde_json::to_string_pretty(&v).unwrap_or_else(|_| self.response.clone()),
            None => self.response.clone(),
        }
    }
}

/// Where the SDK client files and the licence files are on this machine.
#[derive(Clone, Debug)]
pub struct SdkLocation {
    pub sdk_dir: PathBuf,
    pub license_dir: PathBuf,
}

impl SdkLocation {
    /// Looks, in order, at: the given overrides, OESIS_SDK_DIR / OESIS_LICENSE_DIR, folders
    /// "sdk" and "license" next to the executable, the executable's own folder, and the layout
    /// the repository's SDK downloader produces (OPSWAT-SDK/client/... and eval-license under
    /// the folder that holds the marker file "sdkroot").
    pub fn find(sdk_override: Option<PathBuf>, license_override: Option<PathBuf>) -> Result<Self, String> {
        let exe_dir = exe_dir();
        let repo = repo_root(&exe_dir).or_else(|| std::env::current_dir().ok().and_then(|d| repo_root(&d)));

        let has_lib = |d: &Path| d.join(LIBRARY_NAME).is_file();
        let has_lic = |d: &Path| d.join("license.cfg").is_file();

        let sdk_candidates = sdk_candidates(sdk_override);
        // An update downloaded while the SDK was in use is put in place before loading.
        for candidate in &sdk_candidates {
            let _ = crate::update::apply_pending(candidate, std::time::Duration::from_secs(15));
        }
        let sdk_dir = sdk_candidates.iter().find(|d| has_lib(d)).cloned().ok_or_else(|| {
            format!(
                "Could not find {LIBRARY_NAME}. Looked in:\n{}\nCopy the SDK client files for this platform into a folder \"sdk\" next to this program, or set OESIS_SDK_DIR.",
                list(&sdk_candidates)
            )
        })?;

        let mut lic_candidates: Vec<PathBuf> = Vec::new();
        lic_candidates.extend(license_override);
        lic_candidates.extend(std::env::var_os("OESIS_LICENSE_DIR").map(PathBuf::from));
        lic_candidates.push(exe_dir.join("license"));
        lic_candidates.push(exe_dir.clone());
        lic_candidates.push(sdk_dir.clone());
        if let Some(r) = &repo {
            lic_candidates.push(r.join("eval-license"));
        }
        let license_dir = lic_candidates.iter().find(|d| has_lic(d)).cloned().ok_or_else(|| {
            format!(
                "Could not find license.cfg. Looked in:\n{}\nCopy license.cfg and pass_key.txt into a folder \"license\" next to this program, or set OESIS_LICENSE_DIR.",
                list(&lic_candidates)
            )
        })?;

        Ok(Self { sdk_dir, license_dir })
    }
}

impl SdkLocation {
    /// The folder with the licence files, found without needing the SDK (used to download it).
    pub fn license_dir() -> Option<PathBuf> {
        let exe_dir = exe_dir();
        let repo = repo_root(&exe_dir).or_else(|| std::env::current_dir().ok().and_then(|d| repo_root(&d)));
        let mut candidates: Vec<PathBuf> = Vec::new();
        candidates.extend(std::env::var_os("OESIS_LICENSE_DIR").map(PathBuf::from));
        candidates.push(exe_dir.join("license"));
        candidates.push(exe_dir);
        candidates.extend(repo.map(|r| r.join("eval-license")));
        candidates.into_iter().find(|d| d.join("download_token.txt").is_file() || d.join("license.cfg").is_file())
    }

    /// Where an SDK download goes: the SDK folder in use, or "sdk" next to the program.
    pub fn update_target() -> PathBuf {
        sdk_candidates(None)
            .into_iter()
            .find(|d| d.join(LIBRARY_NAME).is_file())
            .unwrap_or_else(|| exe_dir().join("sdk"))
    }
}

fn exe_dir() -> PathBuf {
    std::env::current_exe().ok().and_then(|p| p.parent().map(Path::to_path_buf)).unwrap_or_else(|| PathBuf::from("."))
}

fn sdk_candidates(sdk_override: Option<PathBuf>) -> Vec<PathBuf> {
    let exe_dir = exe_dir();
    let repo = repo_root(&exe_dir).or_else(|| std::env::current_dir().ok().and_then(|d| repo_root(&d)));
    let mut candidates: Vec<PathBuf> = Vec::new();
    candidates.extend(sdk_override);
    candidates.extend(std::env::var_os("OESIS_SDK_DIR").map(PathBuf::from));
    candidates.push(exe_dir.join("sdk"));
    candidates.push(exe_dir);
    candidates.extend(repo.map(|r| r.join("OPSWAT-SDK").join("client").join(platform_dir())));
    candidates
}

fn list(dirs: &[PathBuf]) -> String {
    dirs.iter().map(|d| format!("  {}", d.display())).collect::<Vec<_>>().join("\n")
}

fn repo_root(start: &Path) -> Option<PathBuf> {
    start.ancestors().find(|d| d.join("sdkroot").is_file()).map(Path::to_path_buf)
}

fn platform_dir() -> PathBuf {
    let cpu = if cfg!(target_arch = "aarch64") {
        "arm64"
    } else if cfg!(target_arch = "x86") {
        if cfg!(windows) { "win32" } else { "x86" }
    } else {
        "x64"
    };
    if cfg!(windows) {
        Path::new("windows").join(cpu)
    } else if cfg!(target_os = "macos") {
        PathBuf::from("mac") // one universal build, no CPU subfolder
    } else {
        Path::new("linux").join(cpu)
    }
}

/// A loaded and licensed SDK. Use it from one thread.
pub struct Sdk {
    // Never unloaded: the SDK keeps threads of its own, and unloading under them can crash at exit.
    _library: ManuallyDrop<Library>,
    invoke: JsonCall,
    free: FreeCall,
    teardown: TeardownCall,
    pub location: SdkLocation,
    /// Whether the vulnerability database (v2mod.dat) has been loaded into this SDK session.
    vulnerabilities_loaded: Cell<bool>,
    /// Whether a patch database (patch.dat) has been loaded into this SDK session.
    patches_loaded: Cell<bool>,
}

/// ConsumeOfflineVmodDatabase and LoadPatchDatabase: they load a data file into the SDK.
const LOAD_VULNERABILITIES: i64 = 50520;
const LOAD_PATCHES: i64 = 50302;

/// Methods that answer from the vulnerability database. GetProductPatchLevel (50500) is one
/// of them: with only patch.dat loaded it returns -1019, "VMod source is not initialized".
const NEEDS_VULNERABILITIES: &[i64] = &[50500, 50501, 50502, 50503, 50505];

/// Methods that answer from the patch database.
const NEEDS_PATCHES: &[i64] = &[50300, 50301, 50500];

impl Sdk {
    /// Loads libwaapi and hands it the licence. The returned Call has the secrets removed.
    pub fn open(location: SdkLocation) -> Result<(Self, Call), String> {
        let license_file = location.license_dir.join("license.cfg");
        let license: Value = std::fs::read_to_string(&license_file)
            .map_err(|e| format!("Cannot read {}: {e}", license_file.display()))
            .and_then(|t| {
                serde_json::from_str(t.trim_start_matches('\u{feff}'))
                    .map_err(|_| format!("{} is not a valid OESIS licence file.", license_file.display()))
            })?;
        let (Some(lic), Some(key)) = (license["license"].as_str(), license["license_key"].as_str()) else {
            return Err(format!("{} is not a valid OESIS licence file.", license_file.display()));
        };
        let pass_file = location.license_dir.join("pass_key.txt");
        let pass_key = std::fs::read_to_string(&pass_file)
            .map_err(|e| format!("Cannot read {}: {e}", pass_file.display()))?
            .trim_start_matches('\u{feff}')
            .trim()
            .to_string();
        if pass_key.is_empty() {
            return Err(format!("{} is empty.", pass_file.display()));
        }

        let library_path = location.sdk_dir.join(LIBRARY_NAME);
        let library = load(&library_path).map_err(|e| format!("Cannot load {}: {e}", library_path.display()))?;
        let (setup, invoke, free, teardown) = unsafe {
            let get = |e: libloading::Error| format!("{} is missing an export: {e}", library_path.display());
            (
                *library.get::<JsonCall>(b"wa_api_setup\0").map_err(get)?,
                *library.get::<JsonCall>(b"wa_api_invoke\0").map_err(get)?,
                *library.get::<FreeCall>(b"wa_api_free\0").map_err(get)?,
                *library.get::<TeardownCall>(b"wa_api_teardown\0").map_err(get)?,
            )
        };

        let config = |pass: &str, lic: &str, key: &str| {
            json!({ "config": {
                "passkey_string": pass,
                "license_bytes": lic,
                "license_key_bytes": key,
                "enable_pretty_print": true,
                "silent_mode": true,
                "online_mode": false,
            }})
        };
        let mut call = raw_call(setup, free, &config(&pass_key, lic, key).to_string());
        call.request = serde_json::to_string_pretty(&config("***", "***", "***")).unwrap_or_default();
        if !call.ok() {
            return Err(format!("wa_api_setup failed with code {}.\n{}", call.code, call.response));
        }
        Ok((
            Self {
                _library: ManuallyDrop::new(library),
                invoke,
                free,
                teardown,
                location,
                vulnerabilities_loaded: Cell::new(false),
                patches_loaded: Cell::new(false),
            },
            call,
        ))
    }

    pub fn invoke(&self, request: &str) -> Call {
        let call = raw_call(self.invoke, self.free, request);
        // A database the caller loaded themselves is kept: it is not loaded over later.
        if call.ok() {
            match method_of(request) {
                Some(LOAD_VULNERABILITIES) => self.vulnerabilities_loaded.set(true),
                Some(LOAD_PATCHES) => self.patches_loaded.set(true),
                _ => {}
            }
        }
        call
    }

    /// Loads the data file the request's method answers from, the first time one is needed:
    /// v2mod.dat for vulnerabilities (method 50520), patch.dat with its checksum file for
    /// patch levels and installers (method 50302). Without them those methods have nothing to
    /// answer from. Returns each load that was made, so the caller can show it.
    pub fn prepare(&self, request: &str) -> Vec<(String, Call)> {
        let Some(method) = method_of(request) else { return Vec::new() };
        let file = |name: &str| self.location.sdk_dir.join(name);
        let mut loads = Vec::new();

        if NEEDS_VULNERABILITIES.contains(&method) && !self.vulnerabilities_loaded.get() {
            let database = file("v2mod.dat");
            if database.is_file() {
                let call = self.invoke_method(LOAD_VULNERABILITIES, None, &json!({ "dat_input_source_file": database.to_string_lossy() }));
                loads.push(("ConsumeOfflineVmodDatabase (50520), v2mod.dat".to_string(), call));
            }
        }
        if NEEDS_PATCHES.contains(&method) && !self.patches_loaded.get() {
            // The patch data file is specific to the operating system.
            let (patches, checksums) = if cfg!(windows) {
                ("patch.dat", "ap_checksum.dat")
            } else if cfg!(target_os = "macos") {
                ("patch_mac.dat", "ap_checksum_mac.dat")
            } else {
                ("patch_linux.dat", "ap_checksum.dat")
            };
            let database = file(patches);
            if database.is_file() {
                let call = self.invoke_method(
                    LOAD_PATCHES,
                    None,
                    &json!({
                        "dat_input_source_file": database.to_string_lossy(),
                        "dat_input_checksum_file": file(checksums).to_string_lossy(),
                    }),
                );
                loads.push((format!("LoadPatchDatabase (50302), {patches}"), call));
            }
        }
        loads
    }

    /// Invokes `{"input": {"method": id, "signature": sig, ...params}}`.
    pub fn invoke_method(&self, method: i64, signature: Option<i64>, params: &Value) -> Call {
        self.invoke(&build_request(method, signature, params))
    }
}

impl Drop for Sdk {
    fn drop(&mut self) {
        unsafe { (self.teardown)() };
    }
}

pub fn build_request(method: i64, signature: Option<i64>, params: &Value) -> String {
    let mut input = serde_json::Map::new();
    input.insert("method".into(), json!(method));
    if let Some(s) = signature {
        input.insert("signature".into(), json!(s));
    }
    if let Some(extra) = params.as_object() {
        for (k, v) in extra {
            input.insert(k.clone(), v.clone());
        }
    }
    serde_json::to_string_pretty(&json!({ "input": input })).unwrap_or_default()
}

fn raw_call(function: JsonCall, free: FreeCall, request: &str) -> Call {
    let input = to_wide(request);
    let mut output: *mut WChar = std::ptr::null_mut();
    let started = Instant::now();
    let code = unsafe { function(input.as_ptr(), &mut output) };
    let elapsed = started.elapsed();
    let response = if output.is_null() {
        String::new()
    } else {
        let text = unsafe { from_wide(output) };
        unsafe { free(output) }; // the SDK allocated the reply, so the SDK frees it
        text
    };
    Call { request: request.to_string(), response, code, elapsed }
}

#[cfg(windows)]
fn load(path: &Path) -> Result<Library, libloading::Error> {
    // Lets Windows find the SDK's other libraries (libwautils, libwalocal, ...) beside libwaapi.
    const LOAD_WITH_ALTERED_SEARCH_PATH: u32 = 0x8;
    unsafe { libloading::os::windows::Library::load_with_flags(path, LOAD_WITH_ALTERED_SEARCH_PATH).map(Into::into) }
}

#[cfg(not(windows))]
fn load(path: &Path) -> Result<Library, libloading::Error> {
    unsafe { Library::new(path) }
}

#[cfg(windows)]
fn to_wide(text: &str) -> Vec<WChar> {
    text.encode_utf16().chain(std::iter::once(0)).collect()
}

#[cfg(not(windows))]
fn to_wide(text: &str) -> Vec<WChar> {
    text.chars().map(|c| c as u32).chain(std::iter::once(0)).collect()
}

unsafe fn from_wide(pointer: *const WChar) -> String {
    let mut length = 0;
    while *pointer.add(length) != 0 {
        length += 1;
    }
    let units = std::slice::from_raw_parts(pointer, length);
    #[cfg(windows)]
    {
        String::from_utf16_lossy(units)
    }
    #[cfg(not(windows))]
    {
        units.iter().map(|&u| char::from_u32(u).unwrap_or('\u{fffd}')).collect()
    }
}

/// The method number of a request.
fn method_of(request: &str) -> Option<i64> {
    serde_json::from_str::<Value>(request).ok()?.get("input")?.get("method")?.as_i64()
}
