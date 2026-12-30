//! Method definitions read from the SDK documentation website, so the method lists follow the
//! published documentation instead of the copy built into the program. The last download is
//! kept in the cache folder and used when the website cannot be reached.

use std::io::Read;
use std::path::PathBuf;
use std::time::Duration;

use serde_json::Value;

use crate::cache;
use crate::catalog::Param;

/// The published SDK documentation.
pub const SITE: &str = "https://software.opswat.com/OESIS_V4/html/";

/// The data file behind the documentation's method pages: `var G_METHODS = [ ... ]`.
const FILE: &str = "data/auto_methods.js";

/// Larger than the file has ever been; a guard against a runaway reply.
const LIMIT: u64 = 16 * 1024 * 1024;

pub struct DocMethod {
    pub id: i64,
    pub name: String,
    pub friendly_name: String,
    pub brief: String,
    pub in_params: Vec<Param>,
    pub out_params: Vec<Param>,
    pub deprecated: bool,
    /// The method is called for the endpoint, not for a product.
    pub no_signature: bool,
}

/// Reads the documentation's method list. `None` when the text is not that list.
pub fn parse(text: &str) -> Option<Vec<DocMethod>> {
    let list: Vec<Value> = serde_json::from_str(text.get(text.find('[')?..=text.rfind(']')?)?).ok()?;
    let word = |value: &Value, key: &str| value.get(key).and_then(Value::as_str).unwrap_or("").to_string();
    let flag = |value: &Value, key: &str| value.get(key).and_then(Value::as_bool).unwrap_or(false);
    let params = |value: &Value, key: &str| -> Vec<Param> {
        value
            .get(key)
            .and_then(Value::as_array)
            .map(|list| {
                list.iter()
                    .map(|p| Param {
                        name: word(p, "name"),
                        kind: word(p, "type"),
                        desc: word(p, "desc"),
                        optional: flag(p, "optional"),
                    })
                    .collect()
            })
            .unwrap_or_default()
    };
    let methods: Vec<DocMethod> = list
        .iter()
        .filter(|m| m.get("show_in_documentation").and_then(Value::as_bool) != Some(false))
        .filter_map(|m| {
            let friendly_name = word(m, "friendly_name");
            if friendly_name.is_empty() {
                return None;
            }
            let in_params = params(m, "in_params");
            // "override_default_in" means the method replaces the standard inputs, of which the
            // signature is one, with its own list. That list can name the signature itself, as
            // GetLatestInstaller's does, and then the method is still called for a product.
            let no_signature = flag(m, "override_default_in") && !in_params.iter().any(|p| p.name == "signature");
            Some(DocMethod {
                id: m.get("id")?.as_i64()?,
                name: word(m, "name"),
                friendly_name,
                brief: word(m, "brief"),
                in_params,
                out_params: params(m, "out_params"),
                deprecated: flag(m, "deprecated"),
                no_signature,
            })
        })
        .collect();
    // A page that is not the method list must not empty the program's own lists.
    (methods.len() >= 20).then_some(methods)
}

fn file() -> PathBuf {
    cache::directory().join("methods.js")
}

/// The list from the last successful download.
pub fn saved() -> Option<Vec<DocMethod>> {
    parse(&std::fs::read_to_string(file()).ok()?)
}

/// Downloads the list from the website and keeps a copy for the next start.
pub fn download() -> Result<Vec<DocMethod>, String> {
    let agent = ureq::AgentBuilder::new().timeout_connect(Duration::from_secs(10)).timeout(Duration::from_secs(40)).build();
    let response = agent.get(&format!("{SITE}{FILE}")).call().map_err(|error| match error {
        ureq::Error::Status(code, _) => format!("HTTP {code}"),
        ureq::Error::Transport(transport) => transport.kind().to_string(),
    })?;
    let mut text = String::new();
    response.into_reader().take(LIMIT).read_to_string(&mut text).map_err(|e| e.to_string())?;
    let methods = parse(&text).ok_or("the reply was not the method list")?;

    let path = file();
    if let Some(folder) = path.parent() {
        let _ = std::fs::create_dir_all(folder);
    }
    let partial = path.with_extension("js.part");
    if std::fs::write(&partial, &text).is_ok() {
        let _ = std::fs::rename(&partial, &path);
    }
    Ok(methods)
}

#[cfg(test)]
mod tests {
    use super::*;
    use crate::catalog::Catalog;

    /// A documentation page with enough methods to be accepted, in the site's own format.
    fn page(methods: &str) -> String {
        let filler: Vec<String> = (900_000..900_020).map(|id| format!(r#"{{"id":{id},"friendly_name":"Filler{id}","in_params":[]}}"#)).collect();
        format!("[{methods},{}]", filler.join(","))
    }

    #[test]
    fn a_method_whose_own_inputs_name_the_signature_takes_a_product() {
        let list = parse(&page(
            r#"{"id":50300,"friendly_name":"GetLatestInstaller","override_default_in":true,"in_params":[{"name":"signature","type":"number","optional":false}]},
               {"id":50302,"friendly_name":"LoadPatchDatabase","override_default_in":true,"in_params":[{"name":"dat_input_source_file","type":"string","optional":false}]}"#,
        ))
        .expect("a method list");
        let mut catalog = Catalog::load();
        assert!(catalog.takes_product(50300) && catalog.takes_product(50301), "built-in list");
        catalog.apply_docs(list);
        assert!(catalog.takes_product(50300), "documentation's list");
        assert!(!catalog.takes_product(50302));
    }

    #[test]
    fn patch_and_vulnerability_methods_are_listed_apart() {
        let modules_of = |catalog: &Catalog, id: i64| -> Vec<String> { catalog.modules.iter().filter(|m| m.methods.iter().any(|e| e.id == id)).map(|m| m.name.clone()).collect() };
        let patch = [50200, 50300, 50301, 50302, 50500, 50550, 50902];
        let vulnerability = [50503, 50505, 50520, 50904];
        let check = |catalog: &Catalog| {
            patch.iter().for_each(|&id| assert_eq!(modules_of(catalog, id), ["PATCH MANAGEMENT"], "{id}"));
            vulnerability.iter().for_each(|&id| assert_eq!(modules_of(catalog, id), ["VULNERABILITY"], "{id}"));
            assert_eq!(modules_of(catalog, 50901), ["DEVICE INFO"]);
        };
        let mut catalog = Catalog::load();
        check(&catalog);
        // With one method the program has not heard of, which goes by its number.
        let methods: Vec<String> = patch
            .iter()
            .chain(&vulnerability)
            .chain(&[50310, 50901])
            .map(|id| format!(r#"{{"id":{id},"friendly_name":"M{id}"}}"#))
            .collect();
        catalog.apply_docs(parse(&page(&methods.join(","))).expect("a method list"));
        check(&catalog);
        assert_eq!(modules_of(&catalog, 50310), ["PATCH MANAGEMENT"]);
    }

    #[test]
    fn wadriver_methods_are_not_listed() {
        let mut catalog = Catalog::load();
        catalog.apply_docs(parse(&page(r#"{"id":29001,"friendly_name":"WADriverMethod"}"#)).expect("a method list"));
        assert!(!catalog.modules.iter().any(|m| m.name == "WADRIVER" || m.methods.iter().any(|e| e.id == 29001)));
    }

    #[test]
    fn deprecated_methods_are_not_listed() {
        let listed = |catalog: &Catalog, id: i64| catalog.modules.iter().any(|m| m.methods.iter().any(|e| e.id == id));
        let mut catalog = Catalog::load();
        for id in [30005, 40002, 50509] {
            assert!(!listed(&catalog, id) && catalog.method(id).is_some_and(|m| m.deprecated), "{id}");
        }
        // One the program does not know to be deprecated until the documentation says so.
        assert!(listed(&catalog, 50503));
        let methods = r#"{"id":50503,"friendly_name":"M1","deprecated":true},{"id":50505,"friendly_name":"M2"}"#;
        catalog.apply_docs(parse(&page(methods)).expect("a method list"));
        assert!(!listed(&catalog, 50503) && listed(&catalog, 50505));
        // It can still be sent by typing the request.
        assert!(catalog.method(50503).is_some_and(|m| m.deprecated));
    }

    #[test]
    fn get_latest_installer_asks_first_only_when_it_downloads() {
        let catalog = Catalog::load();
        let asks = |input: &str| catalog.changes_system(50300, input);
        assert!(!asks(r#"{"input":{"method":50300,"signature":3241}}"#));
        assert!(!asks(r#"{"input":{"method":50300,"signature":3241,"download":0}}"#));
        assert!(!asks("{}") && !asks(""));
        assert!(asks(r#"{"input":{"method":50300,"signature":3241,"download":1}}"#));
        assert!(asks(r#"{"download":1}"#) && asks(r#"{"download":"1"}"#));
        assert!(catalog.changes_system(50301, "{}"));
    }
}
