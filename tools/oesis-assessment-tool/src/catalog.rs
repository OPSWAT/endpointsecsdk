//! The SDK's categories and methods, with their parameters and descriptions. The data is the
//! same set of definitions the original OESISEndpointAssessmentTool carried.

use std::collections::{BTreeMap, BTreeSet};

use serde::Deserialize;
use serde_json::Value;

use crate::docs::{self, DocMethod};

#[derive(Clone, Debug, Deserialize)]
pub struct Param {
    #[serde(default)]
    pub name: String,
    #[serde(default, rename = "type")]
    pub kind: String,
    #[serde(default)]
    pub desc: String,
    /// The caller may leave this input out.
    #[serde(default)]
    pub optional: bool,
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
    /// Superseded: marked as deprecated in the documentation, and left off every list.
    #[serde(skip)]
    pub deprecated: bool,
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

/// One entry of a module on the home screen's left-hand list.
#[derive(Clone, Debug, Deserialize)]
pub struct ModuleMethod {
    pub id: i64,
    pub name: String,
    #[serde(default)]
    pub operation: Option<String>,
}

/// A group of methods as the original tool lists them (OESIS Framework CORE, COMPLIANCE...).
#[derive(Clone, Debug, Deserialize)]
pub struct Module {
    pub name: String,
    pub methods: Vec<ModuleMethod>,
}

pub struct Catalog {
    pub categories: Vec<Category>,
    pub methods: Vec<Method>,
    pub modules: Vec<Module>,
    /// Methods called for the endpoint as a whole, so no product signature is sent.
    no_signature: BTreeSet<i64>,
    /// Whether the lists were built from the documentation website's data.
    pub from_docs: bool,
}

/// Methods left off the lists: those of WADriver and of the modules no longer sold, and two
/// that are of no use from this tool. UpdateLicenseInfo (3) is for online licensing, and
/// FetchRemoteData (1032) is for patch management products, few of which implement it. They can
/// still be sent by typing the request, or from the command line.
fn retired(id: i64) -> bool {
    matches!(id, 3 | 1032) || (29000..30000).contains(&id) || (80000..90000).contains(&id) || id >= 120000
}

/// The methods the documentation marks as deprecated, for when its data is not there to say so.
const DEPRECATED: &[i64] = &[30005, 40002, 50509];

/// The module a method belongs to, from the SDK's method numbering.
fn home(id: i64) -> &'static str {
    match id {
        0..=99 | 100..=110 | 1024 | 1032 | 100001 => "OESIS Framework CORE",
        // 50901 is CollectDeviceInventory.
        30000..=39999 | 50901 => "DEVICE INFO",
        40000..=49999 => "CLEANUP",
        // Patch data, patch levels and installers, for products, the system and drivers.
        50200..=50399 | 50500 | 50550 | 50900 | 50902 | 50903 => "PATCH MANAGEMENT",
        50000..=59999 => "VULNERABILITY",
        60000..=69999 => "DIAGNOSTIC",
        70000..=79999 => "PRIVACY",
        97000..=97999 => "NETWORK SCAN",
        111..=28999 => "COMPLIANCE",
        _ => "OTHER",
    }
}

fn group_of(id: i64) -> Group {
    match id {
        0..=99 => Group::Core,
        100..=999 => Group::Common,
        _ => Group::Product,
    }
}

/// Methods known to act on the endpoint as a whole; the documentation's data adds to these.
const NO_SIGNATURE: &[i64] = &[
    1, 111, 1024, 1035, 29001, 29002, 29003, 29004, 29005, 29006, 29010, 29011, 29012, 29013, 29014, 29015, 29017, 29018, 29019, 29020, 29021, 29022, 29023, 30001, 30002, 30003, 30004, 30005, 30006,
    30007, 30008, 30009, 30010, 30011, 30012, 30013, 40002, 40003, 50200, 50302, 50304, 50305, 50306, 50506, 50507, 50509, 50520, 50550, 50701, 50703, 50900, 50901, 50902, 50903, 50904, 60001, 60002,
    60003, 60004, 60005, 80001, 80003, 80004, 80005, 80006, 80007, 80008, 80009, 80010, 80011, 80012, 80014, 97770, 97771, 97772, 97773, 100001, 120001, 120002, 120003, 120004, 120005, 120010,
    120011, 120012, 120013,
];

const LATEST_INSTALLER: i64 = 50300;

/// Methods that change the endpoint (start, stop, uninstall, update, delete, download...).
/// The UI asks for confirmation before running one.
const CHANGES_SYSTEM: &[i64] = &[
    3, 102, 103, 107, 1003, 1005, 1006, 1014, 1015, 1016, 1019, 1021, 1025, 1027, 1028, 1029, 1033, 29001, 29003, 29004, 29006, 29013, 29014, 29015, 29017, 29018, 29021, 29022, 30008, 30012, 40000,
    40001, 40002, 40003, 50200, 50300, 50301, 50305, 50903, 60001, 60002, 60003, 70002, 70003, 70004, 70005, 70006, 70007, 70008, 70009, 80001, 80002, 80003, 80004, 80006, 80011, 80012, 80013, 80014,
    97771, 120001, 120002, 120003, 120005, 120010, 120011, 120013,
];

/// Read-only state methods run automatically when a product is selected.
const STATE_METHODS: &[i64] = &[1000, 1001, 1004, 1007, 1008, 1009, 1010, 1011, 1012];

impl Catalog {
    pub fn load() -> Self {
        let parse = |text: &str, group: Group| -> Vec<Method> {
            let mut list: Vec<Method> = serde_json::from_str(text).expect("embedded method definitions");
            for method in &mut list {
                method.group = group;
                method.deprecated = DEPRECATED.contains(&method.id);
            }
            list
        };
        let mut methods = parse(include_str!("../assets/methods_core.json"), Group::Core);
        methods.extend(parse(include_str!("../assets/methods_common.json"), Group::Common));
        methods.extend(parse(include_str!("../assets/methods_product.json"), Group::Product));
        // Methods added to the SDK after the original tool's lists were written.
        let mut extra = parse(include_str!("../assets/methods_extra.json"), Group::Product);
        for method in &mut extra {
            method.group = group_of(method.id);
        }
        methods.extend(extra);
        let categories: Vec<Category> = serde_json::from_str(include_str!("../assets/categories.json")).expect("embedded category definitions");
        let mut modules: Vec<Module> = serde_json::from_str(include_str!("../assets/modules.json")).expect("embedded module definitions");
        // Listed alphabetically on the left.
        for module in &mut modules {
            module.methods.sort_by_key(|m| m.name.to_lowercase());
        }
        let mut catalog = Self {
            categories,
            methods,
            modules,
            no_signature: NO_SIGNATURE.iter().copied().collect(),
            from_docs: false,
        };
        // The last copy of the website's method list, when there is one.
        if let Some(methods) = docs::saved() {
            catalog.apply_docs(methods);
        }
        catalog
    }

    /// Rebuilds the method definitions and the module lists from the documentation's data.
    /// The built-in lists only decide which module a method they already know sits in.
    pub fn apply_docs(&mut self, documented: Vec<DocMethod>) {
        let ids: BTreeSet<i64> = documented.iter().filter(|m| !m.deprecated).map(|m| m.id).collect();
        for module in &mut self.modules {
            module.methods.retain(|entry| ids.contains(&entry.id));
        }
        for doc in documented {
            if doc.no_signature && doc.id >= 100 {
                self.no_signature.insert(doc.id);
            }
            if !retired(doc.id) && !doc.deprecated {
                let listed = self.modules.iter().any(|m| m.methods.iter().any(|e| e.id == doc.id));
                if !listed {
                    let name = home(doc.id);
                    let entry = ModuleMethod {
                        id: doc.id,
                        name: doc.friendly_name.clone(),
                        operation: None,
                    };
                    match self.modules.iter_mut().find(|m| m.name == name) {
                        Some(module) => module.methods.push(entry),
                        None => self.modules.push(Module {
                            name: name.to_string(),
                            methods: vec![entry],
                        }),
                    }
                }
            }
            let group = self.method(doc.id).map_or(group_of(doc.id), |m| m.group);
            let method = Method {
                id: doc.id,
                name: doc.name,
                friendly_name: doc.friendly_name,
                brief: doc.brief,
                in_params: doc.in_params,
                out_params: doc.out_params,
                group,
                deprecated: doc.deprecated,
            };
            match self.methods.iter_mut().find(|m| m.id == method.id) {
                Some(existing) => *existing = method,
                None => self.methods.push(method),
            }
        }
        for module in &mut self.modules {
            module.methods.sort_by_key(|m| m.name.to_lowercase());
        }
        self.from_docs = true;
    }

    pub fn method(&self, id: i64) -> Option<&Method> {
        self.methods.iter().find(|m| m.id == id)
    }

    /// Finds a method by number, WAAPI name or friendly name.
    pub fn find_method(&self, text: &str) -> Option<&Method> {
        if let Ok(id) = text.parse::<i64>() {
            return self.method(id);
        }
        self.methods.iter().find(|m| m.name.eq_ignore_ascii_case(text) || m.friendly_name.eq_ignore_ascii_case(text))
    }

    pub fn method_label(&self, id: i64) -> String {
        match self.method(id) {
            Some(m) => format!("{} ({})", m.friendly_name, id),
            None => format!("Method {id}"),
        }
    }

    pub fn category_name(&self, id: i64) -> String {
        self.categories.iter().find(|c| c.id == id).map(|c| c.friendly_name.clone()).unwrap_or_else(|| format!("Category {id}"))
    }

    /// Whether the method is called for a product (true) or for the endpoint as a whole.
    pub fn takes_product(&self, id: i64) -> bool {
        id >= 100 && !self.no_signature.contains(&id)
    }

    /// Whether running the method with this input changes the endpoint. GetLatestInstaller
    /// does so only when it is told to download (1); otherwise it just returns a link or an
    /// identifier. The input is the request, or its extra parameters alone.
    pub fn changes_system(&self, id: i64, input: &str) -> bool {
        if id == LATEST_INSTALLER {
            let input: Value = serde_json::from_str(input).unwrap_or(Value::Null);
            let input = input.get("input").unwrap_or(&input);
            return !matches!(input.get("download").map(Value::as_i64), None | Some(Some(0 | 2)));
        }
        CHANGES_SYSTEM.contains(&id)
    }

    /// The product categories a method works with. Empty when the documentation names none:
    /// the method then works with any product, or needs none.
    pub fn categories_for(&self, method: i64) -> Vec<&Category> {
        let key = method.to_string();
        self.categories.iter().filter(|c| c.supported_methods.contains_key(&key)).collect()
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
