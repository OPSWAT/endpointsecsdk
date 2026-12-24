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
            Some(DocMethod {
                id: m.get("id")?.as_i64()?,
                name: word(m, "name"),
                friendly_name,
                brief: word(m, "brief"),
                in_params: params(m, "in_params"),
                out_params: params(m, "out_params"),
                deprecated: flag(m, "deprecated"),
                no_signature: flag(m, "override_default_in"),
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
