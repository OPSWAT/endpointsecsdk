//! Which files each method needs, for deciding what to ship with an integration.
//!
//! The libraries are those the SDK documentation names for each module ("SDK components"), and
//! the data files are the ones the method answers from. Both were checked by running methods
//! from a folder that held nothing else. That showed two things the documentation does not
//! spell out: used offline, as here, the SDK does not start without libwaresource, and
//! CollectDeviceInventory (50901) is in the vulnerability library.

use std::collections::BTreeMap;
use std::path::Path;

#[derive(Clone, Debug, PartialEq, Eq, PartialOrd, Ord)]
pub struct Needed {
    pub file: String,
    pub purpose: &'static str,
}

fn library(name: &str) -> String {
    if cfg!(windows) {
        format!("{name}.dll")
    } else if cfg!(target_os = "macos") {
        format!("{name}.dylib")
    } else {
        format!("{name}.so")
    }
}

/// The files `method` needs on this platform, the SDK's core files first.
pub fn needed(method: i64) -> Vec<Needed> {
    let mut files: Vec<Needed> = Vec::new();
    let mut add = |file: String, purpose: &'static str| files.push(Needed { file, purpose });

    add(library("libwaapi"), "SDK core");
    add(library("libwautils"), "SDK core");
    // The Mac SDK has no such library.
    if !cfg!(target_os = "macos") {
        add(library("libwaheap"), "SDK core");
    }
    add(library("libwaresource"), "SDK core, for use offline");
    if cfg!(windows) {
        add("wa_3rd_party_host_32.exe".into(), "SDK core, helper process");
        add("wa_3rd_party_host_64.exe".into(), "SDK core, helper process");
    }

    let manageability = "Manageability module";
    match method {
        100_001 => add(library("libwaaddon"), "Add-on module"),
        100..=28_999 => add(library("libwalocal"), manageability),
        30_000..=39_999 => add(library("libwadeviceinfo"), "Device info module"),
        40_000..=49_999 => {
            add(library("libwalocal"), manageability);
            add(library("libwaremoval"), "Removal module");
        }
        50_000..=59_999 => {
            add(library("libwalocal"), manageability);
            add(library("libwavmodapi"), "Vulnerability module");
        }
        60_000..=69_999 => add(library("libwacollector"), "Diagnostics module"),
        70_000..=79_999 => add(library("libwaadbrowser"), "Advanced browser module"),
        97_000..=97_999 => add(library("libwanetscan"), "Network scan module"),
        _ => {}
    }
    for (file, purpose) in crate::sdk::data_files(method) {
        add(file.to_string(), purpose);
    }
    files
}

/// The files several methods need between them, each once.
pub fn union(methods: impl Iterator<Item = i64>) -> Vec<Needed> {
    let mut files: Vec<Needed> = Vec::new();
    for file in methods.flat_map(needed) {
        if !files.contains(&file) {
            files.push(file);
        }
    }
    files
}

/// The size of every file in the SDK folder, by name.
pub fn sizes(folder: &Path) -> BTreeMap<String, u64> {
    let entries = std::fs::read_dir(folder).into_iter().flatten().flatten();
    entries
        .filter_map(|entry| {
            // Follows the links the Linux libraries are found through.
            let data = std::fs::metadata(entry.path()).ok().filter(|data| data.is_file())?;
            Some((entry.file_name().to_string_lossy().into_owned(), data.len()))
        })
        .collect()
}

/// "9 files, 65.1 MB", and how many of them are not in the folder and so not counted.
pub fn summary(files: &[Needed], sizes: &BTreeMap<String, u64>) -> String {
    let total: u64 = files.iter().filter_map(|f| sizes.get(&f.file)).sum();
    let missing = files.iter().filter(|f| !sizes.contains_key(&f.file)).count();
    let text = format!("{} files, {}", files.len(), size(total));
    match missing {
        0 => text,
        n => format!("{text} + {n} not downloaded"),
    }
}

pub fn size(bytes: u64) -> String {
    match bytes as f64 / 1_048_576.0 {
        mb if mb >= 0.1 => format!("{mb:.1} MB"),
        _ => format!("{} KB", bytes.div_ceil(1024)),
    }
}

#[cfg(test)]
mod tests {
    use super::*;

    fn names(method: i64) -> Vec<String> {
        needed(method).into_iter().map(|f| f.file).collect()
    }

    #[test]
    fn each_kind_of_method_names_its_library() {
        for (method, name) in [
            (1000, "libwalocal"),
            (30001, "libwadeviceinfo"),
            (40000, "libwaremoval"),
            (50901, "libwavmodapi"),
            (60001, "libwacollector"),
            (70001, "libwaadbrowser"),
            (97770, "libwanetscan"),
        ] {
            assert!(names(method).contains(&library(name)), "{method}");
        }
        let core = names(0);
        assert!(core.contains(&library("libwaresource")) && !core.contains(&library("libwalocal")));
    }

    #[test]
    fn data_files_are_included_once() {
        assert!(names(50505).contains(&"v2mod.dat".to_string()));
        let all = union([50505, 50506, 0].into_iter());
        assert_eq!(all.iter().filter(|f| f.file == "v2mod.dat").count(), 1);
        assert_eq!(names(50505).contains(&"liv.dat".to_string()), cfg!(target_os = "linux"));
        assert_eq!(names(50505).contains(&"mav.dat".to_string()), cfg!(target_os = "macos"));
        #[cfg(windows)]
        assert!(names(50300).contains(&"patch.dat".to_string()) && names(50300).contains(&"ap_checksum.dat".to_string()));
    }

    #[test]
    fn totals_leave_out_what_is_not_there() {
        let files = [Needed { file: "a".into(), purpose: "" }, Needed { file: "b".into(), purpose: "" }];
        let mut sizes = BTreeMap::from([("a".to_string(), 3 * 1_048_576)]);
        assert_eq!(summary(&files, &sizes), "2 files, 3.0 MB + 1 not downloaded");
        sizes.insert("b".into(), 1_572_864);
        assert_eq!(summary(&files, &sizes), "2 files, 4.5 MB");
        assert_eq!(size(448), "1 KB");
    }
}
