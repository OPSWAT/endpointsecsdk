//! The SDK's categories and methods, with their parameters and descriptions. The data is the
//! same set of definitions the original OESISEndpointAssessmentTool carried.

use std::collections::BTreeMap;

use serde::Deserialize;

#[derive(Clone, Debug, Deserialize)]
pub struct Param {
    #[serde(default)]
    pub name: String,
    #[serde(default, rename = "type")]
    pub kind: String,
    #[serde(default)]
    pub desc: String,
}

#[derive(Clone, Copy, Debug, PartialEq, Eq)]
pub enum Group {
    Core,
    Common,
    Product,
}

impl Group {
    pub fn title(self) -> &'static str {
        match self {
            Group::Core => "Core",
            Group::Common => "Common product methods",
            Group::Product => "Category and module methods",
        }
    }
}

#[derive(Clone, Debug, Deserialize)]
pub struct Method {
    pub id: i64,
    #[serde(default)]
    pub name: String,
    #[serde(default)]
    pub friendly_name: String,
    #[serde(default)]
    pub brief: String,
    #[serde(default)]
    pub in_params: Vec<Param>,
    #[serde(default)]
    pub out_params: Vec<Param>,
    #[serde(skip, default = "default_group")]
    pub group: Group,
}

fn default_group() -> Group {
    Group::Product
}

#[derive(Clone, Debug, Deserialize)]
pub struct Category {
    pub id: i64,
    #[serde(default)]
    pub name: String,
    #[serde(default)]
    pub friendly_name: String,
    #[serde(default)]
    pub supported_methods: BTreeMap<String, String>,
}

pub struct Catalog {
    pub categories: Vec<Category>,
    pub methods: Vec<Method>,
}

/// Methods that change the endpoint (start, stop, uninstall, update, delete, download...).
/// The UI asks for confirmation before running one.
const CHANGES_SYSTEM: &[i64] = &[
    3, 102, 103, 107, 1003, 1005, 1006, 1014, 1015, 1016, 1019, 1021, 29001, 29003, 29004, 29006, 40000, 50300,
    50301, 60001, 60002, 60003, 70002, 70003, 70004, 70005, 70006, 70007, 70008, 80001, 80002, 80003, 80004, 80006,
    80011,
];

/// Read-only state methods run automatically when a product is selected.
const STATE_METHODS: &[i64] = &[1000, 1001, 1004, 1007, 1008, 1009, 1010, 1011, 1012];

impl Catalog {
    pub fn load() -> Self {
        let parse = |text: &str, group: Group| -> Vec<Method> {
            let mut list: Vec<Method> = serde_json::from_str(text).expect("embedded method definitions");
            list.iter_mut().for_each(|m| m.group = group);
            list
        };
        let mut methods = parse(include_str!("../assets/methods_core.json"), Group::Core);
        methods.extend(parse(include_str!("../assets/methods_common.json"), Group::Common));
        methods.extend(parse(include_str!("../assets/methods_product.json"), Group::Product));
        let categories: Vec<Category> =
            serde_json::from_str(include_str!("../assets/categories.json")).expect("embedded category definitions");
        Self { categories, methods }
    }

    pub fn method(&self, id: i64) -> Option<&Method> {
        self.methods.iter().find(|m| m.id == id)
    }

    /// Finds a method by number, WAAPI name or friendly name.
    pub fn find_method(&self, text: &str) -> Option<&Method> {
        if let Ok(id) = text.parse::<i64>() {
            return self.method(id);
        }
        self.methods
            .iter()
            .find(|m| m.name.eq_ignore_ascii_case(text) || m.friendly_name.eq_ignore_ascii_case(text))
    }

    pub fn method_label(&self, id: i64) -> String {
        match self.method(id) {
            Some(m) => format!("{} ({})", m.friendly_name, id),
            None => format!("Method {id}"),
        }
    }

    pub fn category_name(&self, id: i64) -> String {
        self.categories
            .iter()
            .find(|c| c.id == id)
            .map(|c| c.friendly_name.clone())
            .unwrap_or_else(|| format!("Category {id}"))
    }

    pub fn changes_system(&self, id: i64) -> bool {
        CHANGES_SYSTEM.contains(&id)
    }

    /// The read-only methods worth running for a product in these categories.
    pub fn detail_methods(&self, categories: &[i64]) -> Vec<i64> {
        let mut ids = vec![101, 104, 109];
        for category in self.categories.iter().filter(|c| categories.contains(&c.id)) {
            for key in category.supported_methods.keys() {
                if let Ok(id) = key.parse::<i64>() {
                    if STATE_METHODS.contains(&id) && !ids.contains(&id) {
                        ids.push(id);
                    }
                }
            }
        }
        ids
    }
}

/// Turns the HTML fragments used in the method descriptions into plain text.
pub fn plain_text(html: &str) -> String {
    let mut out = String::with_capacity(html.len());
    let mut rest = html;
    while let Some(start) = rest.find('<') {
        out.push_str(&rest[..start]);
        match rest[start..].find('>') {
            Some(end) => {
                let tag = rest[start + 1..start + end].trim().to_ascii_lowercase();
                if tag.starts_with("br") || tag == "/p" || tag.starts_with("li") {
                    out.push('\n');
                }
                rest = &rest[start + end + 1..];
            }
            None => {
                out.push_str(&rest[start..]);
                rest = "";
            }
        }
    }
    out.push_str(rest);
    out.replace("&lt;", "<")
        .replace("&gt;", ">")
        .replace("&quot;", "\"")
        .replace("&#39;", "'")
        .replace("&nbsp;", " ")
        .replace("&amp;", "&")
        .trim()
        .to_string()
}
