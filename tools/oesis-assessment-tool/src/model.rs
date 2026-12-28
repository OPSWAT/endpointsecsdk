//! Products as the SDK reports them.

use serde_json::Value;

#[derive(Clone, Debug, serde::Serialize, serde::Deserialize)]
pub struct Product {
    pub signature: i64,
    pub name: String,
    pub vendor: String,
    pub sig_name: String,
    pub categories: Vec<i64>,
    pub version: Option<String>,
}

/// Reads the reply of WAAPI_MID_DETECT_PRODUCTS (method 0).
pub fn parse_detected(result: &Value) -> Vec<Product> {
    let Some(list) = result.get("detected_products").and_then(Value::as_array) else {
        return Vec::new();
    };
    let mut products: Vec<Product> = list
        .iter()
        .filter_map(|p| {
            let text = |v: &Value| v.get("name").and_then(Value::as_str).unwrap_or("").to_string();
            Some(Product {
                signature: p.get("signature")?.as_i64()?,
                name: p.get("product").map(text).unwrap_or_default(),
                vendor: p.get("vendor").map(text).unwrap_or_default(),
                sig_name: p.get("sig_name").and_then(Value::as_str).unwrap_or("").to_string(),
                // Either plain numbers or objects with an "id".
                categories: p
                    .get("categories")
                    .and_then(Value::as_array)
                    .map(|c| c.iter().filter_map(|x| x.as_i64().or_else(|| x.get("id")?.as_i64())).collect())
                    .unwrap_or_default(),
                version: None,
            })
        })
        .collect();
    products.sort_by(|a, b| a.name.to_lowercase().cmp(&b.name.to_lowercase()).then(a.signature.cmp(&b.signature)));
    products
}
