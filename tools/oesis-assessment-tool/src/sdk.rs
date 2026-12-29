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

/// A folder the user named themselves, and how they named it (for the error message).
type Explicit = (PathBuf, &'static str);

/// The folder to use: the one the user named, which must hold `file`, or else the first of the
/// usual places that holds it. A named folder is never replaced by another one.
fn choose(explicit: Option<Explicit>, candidates: &[PathBuf], file: &str, what: &str, advice: &str) -> Result<PathBuf, String> {
    if let Some((folder, source)) = explicit {
        if !folder.is_dir() {
            return Err(format!("The {what} folder given with {source} does not exist: {}", folder.display()));
        }
        if !folder.join(file).is_file() {
            return Err(format!("The {what} folder given with {source} has no {file}: {}", folder.display()));
        }
        return Ok(folder);
    }
    candidates
        .iter()
        .find(|d| d.join(file).is_file())
        .cloned()
        .ok_or_else(|| format!("Could not find {file}. Looked in:\n{}\n{advice}", list(candidates)))
}

/// A folder named in an environment variable (an empty value counts as not set).
fn from_environment(variable: &'static str) -> Option<Explicit> {
    std::env::var_os(variable).filter(|v| !v.is_empty()).map(|v| (PathBuf::from(v), variable))
}

impl SdkLocation {
    /// A folder given on the command line or in OESIS_SDK_DIR / OESIS_LICENSE_DIR is used as it
    /// is, and it is an error if the SDK or the licence is not there. With neither, looks in
    /// order at: folders "sdk" and "license" next to the executable, the executable's own
    /// folder, and the layout the repository's SDK downloader produces (OPSWAT-SDK/client/...
    /// and eval-license under the folder that holds the marker file "sdkroot").
    pub fn find(sdk_override: Option<PathBuf>, license_override: Option<PathBuf>) -> Result<Self, String> {
        let exe_dir = exe_dir();
        let repo = repo_root(&exe_dir).or_else(|| std::env::current_dir().ok().and_then(|d| repo_root(&d)));

        let sdk_explicit = sdk_override.map(|d| (d, "--sdk-dir")).or_else(|| from_environment("OESIS_SDK_DIR"));
        let sdk_candidates = sdk_candidates();
        // An update downloaded while the SDK was in use is put in place before loading.
        let wait = std::time::Duration::from_secs(15);
        match &sdk_explicit {
            Some((folder, _)) => {
                let _ = crate::update::apply_pending(folder, wait);
            }
            None => {
                for candidate in &sdk_candidates {
                    let _ = crate::update::apply_pending(candidate, wait);
                }
            }
        }
        let sdk_dir = choose(
            sdk_explicit,
            &sdk_candidates,
            LIBRARY_NAME,
            "SDK",
            "Copy the SDK client files for this platform into a folder \"sdk\" next to this program, or set OESIS_SDK_DIR.",
        )?;

        let license_explicit = license_override.map(|d| (d, "--license-dir")).or_else(|| from_environment("OESIS_LICENSE_DIR"));
        let mut lic_candidates: Vec<PathBuf> = vec![exe_dir.join("license"), exe_dir.clone(), sdk_dir.clone()];
        if let Some(r) = &repo {
            lic_candidates.push(r.join("eval-license"));
        }
        let license_dir = choose(
            license_explicit,
            &lic_candidates,
            "license.cfg",
            "licence",
            "Copy license.cfg and pass_key.txt into a folder \"license\" next to this program, or set OESIS_LICENSE_DIR.",
        )?;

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
        from_environment("OESIS_SDK_DIR")
            .map(|(folder, _)| folder)
            .into_iter()
            .chain(sdk_candidates())
            .find(|d| d.join(LIBRARY_NAME).is_file())
            .unwrap_or_else(|| exe_dir().join("sdk"))
    }
}

fn exe_dir() -> PathBuf {
    std::env::current_exe().ok().and_then(|p| p.parent().map(Path::to_path_buf)).unwrap_or_else(|| PathBuf::from("."))
}

/// The usual places of the SDK, searched when no folder was named.
fn sdk_candidates() -> Vec<PathBuf> {
    let exe_dir = exe_dir();
    let repo = repo_root(&exe_dir).or_else(|| std::env::current_dir().ok().and_then(|d| repo_root(&d)));
    let mut candidates: Vec<PathBuf> = Vec::new();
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
        if cfg!(windows) {
            "win32"
        } else {
            "x86"
        }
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
    /// The driver data file loaded into this SDK session. The SDK holds one at a time.
    driver_data: Cell<DriverData>,
}

#[derive(Clone, Copy, PartialEq, Debug)]
enum DriverData {
    None,
    /// The file of this name, loaded by the tool.
    File(&'static str),
    /// A file the caller loaded with LoadDriverFirmwareDatabase; it is not replaced.
    Callers,
}

/// LoadDriverFirmwareDatabase: loads a driver data file into the SDK.
const LOAD_DRIVERS: i64 = 50900;

/// The driver data file a method answers from: the patch list for DetectDriverFirmwarePatches,
/// the CVE list for GetDriverFirmwareVulnerabilities. Without it they return -16, "database
/// not initialized". Both files, and the methods, are for Windows only.
fn driver_file(method: i64) -> Option<&'static str> {
    match method {
        50902 => Some("patch_driver_firmware.dat"),
        50904 => Some("driv.dat"),
        _ => None,
    }
}

/// ConsumeOfflineVmodDatabase and LoadPatchDatabase: they load a data file into the SDK.
const LOAD_VULNERABILITIES: i64 = 50520;
const LOAD_PATCHES: i64 = 50302;

/// Methods that answer from the vulnerability database. GetProductPatchLevel (50500) is one
/// of them: with only patch.dat loaded it returns -1019, "VMod source is not initialized".
const NEEDS_VULNERABILITIES: &[i64] = &[50500, 50501, 50502, 50503, 50505, 50506, 50507, 50509];

/// Methods that answer from the patch database.
const NEEDS_PATCHES: &[i64] = &[50300, 50301, 50500];

/// The data files a method answers from, with what each holds. Besides those this tool loads by
/// itself, they are the files the loading methods are given, and those the documentation names.
pub fn data_files(method: i64) -> Vec<(&'static str, &'static str)> {
    let mut files = Vec::new();
    if NEEDS_VULNERABILITIES.contains(&method) || method == LOAD_VULNERABILITIES {
        files.extend(vulnerability_files());
    }
    if NEEDS_PATCHES.contains(&method) || method == LOAD_PATCHES || method == 50304 {
        let (patches, checksums) = patch_files();
        files.push((patches, "Patch data"));
        files.push((checksums, "Installer checksums"));
    }
    // Named by the documentation; Update SDK does not download these two.
    match method {
        50305 | 50306 => files.push(("patchv2.dat", "Package data")),
        50701 | 50703 => files.push(("vhsh.dat", "File hash data")),
        _ => {}
    }
    if cfg!(windows) {
        match method {
            LOAD_DRIVERS | 50902 | 50903 => files.push(("patch_driver_firmware.dat", "Driver and firmware patch data")),
            50904 => files.push(("driv.dat", "Driver and firmware CVE data")),
            _ => {}
        }
    }
    files
}

/// The vulnerability data for this operating system, which the SDK holds side by side: that of
/// applications, and that of the system's own packages where there is such a file.
fn vulnerability_files() -> &'static [(&'static str, &'static str)] {
    if cfg!(target_os = "linux") {
        &[("v2mod.dat", "Vulnerability data"), ("liv.dat", "Linux package vulnerability data")]
    } else if cfg!(target_os = "macos") {
        &[("v2mod.dat", "Vulnerability data"), ("mav.dat", "macOS vulnerability data")]
    } else {
        &[("v2mod.dat", "Vulnerability data")]
    }
}

/// The patch data file for this operating system, and the installer checksums that go with it.
fn patch_files() -> (&'static str, &'static str) {
    if cfg!(windows) {
        ("patch.dat", "ap_checksum.dat")
    } else if cfg!(target_os = "macos") {
        ("patch_mac.dat", "ap_checksum_mac.dat")
    } else {
        ("patch_linux.dat", "ap_checksum.dat")
    }
}

/// The data file a method cannot answer without, by its name in the SDK folder.
pub fn required_data(method: i64) -> Option<&'static str> {
    if let Some(name) = driver_file(method) {
        // There is no driver data for the other systems to download.
        cfg!(windows).then_some(name)
    } else if NEEDS_VULNERABILITIES.contains(&method) {
        Some("v2mod.dat")
    } else if NEEDS_PATCHES.contains(&method) {
        Some(patch_files().0)
    } else {
        None
    }
}

impl Sdk {
    /// Loads libwaapi and hands it the licence. The returned Call has the secrets removed.
    pub fn open(location: SdkLocation) -> Result<(Self, Call), String> {
        let license_file = location.license_dir.join("license.cfg");
        let license: Value = std::fs::read_to_string(&license_file)
            .map_err(|e| format!("Cannot read {}: {e}", license_file.display()))
            .and_then(|t| serde_json::from_str(t.trim_start_matches('\u{feff}')).map_err(|_| format!("{} is not a valid OESIS licence file.", license_file.display())))?;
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
                driver_data: Cell::new(DriverData::None),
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
                Some(LOAD_DRIVERS) => self.driver_data.set(DriverData::Callers),
                _ => {}
            }
        }
        call
    }

    /// Loads the data file the request's method answers from, the first time one is needed:
    /// v2mod.dat and the system's own file for vulnerabilities (method 50520), patch.dat with its checksum file for
    /// patch levels and installers (method 50302), and the driver data files (method 50900). Without them those methods have nothing to
    /// answer from. Returns each load that was made, so the caller can show it.
    pub fn prepare(&self, request: &str) -> Vec<(String, Call)> {
        let Some(method) = method_of(request) else { return Vec::new() };
        let file = |name: &str| self.location.sdk_dir.join(name);
        let mut loads = Vec::new();

        if NEEDS_VULNERABILITIES.contains(&method) && !self.vulnerabilities_loaded.get() {
            for (name, _) in vulnerability_files() {
                let database = file(name);
                if database.is_file() {
                    let call = self.invoke_method(LOAD_VULNERABILITIES, None, &json!({ "dat_input_source_file": database.to_string_lossy() }));
                    loads.push((format!("ConsumeOfflineVmodDatabase (50520), {name}"), call));
                }
            }
        }
        if NEEDS_PATCHES.contains(&method) && !self.patches_loaded.get() {
            // The patch data file is specific to the operating system.
            let (patches, checksums) = patch_files();
            let database = file(patches);
            if database.is_file() {
                let mut input = json!({ "dat_input_source_file": database.to_string_lossy() });
                // Naming a checksum file that is not there fails the whole load, and patch
                // levels need only the patch data.
                if file(checksums).is_file() {
                    input["dat_input_checksum_file"] = json!(file(checksums).to_string_lossy());
                }
                let call = self.invoke_method(LOAD_PATCHES, None, &input);
                loads.push((format!("LoadPatchDatabase (50302), {patches}"), call));
            }
        }
        if let Some(name) = driver_file(method) {
            let loaded = self.driver_data.get();
            let database = file(name);
            if loaded != DriverData::Callers && loaded != DriverData::File(name) && database.is_file() {
                let call = self.invoke_method(LOAD_DRIVERS, None, &json!({ "input_path": database.to_string_lossy() }));
                // A failed load leaves the SDK with neither file.
                self.driver_data.set(if call.ok() { DriverData::File(name) } else { DriverData::None });
                loads.push((format!("LoadDriverFirmwareDatabase (50900), {name}"), call));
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

/// The fields of a request that say what is called and on which product. They are set from
/// the method and signature given, never from the extra parameters.
pub const RESERVED: &[&str] = &["method", "signature"];

/// The first reserved field found among extra parameters, if any.
pub fn reserved_in(params: &Value) -> Option<&'static str> {
    let extra = params.as_object()?;
    RESERVED.iter().copied().find(|name| extra.contains_key(*name))
}

/// Builds `{"input": {"method": id, "signature": sig, ...params}}`. A "method" or "signature"
/// among the parameters is left out: it cannot redirect the call.
pub fn build_request(method: i64, signature: Option<i64>, params: &Value) -> String {
    let mut input = serde_json::Map::new();
    input.insert("method".into(), json!(method));
    if let Some(s) = signature {
        input.insert("signature".into(), json!(s));
    }
    if let Some(extra) = params.as_object() {
        for (k, v) in extra.iter().filter(|(k, _)| !RESERVED.contains(&k.as_str())) {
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
    Call {
        request: request.to_string(),
        response,
        code,
        elapsed,
    }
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
pub fn method_of(request: &str) -> Option<i64> {
    serde_json::from_str::<Value>(request).ok()?.get("input")?.get("method")?.as_i64()
}

/// The product signature a request was sent for, read from the request itself.
pub fn signature_of(request: &str) -> Option<i64> {
    serde_json::from_str::<Value>(request).ok()?.get("input")?.get("signature")?.as_i64()
}

/// One module of the SDK as wa_api_setup reported it.
#[derive(Clone, Debug, PartialEq)]
pub struct ModuleState {
    pub name: String,
    pub version: Option<String>,
    /// 0 or above when the module loaded; the SDK's error code when it did not.
    pub code: i64,
}

impl ModuleState {
    pub fn loaded(&self) -> bool {
        self.code >= 0
    }
}

/// The modules in a setup reply: those that loaded ("configs") and those that did not ("errors").
pub fn modules(setup_reply: &Value) -> Vec<ModuleState> {
    let mut found = Vec::new();
    for key in ["configs", "errors"] {
        for entry in setup_reply.get(key).and_then(Value::as_array).into_iter().flatten() {
            let Some(name) = entry.get("module").and_then(Value::as_str) else { continue };
            found.push(ModuleState {
                name: name.to_string(),
                version: entry.get("version").and_then(Value::as_str).map(str::to_string),
                // An entry under "errors" without a code still did not load.
                code: entry.get("code").and_then(Value::as_i64).unwrap_or(if key == "errors" { -1 } else { 0 }),
            });
        }
    }
    found
}

/// One line that says how setup went, for example "6 modules loaded, 7 not available".
pub fn setup_summary(modules: &[ModuleState]) -> String {
    let loaded = modules.iter().filter(|m| m.loaded()).count();
    match modules.len() - loaded {
        0 => format!("{loaded} modules loaded"),
        missing => format!("{loaded} modules loaded, {missing} not available"),
    }
}

#[cfg(test)]
mod tests {
    use super::*;

    /// A new, empty folder for one test.
    fn folder(name: &str) -> PathBuf {
        let path = std::env::temp_dir().join(format!("oesis-tool-test-{}-{name}", std::process::id()));
        let _ = std::fs::remove_dir_all(&path);
        std::fs::create_dir_all(&path).unwrap();
        path
    }

    #[test]
    fn extra_parameters_cannot_replace_method_or_signature() {
        let request = build_request(1, Some(3624), &json!({ "method": 100, "signature": 3039, "category": 6 }));
        assert_eq!(method_of(&request), Some(1));
        assert_eq!(signature_of(&request), Some(3624));
        assert!(request.contains("\"category\": 6"));
        // Without a signature of its own, the request has none.
        assert_eq!(signature_of(&build_request(1, None, &json!({ "signature": 3039 }))), None);
    }

    #[test]
    fn reserved_fields_are_reported() {
        assert_eq!(reserved_in(&json!({ "method": 100 })), Some("method"));
        assert_eq!(reserved_in(&json!({ "category": 6, "signature": 1 })), Some("signature"));
        assert_eq!(reserved_in(&json!({ "category": 6 })), None);
        assert_eq!(reserved_in(&Value::Null), None);
    }

    #[test]
    fn signature_is_read_from_the_request() {
        assert_eq!(signature_of(r#"{"input":{"method":100,"signature":3039}}"#), Some(3039));
        assert_eq!(signature_of(r#"{"input":{"method":1}}"#), None);
        assert_eq!(signature_of("{ not json"), None);
    }

    #[test]
    fn a_named_folder_without_the_file_is_an_error() {
        let good = folder("good");
        std::fs::write(good.join("lib.x"), b"").unwrap();
        let empty = folder("empty");
        let absent = empty.join("absent");

        // The fallback has the file, and is still not used.
        let fallback = [good.clone()];
        let missing = choose(Some((absent.clone(), "--sdk-dir")), &fallback, "lib.x", "SDK", "").unwrap_err();
        assert!(missing.contains("does not exist") && missing.contains("--sdk-dir"), "{missing}");
        let without = choose(Some((empty.clone(), "OESIS_SDK_DIR")), &fallback, "lib.x", "SDK", "").unwrap_err();
        assert!(without.contains("has no lib.x") && without.contains("OESIS_SDK_DIR"), "{without}");

        assert_eq!(choose(Some((good.clone(), "--sdk-dir")), &[], "lib.x", "SDK", "").unwrap(), good);
        let _ = std::fs::remove_dir_all(&good);
        let _ = std::fs::remove_dir_all(&empty);
    }

    #[test]
    fn with_no_named_folder_the_usual_places_are_searched() {
        let first = folder("first");
        let second = folder("second");
        std::fs::write(second.join("lib.x"), b"").unwrap();
        assert_eq!(choose(None, &[first.clone(), second.clone()], "lib.x", "SDK", "").unwrap(), second);
        assert!(choose(None, std::slice::from_ref(&first), "lib.x", "SDK", "advice").unwrap_err().contains("Could not find lib.x"));
        let _ = std::fs::remove_dir_all(&first);
        let _ = std::fs::remove_dir_all(&second);
    }

    #[test]
    fn setup_reply_lists_loaded_and_missing_modules() {
        let reply = json!({
            "configs": [{ "module": "libwaapi.dll", "version": "4.3.7137.0", "code": 0 }],
            "errors": [{ "module": "libwanetscan.dll", "code": -9 }, { "module": "libwadlp.dll" }],
        });
        let found = modules(&reply);
        assert_eq!(found.len(), 3);
        assert!(found[0].loaded() && found[0].version.as_deref() == Some("4.3.7137.0"));
        assert_eq!((found[1].name.as_str(), found[1].code, found[1].loaded()), ("libwanetscan.dll", -9, false));
        assert!(!found[2].loaded());
        assert_eq!(setup_summary(&found), "1 modules loaded, 2 not available");
        assert_eq!(setup_summary(&found[..1]), "1 modules loaded");
        assert!(modules(&json!({})).is_empty());
    }
}
