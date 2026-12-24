//! The SDK's return codes and what its documentation says each one means.

use std::collections::HashMap;
use std::sync::OnceLock;

use serde::Deserialize;

#[derive(Deserialize)]
struct Entry {
    id: i64,
    name: String,
    brief: String,
}

fn table() -> &'static HashMap<i64, (String, String)> {
    static TABLE: OnceLock<HashMap<i64, (String, String)>> = OnceLock::new();
    TABLE.get_or_init(|| {
        // Taken from the SDK documentation (data/auto_error_codes.js).
        let entries: Vec<Entry> = serde_json::from_str(include_str!("../assets/error_codes.json")).unwrap_or_default();
        entries.into_iter().map(|e| (e.id, (e.name, e.brief))).collect()
    })
}

/// The documented name of a return code, for example WAAPI_ERROR_COMPONENT_NOT_DEPLOYED.
pub fn name(code: i64) -> Option<&'static str> {
    table().get(&code).map(|(name, _)| name.as_str())
}

/// The documented meaning of a return code, as a plain sentence.
pub fn meaning(code: i64) -> Option<String> {
    let (_, brief) = table().get(&code)?;
    // The documentation words every entry as "Defines an error when ...".
    let text = brief.trim();
    let text = ["Defines an error when ", "Defines a failure condition ", "Defines an error "]
        .iter()
        .find_map(|lead| text.strip_prefix(lead))
        .unwrap_or(text);
    let mut letters = text.chars();
    Some(match letters.next() {
        Some(first) => first.to_uppercase().collect::<String>() + letters.as_str(),
        None => String::new(),
    })
}

/// "-9 WAAPI_ERROR_COMPONENT_NOT_DEPLOYED: A call is made to ..." or just the number when
/// the documentation does not list the code.
pub fn describe(code: i64) -> String {
    match (name(code), meaning(code)) {
        (Some(name), Some(meaning)) => format!("{code} {name}: {meaning}"),
        _ => code.to_string(),
    }
}

#[cfg(test)]
mod tests {
    use super::*;

    #[test]
    fn documented_codes_are_named() {
        assert_eq!(name(-9), Some("WAAPI_ERROR_COMPONENT_NOT_DEPLOYED"));
        assert_eq!(name(-12), Some("WAAPI_ERROR_COMPONENT_METHOD_NOT_IMPLEMENTED"));
        assert!(meaning(-9).unwrap().contains("licensed, but is not deployed"));
        assert!(describe(-9).starts_with("-9 WAAPI_ERROR_COMPONENT_NOT_DEPLOYED: "));
    }

    #[test]
    fn unknown_codes_are_just_the_number() {
        assert_eq!(describe(-987_654), "-987654");
    }
}
