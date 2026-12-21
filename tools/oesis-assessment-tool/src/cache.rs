//! The last detected applications, kept between runs so the window can show them at once
//! while a fresh detection runs in the background.

use std::path::PathBuf;

use serde::{Deserialize, Serialize};

use crate::model::Product;

#[derive(Default, Serialize, Deserialize)]
pub struct Cached {
    /// When the applications were detected, as shown in the header.
    pub scanned: String,
    pub products: Vec<Product>,
}

/// The per-user cache folder for this tool.
pub fn directory() -> PathBuf {
    let base = if cfg!(windows) {
        std::env::var_os("LOCALAPPDATA").map(PathBuf::from)
    } else if cfg!(target_os = "macos") {
        std::env::var_os("HOME").map(|h| PathBuf::from(h).join("Library").join("Caches"))
    } else {
        std::env::var_os("XDG_CACHE_HOME")
            .map(PathBuf::from)
            .or_else(|| std::env::var_os("HOME").map(|h| PathBuf::from(h).join(".cache")))
    };
    base.unwrap_or_else(std::env::temp_dir).join("OPSWAT").join("oesis-assessment-tool")
}

fn file() -> PathBuf {
    directory().join("products.json")
}

pub fn load() -> Cached {
    std::fs::read_to_string(file()).ok().and_then(|text| serde_json::from_str(&text).ok()).unwrap_or_default()
}

pub fn save(cached: &Cached) {
    let Ok(text) = serde_json::to_string_pretty(cached) else { return };
    let path = file();
    if let Some(folder) = path.parent() {
        let _ = std::fs::create_dir_all(folder);
    }
    // Write beside the file and rename, so a crash never leaves half a cache.
    let partial = path.with_extension("json.part");
    if std::fs::write(&partial, text).is_ok() {
        let _ = std::fs::rename(&partial, &path);
    }
}
