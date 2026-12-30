//! Command-line mode: the same SDK calls as the window, with JSON on standard output.
//!
//! The command line is checked in full before the SDK is looked for or started, so a mistake is
//! reported at once and nothing runs on a line that was not understood.

use std::collections::HashMap;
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
                                                call one SDK method (number or name); --params is a
                                                JSON object of extra inputs, without \"method\" or
                                                \"signature\"
  oesis-assessment-tool os-info                 operating system information
  oesis-assessment-tool license                 licence information
  oesis-assessment-tool sdk-info                modules and versions the SDK reports at setup
  oesis-assessment-tool update                  download the latest SDK and Analog catalogue data
  oesis-assessment-tool methods                 list the methods this tool knows
  oesis-assessment-tool categories              list the product categories

Options for scan, invoke, os-info, license, sdk-info and update:
  --sdk-dir DIR       folder that holds libwaapi (or set OESIS_SDK_DIR). It is used as given:
                      it is an error if the SDK is not there.
  --license-dir DIR   folder that holds license.cfg and pass_key.txt (or set OESIS_LICENSE_DIR)

Exit codes: 0 success, 1 the SDK could not be started or returned an error, 2 the command line
was not understood.
";

/// What each command accepts. Anything else on its line is an error.
struct Command {
    name: &'static str,
    /// How many values without a flag it takes: at least, at most.
    values: (usize, usize),
    options: &'static [&'static str],
    usage: &'static str,
}

const LOCATION: [&str; 2] = ["sdk-dir", "license-dir"];

const COMMANDS: &[Command] = &[
    Command {
        name: "scan",
        values: (0, 0),
        options: &["category", "sdk-dir", "license-dir"],
        usage: "scan [--category N] [--sdk-dir DIR] [--license-dir DIR]",
    },
    Command {
        name: "invoke",
        values: (1, 1),
        options: &["signature", "params", "sdk-dir", "license-dir"],
        usage: "invoke <method> [--signature N] [--params JSON] [--sdk-dir DIR] [--license-dir DIR]",
    },
    Command {
        name: "os-info",
        values: (0, 0),
        options: &LOCATION,
        usage: "os-info [--sdk-dir DIR] [--license-dir DIR]",
    },
    Command {
        name: "license",
        values: (0, 0),
        options: &LOCATION,
        usage: "license [--sdk-dir DIR] [--license-dir DIR]",
    },
    Command {
        name: "sdk-info",
        values: (0, 0),
        options: &LOCATION,
        usage: "sdk-info [--sdk-dir DIR] [--license-dir DIR]",
    },
    Command {
        name: "update",
        values: (0, 0),
        options: &LOCATION,
        usage: "update [--sdk-dir DIR] [--license-dir DIR]",
    },
    Command {
        name: "methods",
        values: (0, 0),
        options: &[],
        usage: "methods",
    },
    Command {
        name: "categories",
        values: (0, 0),
        options: &[],
        usage: "categories",
    },
];

/// A command line that has been checked and is ready to run.
#[derive(Debug, PartialEq)]
pub enum Plan {
    Help,
    Methods,
    Categories,
    Update,
    SdkInfo,
    OsInfo,
    License,
    Scan {
        category: i64,
    },
    /// The complete request to send.
    Invoke {
        request: String,
    },
}

#[derive(Debug, PartialEq)]
pub struct Invocation {
    pub plan: Plan,
    pub sdk_dir: Option<PathBuf>,
    pub license_dir: Option<PathBuf>,
}

impl Invocation {
    /// Whether the command starts the SDK, which is what needs administrator rights.
    pub fn uses_sdk(&self) -> bool {
        !matches!(self.plan, Plan::Help | Plan::Methods | Plan::Categories)
    }
}

/// Checks a whole command line. Nothing is looked for on disk and the SDK is not touched.
pub fn plan(args: &[String], catalog: &Catalog) -> Result<Invocation, String> {
    let help = Invocation {
        plan: Plan::Help,
        sdk_dir: None,
        license_dir: None,
    };
    if args.iter().any(|a| matches!(a.as_str(), "-h" | "--help" | "help" | "/?")) {
        return Ok(help);
    }
    let Some(name) = args.first() else { return Ok(help) };
    let command = COMMANDS.iter().find(|c| c.name == name).ok_or_else(|| format!("Unknown command \"{name}\".\n\n{HELP}"))?;
    let wrong = |problem: String| format!("{}: {problem}\nUsage: oesis-assessment-tool {}", command.name, command.usage);

    let mut values: Vec<&str> = Vec::new();
    let mut options: HashMap<&str, &str> = HashMap::new();
    let mut rest = args[1..].iter().map(String::as_str);
    while let Some(arg) = rest.next() {
        if let Some(option) = arg.strip_prefix("--") {
            if !command.options.contains(&option) {
                return Err(wrong(format!("unknown option \"--{option}\"")));
            }
            // A following flag is not a value: the value was left out.
            let value = rest.next().filter(|v| !v.starts_with("--")).ok_or_else(|| wrong(format!("--{option} needs a value")))?;
            if options.insert(option, value).is_some() {
                return Err(wrong(format!("--{option} is given twice")));
            }
        } else if arg.len() > 1 && arg.starts_with('-') && arg[1..].chars().all(|c| c.is_ascii_alphabetic()) {
            return Err(wrong(format!("unknown option \"{arg}\"")));
        } else {
            values.push(arg);
        }
    }
    if values.len() > command.values.1 {
        return Err(wrong(format!("unexpected \"{}\"", values[command.values.1])));
    }
    let number = |option: &str, least: i64| -> Result<Option<i64>, String> {
        let Some(text) = options.get(option) else { return Ok(None) };
        match text.parse::<i64>() {
            Ok(value) if value >= least => Ok(Some(value)),
            Ok(_) => Err(wrong(format!("--{option} must be {least} or more"))),
            Err(_) => Err(wrong(format!("--{option} must be a number, not \"{text}\""))),
        }
    };

    let plan = match command.name {
        "methods" => Plan::Methods,
        "categories" => Plan::Categories,
        "update" => Plan::Update,
        "sdk-info" => Plan::SdkInfo,
        "os-info" => Plan::OsInfo,
        "license" => Plan::License,
        "scan" => {
            let category = number("category", 0)?.unwrap_or(0);
            if category != 0 && !catalog.categories.iter().any(|c| c.id == category) {
                return Err(wrong(format!("there is no product category {category}. See: oesis-assessment-tool categories")));
            }
            Plan::Scan { category }
        }
        _ => {
            let Some(method) = values.first() else {
                return Err(wrong("it needs a method number or name".into()));
            };
            let id = match (catalog.find_method(method), method.parse::<i64>()) {
                (Some(known), _) => known.id,
                (None, Ok(id)) if id >= 0 => id,
                (None, Ok(_)) => return Err(wrong("the method number cannot be negative".into())),
                (None, Err(_)) => return Err(wrong(format!("unknown method \"{method}\". See: oesis-assessment-tool methods"))),
            };
            let signature = number("signature", 1)?;
            let params = match options.get("params") {
                None => Value::Null,
                Some(text) => {
                    let params: Value = serde_json::from_str(text).map_err(|e| wrong(format!("--params is not valid JSON: {e}")))?;
                    if !params.is_object() {
                        return Err(wrong("--params must be a JSON object, for example {\"category\": 6}".into()));
                    }
                    if let Some(field) = crate::sdk::reserved_in(&params) {
                        let instead = if field == "method" { "Name the method after \"invoke\"" } else { "Use --signature N" };
                        return Err(wrong(format!("--params cannot set \"{field}\". {instead}.")));
                    }
                    params
                }
            };
            Plan::Invoke {
                request: crate::sdk::build_request(id, signature, &params),
            }
        }
    };
    if values.len() < command.values.0 {
        return Err(wrong("a value is missing".into()));
    }
    Ok(Invocation {
        plan,
        sdk_dir: options.get("sdk-dir").map(PathBuf::from),
        license_dir: options.get("license-dir").map(PathBuf::from),
    })
}

/// Reads the options of the "gui" command.
pub fn gui_options(args: &[String]) -> Result<crate::app::Startup, String> {
    const USE: &str = "Use --view V, --signature N, --run METHOD, --log on and --sdk-debug on|off.";
    let on = |value: &str| matches!(value, "on" | "yes" | "true" | "1");
    let mut startup = crate::app::Startup::default();
    for pair in args.chunks(2) {
        let name = pair[0].as_str();
        let Some(value) = pair.get(1).filter(|v| !v.starts_with("--")) else {
            return Err(if name.starts_with("--") {
                format!("gui: {name} needs a value. {USE}")
            } else {
                format!("gui: unexpected \"{name}\". {USE}")
            });
        };
        match name {
            "--view" => startup.view = Some(value.clone()),
            "--signature" => startup.signature = Some(value.parse().map_err(|_| "gui: --signature must be a number".to_string())?),
            "--run" => startup.run = Some(value.clone()),
            "--sdk-debug" => startup.sdk_debug = value.split(',').map(on).collect(),
            "--log" => startup.log = on(value),
            // The rest set the window up in a known state, for checking it without a mouse.
            "--search" => startup.search = Some(value.clone()),
            "--category" => startup.category = Some(value.parse().map_err(|_| "gui: --category must be a number".to_string())?),
            "--request" => startup.request = Some(value.clone()),
            "--module" => startup.module = Some(value.clone()),
            "--rescan" => startup.rescans = value.parse().map_err(|_| "gui: --rescan must be a number".to_string())?,
            "--select" => startup.select = Some(value.parse().map_err(|_| "gui: --select must be a number".to_string())?),
            "--then-category" => startup.then_category = Some(value.parse().map_err(|_| "gui: --then-category must be a number".to_string())?),
            "--zoom" => startup.zoom = Some(value.parse().map_err(|_| "gui: --zoom must be a number such as 1.5".to_string())?),
            "--size" => {
                let size = value.split_once('x').and_then(|(w, h)| Some((w.parse::<f32>().ok()?, h.parse::<f32>().ok()?)));
                startup.size = Some(size.ok_or("gui: --size must look like 1242x812")?);
            }
            other => return Err(format!("gui: unexpected \"{other}\". {USE}")),
        }
    }
    Ok(startup)
}

/// Why a command did not succeed, which decides the exit code.
enum Failure {
    /// The command line was not understood (exit code 2).
    Usage(String),
    /// The SDK could not be found or started (exit code 1).
    Sdk(String),
}

pub fn run(args: &[String]) -> i32 {
    match run_inner(args) {
        Ok(code) => code,
        Err(Failure::Usage(message)) => {
            eprintln!("{message}");
            2
        }
        Err(Failure::Sdk(message)) => {
            eprintln!("{message}");
            1
        }
    }
}

fn run_inner(args: &[String]) -> Result<i32, Failure> {
    let catalog = Catalog::load();
    let invocation = plan(args, &catalog).map_err(Failure::Usage)?;

    match &invocation.plan {
        Plan::Help => {
            print!("{HELP}");
            return Ok(0);
        }
        Plan::Methods => {
            for m in catalog.methods.iter().filter(|m| !m.deprecated) {
                println!("{:>6}  {:<34} {}", m.id, m.friendly_name, m.name);
            }
            return Ok(0);
        }
        Plan::Categories => {
            for c in &catalog.categories {
                println!("{:>3}  {:<26} {}", c.id, c.friendly_name, c.name);
            }
            return Ok(0);
        }
        Plan::Update => return update(invocation),
        _ => {}
    }

    let location = SdkLocation::find(invocation.sdk_dir, invocation.license_dir).map_err(Failure::Sdk)?;
    // Says which SDK answered, on the error stream so the JSON on standard output stays clean.
    eprintln!("SDK folder: {}", location.sdk_dir.display());
    let (sdk, setup) = Sdk::open(location).map_err(Failure::Sdk)?;
    let modules = crate::sdk::modules(&setup.json().unwrap_or(Value::Null));
    let missing: Vec<_> = modules.iter().filter(|m| !m.loaded()).collect();

    let print_call = |call: crate::sdk::Call| -> i32 {
        println!("{}", call.pretty_response());
        if call.ok() {
            0
        } else {
            eprintln!("SDK returned code {}", crate::codes::describe(call.code as i64));
            1
        }
    };

    match invocation.plan {
        Plan::SdkInfo => {
            println!("{}", setup.pretty_response());
            // Setup succeeds when the core loads; modules that did not load are named.
            eprintln!(
                "{}: {}",
                if missing.is_empty() { "Setup complete" } else { "Setup partly complete" },
                crate::sdk::setup_summary(&modules)
            );
            for module in &missing {
                eprintln!("  {} not available: {}", module.name, crate::codes::describe(module.code));
            }
            Ok(0)
        }
        Plan::OsInfo => Ok(print_call(sdk.invoke_method(1, None, &Value::Null))),
        Plan::License => Ok(print_call(sdk.invoke_method(2, None, &Value::Null))),
        Plan::Invoke { request } => {
            // Vulnerability and patch methods need their data file loaded first.
            for (label, call) in sdk.prepare(&request) {
                eprintln!("{label}: code {}", call.code);
            }
            Ok(print_call(sdk.invoke(&request)))
        }
        Plan::Scan { category } => {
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
        Plan::Help | Plan::Methods | Plan::Categories | Plan::Update => Ok(0),
    }
}

/// Downloads the SDK and the Analog catalogue data into the SDK folder.
fn update(invocation: Invocation) -> Result<i32, Failure> {
    let target = invocation.sdk_dir.unwrap_or_else(SdkLocation::update_target);
    let license_dir = match invocation.license_dir {
        Some(folder) if !folder.is_dir() => return Err(Failure::Sdk(format!("The licence folder given with --license-dir does not exist: {}", folder.display()))),
        Some(folder) => folder,
        None => SdkLocation::license_dir().ok_or_else(|| Failure::Sdk("No licence folder with download_token.txt was found. Use --license-dir.".into()))?,
    };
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
    Ok(if failed.get() { 1 } else { 0 })
}

#[cfg(test)]
mod tests {
    use super::*;

    fn check(line: &[&str]) -> Result<Invocation, String> {
        let args: Vec<String> = line.iter().map(|s| s.to_string()).collect();
        plan(&args, &Catalog::load())
    }

    fn request(line: &[&str]) -> Value {
        match check(line).expect("a valid command line").plan {
            Plan::Invoke { request } => serde_json::from_str(&request).unwrap(),
            other => panic!("not an invoke: {other:?}"),
        }
    }

    // Bug 03: --params cannot redirect the call.
    #[test]
    fn params_cannot_set_method_or_signature() {
        let method = check(&["invoke", "1", "--signature", "3624", "--params", r#"{"method":100}"#]).unwrap_err();
        assert!(method.contains("--params cannot set \"method\""), "{method}");
        let signature = check(&["invoke", "100", "--signature", "3624", "--params", r#"{"signature":3039}"#]).unwrap_err();
        assert!(signature.contains("--params cannot set \"signature\""), "{signature}");
        // Also with no --signature to conflict with.
        assert!(check(&["invoke", "100", "--params", r#"{"signature":3039}"#]).is_err());
    }

    #[test]
    fn invoke_builds_the_request_it_was_asked_for() {
        let built = request(&["invoke", "100", "--signature", "3624", "--params", r#"{"category":6}"#]);
        assert_eq!(built, json!({ "input": { "method": 100, "signature": 3624, "category": 6 } }));
        assert_eq!(request(&["invoke", "1"]), json!({ "input": { "method": 1 } }));
        // A method can be named instead of numbered.
        assert_eq!(request(&["invoke", "GetVersion", "--signature", "41"])["input"]["method"], json!(100));
    }

    // Bug 04: nothing unknown is accepted.
    #[test]
    fn unknown_options_are_rejected() {
        let misspelt = check(&["scan", "--categry", "6"]).unwrap_err();
        assert!(misspelt.contains("unknown option \"--categry\"") && misspelt.contains("Usage:"), "{misspelt}");
        assert!(check(&["methods", "--bad", "yes"]).unwrap_err().contains("unknown option \"--bad\""));
        assert!(check(&["os-info", "-x"]).unwrap_err().contains("unknown option \"-x\""));
        // An option of another command does not belong here.
        assert!(check(&["scan", "--signature", "41"]).is_err());
        assert!(check(&["os-info", "--params", "{}"]).is_err());
        assert!(check(&["categories", "--sdk-dir", "x"]).is_err());
    }

    #[test]
    fn unexpected_values_are_rejected() {
        assert!(check(&["categories", "extra"]).unwrap_err().contains("unexpected \"extra\""));
        assert!(check(&["scan", "6"]).unwrap_err().contains("unexpected \"6\""));
        assert!(check(&["invoke", "1", "2"]).unwrap_err().contains("unexpected \"2\""));
        assert!(check(&["frobnicate"]).unwrap_err().contains("Unknown command"));
    }

    #[test]
    fn missing_and_repeated_values_are_rejected() {
        assert!(check(&["scan", "--category"]).unwrap_err().contains("--category needs a value"));
        assert!(check(&["invoke", "1", "--signature", "--params", "{}"]).unwrap_err().contains("--signature needs a value"));
        assert!(check(&["scan", "--category", "6", "--category", "8"]).unwrap_err().contains("given twice"));
        assert!(check(&["invoke"]).unwrap_err().contains("needs a method"));
    }

    #[test]
    fn numbers_and_names_are_checked() {
        assert!(check(&["scan", "--category", "six"]).unwrap_err().contains("must be a number"));
        assert!(check(&["scan", "--category", "-1"]).unwrap_err().contains("0 or more"));
        assert!(check(&["scan", "--category", "987654"]).unwrap_err().contains("no product category"));
        assert!(check(&["invoke", "unknown-test"]).unwrap_err().contains("unknown method \"unknown-test\""));
        assert!(check(&["invoke", "-3"]).is_err());
        assert!(check(&["invoke", "100", "--signature", "abc"]).unwrap_err().contains("must be a number"));
        assert!(check(&["invoke", "100", "--signature", "0"]).is_err());
        assert_eq!(check(&["scan", "--category", "6"]).unwrap().plan, Plan::Scan { category: 6 });
        assert_eq!(check(&["scan"]).unwrap().plan, Plan::Scan { category: 0 });
    }

    // Bug 10: --params is a JSON object or nothing.
    #[test]
    fn params_must_be_a_json_object() {
        for bad in ["null", "[]", "5", "\"text\"", "true"] {
            let error = check(&["invoke", "1", "--params", bad]).unwrap_err();
            assert!(error.contains("--params must be a JSON object"), "{bad}: {error}");
        }
        assert!(check(&["invoke", "1", "--params", "{oops"]).unwrap_err().contains("not valid JSON"));
        assert!(check(&["invoke", "1", "--params", "{}"]).is_ok());
        assert!(check(&["invoke", "1"]).is_ok());
    }

    #[test]
    fn folders_are_kept_and_help_needs_no_sdk() {
        let invocation = check(&["os-info", "--sdk-dir", "some/where", "--license-dir", "else/where"]).unwrap();
        assert_eq!(invocation.sdk_dir, Some(PathBuf::from("some/where")));
        assert_eq!(invocation.license_dir, Some(PathBuf::from("else/where")));
        assert!(invocation.uses_sdk());
        for line in [&["--help"][..], &["methods"], &["categories"], &["scan", "--help"]] {
            assert!(!check(line).unwrap().uses_sdk(), "{line:?}");
        }
    }

    #[test]
    fn gui_options_are_checked() {
        let args = |line: &[&str]| line.iter().map(|s| s.to_string()).collect::<Vec<_>>();
        assert!(gui_options(&args(&["--view"])).unwrap_err().contains("needs a value"));
        assert!(gui_options(&args(&["--bogus", "1"])).unwrap_err().contains("unexpected"));
        assert!(gui_options(&args(&["--size", "wide"])).is_err());
        let startup = gui_options(&args(&["--size", "1242x812", "--search", "zz", "--category", "6"])).unwrap();
        assert_eq!((startup.size, startup.search.as_deref(), startup.category), (Some((1242.0, 812.0)), Some("zz"), Some(6)));
    }
}
