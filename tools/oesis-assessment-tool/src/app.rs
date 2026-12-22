//! The window.

use std::collections::{BTreeMap, HashMap};
use std::time::Instant;

use eframe::egui::{self, RichText};
use egui_extras::{Column, TableBuilder};

// Palette, after the design mockup.
const BLUE: egui::Color32 = egui::Color32::from_rgb(0x15, 0x5e, 0xef);
const PRIMARY: egui::Color32 = egui::Color32::from_rgb(0x0f, 0x62, 0xfe);
const INK: egui::Color32 = egui::Color32::from_rgb(0x0f, 0x17, 0x2a);
const SLATE: egui::Color32 = egui::Color32::from_rgb(0x33, 0x41, 0x55);
const MUTED: egui::Color32 = egui::Color32::from_rgb(0x64, 0x74, 0x8b);
const BORDER: egui::Color32 = egui::Color32::from_rgb(0xd5, 0xdc, 0xe6);
const SIDEBAR: egui::Color32 = egui::Color32::from_rgb(0xf5, 0xf8, 0xfc);
const CHIP: egui::Color32 = egui::Color32::from_rgb(0xdb, 0xe8, 0xff);
const GUTTER: egui::Color32 = egui::Color32::from_rgb(0xf8, 0xfa, 0xfc);
const GREEN: egui::Color32 = egui::Color32::from_rgb(0x16, 0xa3, 0x4a);
const AMBER: egui::Color32 = egui::Color32::from_rgb(0xf5, 0x9e, 0x0b);
const RED: egui::Color32 = egui::Color32::from_rgb(0xdc, 0x26, 0x26);

use serde_json::{json, Value};

use crate::cache;
use crate::catalog::{plain_text, Catalog, Group, ModuleMethod};
use crate::engine::{Engine, Event, Record, Request, Tag};
use crate::model::{self, Product};
use crate::sdk::{build_request, SdkLocation};
use crate::update::{self, Progress};

const DOCS: &str = crate::docs::SITE;
/// The online API documentation, one page per method (the one OESIS Explorer links to).
const API_DOCS: &str = "https://software.opswat.com/OESIS_V4/api_documentation/";

/// A method's page there. Page names are the method name with a dash at each lower-to-upper
/// case change: GetUninstallHive -> get-uninstall-hive, GetOSInfo -> get-osinfo. The network
/// scan methods have no page, so those open the front page.
fn method_page(id: i64, name: &str) -> String {
    if name.is_empty() || (97770..=97773).contains(&id) {
        return API_DOCS.to_string();
    }
    let mut page = String::new();
    let mut before = ' ';
    for letter in name.chars() {
        if letter.is_ascii_uppercase() && (before.is_ascii_lowercase() || before.is_ascii_digit()) {
            page.push('-');
        }
        page.push(letter.to_ascii_lowercase());
        before = letter;
    }
    format!("{API_DOCS}api/{page}")
}

/// The file whose presence beside the SDK library switches its debug logging on.
const SDK_DEBUG_FILE: &str = "v4Debug.dat";
const SDK_DEBUG_TEXT: &str = "This file enables the debug mode on OESIS Framework V4.\r\nWritten by the OESIS Endpoint Assessment Tool. Delete it, or switch SDK debug logging off in the tool, to stop the logging.\r\n";

const TITLE: &str = "OESIS Endpoint Assessment Tool";

/// Methods shown on the Device page (only those the catalogue knows are requested).
const DEVICE_METHODS: &[i64] = &[1, 4, 6, 30001, 30002, 30003, 30004, 30005, 30006];

/// How the window starts: which page, and which product to select once detection finishes.
#[derive(Default)]
pub struct Startup {
    pub view: Option<String>,
    pub signature: Option<i64>,
    /// A method (name or number) to run from the home screen once detection finishes.
    pub run: Option<String>,
    /// Start with request logging on.
    pub log: bool,
    /// Switch the SDK's own debug logging on or off once the SDK has started; several
    /// values are applied one after the other, each followed by an SDK restart.
    pub sdk_debug: Vec<bool>,
}

pub fn run(startup: Startup) -> Result<(), String> {
    let view = match startup.view.as_deref().map(str::to_ascii_lowercase).as_deref() {
        None | Some("home") | Some("products") => View::Home,
        Some("developer") => View::Developer,
        Some("device") => View::Device,
        Some("license") => View::License,
        Some("log") => View::Log,
        Some(other) => return Err(format!("Unknown view \"{other}\". Use home, developer, device, license or log.")),
    };
    let select = startup.signature;
    let run_method = startup.run;
    let capture = startup.log;
    let sdk_debug = startup.sdk_debug.clone();
    let options = eframe::NativeOptions {
        viewport: egui::ViewportBuilder::default().with_inner_size([1240.0, 780.0]).with_min_inner_size([820.0, 520.0]),
        ..Default::default()
    };
    eframe::run_native(TITLE, options, Box::new(move |cc| Ok(Box::new(App::new(cc, view, select, run_method.clone(), capture, sdk_debug.clone()))))).map_err(|e| e.to_string())
}

#[derive(Clone, Copy, PartialEq)]
enum View {
    Home,
    Developer,
    Device,
    License,
    Log,
}

enum Setup {
    Starting,
    Ready(SdkLocation),
    Failed(String),
}

struct Developer {
    filter: String,
    method: i64,
    signature: Option<i64>,
    params: String,
    confirmed: bool,
    running: bool,
    error: Option<String>,
    last: Option<Record>,
}

struct App {
    catalog: Catalog,
    /// The method list being fetched from the documentation website.
    docs: Option<std::sync::mpsc::Receiver<Result<Vec<crate::docs::DocMethod>, String>>>,
    engine: Engine,
    setup: Setup,
    view: View,
    pending: usize,

    products: Vec<Product>,
    scanning: bool,
    scan_started: Instant,
    scan_time: String,
    console: String,
    /// The module chosen on the left, an index into the catalogue's modules.
    module: usize,
    /// The example last loaded into JSON-In.
    example: Option<String>,
    request_text: String,
    response_text: String,
    request_error: Option<String>,
    running: bool,
    status: String,
    /// A method that changes the endpoint, waiting for the user's go-ahead.
    confirm: Option<i64>,
    show_details: bool,
    sdk_version: Option<String>,
    ctx: egui::Context,
    /// True while the tiles show the saved list from the last run.
    from_cache: bool,
    versions_pending: usize,
    update: Option<std::sync::mpsc::Receiver<Progress>>,
    update_status: String,
    restart_prompt: bool,
    scan_error: Option<String>,
    category_filter: i64,
    search: String,
    selected: Option<i64>,
    select_on_scan: Option<i64>,
    run_on_scan: Option<String>,
    details: HashMap<i64, BTreeMap<i64, Record>>,

    developer: Developer,
    device: BTreeMap<i64, Record>,
    device_requested: bool,
    license: Option<Record>,
    log: Vec<Record>,
    log_selected: Option<usize>,
    /// The file requests and their results are written to while logging is on.
    capture: Option<std::path::PathBuf>,
    /// A change to the SDK's debug logging asked for at start, made once the SDK is up.
    sdk_debug_wanted: std::collections::VecDeque<bool>,
    /// The SDK folder of the last successful start, kept while the SDK restarts.
    sdk_folder: Option<std::path::PathBuf>,
}

impl App {
    fn new(cc: &eframe::CreationContext<'_>, view: View, select: Option<i64>, run_on_scan: Option<String>, capture: bool, sdk_debug: Vec<bool>) -> Self {
        egui_extras::install_image_loaders(&cc.egui_ctx);
        install_fonts(&cc.egui_ctx);
        install_style(&cc.egui_ctx);
        let ctx = cc.egui_ctx.clone();
        let saved = cache::load();
        let from_cache = !saved.products.is_empty();
        let first = saved.products.first().map(|p| p.signature);
        let egui_ctx = cc.egui_ctx.clone();
        let engine = Engine::start(move || ctx.request_repaint());
        engine.send(Request::Setup);
        let mut app = Self {
            catalog: Catalog::load(),
            docs: Some({
                // Refresh the method lists from the website without holding up the window.
                let (send, receive) = std::sync::mpsc::channel();
                let wake = cc.egui_ctx.clone();
                std::thread::spawn(move || {
                    let _ = send.send(crate::docs::download());
                    wake.request_repaint();
                });
                receive
            }),
            engine,
            setup: Setup::Starting,
            view,
            select_on_scan: select,
            run_on_scan,
            pending: 0,
            products: saved.products,
            ctx: egui_ctx,
            from_cache,
            versions_pending: 0,
            update: None,
            update_status: String::new(),
            restart_prompt: false,
            scanning: false,
            scan_started: Instant::now(),
            scan_time: saved.scanned,
            console: String::new(),
            module: 0,
            example: None,
            request_text: String::new(),
            response_text: String::new(),
            request_error: None,
            running: false,
            status: String::new(),
            confirm: None,
            show_details: false,
            sdk_version: None,
            scan_error: None,
            category_filter: 0,
            search: String::new(),
            selected: first,
            details: HashMap::new(),
            developer: Developer {
                filter: String::new(),
                method: 0,
                signature: None,
                params: "{}".into(),
                confirmed: false,
                running: false,
                error: None,
                last: None,
            },
            device: BTreeMap::new(),
            device_requested: false,
            license: None,
            log: Vec::new(),
            log_selected: None,
            capture: None,
            sdk_debug_wanted: sdk_debug.into(),
            sdk_folder: None,
        };
        if capture {
            app.set_capture(true);
        }
        // With saved applications there is a product to build the first request for.
        if app.selected.is_some() {
            if let Some(first) = app.catalog.modules.first().and_then(|m| m.methods.iter().find(|e| e.id == 1).or(m.methods.first())).cloned() {
                app.load_example(&first);
            }
        }
        app
    }

    fn ready(&self) -> bool {
        matches!(self.setup, Setup::Ready(_))
    }

    fn invoke(&mut self, tag: Tag, method: i64, signature: Option<i64>, params: &Value, urgent: bool) {
        let label = self.catalog.method_label(method);
        self.pending += 1;
        self.engine.send(Request::Invoke { tag, label, json: build_request(method, signature, params), urgent });
    }

    fn scan(&mut self) {
        if !self.ready() || self.scanning {
            return;
        }
        self.scanning = true;
        self.scan_started = Instant::now();
        self.scan_error = None;
        // WinGet-sourced products are listed with the OPSWAT-curated ones (Windows; ignored elsewhere).
        self.invoke(Tag::Detect, 0, None, &json!({ "category": 0, "enable_winget_source": true }), true);
    }

    // ---------------------------------------------------------------- SDK and catalogue update

    fn start_update(&mut self) {
        if self.update.is_some() {
            return;
        }
        let (target, license_dir) = match &self.setup {
            Setup::Ready(location) => (location.sdk_dir.clone(), Some(location.license_dir.clone())),
            _ => (SdkLocation::update_target(), SdkLocation::license_dir()),
        };
        let Some(license_dir) = license_dir else {
            self.print("Update: no licence folder with download_token.txt was found.\n");
            return;
        };
        let plan = update::Plan { target, license_dir, in_use: self.ready() };
        let (sender, receiver) = std::sync::mpsc::channel();
        let ctx = self.ctx.clone();
        std::thread::spawn(move || {
            update::run(plan, |progress| {
                let _ = sender.send(progress);
                ctx.request_repaint();
            })
        });
        self.update = Some(receiver);
        self.update_status = "Starting the update".into();
        self.print("Updating the SDK and the Analog catalogue...\n");
    }

    fn poll_update(&mut self) {
        let Some(receiver) = &self.update else { return };
        let events: Vec<Progress> = receiver.try_iter().collect();
        for event in events {
            match event {
                Progress::Step(text) => {
                    self.print(&format!("  {text}\n"));
                    self.update_status = text;
                }
                Progress::Bytes { file, done, total } => {
                    let megabytes = |bytes: u64| bytes / (1024 * 1024);
                    self.update_status = match total {
                        Some(total) => format!("{file}: {} of {} MB", megabytes(done), megabytes(total)),
                        None => format!("{file}: {} MB", megabytes(done)),
                    };
                }
                Progress::Done { files, pending } => {
                    self.update = None;
                    self.update_status.clear();
                    if files == 0 {
                        self.print("The SDK and the Analog catalogue are already up to date.\n");
                    } else if pending {
                        self.print(&format!("{files} files downloaded. Restart the tool to start using them.\n"));
                        self.restart_prompt = true;
                    } else {
                        self.print(&format!("{files} files updated. Starting the SDK.\n"));
                        self.setup = Setup::Starting;
                        self.engine.send(Request::Setup);
                    }
                }
                Progress::Failed(message) => {
                    self.update = None;
                    self.update_status.clear();
                    self.print(&format!("Update failed: {message}\n"));
                }
            }
        }
    }

    /// Offers the restart that puts a downloaded update in place.
    fn restart_dialog(&mut self, ctx: &egui::Context) {
        if !self.restart_prompt {
            return;
        }
        let mut restart = false;
        let mut later = false;
        egui::Window::new("Update downloaded").collapsible(false).resizable(false).anchor(egui::Align2::CENTER_CENTER, [0.0, 0.0]).show(ctx, |ui| {
            ui.label("The new SDK and catalogue files are downloaded.\nThey replace the ones in use when the tool restarts.");
            ui.add_space(8.0);
            ui.horizontal(|ui| {
                restart = ui.button("Restart now").clicked();
                later = ui.button("Later").clicked();
            });
        });
        if later {
            self.restart_prompt = false;
        }
        if restart {
            self.restart_prompt = false;
            if let Ok(program) = std::env::current_exe() {
                let _ = std::process::Command::new(program).args(std::env::args().skip(1)).spawn();
            }
            ctx.send_viewport_cmd(egui::ViewportCommand::Close);
        }
    }

    fn request_details(&mut self, signature: i64) {
        let Some(product) = self.products.iter().find(|p| p.signature == signature) else { return };
        let methods = self.catalog.detail_methods(&product.categories);
        self.details.insert(signature, BTreeMap::new());
        for method in methods {
            self.invoke(Tag::Detail(signature, method), method, Some(signature), &Value::Null, true);
        }
    }

    fn request_device(&mut self) {
        self.device.clear();
        self.device_requested = true;
        for &method in DEVICE_METHODS {
            if self.catalog.method(method).is_some() {
                self.invoke(Tag::Device(method), method, None, &Value::Null, true);
            }
        }
    }

    fn handle_events(&mut self) {
        while let Ok(event) = self.engine.events.try_recv() {
            match event {
                Event::Setup(Ok(location)) => {
                    self.sdk_folder = Some(location.sdk_dir.clone());
                    self.setup = Setup::Ready(location);
                    let mut restarted = false;
                    while let Some(wanted) = self.sdk_debug_wanted.pop_front() {
                        if wanted != self.sdk_debug() {
                            // Restarts the SDK; the scan follows when it is up again.
                            self.set_sdk_debug(wanted);
                            restarted = true;
                            break;
                        }
                    }
                    if restarted {
                        continue;
                    }
                    self.scan();
                    self.invoke(Tag::License, 2, None, &Value::Null, true);
                }
                Event::Setup(Err(message)) => self.setup = Setup::Failed(message),
                Event::Call(record) => self.handle_record(record),
            }
        }
    }

    fn handle_record(&mut self, record: Record) {
        if !matches!(record.tag, Tag::Setup | Tag::Database) {
            self.pending = self.pending.saturating_sub(1);
        }
        match &record.tag {
            Tag::Setup => {
                // Each module reports its version; they are released together.
                self.sdk_version = record.call.json().and_then(|reply| {
                    reply.get("configs")?.as_array()?.iter().find_map(|c| c.get("version")?.as_str().map(str::to_string))
                });
            }
            Tag::Detect => {
                self.scanning = false;
                if record.call.ok() {
                    // Keep the versions already known until the fresh ones arrive.
                    let known: HashMap<i64, Option<String>> = self.products.iter().map(|p| (p.signature, p.version.clone())).collect();
                    self.products = model::parse_detected(&record.call.result().unwrap_or(Value::Null));
                    for product in &mut self.products {
                        product.version = known.get(&product.signature).cloned().flatten();
                    }
                    self.from_cache = false;
                    self.versions_pending = self.products.len();
                    self.scan_time = chrono::Local::now().format("%b %-d %Y | %-I:%M:%S %p").to_string();
                    if self.selected.is_none() {
                        self.selected = self.products.first().map(|p| p.signature);
                        self.developer.signature = self.selected;
                    }
                    self.details.clear();
                    if let Some(signature) = self.select_on_scan.take() {
                        self.show_details = true;
                        self.selected = Some(signature);
                        self.developer.signature = Some(signature);
                        if self.view == View::Developer {
                            self.select_method(100);
                        }
                    }
                    if let Some(selected) = self.selected {
                        if !self.products.iter().any(|p| p.signature == selected) {
                            self.selected = self.products.first().map(|p| p.signature);
                        }
                        if let (true, Some(selected)) = (self.show_details, self.selected) {
                            self.request_details(selected);
                        }
                    }
                    if let Some(wanted) = self.run_on_scan.take() {
                        let found = self.catalog.modules.iter().enumerate().find_map(|(index, module)| {
                            let entry = module
                                .methods
                                .iter()
                                .find(|m| m.name.eq_ignore_ascii_case(&wanted) || m.id.to_string() == wanted)?;
                            Some((index, entry.clone()))
                        });
                        match found {
                            Some((index, entry)) => {
                                self.module = index;
                                self.load_example(&entry);
                                self.run_request(false);
                            }
                            None => self.print(&format!("No method \"{wanted}\" on the module list.\n")),
                        }
                    }
                    if self.request_text.is_empty() {
                        if let Some(first) = self.catalog.modules.get(self.module).and_then(|m| m.methods.first()).cloned() {
                            self.load_example(&first);
                        }
                    }
                    let signatures: Vec<i64> = self.products.iter().map(|p| p.signature).collect();
                    for signature in signatures {
                        self.invoke(Tag::Version(signature), 100, Some(signature), &Value::Null, false);
                    }
                } else {
                    self.scan_error = Some(format!("Detection failed with code {}.", record.call.code));
                }
            }
            Tag::Version(signature) => {
                let version = record
                    .call
                    .result()
                    .and_then(|r| r.get("version")?.as_str().map(str::to_string))
                    .unwrap_or_else(|| "unknown".into());
                if let Some(product) = self.products.iter_mut().find(|p| p.signature == *signature) {
                    product.version = Some(version);
                }
                self.versions_pending = self.versions_pending.saturating_sub(1);
                if self.versions_pending == 0 && !self.scanning {
                    cache::save(&cache::Cached { scanned: self.scan_time.clone(), products: self.products.clone() });
                }
            }
            Tag::Detail(signature, method) => {
                if let Some(entry) = self.details.get_mut(signature) {
                    entry.insert(*method, record.clone());
                }
            }
            Tag::Device(method) => {
                self.device.insert(*method, record.clone());
            }
            Tag::License => self.license = Some(record.clone()),
            Tag::Database => {
                if !record.call.ok() {
                    self.print(&format!("{} failed with code {}\n", record.label, record.call.code));
                }
            }
            Tag::Developer => {
                self.response_text = record.call.pretty_response();
                self.running = false;
                self.status = if record.call.ok() {
                    format!("{} finished in {} ms", record.label, record.call.elapsed.as_millis())
                } else {
                    format!("{} returned code {}", record.label, record.call.code)
                };
                self.developer.running = false;
                self.developer.last = Some(record.clone());
            }
        }
        self.write_capture(&record);
        self.log.push(record);
    }

    /// The folder the SDK library is in, where its debug switch and debug logs live.
    /// Known also while the SDK is starting or restarting, so the debug switch always works.
    fn sdk_dir(&self) -> Option<std::path::PathBuf> {
        match &self.setup {
            Setup::Ready(location) => Some(location.sdk_dir.clone()),
            _ => Some(self.sdk_folder.clone().unwrap_or_else(SdkLocation::update_target)),
        }
    }

    /// Whether the SDK's own debug logging is on: it is when a file named v4Debug.dat sits
    /// beside the SDK library.
    fn sdk_debug(&self) -> bool {
        self.sdk_dir().is_some_and(|folder| folder.join(SDK_DEBUG_FILE).is_file())
    }

    /// Switches the SDK's debug logging by adding or removing v4Debug.dat, then starts the SDK
    /// again, because it only looks for the file when it starts. The SDK writes its trace to
    /// v4DebugInfo_*.log files in the same folder.
    fn set_sdk_debug(&mut self, on: bool) {
        let Some(folder) = self.sdk_dir() else { return };
        let file = folder.join(SDK_DEBUG_FILE);
        let changed = if on { std::fs::write(&file, SDK_DEBUG_TEXT) } else { std::fs::remove_file(&file) };
        if let Err(error) = changed {
            self.status = format!("Cannot switch SDK debug logging in {}: {error}", folder.display());
            return;
        }
        self.print(if on { "SDK debug logging on. Starting the SDK again.\n" } else { "SDK debug logging off. Starting the SDK again.\n" });
        self.setup = Setup::Starting;
        self.engine.send(Request::Setup);
    }

    /// Turns request logging on (a new file per time it is switched on) or off.
    fn set_capture(&mut self, on: bool) {
        if !on {
            self.capture = None;
            self.status = "Request logging is off".into();
            return;
        }
        let folder = log_folder();
        let path = folder.join(format!("requests-{}.log", chrono::Local::now().format("%Y%m%d-%H%M%S")));
        let started = format!("OESIS Endpoint Assessment Tool request log, started {}\n\n", chrono::Local::now().format("%Y-%m-%d %H:%M:%S"));
        match std::fs::create_dir_all(&folder).and_then(|_| std::fs::write(&path, started)) {
            Ok(()) => {
                self.status = "Request logging is on".into();
                self.capture = Some(path);
            }
            Err(error) => self.status = format!("Cannot write a log in {}: {error}", folder.display()),
        }
    }

    /// Appends a call and its result to the log file. The background version lookups after
    /// a scan are left out; they would bury the requests being captured.
    fn write_capture(&mut self, record: &Record) {
        use std::io::Write;
        let Some(path) = &self.capture else { return };
        if matches!(record.tag, Tag::Version(_)) {
            return;
        }
        let memory = record.memory.map_or(String::new(), |m| format!("  memory {:.1} MB", m as f64 / 1_048_576.0));
        let entry = format!(
            "=== {}  {}  code {}  {} ms{memory}\n--- request\n{}\n--- response\n{}\n\n",
            chrono::Local::now().format("%Y-%m-%d %H:%M:%S"),
            record.label,
            record.call.code,
            record.call.elapsed.as_millis(),
            record.call.request.trim(),
            record.call.pretty_response().trim(),
        );
        let written = std::fs::OpenOptions::new().append(true).open(path).and_then(|mut file| file.write_all(entry.as_bytes()));
        if let Err(error) = written {
            self.status = format!("Request logging stopped: {error}");
            self.capture = None;
        }
    }

    // ---------------------------------------------------------------- home: the API console

    /// The product the requests are for, if it is still in the list.
    fn selected_product(&self) -> Option<&Product> {
        self.selected.and_then(|s| self.products.iter().find(|p| p.signature == s))
    }

    /// Fills JSON-In with a ready-to-run request for a method.
    fn load_example(&mut self, entry: &ModuleMethod) {
        let mut params = serde_json::Map::new();
        if let Some(operation) = &entry.operation {
            params.insert("operation".into(), json!(operation));
        }
        let mut text = serde_json::to_string(&Value::Object(params)).unwrap_or_else(|_| "{}".into());
        if let Some(method) = self.catalog.method(entry.id) {
            // Inputs the caller must supply get a placeholder of the right type.
            // Optional inputs are left out: a placeholder for one changes what the call does
            // (an empty "categories" list makes DetectProducts ignore "category").
            for param in method.in_params.iter().filter(|p| !p.optional && !p.desc.trim_start().to_ascii_lowercase().starts_with("(optional)")) {
                add_param(&mut text, &param.name, &param.kind);
            }
        }
        // DetectProducts is shown the way the tool's own scan calls it.
        if entry.id == 0 {
            add_param(&mut text, "enable_winget_source", "boolean");
            text = text.replace("\"enable_winget_source\": false", "\"enable_winget_source\": true");
        }
        let params: Value = serde_json::from_str(&text).unwrap_or(Value::Null);
        let signature = if self.catalog.takes_product(entry.id) { self.selected } else { None };
        self.request_text = build_request(entry.id, signature, &params);
        self.example = Some(entry.name.clone());
        self.request_error = None;
    }

    /// Points the request in JSON-In at the newly chosen product.
    fn retarget_request(&mut self) {
        let Some(signature) = self.selected else { return };
        let Ok(mut request) = serde_json::from_str::<Value>(&self.request_text) else { return };
        if let Some(input) = request.get_mut("input").and_then(Value::as_object_mut) {
            if input.contains_key("signature") {
                input.insert("signature".into(), json!(signature));
                self.request_text = serde_json::to_string_pretty(&request).unwrap_or_default();
            }
        }
    }

    /// Sends JSON-In to the SDK, asking first when the method changes the endpoint.
    fn run_request(&mut self, confirmed: bool) {
        if !self.ready() || self.running {
            return;
        }
        let request = match serde_json::from_str::<Value>(self.request_text.trim()) {
            Ok(request) => request,
            Err(error) => {
                self.request_error = Some(format!("JSON-In is not valid JSON: {error}"));
                return;
            }
        };
        let Some(method) = request.get("input").and_then(|i| i.get("method")).and_then(Value::as_i64) else {
            self.request_error = Some("JSON-In needs an \"input\" object with a numeric \"method\".".into());
            return;
        };
        self.request_error = None;
        if self.catalog.changes_system(method) && !confirmed {
            self.confirm = Some(method);
            return;
        }
        self.running = true;
        self.pending += 1;
        let label = self.catalog.method_label(method);
        self.status = format!("Running {label}");
        self.engine.send(Request::Invoke { tag: Tag::Developer, label, json: self.request_text.clone(), urgent: true });
    }

    fn print(&mut self, text: &str) {
        self.console.push_str(text);
        if let Some(line) = text.lines().rev().find(|l| !l.trim().is_empty()) {
            self.status = line.trim().to_string();
        }
        const LIMIT: usize = 200_000;
        if self.console.len() > LIMIT {
            let cut = self.console.len() - LIMIT / 2;
            let cut = self.console[cut..].find('\n').map_or(cut, |i| cut + i + 1);
            self.console.drain(..cut);
        }
    }

    fn sidebar(&mut self, ctx: &egui::Context) {
        let mut pick: Option<usize> = None;
        let mut pick_method: Option<ModuleMethod> = None;
        egui::SidePanel::left("sidebar")
            .resizable(false)
            .exact_width(264.0)
            .frame(egui::Frame::new().fill(SIDEBAR).inner_margin(egui::Margin { left: 12, right: 12, top: 26, bottom: 14 }))
            .show(ctx, |ui| {
                ui.horizontal(|ui| {
                    ui.add_space(12.0);
                    ui.vertical(|ui| {
                        ui.add(egui::Image::new(egui::include_image!("../assets/logo.svg")).fit_to_exact_size(egui::vec2(152.0, 24.0)));
                        ui.add_space(10.0);
                        ui.label(bold("OESIS", 22.0).color(BLUE));
                        ui.label(RichText::new("Assessment Tool").color(MUTED).size(15.0));
                    });
                });
                ui.add_space(22.0);

                egui::TopBottomPanel::bottom("sidebar_foot").frame(egui::Frame::new().fill(SIDEBAR)).show_inside(ui, |ui| {
                    ui.add_space(8.0);
                    ui.separator();
                    ui.add_space(6.0);
                    ui.horizontal(|ui| {
                        ui.add_space(8.0);
                        ui.vertical(|ui| {
                            ui.label(RichText::new("Version").color(MUTED).size(12.5));
                            ui.label(RichText::new(self.sdk_version.as_deref().unwrap_or("SDK not loaded")).color(INK).size(13.5));
                            let source = if self.catalog.from_docs { "Methods from the online documentation" } else { "Methods from the built-in list" };
                            ui.label(RichText::new(source).color(MUTED).size(11.5));
                            ui.add_space(12.0);
                            ui.hyperlink_to(bold("Help", 14.0).color(BLUE), format!("{DOCS}index.html"));
                        });
                    });
                });

                egui::ScrollArea::vertical().auto_shrink([false, false]).show(ui, |ui| {
                    ui.spacing_mut().item_spacing.y = 4.0;
                    for (index, module) in self.catalog.modules.iter().enumerate() {
                        let open = self.module == index;
                        let title = format!("{}  ({})", module_title(&module.name), module.methods.len());
                        if nav_item(ui, module_icon(&module.name), &title, open).clicked() {
                            pick = Some(index);
                        }
                        // The chosen module lists every one of its methods underneath.
                        if open {
                            for entry in &module.methods {
                                let current = self.example.as_deref() == Some(entry.name.as_str());
                                let note = if entry.deprecated { ", deprecated" } else { "" };
                                if method_item(ui, &entry.name, current, entry.deprecated).on_hover_text(format!("{} (method {}{note})", entry.name, entry.id)).clicked() {
                                    pick_method = Some(entry.clone());
                                }
                            }
                            ui.add_space(4.0);
                        }
                    }
                });
            });
        if let Some(index) = pick {
            self.module = index;
            if let Some(first) = self.catalog.modules[index].methods.first().cloned() {
                self.load_example(&first);
            }
        }
        if let Some(entry) = pick_method {
            self.load_example(&entry);
        }
    }

    fn home_view(&mut self, ctx: &egui::Context) {
        self.sidebar(ctx);
        if self.show_details {
            if let Some(signature) = self.selected {
                self.product_panel(ctx, signature);
            }
        }

        // Status line at the bottom.
        egui::TopBottomPanel::bottom("footer")
            .frame(egui::Frame::new().fill(egui::Color32::WHITE).inner_margin(egui::Margin { left: 22, right: 22, top: 8, bottom: 10 }))
            .show(ctx, |ui| {
                ui.separator();
                ui.horizontal(|ui| {
                    let (colour, text) = match &self.setup {
                        Setup::Failed(_) => (RED, "SDK not started".to_string()),
                        Setup::Starting => (AMBER, "Starting the SDK".to_string()),
                        Setup::Ready(_) if self.update.is_some() => (AMBER, self.update_status.clone()),
                        Setup::Ready(_) if self.running => (AMBER, self.status.clone()),
                        Setup::Ready(_) if self.status.is_empty() => (GREEN, "Ready".to_string()),
                        Setup::Ready(_) => (GREEN, self.status.clone()),
                    };
                    dot(ui, colour);
                    ui.label(RichText::new(text).color(INK).size(13.5));
                    if self.update.is_some() || self.running {
                        ui.spinner();
                    }
                    if crate::LIMITED.load(std::sync::atomic::Ordering::Relaxed) {
                        ui.separator();
                        ui.label(RichText::new("Running without administrator rights").color(AMBER).size(12.5))
                            .on_hover_text("Started with --no-elevate. Methods that need administrator rights will fail.");
                    }
                    if self.sdk_debug() {
                        ui.separator();
                        let link = ui
                            .link(RichText::new("SDK debug logging on").color(AMBER).size(12.5))
                            .on_hover_text("v4DebugInfo_*.log files are being written in the SDK folder. Click to open it.");
                        if let (true, Some(folder)) = (link.clicked(), self.sdk_dir()) {
                            open_path(&folder);
                        }
                    }
                    // Shown for as long as requests are being written to a file.
                    if let Some(path) = &self.capture {
                        ui.with_layout(egui::Layout::right_to_left(egui::Align::Center), |ui| {
                            let name = path.file_name().map(|n| n.to_string_lossy().into_owned()).unwrap_or_default();
                            let link = ui
                                .link(RichText::new(format!("Logging to {name}")).color(BLUE).size(12.5))
                                .on_hover_text(format!("{}\nClick to open the log folder.", path.display()));
                            if link.clicked() {
                                open_path(&log_folder());
                            }
                            dot(ui, RED);
                        });
                    }
                });
            });

        egui::CentralPanel::default()
            .frame(egui::Frame::new().fill(egui::Color32::WHITE).inner_margin(egui::Margin { left: 22, right: 22, top: 14, bottom: 4 }))
            .show(ctx, |ui| {
                // Title, Rescan and the menu.
                ui.horizontal(|ui| {
                    ui.vertical(|ui| {
                        ui.label(bold("Framework assessment", 27.0).color(INK));
                        ui.label(RichText::new("Discover products and inspect endpoint capabilities").color(SLATE).size(15.0));
                    });
                    ui.with_layout(egui::Layout::right_to_left(egui::Align::Center), |ui| {
                        ui.menu_button(bold("···", 18.0).color(INK), |ui| {
                            let mut go = |ui: &mut egui::Ui, text: &str, view: View| {
                                if ui.button(text).clicked() {
                                    self.view = view;
                                    ui.close_menu();
                                }
                            };
                            go(ui, "Device profile", View::Device);
                            go(ui, "License", View::License);
                            go(ui, "Call log", View::Log);
                            go(ui, "Method reference", View::Developer);
                            ui.separator();
                            let mut logging = self.capture.is_some();
                            if ui.checkbox(&mut logging, "Log requests to a file").on_hover_text("Write every request and its result to a log file").changed() {
                                self.set_capture(logging);
                                ui.close_menu();
                            }
                            if let Some(path) = self.capture.clone() {
                                if ui.button("Open the log file").clicked() {
                                    open_path(&path);
                                    ui.close_menu();
                                }
                                if ui.button("Copy the log file path").clicked() {
                                    ui.ctx().copy_text(path.display().to_string());
                                    self.status = "Log file path copied to the clipboard".into();
                                    ui.close_menu();
                                }
                            }
                            // Always there, so earlier logs can be reached with logging off.
                            if ui.button("Open the log folder").on_hover_text(log_folder().display().to_string()).clicked() {
                                let folder = log_folder();
                                let _ = std::fs::create_dir_all(&folder);
                                open_path(&folder);
                                ui.close_menu();
                            }
                            let mut debugging = self.sdk_debug();
                            // A plain on/off box, never greyed: a change made while the SDK is busy
                            // or restarting waits its turn behind the call in progress.
                            let switch = ui
                                .checkbox(&mut debugging, "SDK debug logging (v4Debug)")
                                .on_hover_text("The SDK's own detailed trace, for OPSWAT support. Restarts the SDK. Stays on until switched off.");
                            if switch.changed() {
                                self.set_sdk_debug(debugging);
                                ui.close_menu();
                            }
                            if self.sdk_debug() && ui.button("Open the SDK debug log folder").on_hover_text("The v4DebugInfo_*.log files").clicked() {
                                if let Some(folder) = self.sdk_dir() {
                                    open_path(&folder);
                                }
                                ui.close_menu();
                            }
                            ui.separator();
                            if ui.add_enabled(self.selected.is_some(), egui::Button::new("Product details")).clicked() {
                                self.show_details = true;
                                if let Some(signature) = self.selected {
                                    if !self.details.contains_key(&signature) {
                                        self.request_details(signature);
                                    }
                                }
                                ui.close_menu();
                            }
                        });
                        ui.add_space(6.0);
                        if primary_button(ui, "⟳  Rescan", self.ready() && !self.scanning).clicked() {
                            self.scan();
                        }
                        ui.add_space(6.0);
                        if self.update.is_some() {
                            ui.add_enabled(false, secondary("Updating…"));
                        } else if ui.add(secondary("⬇  Update SDK")).on_hover_text("Download the latest SDK and Analog catalogue data").clicked() {
                            self.start_update();
                        }
                        ui.add_space(6.0);
                        if ui.add(secondary("Logs")).on_hover_text(format!("Open the log folder\n{}", log_folder().display())).clicked() {
                            let folder = log_folder();
                            let _ = std::fs::create_dir_all(&folder);
                            open_path(&folder);
                        }
                    });
                });
                ui.add_space(4.0);
                ui.separator();

                // Scan status.
                ui.horizontal(|ui| {
                    let starting = matches!(self.setup, Setup::Starting);
                    let (colour, text) = if let Some(error) = &self.scan_error {
                        (RED, error.clone())
                    } else if (self.scanning || starting) && self.from_cache {
                        (AMBER, "Refreshing saved results".to_string())
                    } else if self.scanning || starting {
                        (AMBER, "Scanning".to_string())
                    } else if matches!(self.setup, Setup::Failed(_)) {
                        (RED, "Not scanned".to_string())
                    } else {
                        (GREEN, "Scan complete".to_string())
                    };
                    dot(ui, colour);
                    ui.label(bold(&text, 16.0).color(INK));
                    if !self.scan_time.is_empty() {
                        ui.separator();
                        ui.label(RichText::new(&self.scan_time).color(INK).size(14.0));
                    }
                    if self.scanning {
                        ui.spinner();
                    }
                    if self.versions_pending > 0 && !self.scanning {
                        ui.label(RichText::new(format!("reading versions, {} left", self.versions_pending)).color(MUTED).size(12.5));
                    }
                });
                ui.add_space(8.0);

                // Product, category and search.
                let needle = self.search.to_lowercase();
                let shown: Vec<usize> = self
                    .products
                    .iter()
                    .enumerate()
                    .filter(|(_, p)| self.category_filter == 0 || p.categories.contains(&self.category_filter))
                    .filter(|(_, p)| needle.is_empty() || p.name.to_lowercase().contains(&needle) || p.vendor.to_lowercase().contains(&needle))
                    .map(|(i, _)| i)
                    .collect();
                let before = self.selected;
                card().show(ui, |ui| {
                    ui.horizontal(|ui| {
                        ui.label(bold("Product", 16.0).color(INK));
                        ui.add_space(14.0);
                        // The box holds one product at a time; say how many more the list has.
                        let current = match self.selected_product() {
                            Some(p) if shown.len() > 1 => {
                                let place = shown.iter().position(|&i| self.products[i].signature == p.signature).map_or(1, |n| n + 1);
                                format!("{} ({})   {place} of {}", p.name, p.signature, shown.len())
                            }
                            Some(p) => format!("{} ({})", p.name, p.signature),
                            None => "No product".to_string(),
                        };
                        egui::ComboBox::from_id_salt("product").selected_text(RichText::new(current).size(14.5)).width(300.0).height(420.0).show_ui(ui, |ui| {
                            for &index in &shown {
                                let product = &self.products[index];
                                let text = match &product.version {
                                    Some(version) => format!("{} ({})   {version}", product.name, product.signature),
                                    None => format!("{} ({})", product.name, product.signature),
                                };
                                ui.selectable_value(&mut self.selected, Some(product.signature), text);
                            }
                            if shown.is_empty() {
                                ui.label(RichText::new("No products match").color(MUTED));
                            }
                        });
                        ui.add_space(8.0);
                        let current = if self.category_filter == 0 { "All products".to_string() } else { self.catalog.category_name(self.category_filter) };
                        egui::ComboBox::from_id_salt("category").selected_text(RichText::new(current).size(14.5)).width(230.0).height(420.0).show_ui(ui, |ui| {
                            ui.selectable_value(&mut self.category_filter, 0, "All products");
                            // Alphabetical, like the methods on the left.
                            let mut categories: Vec<_> = self.catalog.categories.iter().filter(|c| c.id != 0).collect();
                            categories.sort_by_key(|c| c.friendly_name.to_lowercase());
                            for category in categories {
                                let count = self.products.iter().filter(|p| p.categories.contains(&category.id)).count();
                                if count > 0 {
                                    ui.selectable_value(&mut self.category_filter, category.id, format!("{} ({count})", category.friendly_name));
                                }
                            }
                        });
                        ui.add_space(8.0);
                        egui::Frame::new().stroke(egui::Stroke::new(1.0_f32, BORDER)).corner_radius(6.0).inner_margin(egui::Margin::symmetric(10, 6)).show(ui, |ui| {
                            ui.label(RichText::new("🔍").color(SLATE));
                            ui.add(egui::TextEdit::singleline(&mut self.search).hint_text("Search products").frame(false).desired_width(f32::INFINITY));
                        });
                    });
                });
                // A search or category that hides the chosen product moves to the first match.
                if !shown.is_empty() && !self.selected.is_some_and(|s| shown.iter().any(|&i| self.products[i].signature == s)) {
                    self.selected = Some(self.products[shown[0]].signature);
                }
                if self.selected != before {
                    self.developer.signature = self.selected;
                    self.retarget_request();
                    if let (true, Some(signature)) = (self.show_details, self.selected) {
                        if !self.details.contains_key(&signature) {
                            self.request_details(signature);
                        }
                    }
                }
                ui.add_space(10.0);

                // API console.
                let mut example: Option<ModuleMethod> = None;
                let mut run = false;
                card().show(ui, |ui| {
                    ui.horizontal(|ui| {
                        ui.label(bold("API Console", 24.0).color(INK));
                        ui.separator();
                        let chip = egui::Button::new(bold("ℹ  Example payloads", 14.0).color(BLUE)).fill(CHIP).stroke(egui::Stroke::NONE).corner_radius(6.0);
                        egui::menu::menu_custom_button(ui, chip, |ui| {
                            ui.set_min_width(240.0);
                            let module = &self.catalog.modules[self.module];
                            ui.label(RichText::new(module_title(&module.name)).color(MUTED).size(12.0));
                            egui::ScrollArea::vertical().max_height(420.0).show(ui, |ui| {
                                for entry in &module.methods {
                                    if ui.button(format!("{}   {}", entry.name, entry.id)).clicked() {
                                        example = Some(entry.clone());
                                        ui.close_menu();
                                    }
                                }
                                if module.methods.is_empty() {
                                    ui.label(RichText::new("No examples for this module yet").color(MUTED));
                                }
                            });
                        });
                        if let Some(name) = &self.example {
                            ui.label(RichText::new(name).color(SLATE).size(13.5));
                        }
                        ui.with_layout(egui::Layout::right_to_left(egui::Align::Center), |ui| {
                            run = primary_button(ui, "▶  Run request", self.ready() && !self.running).clicked();
                            // The SDK documentation page of the method in JSON-In.
                            let method = serde_json::from_str::<Value>(&self.request_text)
                                .ok()
                                .and_then(|r| r.get("input")?.get("method")?.as_i64())
                                .and_then(|id| self.catalog.method(id));
                            let link = match method {
                                Some(m) => method_page(m.id, &m.friendly_name),
                                None => API_DOCS.to_string(),
                            };
                            ui.add_space(6.0);
                            ui.hyperlink_to(bold("Documentation", 14.0).color(BLUE), link).on_hover_text("Open this method in the SDK documentation");
                            ui.add_space(6.0);
                            if let Some(error) = &self.request_error {
                                ui.colored_label(RED, error);
                            }
                        });
                    });
                    ui.add_space(8.0);

                    let mut format = false;
                    let mut clear = false;
                    let mut copy_request = false;
                    let mut copied: Option<&str> = None;
                    ui.columns(2, |columns| {
                        panel(&mut columns[0], "JSON-In", |ui| {
                            copy_request = copy_button(ui, "copy_in", "Copy", true);
                            format = ui.add(secondary("<>  Format")).clicked();
                        }, |ui| json_editor(ui, "json_in", &mut self.request_text));
                        panel(&mut columns[1], "JSON-Out", |ui| {
                            clear = ui.add(secondary("Clear")).clicked();
                            if copy_button(ui, "copy_out", "Copy", true) {
                                ui.ctx().copy_text(self.response_text.clone());
                                copied = Some("JSON-Out");
                            }
                        }, |ui| {
                            let mut shown = self.response_text.as_str();
                            json_editor(ui, "json_out", &mut shown);
                        });
                    });
                    if copy_request {
                        ui.ctx().copy_text(self.request_text.clone());
                        copied = Some("JSON-In");
                    }
                    if let Some(what) = copied {
                        self.status = format!("{what} copied to the clipboard");
                    }
                    if format {
                        match serde_json::from_str::<Value>(self.request_text.trim()) {
                            Ok(value) => {
                                self.request_text = serde_json::to_string_pretty(&value).unwrap_or_default();
                                self.request_error = None;
                            }
                            Err(error) => self.request_error = Some(format!("JSON-In is not valid JSON: {error}")),
                        }
                    }
                    if clear {
                        self.response_text.clear();
                    }
                });
                if let Some(entry) = example {
                    self.load_example(&entry);
                }
                if run {
                    self.run_request(false);
                }
            });

        self.confirm_dialog(ctx);
        self.restart_dialog(ctx);
    }

    /// Asks before running a method that changes the endpoint.
    fn confirm_dialog(&mut self, ctx: &egui::Context) {
        let Some(method) = self.confirm else { return };
        let mut run = false;
        let mut cancel = false;
        egui::Window::new("Run this request?").collapsible(false).resizable(false).anchor(egui::Align2::CENTER_CENTER, [0.0, 0.0]).show(ctx, |ui| {
            ui.label(format!("{} changes the endpoint.", self.catalog.method_label(method)));
            if let Some(product) = self.selected_product().filter(|_| self.catalog.takes_product(method)) {
                ui.label(format!("Product: {} ({})", product.name, product.signature));
            }
            ui.add_space(8.0);
            ui.horizontal(|ui| {
                run = ui.button("Run it").clicked();
                cancel = ui.button("Cancel").clicked();
            });
        });
        if run || cancel {
            self.confirm = None;
        }
        if run {
            self.run_request(true);
        }
    }

    /// The bar on the secondary pages, with the way back to the home screen.
    fn back_bar(&mut self, ctx: &egui::Context) {
        egui::TopBottomPanel::top("back").frame(egui::Frame::new().fill(SIDEBAR).inner_margin(10.0)).show(ctx, |ui| {
            ui.horizontal(|ui| {
                if ui.add(egui::Label::new(bold("⏴ Home", 14.0).color(BLUE)).sense(egui::Sense::click())).on_hover_cursor(egui::CursorIcon::PointingHand).clicked() {
                    self.view = View::Home;
                }
                ui.separator();
                for (view, text) in [(View::Device, "Device profile"), (View::License, "License"), (View::Log, "Call log"), (View::Developer, "Method reference")] {
                    let colour = if self.view == view { INK } else { BLUE };
                    if ui.add(egui::Label::new(RichText::new(text).color(colour)).sense(egui::Sense::click())).on_hover_cursor(egui::CursorIcon::PointingHand).clicked() {
                        self.view = view;
                    }
                    ui.add_space(8.0);
                }
            });
        });
    }

    fn product_panel(&mut self, ctx: &egui::Context, signature: i64) {
        let Some(product) = self.products.iter().find(|p| p.signature == signature).cloned() else { return };
        let mut refresh = false;
        let mut open_developer = false;
        let mut close = false;

        egui::SidePanel::right("product").default_width(430.0).min_width(300.0).show(ctx, |ui| {
            ui.add_space(6.0);
            ui.horizontal(|ui| {
                ui.heading(&product.name);
                ui.with_layout(egui::Layout::right_to_left(egui::Align::Center), |ui| {
                    close = ui.button("Close").clicked();
                });
            });
            egui::Grid::new("product_facts").num_columns(2).spacing([12.0, 4.0]).show(ui, |ui| {
                let mut fact = |name: &str, value: String| {
                    ui.label(RichText::new(name).weak());
                    ui.label(value);
                    ui.end_row();
                };
                fact("Vendor", product.vendor.clone());
                fact("Version", product.version.clone().unwrap_or_else(|| "…".into()));
                fact("Signature", format!("{} ({})", product.signature, product.sig_name));
                let names: Vec<String> = product.categories.iter().map(|&c| self.catalog.category_name(c)).collect();
                fact("Categories", names.join(", "));
            });
            ui.add_space(4.0);
            ui.horizontal(|ui| {
                refresh = ui.button("Refresh").clicked();
                open_developer = ui.button("Run a method on this product…").clicked();
            });
            ui.separator();

            egui::ScrollArea::vertical().auto_shrink([false, false]).show(ui, |ui| {
                let methods = self.catalog.detail_methods(&product.categories);
                let records = self.details.get(&signature);
                for method in methods {
                    let title = self.catalog.method(method).map(|m| m.friendly_name.clone()).unwrap_or_default();
                    egui::CollapsingHeader::new(RichText::new(title).strong())
                        .id_salt(("detail", method))
                        .default_open(true)
                        .show(ui, |ui| match records.and_then(|r| r.get(&method)) {
                            Some(record) => show_record(ui, egui::Id::new(("detail", signature, method)), record),
                            None => {
                                ui.spinner();
                            }
                        });
                }
            });
        });

        if close {
            self.show_details = false;
        }
        if refresh {
            self.request_details(signature);
        }
        if open_developer {
            self.developer.signature = Some(signature);
            if self.developer.method < 100 {
                self.select_method(100);
            }
            self.view = View::Developer;
        }
    }

    // ---------------------------------------------------------------- developer

    fn select_method(&mut self, id: i64) {
        self.developer.method = id;
        self.developer.params = "{}".into();
        self.developer.confirmed = false;
        self.developer.error = None;
        self.developer.last = None;
    }

    fn developer_view(&mut self, ctx: &egui::Context) {
        let mut pick: Option<i64> = None;
        egui::SidePanel::left("methods").default_width(270.0).min_width(200.0).show(ctx, |ui| {
            ui.add_space(6.0);
            ui.add(egui::TextEdit::singleline(&mut self.developer.filter).hint_text("Filter methods").desired_width(f32::INFINITY));
            ui.separator();
            let needle = self.developer.filter.to_lowercase();
            egui::ScrollArea::vertical().auto_shrink([false, false]).show(ui, |ui| {
                for group in [Group::Core, Group::Common, Group::Product] {
                    let methods: Vec<_> = self
                        .catalog
                        .methods
                        .iter()
                        .filter(|m| m.group == group)
                        .filter(|m| {
                            needle.is_empty()
                                || m.friendly_name.to_lowercase().contains(&needle)
                                || m.name.to_lowercase().contains(&needle)
                                || m.id.to_string().contains(&needle)
                        })
                        .collect();
                    if methods.is_empty() {
                        continue;
                    }
                    ui.label(RichText::new(group.title()).weak());
                    for method in methods {
                        let text = format!("{}  {}", method.id, method.friendly_name);
                        if ui.selectable_label(self.developer.method == method.id, text).clicked() {
                            pick = Some(method.id);
                        }
                    }
                    ui.add_space(8.0);
                }
            });
        });
        if let Some(id) = pick {
            self.select_method(id);
        }

        let Some(method) = self.catalog.method(self.developer.method).cloned() else { return };
        let changes_system = self.catalog.changes_system(method.id);
        let mut run = false;

        egui::CentralPanel::default().show(ctx, |ui| {
            egui::ScrollArea::vertical().auto_shrink([false, false]).show(ui, |ui| {
                ui.heading(format!("{} ({})", method.friendly_name, method.id));
                ui.label(RichText::new(&method.name).weak().monospace());
                ui.add_space(4.0);
                ui.label(plain_text(&method.brief));
                ui.add_space(8.0);

                ui.horizontal(|ui| {
                    ui.label("Product");
                    let current = match self.developer.signature {
                        None => "(none)".to_string(),
                        Some(s) => self
                            .products
                            .iter()
                            .find(|p| p.signature == s)
                            .map(|p| format!("{} ({})", p.name, p.signature))
                            .unwrap_or_else(|| s.to_string()),
                    };
                    egui::ComboBox::from_id_salt("dev_product").selected_text(current).width(340.0).show_ui(ui, |ui| {
                        ui.selectable_value(&mut self.developer.signature, None, "(none)");
                        for product in &self.products {
                            let text = format!("{} ({})", product.name, product.signature);
                            ui.selectable_value(&mut self.developer.signature, Some(product.signature), text);
                        }
                    });
                    if method.group == Group::Core && self.developer.signature.is_some() {
                        ui.label(RichText::new("Core methods do not take a product.").weak());
                    }
                });

                if !method.in_params.is_empty() {
                    ui.add_space(6.0);
                    ui.strong("Input parameters");
                    for param in &method.in_params {
                        ui.horizontal_wrapped(|ui| {
                            if ui.small_button("+").on_hover_text("Add to the parameters below").clicked() {
                                add_param(&mut self.developer.params, &param.name, &param.kind);
                            }
                            ui.label(RichText::new(&param.name).monospace().strong());
                            ui.label(RichText::new(&param.kind).weak());
                            ui.label(plain_text(&param.desc));
                        });
                    }
                }

                ui.add_space(6.0);
                ui.strong("Parameters (JSON object)");
                ui.add(
                    egui::TextEdit::multiline(&mut self.developer.params)
                        .code_editor()
                        .desired_rows(4)
                        .desired_width(f32::INFINITY),
                );

                ui.add_space(6.0);
                ui.horizontal(|ui| {
                    if changes_system {
                        ui.checkbox(&mut self.developer.confirmed, "This method changes the endpoint. Run it anyway.");
                    }
                    let allowed = self.ready() && !self.developer.running && (!changes_system || self.developer.confirmed);
                    run = ui.add_enabled(allowed, egui::Button::new("▶ Run")).clicked();
                    if self.developer.running {
                        ui.spinner();
                    }
                });
                if let Some(error) = &self.developer.error {
                    ui.colored_label(ui.visuals().error_fg_color, error);
                }

                if let Some(record) = &self.developer.last {
                    ui.separator();
                    ui.horizontal(|ui| {
                        let colour = if record.call.ok() { ui.visuals().text_color() } else { ui.visuals().error_fg_color };
                        ui.colored_label(colour, format!("Return code {}", record.call.code));
                        ui.label(format!("{} ms", record.call.elapsed.as_millis()));
                        if copy_button(ui, "copy_detail", "Copy response", false) {
                            ui.ctx().copy_text(record.call.pretty_response());
                        }
                    });
                    ui.collapsing("Request", |ui| code_block(ui, &record.call.request));
                    code_block(ui, &record.call.pretty_response());
                }

                if !method.out_params.is_empty() {
                    ui.add_space(8.0);
                    ui.collapsing("Output parameters", |ui| {
                        for param in &method.out_params {
                            ui.horizontal_wrapped(|ui| {
                                ui.label(RichText::new(&param.name).monospace().strong());
                                ui.label(RichText::new(&param.kind).weak());
                                ui.label(plain_text(&param.desc));
                            });
                        }
                    });
                }
            });
        });

        if run {
            match serde_json::from_str::<Value>(self.developer.params.trim()) {
                Ok(params) if params.is_object() => {
                    self.developer.error = None;
                    self.developer.running = true;
                    self.developer.confirmed = false;
                    let signature = if method.group == Group::Core { None } else { self.developer.signature };
                    self.invoke(Tag::Developer, method.id, signature, &params, true);
                }
                Ok(_) => self.developer.error = Some("The parameters must be a JSON object, for example {}.".into()),
                Err(error) => self.developer.error = Some(format!("The parameters are not valid JSON: {error}")),
            }
        }
    }

    // ---------------------------------------------------------------- device, licence, log

    fn device_view(&mut self, ctx: &egui::Context) {
        if self.ready() && !self.device_requested {
            self.request_device();
        }
        let mut refresh = false;
        egui::CentralPanel::default().show(ctx, |ui| {
            ui.horizontal(|ui| {
                ui.heading("Device");
                refresh = ui.add_enabled(self.ready(), egui::Button::new("Refresh")).clicked();
            });
            ui.separator();
            egui::ScrollArea::vertical().auto_shrink([false, false]).show(ui, |ui| {
                for &method in DEVICE_METHODS {
                    let Some(definition) = self.catalog.method(method) else { continue };
                    egui::CollapsingHeader::new(RichText::new(&definition.friendly_name).strong())
                        .id_salt(("device", method))
                        .default_open(method == 1)
                        .show(ui, |ui| match self.device.get(&method) {
                            Some(record) => show_record(ui, egui::Id::new(("device", method)), record),
                            None => {
                                ui.spinner();
                            }
                        });
                }
            });
        });
        if refresh {
            self.request_device();
        }
    }

    fn license_view(&mut self, ctx: &egui::Context) {
        let mut refresh = false;
        let mut retry = false;
        egui::CentralPanel::default().show(ctx, |ui| {
            ui.horizontal(|ui| {
                ui.heading("License");
                refresh = ui.add_enabled(self.ready(), egui::Button::new("Refresh")).clicked();
            });
            ui.separator();
            match &self.setup {
                Setup::Ready(location) => {
                    egui::Grid::new("paths").num_columns(2).spacing([12.0, 4.0]).show(ui, |ui| {
                        ui.label(RichText::new("SDK folder").weak());
                        ui.label(location.sdk_dir.display().to_string());
                        ui.end_row();
                        ui.label(RichText::new("License folder").weak());
                        ui.label(location.license_dir.display().to_string());
                        ui.end_row();
                    });
                    ui.separator();
                    egui::ScrollArea::vertical().auto_shrink([false, false]).show(ui, |ui| match &self.license {
                        Some(record) => show_record(ui, egui::Id::new("license"), record),
                        None => {
                            ui.spinner();
                        }
                    });
                }
                Setup::Starting => {
                    ui.spinner();
                }
                Setup::Failed(message) => {
                    ui.colored_label(ui.visuals().error_fg_color, message);
                    retry = ui.button("Try again").clicked();
                }
            }
        });
        if refresh {
            self.license = None;
            self.invoke(Tag::License, 2, None, &Value::Null, true);
        }
        if retry {
            self.setup = Setup::Starting;
            self.engine.send(Request::Setup);
        }
    }

    fn log_view(&mut self, ctx: &egui::Context) {
        if let Some(record) = self.log_selected.and_then(|i| self.log.get(i)) {
            egui::TopBottomPanel::bottom("log_detail").resizable(true).default_height(320.0).show(ctx, |ui| {
                ui.horizontal(|ui| {
                    ui.strong(&record.label);
                    if copy_button(ui, "copy_log_request", "Copy request", false) {
                        ui.ctx().copy_text(record.call.request.clone());
                    }
                    if copy_button(ui, "copy_log_response", "Copy response", false) {
                        ui.ctx().copy_text(record.call.pretty_response());
                    }
                });
                egui::ScrollArea::vertical().auto_shrink([false, false]).show(ui, |ui| {
                    ui.label(RichText::new("Request").weak());
                    code_block(ui, &record.call.request);
                    ui.label(RichText::new("Response").weak());
                    code_block(ui, &record.call.pretty_response());
                });
            });
        }

        let mut clear = false;
        egui::CentralPanel::default().show(ctx, |ui| {
            ui.horizontal(|ui| {
                ui.heading("Call log");
                ui.label(format!("{} calls", self.log.len()));
                clear = ui.button("Clear").clicked();
            });
            // Memory of this process, which is where the SDK runs.
            ui.horizontal(|ui| {
                let megabytes = |bytes: u64| format!("{:.1} MB", bytes as f64 / 1_048_576.0);
                let now = crate::engine::memory_now();
                ui.label(RichText::new("Memory used").color(MUTED));
                ui.label(bold(&now.map_or("not available".to_string(), megabytes), 15.0).color(INK));
                let after: Vec<u64> = self.log.iter().filter_map(|r| r.memory).collect();
                if let (Some(first), Some(highest)) = (after.first(), after.iter().max()) {
                    ui.separator();
                    ui.label(RichText::new(format!("after SDK start {}", megabytes(*first))).color(MUTED));
                    ui.separator();
                    ui.label(RichText::new(format!("highest after a call {}", megabytes(*highest))).color(MUTED));
                }
                // Keep the figure current while the page is open.
                ui.ctx().request_repaint_after(std::time::Duration::from_secs(1));
            });
            ui.separator();
            let mut clicked = None;
            TableBuilder::new(ui)
                .striped(true)
                .sense(egui::Sense::click())
                .stick_to_bottom(true)
                .cell_layout(egui::Layout::left_to_right(egui::Align::Center))
                .column(Column::exact(50.0))
                .column(Column::initial(300.0).clip(true))
                .column(Column::exact(90.0))
                .column(Column::exact(70.0))
                .column(Column::exact(80.0))
                .column(Column::exact(100.0))
                .column(Column::exact(100.0))
                .column(Column::remainder())
                .header(22.0, |mut header| {
                    for title in ["#", "Method", "Signature", "Code", "Time", "Memory after", "Change", ""] {
                        header.col(|ui| {
                            ui.strong(title);
                        });
                    }
                })
                .body(|body| {
                    body.rows(20.0, self.log.len(), |mut row| {
                        let index = row.index();
                        let record = &self.log[index];
                        row.set_selected(self.log_selected == Some(index));
                        row.col(|ui| {
                            ui.label((index + 1).to_string());
                        });
                        row.col(|ui| {
                            ui.label(&record.label);
                        });
                        row.col(|ui| {
                            let signature = match record.tag {
                                Tag::Version(s) | Tag::Detail(s, _) => s.to_string(),
                                _ => String::new(),
                            };
                            ui.label(signature);
                        });
                        row.col(|ui| {
                            let colour = if record.call.ok() { ui.visuals().text_color() } else { ui.visuals().error_fg_color };
                            ui.colored_label(colour, record.call.code.to_string());
                        });
                        row.col(|ui| {
                            ui.label(format!("{} ms", record.call.elapsed.as_millis()));
                        });
                        row.col(|ui| {
                            if let Some(memory) = record.memory {
                                ui.label(format!("{:.1} MB", memory as f64 / 1_048_576.0));
                            }
                        });
                        row.col(|ui| {
                            // Against the call before it; growth of 1 MB or more stands out.
                            let before = index.checked_sub(1).and_then(|i| self.log[i].memory);
                            if let (Some(memory), Some(before)) = (record.memory, before) {
                                let change = (memory as f64 - before as f64) / 1_048_576.0;
                                let colour = if change >= 1.0 { AMBER } else { MUTED };
                                ui.colored_label(colour, format!("{change:+.1} MB"));
                            }
                        });
                        row.col(|_| {});
                        if row.response().clicked() {
                            clicked = Some(index);
                        }
                    });
                });
            if clicked.is_some() {
                self.log_selected = clicked;
            }
        });
        if clear {
            self.log.clear();
            self.log_selected = None;
        }
    }

    fn setup_failed_view(&mut self, ctx: &egui::Context, message: String) {
        let mut retry = false;
        let mut download = false;
        egui::CentralPanel::default().show(ctx, |ui| {
            ui.add_space(20.0);
            ui.heading("The OESIS SDK could not be started");
            ui.add_space(8.0);
            ui.colored_label(ui.visuals().error_fg_color, message);
            ui.add_space(12.0);
            ui.horizontal(|ui| {
                retry = ui.button("Try again").clicked();
                let can_download = SdkLocation::license_dir().is_some_and(|folder| update::has_token(&folder));
                if self.update.is_some() {
                    ui.spinner();
                    ui.label(&self.update_status);
                } else if can_download && ui.button("Download the SDK").clicked() {
                    download = true;
                }
            });
            if !self.console.is_empty() {
                ui.add_space(12.0);
                ui.label(RichText::new(&self.console).monospace().size(12.0));
            }
        });
        if retry {
            self.setup = Setup::Starting;
            self.engine.send(Request::Setup);
        }
        if download {
            self.start_update();
        }
    }
}

impl eframe::App for App {
    fn update(&mut self, ctx: &egui::Context, _frame: &mut eframe::Frame) {
        self.handle_events();
        self.poll_update();
        if let Some(Ok(reply)) = self.docs.as_ref().map(|r| r.try_recv()) {
            self.docs = None;
            // A failed download leaves the saved or built-in lists as they are.
            if let Ok(methods) = reply {
                self.catalog.apply_docs(methods);
            }
        }
        if self.view != View::Home {
            self.back_bar(ctx);
        }

        if let Setup::Failed(message) = &self.setup {
            if self.view != View::License {
                self.setup_failed_view(ctx, message.clone());
                return;
            }
        }
        match self.view {
            View::Home => self.home_view(ctx),
            View::Developer => self.developer_view(ctx),
            View::Device => self.device_view(ctx),
            View::License => self.license_view(ctx),
            View::Log => self.log_view(ctx),
        }
    }
}

// -------------------------------------------------------------------- shared widgets

/// Text in the bold face (the system's UI font where one was found).
fn bold(text: &str, size: f32) -> RichText {
    RichText::new(text).font(egui::FontId::new(size, egui::FontFamily::Name("bold".into())))
}

/// Uses the platform's own interface font, with a bold face, when it can be found.
fn install_fonts(ctx: &egui::Context) {
    let pairs: &[(&str, &str)] = if cfg!(windows) {
        &[("C:/Windows/Fonts/segoeui.ttf", "C:/Windows/Fonts/seguisb.ttf"), ("C:/Windows/Fonts/arial.ttf", "C:/Windows/Fonts/arialbd.ttf")]
    } else if cfg!(target_os = "macos") {
        &[("/System/Library/Fonts/Supplemental/Arial.ttf", "/System/Library/Fonts/Supplemental/Arial Bold.ttf")]
    } else {
        &[
            ("/usr/share/fonts/truetype/dejavu/DejaVuSans.ttf", "/usr/share/fonts/truetype/dejavu/DejaVuSans-Bold.ttf"),
            ("/usr/share/fonts/truetype/liberation/LiberationSans-Regular.ttf", "/usr/share/fonts/truetype/liberation/LiberationSans-Bold.ttf"),
            ("/usr/share/fonts/dejavu/DejaVuSans.ttf", "/usr/share/fonts/dejavu/DejaVuSans-Bold.ttf"),
        ]
    };
    let mut fonts = egui::FontDefinitions::default();
    let fallback = fonts.families.get(&egui::FontFamily::Proportional).cloned().unwrap_or_default();
    let mut bold_family = fallback.clone();
    for (regular, heavy) in pairs {
        if let (Ok(regular), Ok(heavy)) = (std::fs::read(regular), std::fs::read(heavy)) {
            fonts.font_data.insert("ui".into(), egui::FontData::from_owned(regular).into());
            fonts.font_data.insert("ui-bold".into(), egui::FontData::from_owned(heavy).into());
            fonts.families.entry(egui::FontFamily::Proportional).or_default().insert(0, "ui".into());
            bold_family.insert(0, "ui-bold".into());
            break;
        }
    }
    fonts.families.insert(egui::FontFamily::Name("bold".into()), bold_family);
    ctx.set_fonts(fonts);
}

fn install_style(ctx: &egui::Context) {
    let mut visuals = egui::Visuals::light();
    visuals.panel_fill = egui::Color32::WHITE;
    visuals.window_fill = egui::Color32::WHITE;
    visuals.extreme_bg_color = egui::Color32::WHITE;
    visuals.hyperlink_color = BLUE;
    visuals.selection.bg_fill = CHIP;
    visuals.selection.stroke = egui::Stroke::new(1.0_f32, INK);
    visuals.widgets.noninteractive.fg_stroke.color = INK;
    visuals.widgets.noninteractive.bg_stroke = egui::Stroke::new(1.0_f32, BORDER);
    let radius = egui::CornerRadius::same(6);
    for widget in [&mut visuals.widgets.inactive, &mut visuals.widgets.hovered, &mut visuals.widgets.active, &mut visuals.widgets.open] {
        widget.corner_radius = radius;
        widget.bg_stroke = egui::Stroke::new(1.0_f32, BORDER);
        widget.fg_stroke.color = INK;
    }
    visuals.widgets.inactive.weak_bg_fill = egui::Color32::WHITE;
    visuals.widgets.inactive.bg_fill = egui::Color32::WHITE;
    visuals.widgets.hovered.weak_bg_fill = egui::Color32::from_rgb(0xf1, 0xf5, 0xf9);
    visuals.widgets.active.weak_bg_fill = egui::Color32::from_rgb(0xe2, 0xe8, 0xf0);
    visuals.widgets.open.weak_bg_fill = egui::Color32::from_rgb(0xf1, 0xf5, 0xf9);
    visuals.window_corner_radius = egui::CornerRadius::same(8);
    visuals.menu_corner_radius = egui::CornerRadius::same(8);
    // One light look whatever the system theme is.
    ctx.set_theme(egui::Theme::Light);
    ctx.all_styles_mut(|style| {
        style.visuals = visuals.clone();
        style.spacing.button_padding = egui::vec2(12.0, 7.0);
        style.spacing.interact_size.y = 32.0;
        style.spacing.combo_height = 420.0;
        use egui::{FontFamily::{Monospace, Proportional}, FontId, TextStyle};
        style.text_styles.insert(TextStyle::Body, FontId::new(14.0, Proportional));
        style.text_styles.insert(TextStyle::Button, FontId::new(14.0, Proportional));
        style.text_styles.insert(TextStyle::Small, FontId::new(12.0, Proportional));
        style.text_styles.insert(TextStyle::Heading, FontId::new(22.0, Proportional));
        style.text_styles.insert(TextStyle::Monospace, FontId::new(13.5, Monospace));
    });
}

/// A white box with a thin border and rounded corners.
fn card() -> egui::Frame {
    egui::Frame::new().fill(egui::Color32::WHITE).stroke(egui::Stroke::new(1.0_f32, BORDER)).corner_radius(8.0).inner_margin(egui::Margin::symmetric(16, 12))
}

fn primary_button(ui: &mut egui::Ui, text: &str, enabled: bool) -> egui::Response {
    let fill = if enabled { PRIMARY } else { egui::Color32::from_rgb(0x9d, 0xbd, 0xf7) };
    let button = egui::Button::new(bold(text, 15.0).color(egui::Color32::WHITE)).fill(fill).stroke(egui::Stroke::NONE).corner_radius(7.0).min_size(egui::vec2(0.0, 38.0));
    let response = ui.add(button);
    if enabled { response.on_hover_cursor(egui::CursorIcon::PointingHand) } else { response.on_hover_cursor(egui::CursorIcon::NotAllowed) }
}

/// A copy button that reads "Copied" in green for a moment after it is pressed, so the press
/// is seen to have worked. Returns whether it was pressed; the caller does the copying.
fn copy_button(ui: &mut egui::Ui, id: &str, label: &str, outlined: bool) -> bool {
    const SHOWN: f64 = 1.6;
    let id = egui::Id::new(("copied", id));
    let now = ui.input(|i| i.time);
    let pressed_at: Option<f64> = ui.data(|d| d.get_temp(id));
    let recent = pressed_at.is_some_and(|at| now - at < SHOWN);
    let button = match (recent, outlined) {
        (true, true) => egui::Button::new(bold("✔  Copied", 13.5).color(GREEN)).fill(egui::Color32::WHITE).stroke(egui::Stroke::new(1.0_f32, GREEN)).corner_radius(6.0),
        (true, false) => egui::Button::new(RichText::new("✔  Copied").color(GREEN)),
        (false, true) => secondary(label),
        (false, false) => egui::Button::new(label),
    };
    let clicked = ui.add(button).clicked();
    if clicked {
        ui.data_mut(|d| d.insert_temp(id, now));
    }
    if recent || clicked {
        // Come back to put the label back when the moment has passed.
        ui.ctx().request_repaint_after(std::time::Duration::from_millis(200));
    }
    clicked
}

/// Where the request logs are written.
fn log_folder() -> std::path::PathBuf {
    crate::cache::directory().join("logs")
}

/// Opens a file or folder with the operating system's own viewer.
fn open_path(path: &std::path::Path) {
    let program = if cfg!(windows) {
        "explorer"
    } else if cfg!(target_os = "macos") {
        "open"
    } else {
        "xdg-open"
    };
    let _ = std::process::Command::new(program).arg(path).spawn();
}

/// A white, outlined button.
fn secondary(text: &str) -> egui::Button<'static> {
    egui::Button::new(bold(text, 13.5).color(INK)).fill(egui::Color32::WHITE).stroke(egui::Stroke::new(1.0_f32, BORDER)).corner_radius(6.0)
}

fn dot(ui: &mut egui::Ui, colour: egui::Color32) {
    let (rect, _) = ui.allocate_exact_size(egui::vec2(14.0, 14.0), egui::Sense::hover());
    ui.painter().circle_filled(rect.center(), 6.0, colour);
}

/// One entry of the left-hand navigation.
fn nav_item(ui: &mut egui::Ui, icon: &str, title: &str, selected: bool) -> egui::Response {
    let (rect, response) = ui.allocate_exact_size(egui::vec2(ui.available_width(), 40.0), egui::Sense::click());
    let painter = ui.painter();
    if selected {
        painter.rect_filled(rect, 7.0, CHIP);
    } else if response.hovered() {
        painter.rect_filled(rect, 7.0, egui::Color32::from_rgb(0xec, 0xf1, 0xf9));
    }
    let colour = if selected { BLUE } else { SLATE };
    painter.text(rect.left_center() + egui::vec2(26.0, 0.0), egui::Align2::CENTER_CENTER, icon, egui::FontId::proportional(17.0), colour);
    let font = if selected { egui::FontId::new(15.0, egui::FontFamily::Name("bold".into())) } else { egui::FontId::proportional(15.0) };
    painter.text(rect.left_center() + egui::vec2(52.0, 0.0), egui::Align2::LEFT_CENTER, title, font, INK);
    response.on_hover_cursor(egui::CursorIcon::PointingHand)
}

/// One method under the open module on the left.
fn method_item(ui: &mut egui::Ui, name: &str, selected: bool, faded: bool) -> egui::Response {
    let (rect, response) = ui.allocate_exact_size(egui::vec2(ui.available_width(), 26.0), egui::Sense::click());
    let painter = ui.painter().with_clip_rect(rect);
    if selected {
        painter.rect_filled(rect, 6.0, egui::Color32::from_rgb(0xec, 0xf1, 0xf9));
    } else if response.hovered() {
        painter.rect_filled(rect, 6.0, egui::Color32::from_rgb(0xf1, 0xf4, 0xf9));
    }
    let font = if selected { egui::FontId::new(13.0, egui::FontFamily::Name("bold".into())) } else { egui::FontId::proportional(13.0) };
    let colour = if selected { BLUE } else if faded { MUTED } else { SLATE };
    painter.text(rect.left_center() + egui::vec2(44.0, 0.0), egui::Align2::LEFT_CENTER, name, font, colour);
    response.on_hover_cursor(egui::CursorIcon::PointingHand)
}

/// "DEVICE INFO" as "Device info"; names with their own capitals are kept.
fn module_title(name: &str) -> String {
    match name {
        "OESIS Framework CORE" => "OESIS Framework Core".into(),
        "WADRIVER" => "WADriver".into(),
        "ANTI-SCREENCAPTURE" => "Anti-screen capture".into(),
        "ANTI-KEYLOGGER" => "Anti-keylogger".into(),
        other => {
            let lower = other.to_lowercase();
            let mut letters = lower.chars();
            match letters.next() {
                Some(first) => first.to_uppercase().collect::<String>() + letters.as_str(),
                None => String::new(),
            }
        }
    }
}

fn module_icon(name: &str) -> &'static str {
    match name {
        "OESIS Framework CORE" => "📚",
        "COMPLIANCE" => "✔",
        "CLEANUP" => "🗑",
        "DEVICE INFO" => "🖥",
        "VULNERABILITY" => "🐛",
        "DIAGNOSTIC" => "📈",
        "WADRIVER" => "⚙",
        "PRIVACY" => "👁",
        "INFECTION" => "☣",
        "ANTI-SCREENCAPTURE" => "⛶",
        "ANTI-KEYLOGGER" => "⌨",
        "NETWORK SCAN" => "🌐",
        _ => "•",
    }
}

/// A titled box with buttons on the right of its title and a body that fills the rest.
fn panel(ui: &mut egui::Ui, title: &str, buttons: impl FnOnce(&mut egui::Ui), body: impl FnOnce(&mut egui::Ui)) {
    egui::Frame::new().fill(egui::Color32::WHITE).stroke(egui::Stroke::new(1.0_f32, BORDER)).corner_radius(8.0).show(ui, |ui| {
        egui::Frame::new().inner_margin(egui::Margin::symmetric(16, 8)).show(ui, |ui| {
            ui.horizontal(|ui| {
                ui.label(bold(title, 19.0).color(INK));
                ui.with_layout(egui::Layout::right_to_left(egui::Align::Center), buttons);
            });
        });
        ui.add(egui::Separator::default().spacing(0.0));
        body(ui);
    });
}

/// JSON with line numbers and colours. Read-only when given a `&str`.
fn json_editor(ui: &mut egui::Ui, id: &str, text: &mut dyn egui::TextBuffer) {
    let font = egui::FontId::monospace(14.0);
    egui::ScrollArea::both().id_salt(id).auto_shrink([false, false]).show(ui, |ui| {
        ui.horizontal_top(|ui| {
            ui.spacing_mut().item_spacing.x = 0.0;
            let lines = text.as_str().split('\n').count().max(1);
            let numbers: String = (1..=lines).map(|n| format!("{n:>3}")).collect::<Vec<_>>().join("\n");
            egui::Frame::new().fill(GUTTER).inner_margin(egui::Margin { left: 10, right: 12, top: 10, bottom: 10 }).show(ui, |ui| {
                ui.set_min_height(ui.available_height());
                ui.add(egui::Label::new(RichText::new(numbers).font(font.clone()).color(MUTED)).extend().selectable(false));
            });
            egui::Frame::new().inner_margin(egui::Margin { left: 12, right: 10, top: 10, bottom: 10 }).show(ui, |ui| {
                let mut layouter = |ui: &egui::Ui, text: &str, _wrap: f32| ui.fonts(|fonts| fonts.layout_job(json_job(text, font.clone())));
                ui.add(
                    egui::TextEdit::multiline(text)
                        .frame(false)
                        .margin(egui::Margin::ZERO)
                        .desired_width(f32::INFINITY)
                        .desired_rows(lines)
                        .layouter(&mut layouter),
                );
            });
        });
    });
}

/// Colours JSON: keys blue, strings green, numbers and words blue, the rest dark.
fn json_job(text: &str, font: egui::FontId) -> egui::text::LayoutJob {
    const KEY: egui::Color32 = egui::Color32::from_rgb(0x1d, 0x4e, 0xd8);
    const STRING: egui::Color32 = egui::Color32::from_rgb(0x15, 0x80, 0x3d);
    const WORD: egui::Color32 = egui::Color32::from_rgb(0x25, 0x63, 0xeb);
    let mut job = egui::text::LayoutJob::default();
    job.wrap.max_width = f32::INFINITY;
    let mut push = |piece: &str, colour: egui::Color32| {
        job.append(piece, 0.0, egui::TextFormat { font_id: font.clone(), color: colour, ..Default::default() });
    };
    let bytes = text.as_bytes();
    let mut at = 0;
    while at < bytes.len() {
        let start = at;
        match bytes[at] {
            b'"' => {
                at += 1;
                while at < bytes.len() && bytes[at] != b'"' && bytes[at] != b'\n' {
                    at += if bytes[at] == b'\\' { 2 } else { 1 };
                }
                at = (at + 1).min(bytes.len());
                // Step back to a character boundary if an escape ran past the end.
                while !text.is_char_boundary(at) {
                    at -= 1;
                }
                let is_key = text[at..].trim_start().starts_with(':');
                push(&text[start..at], if is_key { KEY } else { STRING });
            }
            b'-' | b'0'..=b'9' | b'a'..=b'z' | b'A'..=b'Z' => {
                while at < bytes.len() && (bytes[at].is_ascii_alphanumeric() || matches!(bytes[at], b'-' | b'+' | b'.' | b'_')) {
                    at += 1;
                }
                push(&text[start..at], WORD);
            }
            _ => {
                at += 1;
                while at < bytes.len() && !matches!(bytes[at], b'"' | b'-' | b'0'..=b'9' | b'a'..=b'z' | b'A'..=b'Z') {
                    at += 1;
                }
                while !text.is_char_boundary(at) {
                    at += 1;
                }
                push(&text[start..at], INK);
            }
        }
    }
    job
}

fn code_block(ui: &mut egui::Ui, text: &str) {
    let mut shown = text;
    ui.add(egui::TextEdit::multiline(&mut shown).code_editor().desired_rows(2).desired_width(f32::INFINITY));
}

/// A reply shown as a tree when it succeeded, and as the raw reply when it did not.
fn show_record(ui: &mut egui::Ui, id: egui::Id, record: &Record) {
    if !record.call.ok() {
        ui.colored_label(ui.visuals().error_fg_color, format!("Return code {}", record.call.code));
        let description = record.call.json().and_then(|v| {
            let error = v.get("error")?;
            error.get("description").or_else(|| error.get("message"))?.as_str().map(str::to_string)
        });
        match description {
            Some(text) => {
                ui.label(text);
            }
            None if !record.call.response.trim().is_empty() => code_block(ui, &record.call.pretty_response()),
            None => {}
        }
        return;
    }
    match record.call.result() {
        Some(Value::Object(mut map)) => {
            // Bookkeeping the SDK adds to every reply; the call log has it.
            for key in ["method", "code", "timing", "timestamp", "signature"] {
                map.shift_remove(key);
            }
            if map.is_empty() {
                ui.label(RichText::new("Succeeded, nothing returned.").weak());
            } else {
                json_tree(ui, id, &Value::Object(map));
            }
        }
        Some(result) => json_tree(ui, id, &result),
        None => code_block(ui, &record.call.pretty_response()),
    }
}

fn scalar(value: &Value) -> String {
    match value {
        Value::String(text) => text.clone(),
        Value::Null => "null".into(),
        Value::Array(_) => "[]".into(),
        Value::Object(_) => "{}".into(),
        other => other.to_string(),
    }
}

fn is_leaf(value: &Value) -> bool {
    match value {
        Value::Array(items) => items.is_empty(),
        Value::Object(map) => map.is_empty(),
        _ => true,
    }
}

fn json_tree(ui: &mut egui::Ui, id: egui::Id, value: &Value) {
    let entry = |ui: &mut egui::Ui, key: String, child: &Value| {
        if is_leaf(child) {
            ui.horizontal_wrapped(|ui| {
                ui.label(RichText::new(&key).weak());
                ui.label(scalar(child));
            });
        } else {
            // Name a list entry after its "name" where it has one.
            let title = match child.get("name").and_then(Value::as_str) {
                Some(name) if key.starts_with('[') => format!("{key} {name}"),
                _ => key.clone(),
            };
            egui::CollapsingHeader::new(title).id_salt(id.with(&key)).show(ui, |ui| json_tree(ui, id.with(&key), child));
        }
    };
    match value {
        Value::Object(map) => {
            for (key, child) in map {
                entry(ui, key.clone(), child);
            }
        }
        Value::Array(items) => {
            for (index, child) in items.iter().enumerate() {
                entry(ui, format!("[{index}]"), child);
            }
        }
        other => {
            ui.label(scalar(other));
        }
    }
}

/// Adds `name` to the JSON object in `params` with a placeholder of the right type.
fn add_param(params: &mut String, name: &str, kind: &str) {
    let mut object = match serde_json::from_str::<Value>(params.trim()) {
        Ok(Value::Object(map)) => map,
        _ => serde_json::Map::new(),
    };
    if !object.contains_key(name) {
        let kind = kind.to_ascii_lowercase();
        let placeholder = if kind.starts_with("array") {
            json!([])
        } else if kind.contains("bool") {
            json!(false)
        } else if kind.contains("number") || kind.contains("int") {
            json!(0)
        } else if kind.contains("object") {
            json!({})
        } else {
            json!("")
        };
        object.insert(name.to_string(), placeholder);
    }
    *params = serde_json::to_string_pretty(&Value::Object(object)).unwrap_or_else(|_| "{}".into());
}
