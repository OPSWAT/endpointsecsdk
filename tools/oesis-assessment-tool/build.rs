//! Embeds the Windows manifest. The program starts with the rights of whoever started it and
//! asks for administrator rights itself (see `require_administrator` in main.rs), so that
//! `--no-elevate` can skip the request; a manifest that demanded elevation could not be skipped.

use embed_manifest::manifest::ExecutionLevel;
use embed_manifest::{embed_manifest, new_manifest};

fn main() {
    println!("cargo:rerun-if-changed=build.rs");
    if std::env::var_os("CARGO_CFG_WINDOWS").is_some() {
        embed_manifest(new_manifest("OPSWAT.OesisEndpointAssessmentTool").requested_execution_level(ExecutionLevel::AsInvoker))
            .expect("the Windows manifest could not be embedded");
    }
}
