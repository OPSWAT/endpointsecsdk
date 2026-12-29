//! OESIS Endpoint Assessment Tool: a cross-platform Rust port of OESISEndpointAssessmentTool.
//!
//! With no arguments it opens the window. With arguments it runs as a command-line tool.

#![cfg_attr(windows, windows_subsystem = "windows")]

mod app;
mod cache;
mod catalog;
mod cli;
mod codes;
mod docs;
mod engine;
mod footprint;
mod model;
mod sdk;
mod update;

/// Skips the administrator requirement. Some SDK methods then fail with an access error.
const NO_ELEVATE: &str = "--no-elevate";

/// Set when the tool runs without administrator rights because the requirement was skipped.
pub static LIMITED: std::sync::atomic::AtomicBool = std::sync::atomic::AtomicBool::new(false);

fn main() {
    let mut args: Vec<String> = std::env::args().skip(1).collect();
    // The tool needs administrator rights unless told otherwise (for testing without them).
    let bypass = args.iter().any(|a| a == NO_ELEVATE) || std::env::var_os("OESIS_NO_ELEVATE").is_some_and(|v| v == "1");
    args.retain(|a| a != NO_ELEVATE);
    // The command line is checked first: a mistake is reported at once, before the
    // administrator prompt and before the SDK is started.
    let command = match args.first().map(String::as_str) {
        None => Command::Window(Box::default()),
        Some("gui") => {
            attach_console();
            Command::Window(Box::new(cli::gui_options(&args[1..]).unwrap_or_else(|message| usage_error(&message))))
        }
        Some(_) => {
            attach_console();
            match cli::plan(&args, &catalog::Catalog::load()) {
                Ok(invocation) => Command::Line { uses_sdk: invocation.uses_sdk() },
                Err(message) => usage_error(&message),
            }
        }
    };
    // Listing methods or printing the help does not touch the SDK, so it needs no rights.
    let needs_rights = !matches!(command, Command::Line { uses_sdk: false });
    if needs_rights && !elevated() {
        if bypass {
            LIMITED.store(true, std::sync::atomic::Ordering::Relaxed);
        } else {
            request_elevation(&args);
        }
    }
    let startup = match command {
        Command::Window(startup) => *startup,
        Command::Line { .. } => std::process::exit(cli::run(&args)),
    };
    // The window is drawn with OpenGL. Where that cannot start (OpenGL older than 2.0, as on a
    // virtual machine with a basic display adapter) the tool starts itself again drawing
    // through DirectX, Metal or Vulkan instead. The variable can also be set by hand.
    let direct = std::env::var_os(RENDERER).is_some_and(|v| v == "wgpu" || v == "software");
    if direct {
        // A graphics fault here ends the program; say so in a message, not by vanishing.
        std::panic::set_hook(Box::new(|panic| {
            eprintln!("{panic}");
            let text = panic
                .payload()
                .downcast_ref::<String>()
                .cloned()
                .or_else(|| panic.payload().downcast_ref::<&str>().map(|s| s.to_string()))
                .unwrap_or_default();
            window_failed(&text);
            std::process::exit(1);
        }));
    }
    let Err(error) = app::run(startup, direct) else { return };
    if !direct {
        if let Ok(program) = std::env::current_exe() {
            // Already elevated or told not to be, so the new copy does not ask again.
            if std::process::Command::new(program).args(std::env::args().skip(1)).env(RENDERER, "wgpu").spawn().is_ok() {
                return;
            }
        }
    }
    eprintln!("{error}");
    window_failed(&error);
    std::process::exit(1);
}

/// Chooses how the window is drawn: "wgpu" for DirectX, Metal or Vulkan in place of OpenGL,
/// "software" for the same on the system's software renderer.
const RENDERER: &str = "OESIS_RENDERER";

/// Says why the window did not open. Without this the tool would just vanish, because a
/// windowed program has no console to print to.
#[cfg(windows)]
fn window_failed(error: &str) {
    use std::os::windows::ffi::OsStrExt;
    #[link(name = "user32")]
    extern "system" {
        fn MessageBoxW(window: *mut std::ffi::c_void, text: *const u16, caption: *const u16, kind: u32) -> i32;
    }
    let wide = |text: &str| -> Vec<u16> { std::ffi::OsStr::new(text).encode_wide().chain(Some(0)).collect() };
    let text = format!("The window could not be opened on this machine's graphics.\n\n{error}\n\nThe command line still works: oesis-assessment-tool --help");
    const MB_ICONWARNING: u32 = 0x30;
    unsafe { MessageBoxW(std::ptr::null_mut(), wide(&text).as_ptr(), wide("OESIS Endpoint Assessment Tool").as_ptr(), MB_ICONWARNING) };
}

#[cfg(not(windows))]
fn window_failed(_error: &str) {}

/// What the arguments ask for.
enum Command {
    Window(Box<app::Startup>),
    Line { uses_sdk: bool },
}

/// Reports a command line that was not understood and ends with exit code 2.
fn usage_error(message: &str) -> ! {
    eprintln!("{message}");
    std::process::exit(2);
}

/// A Windows GUI program has no console of its own; borrow the one it was started from so the
/// command-line mode can print. Redirected output (pipes, files) works without this.
#[cfg(windows)]
fn attach_console() {
    #[link(name = "kernel32")]
    extern "system" {
        fn AttachConsole(process_id: u32) -> i32;
    }
    const ATTACH_PARENT_PROCESS: u32 = u32::MAX;
    unsafe { AttachConsole(ATTACH_PARENT_PROCESS) };
}

#[cfg(not(windows))]
fn attach_console() {}

/// Whether this process has administrator rights.
#[cfg(windows)]
fn elevated() -> bool {
    use std::ffi::c_void;
    #[link(name = "advapi32")]
    extern "system" {
        fn OpenProcessToken(process: *mut c_void, access: u32, token: *mut *mut c_void) -> i32;
        fn GetTokenInformation(token: *mut c_void, class: u32, info: *mut c_void, length: u32, needed: *mut u32) -> i32;
    }
    #[link(name = "kernel32")]
    extern "system" {
        fn GetCurrentProcess() -> *mut c_void;
        fn CloseHandle(handle: *mut c_void) -> i32;
    }
    const TOKEN_QUERY: u32 = 0x0008;
    const TOKEN_ELEVATION: u32 = 20;
    unsafe {
        let mut token = std::ptr::null_mut();
        if OpenProcessToken(GetCurrentProcess(), TOKEN_QUERY, &mut token) == 0 {
            return false;
        }
        let (mut is_elevated, mut needed) = (0u32, 0u32);
        let read = GetTokenInformation(token, TOKEN_ELEVATION, (&mut is_elevated as *mut u32).cast(), 4, &mut needed);
        CloseHandle(token);
        read != 0 && is_elevated != 0
    }
}

#[cfg(unix)]
fn elevated() -> bool {
    extern "C" {
        fn geteuid() -> u32;
    }
    unsafe { geteuid() == 0 }
}

/// Starts the tool again with administrator rights (Windows shows its elevation prompt) and
/// ends this copy. If the prompt is declined, says why the tool did not start.
#[cfg(windows)]
fn request_elevation(args: &[String]) -> ! {
    use std::ffi::c_void;
    use std::os::windows::ffi::OsStrExt;
    #[link(name = "shell32")]
    extern "system" {
        fn ShellExecuteW(window: *mut c_void, verb: *const u16, file: *const u16, parameters: *const u16, folder: *const u16, show: i32) -> isize;
    }
    #[link(name = "user32")]
    extern "system" {
        fn MessageBoxW(window: *mut c_void, text: *const u16, caption: *const u16, kind: u32) -> i32;
    }
    let wide = |text: &std::ffi::OsStr| -> Vec<u16> { text.encode_wide().chain(Some(0)).collect() };
    // Quoted the way Windows programs split their command line.
    let quoted: Vec<String> = args
        .iter()
        .map(|arg| {
            let mut out = String::from("\"");
            let mut slashes = 0;
            for letter in arg.chars() {
                match letter {
                    '\\' => slashes += 1,
                    '"' => {
                        out.push_str(&"\\".repeat(slashes * 2 + 1));
                        slashes = 0;
                        out.push('"');
                        continue;
                    }
                    _ => {
                        out.push_str(&"\\".repeat(slashes));
                        slashes = 0;
                    }
                }
                if letter != '\\' {
                    out.push(letter);
                }
            }
            out.push_str(&"\\".repeat(slashes * 2));
            out.push('"');
            out
        })
        .collect();
    let program = std::env::current_exe().unwrap_or_default();
    let started = unsafe {
        ShellExecuteW(
            std::ptr::null_mut(),
            wide("runas".as_ref()).as_ptr(),
            wide(program.as_os_str()).as_ptr(),
            wide(quoted.join(" ").as_ref()).as_ptr(),
            std::ptr::null(),
            1,
        )
    };
    if started > 32 {
        std::process::exit(0);
    }
    const MB_ICONWARNING: u32 = 0x30;
    let text = "This tool needs administrator rights, and they were not given.\n\nStart it again and approve the Windows prompt.";
    unsafe {
        MessageBoxW(
            std::ptr::null_mut(),
            wide(text.as_ref()).as_ptr(),
            wide("OESIS Endpoint Assessment Tool".as_ref()).as_ptr(),
            MB_ICONWARNING,
        )
    };
    std::process::exit(1);
}

#[cfg(unix)]
fn request_elevation(_args: &[String]) -> ! {
    eprintln!("This tool needs administrator rights. Start it with sudo.");
    std::process::exit(1);
}
