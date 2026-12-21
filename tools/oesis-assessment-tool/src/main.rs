//! OESIS Endpoint Assessment Tool: a cross-platform Rust port of OESISEndpointAssessmentTool.
//!
//! With no arguments it opens the window. With arguments it runs as a command-line tool.

#![cfg_attr(windows, windows_subsystem = "windows")]

mod app;
mod cache;
mod catalog;
mod cli;
mod docs;
mod engine;
mod model;
mod sdk;
mod update;

fn main() {
    let args: Vec<String> = std::env::args().skip(1).collect();
    let startup = match args.first().map(String::as_str) {
        None => app::Startup::default(),
        Some("gui") => {
            attach_console();
            match cli::gui_options(&args[1..]) {
                Ok(startup) => startup,
                Err(message) => {
                    eprintln!("{message}");
                    std::process::exit(2);
                }
            }
        }
        Some(_) => {
            attach_console();
            std::process::exit(cli::run(&args));
        }
    };
    if let Err(error) = app::run(startup) {
        eprintln!("{error}");
        std::process::exit(1);
    }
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
