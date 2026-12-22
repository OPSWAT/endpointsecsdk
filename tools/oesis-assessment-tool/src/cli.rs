//! Command-line mode: the same SDK calls as the window, with JSON on standard output.

use std::path::PathBuf;

use serde_json::{json, Value};

use crate::catalog::Catalog;
use crate::model;
use crate::sdk::{Sdk, SdkLocation};

const HELP: &str = "\
OESIS Endpoint Assessment Tool

Usage:
  oesis-assessment-tool                         open the window
  oesis-assessment-tool gui [--view V] [--signature N] [--run METHOD]
                                                open the window on a page (home, developer, device,
                                                license, log), select a product, run a method
  oesis-assessment-tool scan [--category N]     detect products and their versions
  oesis-assessment-tool invoke <method> [--signature N] [--params JSON]
                                                call one SDK method (number or name)
  oesis-assessment-tool os-info                 operating system information
  oesis-assessment-tool license                 licence information
  oesis-assessment-tool sdk-info                modules and versions the SDK reports at setup
  oesis-assessment-tool update                  download the latest SDK and Analog catalogue data
  oesis-assessment-tool methods                 list the methods this tool knows
  oesis-assessment-tool categories              list the product categories

Options:
  --sdk-dir DIR       folder that holds libwaapi (or set OESIS_SDK_DIR)
  --license-dir DIR   folder that holds license.cfg and pass_key.txt (or set OESIS_LICENSE_DIR)
";

/// Reads the options of the "gui" command.
pub fn gui_options(args: &[String]) -> Result<crate::app::Startup, String> {
    let mut startup = crate::app::Startup::default();
    let mut pairs = args.chunks(2);
    for pair in &mut pairs {
        match (pair[0].as_str(), pair.get(1)) {
            ("--view", Some(value)) => startup.view = Some(value.clone()),
            ("--signature", Some(value)) => {
                startup.signature = Some(value.parse().map_err(|_| "--signature must be a number".to_string())?)
            }
            ("--run", Some(value)) => startup.run = Some(value.clone()),
            ("--sdk-debug", Some(value)) => startup.sdk_debug = value.split(',').map(|v| matches!(v, "on" | "yes" | "true" | "1")).collect(),
            ("--log", Some(value)) => startup.log = matches!(value.as_str(), "on" | "yes" | "true" | "1"),
            (other, _) => return Err(format!("gui: unexpected \"{other}\". Use --view V, --signature N, --run METHOD, --log on and --sdk-debug on|off.")),
        }
    }
    Ok(startup)
}

pub fn run(args: &[String]) -> i32 {
    match run_inner(args) {
        Ok(code) => code,
        Err(message) => {
            eprintln!("{message}");
            2
        }
    }
}

fn run_inner(args: &[String]) -> Result<i32, String> {
    let mut positional: Vec<&str> = Vec::new();
    let mut options: std::collections::HashMap<&str, &str> = Default::default();
    let mut i = 0;
    while i < args.len() {
        let arg = args[i].as_str();
        if matches!(arg, "-h" | "--help" | "help" | "/?") {
            print!("{HELP}");
            return Ok(0);
        }
        if let Some(name) = arg.strip_prefix("--") {
            let value = args.get(i + 1).ok_or_else(|| format!("--{name} needs a value"))?;
            options.insert(name, value.as_str());
            i += 2;
        } else {
            positional.push(arg);
            i += 1;
        }
    }
    let number = |name: &str| -> Result<Option<i64>, String> {
        options.get(name).map(|v| v.parse::<i64>().map_err(|_| format!("--{name} must be a number"))).transpose()
    };

    let catalog = Catalog::load();
    let command = *positional.first().ok_or(HELP)?;

    match command {
        "methods" => {
            for m in &catalog.methods {
                println!("{:>6}  {:<34} {}", m.id, m.friendly_name, m.name);
            }
            return Ok(0);
        }
        "categories" => {
            for c in &catalog.categories {
                println!("{:>3}  {:<26} {}", c.id, c.friendly_name, c.name);
            }
            return Ok(0);
        }
        "update" => {
            // Download the SDK and the Analog catalogue data into the SDK folder.
            let target = options.get("sdk-dir").map(PathBuf::from).unwrap_or_else(SdkLocation::update_target);
            let license_dir = options
                .get("license-dir")
                .map(PathBuf::from)
                .or_else(SdkLocation::license_dir)
                .ok_or("No licence folder with download_token.txt was found. Use --license-dir.")?;
            println!("Updating {}", target.display());
            let failed = std::cell::Cell::new(false);
            let last = std::cell::Cell::new(std::time::Instant::now());
            crate::update::run(crate::update::Plan { target, license_dir, in_use: false }, |progress| match progress {
                crate::update::Progress::Step(text) => println!("{text}"),
                crate::update::Progress::Bytes { file, done, total } => {
                    if last.get().elapsed().as_secs() >= 5 || Some(done) == total {
                        last.set(std::time::Instant::now());
                        match total {
                            Some(total) => println!("  {file}: {} of {} MB", done >> 20, total >> 20),
                            None => println!("  {file}: {} MB", done >> 20),
                        }
                    }
                }
                crate::update::Progress::Done { files: 0, .. } => println!("Already up to date."),
                crate::update::Progress::Done { files, .. } => println!("{files} files updated."),
                crate::update::Progress::Failed(message) => {
                    eprintln!("Update failed: {message}");
                    failed.set(true);
                }
            });
            return Ok(if failed.get() { 1 } else { 0 });
        }
        "scan" | "invoke" | "os-info" | "license" | "sdk-info" => {}
        other => return Err(format!("Unknown command \"{other}\".\n\n{HELP}")),
    }

    let location = SdkLocation::find(
        options.get("sdk-dir").map(PathBuf::from),
        options.get("license-dir").map(PathBuf::from),
    )?;
    let (sdk, setup) = Sdk::open(location)?;
    if command == "sdk-info" {
        println!("{}", setup.pretty_response());
        return Ok(0);
    }

    let print_call = |call: crate::sdk::Call| -> i32 {
        println!("{}", call.pretty_response());
        if call.ok() {
            0
        } else {
            eprintln!("SDK returned code {}", call.code);
            1
        }
    };

    match command {
        "os-info" => Ok(print_call(sdk.invoke_method(1, None, &Value::Null))),
        "license" => Ok(print_call(sdk.invoke_method(2, None, &Value::Null))),
        "invoke" => {
            let name = positional.get(1).ok_or("invoke needs a method number or name")?;
            let id = match catalog.find_method(name) {
                Some(m) => m.id,
                None => name.parse::<i64>().map_err(|_| format!("Unknown method \"{name}\". See: methods"))?,
            };
            let params: Value = match options.get("params") {
                Some(text) => serde_json::from_str(text).map_err(|e| format!("--params is not valid JSON: {e}"))?,
                None => Value::Null,
            };
            if !(params.is_null() || params.is_object()) {
                return Err("--params must be a JSON object".into());
            }
            let request = crate::sdk::build_request(id, number("signature")?, &params);
            // Vulnerability and patch methods need their data file loaded first.
            for (label, call) in sdk.prepare(&request) {
                eprintln!("{label}: code {}", call.code);
            }
            Ok(print_call(sdk.invoke(&request)))
        }
        _ => {
            let category = number("category")?.unwrap_or(0);
            let detect = sdk.invoke_method(0, None, &json!({ "category": category, "enable_winget_source": true }));
            if !detect.ok() {
                return Ok(print_call(detect));
            }
            let mut products = model::parse_detected(&detect.result().unwrap_or(Value::Null));
            for product in &mut products {
                let version = sdk.invoke_method(100, Some(product.signature), &Value::Null);
                product.version = version.result().and_then(|r| r.get("version")?.as_str().map(str::to_string));
            }
            let output: Vec<Value> = products
                .iter()
                .map(|p| {
                    json!({
                        "signature": p.signature,
                        "name": p.name,
                        "vendor": p.vendor,
                        "sig_name": p.sig_name,
                        "version": p.version,
                        "categories": p.categories.iter().map(|&c| json!({ "id": c, "name": catalog.category_name(c) })).collect::<Vec<_>>(),
                    })
                })
                .collect();
            println!("{}", serde_json::to_string_pretty(&output).unwrap_or_default());
            Ok(0)
        }
    }
}
