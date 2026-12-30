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
const SDK_DEBUG_TEXT: &str =
    "This file enables the debug mode on OESIS Framework V4.\r\nWritten by the OESIS Endpoint Assessment Tool. Delete it, or switch SDK debug logging off in the tool, to stop the logging.\r\n";

const TITLE: &str = "OESIS Endpoint Assessment Tool";

/// NetscanPerformActiveScan.
const ACTIVE_SCAN: i64 = 97771;

/// Methods shown on the Device page (only those the catalogue knows are requested).
const DEVICE_METHODS: &[i64] = &[1, 4, 6, 30001, 30002, 30003, 30004, 30006];

/// How the window starts: which page, and which product to select once detection finishes.
#[derive(Debug, Default)]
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
    /// Select a product without opening its details.
    pub select: Option<i64>,
    /// Start with this text in the product search box, and this category chosen.
    pub search: Option<String>,
    pub category: Option<i64>,
    /// Open this module on the left.
    pub module: Option<String>,
    /// Put this text in JSON-In and run it once detection finishes.
    pub request: Option<String>,
    /// The window's size and zoom, to check the layout at a known size and scale.
    pub size: Option<(f32, f32)>,
    pub zoom: Option<f32>,
    /// Change to this category once the first console reply is shown (checks that a reply
    /// does not outlive its request).
    pub then_category: Option<i64>,
    /// Scan again this many times, each when the scan before it has finished.
    pub rescans: u32,
}

/// Opens the window. `direct` draws through the system's own graphics interface (DirectX,
/// Metal, Vulkan) in place of OpenGL, for machines whose OpenGL is too old: a virtual machine
/// with a basic display adapter offers only OpenGL 1.1.
pub fn run(startup: Startup, direct: bool) -> Result<(), String> {
    let view = match startup.view.as_deref().map(str::to_ascii_lowercase).as_deref() {
        None | Some("home") | Some("products") => View::Home,
        Some("developer") => View::Developer,
        Some("device") => View::Device,
        Some("license") => View::License,
        Some("log") => View::Log,
        // The home page with the list of SDK modules, or of the files needed, open.
        Some("modules" | "files") => View::Home,
        Some(other) => return Err(format!("Unknown view \"{other}\". Use home, developer, device, license, log, modules or files.")),
    };
    let size = startup.size.unwrap_or((1240.0, 780.0));
    let options = eframe::NativeOptions {
        viewport: egui::ViewportBuilder::default()
            .with_inner_size([size.0, size.1])
            .with_min_inner_size([MIN_SIZE.0, MIN_SIZE.1])
            .with_icon(window_icon()),
        renderer: if direct { eframe::Renderer::Wgpu } else { eframe::Renderer::Glow },
        wgpu_options: direct_options(),
        ..Default::default()
    };
    let mut startup = Some(startup);
    eframe::run_native(TITLE, options, Box::new(move |cc| Ok(Box::new(App::new(cc, view, startup.take().unwrap_or_default()))))).map_err(|e| e.to_string())
}

/// The icon of the window, which macOS shows in the Dock. Without one, the window library's own is shown.
fn window_icon() -> egui::IconData {
    let size = egui::SizeHint::Size(256, 256);
    let Ok(image) = egui_extras::image::load_svg_bytes_with_size(include_bytes!("../assets/icon.svg"), Some(size)) else {
        return egui::IconData::default();
    };
    let rgba = image.pixels.iter().flat_map(|pixel| pixel.to_srgba_unmultiplied()).collect();
    egui::IconData {
        rgba,
        width: image.size[0] as u32,
        height: image.size[1] as u32,
    }
}

/// How the window is drawn without OpenGL. Any adapter that can show the window will do, a
/// real graphics card first and the system's software renderer otherwise: on a virtual
/// machine the software renderer is the only one there is.
fn direct_options() -> eframe::egui_wgpu::WgpuConfiguration {
    use eframe::egui_wgpu::{WgpuSetup, WgpuSetupCreateNew};
    let choose = |adapters: &[wgpu::Adapter], surface: Option<&wgpu::Surface<'_>>| {
        let usable = |adapter: &&wgpu::Adapter| surface.is_none_or(|surface| adapter.is_surface_supported(surface));
        let real = |adapter: &&wgpu::Adapter| matches!(adapter.get_info().device_type, wgpu::DeviceType::DiscreteGpu | wgpu::DeviceType::IntegratedGpu);
        // OESIS_RENDERER=software passes over the graphics card, to try the software renderer.
        let software_only = std::env::var_os("OESIS_RENDERER").is_some_and(|v| v == "software");
        let chosen = adapters
            .iter()
            .filter(usable)
            .find(|a| real(a) && !software_only)
            .or_else(|| adapters.iter().filter(usable).find(|a| !real(a)))
            .or_else(|| adapters.iter().find(usable));
        // Said on the error stream, where a start from a terminal shows it.
        for adapter in adapters {
            let info = adapter.get_info();
            let mark = if chosen.is_some_and(|c| c.get_info() == info) { "using" } else { "found" };
            eprintln!("Graphics adapter {mark}: {} ({:?}, {:?})", info.name, info.backend, info.device_type);
        }
        chosen.cloned().ok_or_else(|| "no graphics adapter can show the window".to_string())
    };
    let mut setup = WgpuSetupCreateNew {
        native_adapter_selector: Some(std::sync::Arc::new(choose)),
        ..Default::default()
    };
    // Not OpenGL again: this path is taken because OpenGL could not be used.
    // (WGPU_BACKEND, for example dx12 or vulkan, narrows the choice further.)
    setup.instance_descriptor.backends = wgpu::Backends::from_env().unwrap_or(wgpu::Backends::DX12 | wgpu::Backends::METAL | wgpu::Backends::VULKAN);
    eframe::egui_wgpu::WgpuConfiguration {
        wgpu_setup: WgpuSetup::CreateNew(setup),
        ..Default::default()
    }
}

/// The smallest window the layout is made for.
const MIN_SIZE: (f32, f32) = (960.0, 680.0);

/// Below this width of the middle area, rows that sit side by side are stacked instead.
const NARROW: f32 = 780.0;

/// The product details sit beside the API console only in a window at least this wide;
/// in a smaller one they take the console's place, so nothing is squeezed or covered.
const DETAILS_BESIDE: f32 = 1500.0;

const SIDEBAR_WIDTH: f32 = 288.0;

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
    /// The number of the request whose reply is awaited.
    ticket: Option<u64>,
    /// The method, product and parameters `last` (or the awaited reply) answers.
    answered: Option<(i64, Option<i64>, String)>,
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
    /// What the failure of the last request means, shown until the request is changed or sent.
    failure: Option<String>,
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
    /// The product last selected, put back when a search that hid everything is cleared.
    preferred: Option<i64>,
    select_on_scan: Option<i64>,
    open_details_on_scan: bool,
    run_on_scan: Option<String>,
    request_on_scan: Option<String>,
    /// Counts the requests run from the console and the Method reference.
    tickets: u64,
    /// The console request whose reply is awaited.
    awaiting: Option<u64>,
    /// The request JSON-Out answers, or will answer when the awaited reply arrives.
    sent: Option<String>,
    /// The JSON-In text the error shown was found in.
    error_for: String,
    /// Counts scans, so replies to an earlier scan are not counted in the current one.
    scan_id: u32,
    scanned: bool,
    versions_total: usize,
    version_errors: usize,
    /// The modules the SDK reported at setup, loaded or not.
    modules: Vec<crate::sdk::ModuleState>,
    show_modules: bool,
    show_files: bool,
    /// The files in the SDK folder and their sizes.
    sizes: std::collections::BTreeMap<String, u64>,
    /// Bring the selected method into view on the left.
    scroll_to_method: bool,
    then_category: Option<i64>,
    rescans: u32,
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
    fn new(cc: &eframe::CreationContext<'_>, view: View, startup: Startup) -> Self {
        egui_extras::install_image_loaders(&cc.egui_ctx);
        install_fonts(&cc.egui_ctx);
        install_style(&cc.egui_ctx);
        if let Some(zoom) = startup.zoom {
            cc.egui_ctx.set_zoom_factor(zoom.clamp(0.5, 3.0));
        }
        let capture = startup.log;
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
            select_on_scan: startup.signature.or(startup.select),
            open_details_on_scan: startup.signature.is_some(),
            run_on_scan: startup.run,
            request_on_scan: startup.request,
            preferred: first,
            tickets: 0,
            awaiting: None,
            sent: None,
            error_for: String::new(),
            scan_id: 0,
            scanned: !saved.scanned.is_empty(),
            versions_total: 0,
            version_errors: 0,
            modules: Vec::new(),
            show_modules: startup.view.as_deref().is_some_and(|v| v.eq_ignore_ascii_case("modules")),
            show_files: startup.view.as_deref().is_some_and(|v| v.eq_ignore_ascii_case("files")),
            sizes: Default::default(),
            scroll_to_method: true,
            then_category: startup.then_category,
            rescans: startup.rescans,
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
            failure: None,
            running: false,
            status: String::new(),
            confirm: None,
            show_details: false,
            sdk_version: None,
            scan_error: None,
            category_filter: startup.category.unwrap_or(0),
            search: startup.search.unwrap_or_default(),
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
                ticket: None,
                answered: None,
            },
            device: BTreeMap::new(),
            device_requested: false,
            license: None,
            log: Vec::new(),
            log_selected: None,
            capture: None,
            sdk_debug_wanted: startup.sdk_debug.into(),
            sdk_folder: None,
        };
        if capture {
            app.set_capture(true);
        }
        if let Some(wanted) = startup.module {
            let found = app
                .catalog
                .modules
                .iter()
                .position(|m| m.name.eq_ignore_ascii_case(&wanted) || module_title(&m.name).eq_ignore_ascii_case(&wanted));
            app.module = found.unwrap_or(0);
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
        self.engine.send(Request::Invoke {
            tag,
            label,
            json: build_request(method, signature, params),
            urgent,
        });
    }

    /// A scan is under way until detection and every version lookup have come back.
    fn scan_busy(&self) -> bool {
        self.scanning || self.versions_pending > 0
    }

    fn scan_state(&self) -> ScanState {
        scan_state(&ScanFacts {
            starting: matches!(self.setup, Setup::Starting),
            detecting: self.scanning,
            versions_left: self.versions_pending,
            versions_total: self.versions_total,
            version_errors: self.version_errors,
            error: self.scan_error.clone(),
            scanned: self.scanned,
        })
    }

    /// Starts a scan. One scan runs at a time: a second is not started over the first.
    fn scan(&mut self) {
        if !self.ready() || self.scan_busy() {
            return;
        }
        self.scan_id += 1;
        self.scanning = true;
        self.scan_started = Instant::now();
        self.scan_error = None;
        self.version_errors = 0;
        // WinGet-sourced products are listed with the OPSWAT-curated ones (Windows; ignored elsewhere).
        self.invoke(Tag::Detect(self.scan_id), 0, None, &json!({ "category": 0, "enable_winget_source": true }), true);
    }

    /// The scan is over: detection and every version lookup have come back.
    fn finish_scan(&mut self) {
        self.scan_time = chrono::Local::now().format("%b %-d %Y | %-I:%M:%S %p").to_string();
        cache::save(&cache::Cached {
            scanned: self.scan_time.clone(),
            products: self.products.clone(),
        });
        if self.rescans > 0 {
            self.rescans -= 1;
            self.scan();
        }
    }

    fn ticket(&mut self) -> u64 {
        self.tickets += 1;
        self.tickets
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
        let plan = update::Plan {
            target,
            license_dir,
            in_use: self.ready(),
        };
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
        egui::Window::new("Update downloaded")
            .collapsible(false)
            .resizable(false)
            .anchor(egui::Align2::CENTER_CENTER, [0.0, 0.0])
            .show(ctx, |ui| {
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
                    // The SDK started afresh: what an earlier scan still had queued is dropped
                    // by its scan number, and requests sent to the old SDK get no reply.
                    self.scanning = false;
                    self.versions_pending = 0;
                    self.running = false;
                    self.awaiting = None;
                    self.developer.running = false;
                    self.developer.ticket = None;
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
                let reply = record.call.json().unwrap_or(Value::Null);
                // Modules this tool offers no methods for are normally absent, which is no fault.
                self.modules = crate::sdk::modules(&reply);
                self.modules.retain(|m| m.loaded() || !not_offered(&m.name));
                self.sizes = self.sdk_dir().map(|folder| crate::footprint::sizes(&folder)).unwrap_or_default();
                self.sdk_version = self.modules.iter().find_map(|m| m.version.clone());
            }
            Tag::Detect(scan) if *scan != self.scan_id => {} // an earlier scan's reply
            Tag::Detect(_) => {
                self.scanning = false;
                self.scanned = true;
                if record.call.ok() {
                    // Keep the versions already known until the fresh ones arrive.
                    let known: HashMap<i64, Option<String>> = self.products.iter().map(|p| (p.signature, p.version.clone())).collect();
                    self.products = model::parse_detected(&record.call.result().unwrap_or(Value::Null));
                    for product in &mut self.products {
                        product.version = known.get(&product.signature).cloned().flatten();
                    }
                    self.from_cache = false;
                    self.versions_pending = self.products.len();
                    self.versions_total = self.products.len();
                    if self.selected.is_none() {
                        self.selected = self.products.first().map(|p| p.signature);
                        self.developer.signature = self.selected;
                    }
                    self.details.clear();
                    if let Some(signature) = self.select_on_scan.take() {
                        self.show_details = self.open_details_on_scan;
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
                            let entry = module.methods.iter().find(|m| m.name.eq_ignore_ascii_case(&wanted) || m.id.to_string() == wanted)?;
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
                    if let Some(text) = self.request_on_scan.take() {
                        self.request_text = text;
                        self.example = None;
                        self.run_request(false);
                    }
                    if self.request_text.is_empty() {
                        if let Some(first) = self.catalog.modules.get(self.module).and_then(|m| m.methods.first()).cloned() {
                            self.load_example(&first);
                        }
                    }
                    let signatures: Vec<i64> = self.products.iter().map(|p| p.signature).collect();
                    for signature in signatures {
                        self.invoke(Tag::Version(signature, self.scan_id), 100, Some(signature), &Value::Null, false);
                    }
                    if self.versions_pending == 0 {
                        self.finish_scan();
                    }
                } else {
                    self.scan_error = Some(format!("Detection failed with code {}.", record.call.code));
                }
            }
            Tag::Version(_, scan) if *scan != self.scan_id => {} // an earlier scan's reply
            Tag::Version(signature, _) => {
                if !record.call.ok() {
                    self.version_errors += 1;
                }
                let version = record.call.result().and_then(|r| r.get("version")?.as_str().map(str::to_string)).unwrap_or_else(|| "unknown".into());
                if let Some(product) = self.products.iter_mut().find(|p| p.signature == *signature) {
                    product.version = Some(version);
                }
                self.versions_pending = self.versions_pending.saturating_sub(1);
                if self.versions_pending == 0 && !self.scanning {
                    self.finish_scan();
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
            Tag::Console(ticket) => {
                // Only the reply to the request JSON-In still holds is shown. A reply to a
                // request that was changed or replaced meanwhile goes to the call log alone.
                if self.awaiting == Some(*ticket) {
                    self.awaiting = None;
                    self.running = false;
                    self.response_text = record.call.pretty_response();
                    if let Some(category) = self.then_category.take() {
                        self.category_filter = category;
                    }
                    self.status = if record.call.ok() {
                        format!("{} finished in {} ms", record.label, record.call.elapsed.as_millis())
                    } else {
                        match crate::codes::name(record.call.code as i64) {
                            Some(name) => format!("{} returned code {} ({name})", record.label, record.call.code),
                            None => format!("{} returned code {}", record.label, record.call.code),
                        }
                    };
                    self.failure = failure_note(record.call.code as i64, &record.call.request);
                }
            }
            Tag::Reference(ticket) => {
                if self.developer.ticket == Some(*ticket) {
                    self.developer.ticket = None;
                    self.developer.running = false;
                    self.developer.last = Some(record.clone());
                }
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
        self.print(if on {
            "SDK debug logging on. Starting the SDK again.\n"
        } else {
            "SDK debug logging off. Starting the SDK again.\n"
        });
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
        if matches!(record.tag, Tag::Version(..)) {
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
                add_param(&mut text, param);
            }
        }
        // Every input of SetPowerOptions is optional, and with none it has nothing to set.
        if entry.id == 30008 {
            text = json!({ "screen_off_timeout": 600, "sleep_timeout": 1800 }).to_string();
        }
        // One target is enough, and a blank one fails. This computer's own address works anywhere
        // and sends nothing to a network the user did not choose.
        if entry.id == ACTIVE_SCAN {
            text = json!({ "ipv4": "127.0.0.1" }).to_string();
        }
        // DetectProducts is shown the way the tool's own scan calls it.
        if entry.id == 0 {
            text = json!({ "enable_winget_source": true }).to_string();
        }
        let params: Value = serde_json::from_str(&text).unwrap_or(Value::Null);
        let signature = if self.catalog.takes_product(entry.id) { self.selected } else { None };
        self.request_text = build_request(entry.id, signature, &params);
        self.example = Some(entry.name.clone());
        self.request_error = None;
        self.scroll_to_method = true;
    }

    /// The products the category and the search leave in the list, as indexes.
    fn shown_products(&self) -> Vec<usize> {
        let needle = self.search.trim().to_lowercase();
        self.products
            .iter()
            .enumerate()
            .filter(|(_, p)| self.category_filter == 0 || p.categories.contains(&self.category_filter))
            .filter(|(_, p)| needle.is_empty() || p.name.to_lowercase().contains(&needle) || p.vendor.to_lowercase().contains(&needle))
            .map(|(i, _)| i)
            .collect()
    }

    /// Brings the selection in line with the list: nothing is selected when the list is
    /// empty, so no request can go to a product that is no longer shown.
    fn settle_selection(&mut self) {
        if self.selected.is_some() {
            self.preferred = self.selected;
        }
        let shown: Vec<i64> = self.shown_products().iter().map(|&i| self.products[i].signature).collect();
        let settled = resolve_selection(&shown, self.selected, self.preferred);
        if settled != self.selected {
            self.selected = settled;
            self.selection_changed();
        }
    }

    /// Follows a change of the selected product through the rest of the window.
    fn selection_changed(&mut self) {
        self.developer.signature = self.selected;
        self.retarget_request();
        if let (true, Some(signature)) = (self.show_details, self.selected) {
            if !self.details.contains_key(&signature) {
                self.request_details(signature);
            }
        }
    }

    /// Keeps JSON-Out and the error line true to what JSON-In holds now.
    fn sync_console(&mut self) {
        // A reply belongs to the request it was sent for. Once JSON-In holds another request
        // (another method, product or input) the old reply is taken away, and a reply still
        // on its way will not be shown.
        if self.sent.as_deref().is_some_and(|sent| !same_request(sent, &self.request_text)) {
            self.sent = None;
            self.response_text.clear();
            if self.awaiting.take().is_some() {
                self.running = false;
                self.status = "The request changed; the earlier reply will not be shown".into();
            }
        }
        // An error stays until the text it was found in has been put right.
        if self.request_error.is_some() && self.error_for != self.request_text {
            self.error_for = self.request_text.clone();
            self.request_error = check_request(&self.request_text).err();
        }
    }

    /// Why the request in JSON-In cannot run now, if it needs a product and none is selected.
    fn blocked(&self) -> Option<&'static str> {
        let method = crate::sdk::method_of(&self.request_text)?;
        if !self.catalog.takes_product(method) || self.selected.is_some() {
            return None;
        }
        Some(if self.products.is_empty() {
            "No products have been detected yet, and this method needs one."
        } else {
            "No matching products. Clear the search or pick another category to run this method. Methods that do not need a product can still run."
        })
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
        // Never against a product the search or category has taken out of the list.
        self.settle_selection();
        self.error_for = self.request_text.clone();
        let method = match check_request(&self.request_text) {
            Ok(method) => method,
            Err(error) => {
                self.request_error = Some(error);
                return;
            }
        };
        if let Some(reason) = self.blocked() {
            self.request_error = Some(reason.into());
            return;
        }
        self.request_error = None;
        if self.catalog.changes_system(method, &self.request_text) && !confirmed {
            self.confirm = Some(method);
            return;
        }
        let ticket = self.ticket();
        self.awaiting = Some(ticket);
        self.sent = Some(self.request_text.clone());
        self.failure = None;
        self.response_text.clear();
        self.running = true;
        self.pending += 1;
        let label = self.catalog.method_label(method);
        self.status = if method == 50902 {
            format!("Running {label}. This can take several minutes")
        } else {
            format!("Running {label}")
        };
        self.engine.send(Request::Invoke {
            tag: Tag::Console(ticket),
            label,
            json: self.request_text.clone(),
            urgent: true,
        });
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
        let mut scroll = self.scroll_to_method;
        egui::SidePanel::left("sidebar")
            .resizable(false)
            .exact_width(SIDEBAR_WIDTH)
            .frame(egui::Frame::new().fill(SIDEBAR).inner_margin(egui::Margin {
                left: 12,
                right: 12,
                top: 26,
                bottom: 14,
            }))
            .show(ctx, |ui| {
                ui.horizontal(|ui| {
                    ui.add_space(12.0);
                    ui.vertical(|ui| {
                        ui.add(egui::Image::new(egui::include_image!("../assets/logo.svg")).fit_to_exact_size(egui::vec2(152.0, 24.0)));
                        ui.add_space(10.0);
                        ui.label(bold("OESIS", 22.0).color(BLUE));
                        ui.label(RichText::new("Assessment Tool").color(MUTED).size(15.0));
                        ui.add_space(4.0);
                        ui.hyperlink_to(bold("SDK documentation", 13.5).color(BLUE), API_DOCS).on_hover_text("Open the OESIS SDK documentation");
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
                            let source = if self.catalog.from_docs {
                                "Methods from the online documentation"
                            } else {
                                "Methods from the built-in list"
                            };
                            ui.label(RichText::new(source).color(MUTED).size(11.5));
                        });
                    });
                });

                egui::ScrollArea::vertical().auto_shrink([false, false]).show(ui, |ui| {
                    ui.spacing_mut().item_spacing.y = 4.0;
                    // The scroll bar is drawn over the right edge; keep the rows clear of it.
                    ui.set_max_width(ui.available_width() - 14.0);
                    for (index, module) in self.catalog.modules.iter().enumerate() {
                        let open = self.module == index;
                        let title = format!("{}  ({})", module_title(&module.name), module.methods.len());
                        // A module whose library the SDK did not load is marked, not hidden.
                        let problem = module_problem(&self.modules, &module.name);
                        let mut item = nav_item(ui, module_icon(&module.name), &title, open, problem.is_some());
                        if let Some(problem) = &problem {
                            item = item.on_hover_text(problem);
                        }
                        if item.clicked() {
                            pick = Some(index);
                        }
                        // The chosen module lists every one of its methods underneath.
                        if open {
                            for entry in &module.methods {
                                let current = self.example.as_deref() == Some(entry.name.as_str());
                                let item = method_item(ui, &entry.name, current).on_hover_text(format!("{} (method {})", entry.name, entry.id));
                                if current && scroll {
                                    // Just far enough to bring the selected method into view.
                                    item.scroll_to_me(None);
                                    scroll = false;
                                }
                                if item.clicked() {
                                    pick_method = Some(entry.clone());
                                }
                            }
                            ui.add_space(4.0);
                        }
                    }
                });
            });
        self.scroll_to_method = false;
        // Opening a module shows its methods. The request in JSON-In is left alone until a
        // method is picked, so an edited request is not lost to a click on a module.
        if let Some(index) = pick {
            self.module = index;
        }
        if let Some(entry) = pick_method {
            self.load_example(&entry);
        }
    }

    fn home_view(&mut self, ctx: &egui::Context) {
        self.settle_selection();
        self.sync_console();
        self.sidebar(ctx);

        let width = ctx.screen_rect().width();
        let details = if self.show_details { self.selected } else { None };
        let beside = width >= DETAILS_BESIDE;
        if let (Some(signature), true) = (details, beside) {
            // Never so wide that the console beside it is squeezed.
            let most = (width - SIDEBAR_WIDTH - 820.0).max(320.0);
            egui::SidePanel::right("product")
                .default_width(430.0_f32.min(most))
                .width_range(300.0..=most)
                .show(ctx, |ui| self.product_details(ui, signature));
        }
        self.footer(ctx);

        egui::CentralPanel::default()
            .frame(egui::Frame::new().fill(egui::Color32::WHITE).inner_margin(egui::Margin {
                left: 22,
                right: 22,
                top: 14,
                bottom: 4,
            }))
            .show(ctx, |ui| {
                self.header(ui);
                ui.add_space(4.0);
                ui.separator();
                self.scan_status(ui);
                ui.add_space(8.0);
                self.product_row(ui);
                ui.add_space(10.0);
                match details {
                    // In a window too small for both, the details take the console's place.
                    Some(signature) if !beside => {
                        card().show(ui, |ui| self.product_details(ui, signature));
                    }
                    _ => self.console(ui),
                }
            });

        self.modules_window(ctx);
        self.files_window(ctx);
        self.confirm_dialog(ctx);
        self.restart_dialog(ctx);
    }

    /// The status line at the bottom. The message is cut short with "…" when the line is
    /// full; the notices on the right are always shown whole.
    fn footer(&mut self, ctx: &egui::Context) {
        egui::TopBottomPanel::bottom("footer")
            .frame(egui::Frame::new().fill(egui::Color32::WHITE).inner_margin(egui::Margin {
                left: 22,
                right: 22,
                top: 8,
                bottom: 10,
            }))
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
                    // The notices take this much room; when the line cannot hold them and a
                    // readable status as well, the notices go on a line of their own.
                    let limited = crate::LIMITED.load(std::sync::atomic::Ordering::Relaxed);
                    let notices = [(limited, 240.0), (self.sdk_debug(), 160.0), (self.capture.is_some(), 300.0)];
                    let needed: f32 = notices.iter().filter(|(shown, _)| *shown).map(|(_, width)| width).sum();
                    let two_lines = needed > 0.0 && ui.available_width() < needed + 340.0;
                    let busy = self.update.is_some() || self.running;
                    let status = |ui: &mut egui::Ui| {
                        if busy {
                            ui.spinner();
                        }
                        ui.add(egui::Label::new(RichText::new(&text).color(INK).size(13.5)).truncate()).on_hover_text(&text);
                    };
                    if two_lines {
                        ui.vertical(|ui| {
                            ui.horizontal(|ui| {
                                dot(ui, colour);
                                status(ui);
                            });
                            ui.horizontal(|ui| {
                                ui.with_layout(egui::Layout::right_to_left(egui::Align::Center), |ui| self.footer_notices(ui, false));
                            });
                        });
                    } else {
                        dot(ui, colour);
                        ui.with_layout(egui::Layout::right_to_left(egui::Align::Center), |ui| {
                            self.footer_notices(ui, true);
                            ui.with_layout(egui::Layout::left_to_right(egui::Align::Center), status);
                        });
                    }
                });
            });
    }

    /// The standing notices at the right of the status line, laid out from the right.
    /// `divide_last` draws a divider after the last one, towards the status text.
    fn footer_notices(&mut self, ui: &mut egui::Ui, divide_last: bool) {
        let mut first = true;
        let mut divide = |ui: &mut egui::Ui| {
            if !std::mem::take(&mut first) {
                ui.separator();
            }
        };
        // Shown for as long as requests are being written to a file.
        if let Some(path) = &self.capture {
            divide(ui);
            let name = path.file_name().map(|n| n.to_string_lossy().into_owned()).unwrap_or_default();
            let link = ui
                .link(RichText::new(format!("Logging to {name}")).color(BLUE).size(12.5))
                .on_hover_text(format!("{}\nClick to open the log folder.", path.display()));
            if link.clicked() {
                open_path(&log_folder());
            }
            dot(ui, RED);
        }
        if self.sdk_debug() {
            divide(ui);
            let link = ui
                .link(RichText::new("SDK debug logging on").color(AMBER).size(12.5))
                .on_hover_text("v4DebugInfo_*.log files are being written in the SDK folder. Click to open it.");
            if let (true, Some(folder)) = (link.clicked(), self.sdk_dir()) {
                open_path(&folder);
            }
        }
        if crate::LIMITED.load(std::sync::atomic::Ordering::Relaxed) {
            divide(ui);
            ui.label(RichText::new("Running without administrator rights").color(AMBER).size(12.5))
                .on_hover_text("Started with --no-elevate. Methods that need administrator rights will fail.");
        }
        if divide_last && !first {
            ui.separator();
        }
    }

    /// Title and the buttons beside it; the buttons move under the title in a narrow window.
    fn header(&mut self, ui: &mut egui::Ui) {
        if ui.available_width() < NARROW {
            ui.label(bold("Framework assessment", 24.0).color(INK));
            ui.label(RichText::new("Discover products and inspect endpoint capabilities").color(SLATE).size(14.0));
            ui.add_space(4.0);
            ui.horizontal_wrapped(|ui| {
                self.logs_button(ui);
                self.update_button(ui);
                self.rescan_button(ui);
                self.more_menu(ui);
            });
            return;
        }
        ui.horizontal(|ui| {
            ui.vertical(|ui| {
                ui.label(bold("Framework assessment", 27.0).color(INK));
                ui.label(RichText::new("Discover products and inspect endpoint capabilities").color(SLATE).size(15.0));
            });
            ui.with_layout(egui::Layout::right_to_left(egui::Align::Center), |ui| {
                self.more_menu(ui);
                ui.add_space(6.0);
                self.rescan_button(ui);
                ui.add_space(6.0);
                self.update_button(ui);
                ui.add_space(6.0);
                self.logs_button(ui);
            });
        });
    }

    fn logs_button(&mut self, ui: &mut egui::Ui) {
        if ui
            .add(secondary("Logs").min_size(egui::vec2(0.0, HEADER_BUTTON.y)))
            .on_hover_text(format!("Open the log folder\n{}", log_folder().display()))
            .clicked()
        {
            let folder = log_folder();
            let _ = std::fs::create_dir_all(&folder);
            open_path(&folder);
        }
    }

    fn update_button(&mut self, ui: &mut egui::Ui) {
        if self.update.is_some() {
            ui.add_enabled(false, secondary("Updating…").min_size(HEADER_BUTTON));
        } else if ui
            .add(secondary("⬇  Update SDK").min_size(HEADER_BUTTON))
            .on_hover_text("Download the latest SDK and Analog catalogue data")
            .clicked()
        {
            self.start_update();
        }
    }

    /// Rescan waits until the scan under way has finished, versions included.
    fn rescan_button(&mut self, ui: &mut egui::Ui) {
        let free = self.ready() && !self.scan_busy();
        let button = primary_button(ui, "⟳  Rescan", free, HEADER_BUTTON);
        let button = if self.scan_busy() { button.on_hover_text("A scan is under way") } else { button };
        if button.clicked() && free {
            self.scan();
        }
    }

    fn more_menu(&mut self, ui: &mut egui::Ui) {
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
            if ui.button("Files needed").on_hover_text("The SDK files each function needs, and their size").clicked() {
                self.open_files();
                ui.close_menu();
            }
            if ui.button("SDK modules").on_hover_text("The modules the SDK loaded, and those it could not").clicked() {
                self.show_modules = true;
                ui.close_menu();
            }
            ui.separator();
            let mut logging = self.capture.is_some();
            if ui
                .checkbox(&mut logging, "Log requests to a file")
                .on_hover_text("Write every request and its result to a log file")
                .changed()
            {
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
    }

    /// Where the scan stands: starting, detecting, reading versions, or how it ended.
    fn scan_status(&mut self, ui: &mut egui::Ui) {
        let state = self.scan_state();
        let (colour, text, note) = match &state {
            ScanState::Initializing => (AMBER, "Initializing SDK", String::new()),
            ScanState::Detecting => (AMBER, "Detecting products", String::new()),
            ScanState::ReadingVersions { done, total } => (AMBER, "Reading product versions", format!("{done} of {total}")),
            ScanState::Complete => (GREEN, "Scan complete", String::new()),
            ScanState::CompleteWithErrors(1) => (AMBER, "Scan completed with errors", "1 product version could not be read".to_string()),
            ScanState::CompleteWithErrors(count) => (AMBER, "Scan completed with errors", format!("{count} product versions could not be read")),
            ScanState::Failed(error) => (RED, "Scan failed", error.clone()),
            ScanState::NotScanned => (MUTED, "Not scanned", String::new()),
        };
        let busy = matches!(state, ScanState::Initializing | ScanState::Detecting | ScanState::ReadingVersions { .. });
        ui.horizontal_wrapped(|ui| {
            dot(ui, colour);
            ui.label(bold(text, 16.0).color(INK));
            if !note.is_empty() {
                ui.label(RichText::new(note).color(SLATE).size(13.5));
            }
            if busy {
                ui.spinner();
            }
            if !self.scan_time.is_empty() {
                ui.separator();
                // While a scan runs, the time shown is still that of the scan before it.
                let time = if busy { format!("last scan {}", self.scan_time) } else { self.scan_time.clone() };
                ui.label(RichText::new(time).color(INK).size(14.0));
            }
            if busy && self.from_cache {
                ui.label(RichText::new("showing saved results").color(MUTED).size(12.5));
            }
        });
    }

    /// Product, category and search.
    fn product_row(&mut self, ui: &mut egui::Ui) {
        let shown = self.shown_products();
        let before = self.selected;
        card().show(ui, |ui| {
            let narrow = ui.available_width() < NARROW - 40.0;
            // In a narrow window the two lists share the row and the search goes underneath.
            let (product_width, category_width) = if narrow {
                let each = ((ui.available_width() - 110.0) / 2.0).max(150.0);
                (each.min(300.0), each.min(230.0))
            } else {
                (300.0, 230.0)
            };
            ui.horizontal(|ui| {
                ui.label(bold("Product", 16.0).color(INK));
                ui.add_space(14.0);
                // The box holds one product at a time; say how many more the list has.
                let current = match self.selected_product() {
                    _ if shown.is_empty() && !self.products.is_empty() => "No matching products".to_string(),
                    Some(p) if shown.len() > 1 => {
                        let place = shown.iter().position(|&i| self.products[i].signature == p.signature).map_or(1, |n| n + 1);
                        format!("{} ({})   {place} of {}", p.name, p.signature, shown.len())
                    }
                    Some(p) => format!("{} ({})", p.name, p.signature),
                    None => "No product".to_string(),
                };
                let colour = if shown.is_empty() { MUTED } else { INK };
                // The list remembers the height it last opened at and does not grow past it, so a
                // list once opened on two products stayed two rows tall. A list of another
                // length is given a fresh start, and opens as tall as it needs (up to its limit).
                let product_list = ("product", shown.len());
                egui::ComboBox::from_id_salt(product_list)
                    .selected_text(RichText::new(current.clone()).size(14.5).color(colour))
                    .width(product_width)
                    .height(420.0)
                    .truncate()
                    .show_ui(ui, |ui| {
                        for &index in &shown {
                            let product = &self.products[index];
                            let text = match &product.version {
                                Some(version) => format!("{} ({})   {version}", product.name, product.signature),
                                None => format!("{} ({})", product.name, product.signature),
                            };
                            ui.selectable_value(&mut self.selected, Some(product.signature), text);
                        }
                        if shown.is_empty() {
                            ui.label(RichText::new("No matching products").color(MUTED));
                        }
                    })
                    .response
                    .widget_info(|| egui::WidgetInfo::labeled(egui::WidgetType::ComboBox, true, format!("Product: {current}")));
                ui.add_space(8.0);
                let current = if self.category_filter == 0 {
                    "All products".to_string()
                } else {
                    self.catalog.category_name(self.category_filter)
                };
                egui::ComboBox::from_id_salt(("category", self.products.len()))
                    .selected_text(RichText::new(current.clone()).size(14.5))
                    .width(category_width)
                    .height(420.0)
                    .truncate()
                    .show_ui(ui, |ui| {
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
                    })
                    .response
                    .widget_info(|| egui::WidgetInfo::labeled(egui::WidgetType::ComboBox, true, format!("Category: {current}")));
                if !narrow {
                    ui.add_space(8.0);
                    search_box(ui, &mut self.search);
                }
            });
            if narrow {
                ui.add_space(6.0);
                search_box(ui, &mut self.search);
            }
        });
        if self.selected != before {
            self.selection_changed();
        }
        // A search or category that hides the chosen product moves to the first match, and
        // one that hides every product leaves none selected.
        self.settle_selection();
    }

    /// The API console: the request, the button that runs it, and the reply.
    /// What the method in JSON-In needs from the SDK folder that is not there.
    fn missing_file(&self) -> Option<String> {
        let method = crate::sdk::method_of(&self.request_text)?;
        let Setup::Ready(location) = &self.setup else { return None };
        let module = self.catalog.modules.iter().find(|m| m.methods.iter().any(|e| e.id == method));
        let library = module.and_then(|m| module_library(&m.name)).filter(|_| cfg!(windows)).map(|library| format!("{library}.dll"));
        let name = self.catalog.method(method).map_or_else(|| method.to_string(), |m| m.friendly_name.clone());
        let needed = library.into_iter().chain(crate::sdk::required_data(method).map(str::to_string));
        missing_file(&location.sdk_dir, &name, needed)
    }

    /// Why the request in JSON-In will not work with the product it names, when the method is
    /// for another kind of product, and the category to look in instead.
    fn category_warning(&self) -> Option<(String, i64)> {
        let method = crate::sdk::method_of(&self.request_text)?;
        if !self.catalog.takes_product(method) {
            return None;
        }
        let product = match crate::sdk::signature_of(&self.request_text) {
            // A signature typed by hand for a product that was not found is not judged.
            Some(signature) => Some(self.products.iter().find(|p| p.signature == signature)?),
            None => None,
        };
        let name = self.catalog.method(method).map_or_else(|| method.to_string(), |m| m.friendly_name.clone());
        category_warning(&name, &self.catalog.categories_for(method), product)
    }

    fn console(&mut self, ui: &mut egui::Ui) {
        let mut example: Option<ModuleMethod> = None;
        let mut run = false;
        let blocked = self.blocked();
        card().show(ui, |ui| {
            let narrow = ui.available_width() < NARROW - 40.0;
            ui.horizontal(|ui| {
                ui.label(bold("API Console", if narrow { 20.0 } else { 24.0 }).color(INK));
                ui.separator();
                let title = if self.example.is_some() { "ℹ  Example inputs for:" } else { "ℹ  Example inputs" };
                let mut about = String::new();
                if let Some(method) = crate::sdk::method_of(&self.request_text).and_then(|id| self.catalog.method(id)) {
                    about = format!("{} (method {})\n", method.friendly_name, method.id);
                    if !method.brief.is_empty() {
                        about += &format!("{}\n", method.brief);
                    }
                    about.push('\n');
                }
                about += "Click to pick a method. JSON-In is filled with an example input for it.";
                let chip = egui::Button::new(bold(title, 14.0).color(BLUE)).fill(CHIP).stroke(egui::Stroke::NONE).corner_radius(6.0);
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
                })
                .response
                .on_hover_text(about);
                ui.with_layout(egui::Layout::right_to_left(egui::Align::Center), |ui| {
                    let can_run = self.ready() && !self.running && blocked.is_none();
                    let button = primary_button(ui, "▶  Run request", can_run, egui::vec2(0.0, 38.0));
                    let button = match blocked {
                        Some(reason) => button.on_hover_text(reason),
                        None => button,
                    };
                    run = button.clicked() && can_run;
                    // The SDK documentation page of the method in JSON-In.
                    let method = crate::sdk::method_of(&self.request_text).and_then(|id| self.catalog.method(id));
                    let link = match method {
                        Some(m) => method_page(m.id, &m.friendly_name),
                        None => API_DOCS.to_string(),
                    };
                    ui.add_space(6.0);
                    ui.hyperlink_to(bold("Documentation", 14.0).color(BLUE), link)
                        .on_hover_text("Open this method in the SDK documentation");
                    ui.add_space(6.0);
                    // The method's name takes what room is left, cut short with "…" if need be.
                    ui.with_layout(egui::Layout::left_to_right(egui::Align::Center), |ui| {
                        if let Some(name) = &self.example {
                            ui.add(egui::Label::new(RichText::new(name).color(SLATE).size(13.5)).truncate()).on_hover_text(name);
                        }
                    });
                });
            });
            // Messages have a line of their own under the toolbar, where they wrap and cover
            // nothing.
            if let Some(error) = &self.request_error {
                ui.add_space(6.0);
                message_box(ui, error, RED, egui::Color32::from_rgb(0xfe, 0xf2, 0xf2));
            } else if let Some(reason) = blocked {
                ui.add_space(6.0);
                message_box(ui, reason, INK, egui::Color32::from_rgb(0xff, 0xfb, 0xeb));
            } else if let Some(failure) = self.failure.as_ref().filter(|_| self.sent.as_ref() == Some(&self.request_text)) {
                ui.add_space(6.0);
                message_box(ui, failure, INK, egui::Color32::from_rgb(0xff, 0xfb, 0xeb));
            }
            if let Some(missing) = self.missing_file() {
                ui.add_space(6.0);
                message_box(ui, &format!("⚠  {missing}"), INK, egui::Color32::from_rgb(0xff, 0xfb, 0xeb));
            }
            // Shown as well as the failure it explains.
            if let Some((warning, category)) = self.category_warning() {
                ui.add_space(6.0);
                let found = self.products.iter().filter(|p| p.categories.contains(&category)).count();
                let title = self.catalog.category_name(category);
                let warning = if found == 0 { format!("{warning} None was found on this computer.") } else { warning };
                message_box(ui, &format!("⚠  {warning}"), INK, egui::Color32::from_rgb(0xff, 0xfb, 0xeb));
                if found > 0 && self.category_filter != category {
                    ui.add_space(4.0);
                    if ui.add(secondary(&format!("Show {title} products ({found})"))).clicked() {
                        self.search.clear();
                        self.category_filter = category;
                    }
                }
            }
            if let (Some(method), true) = (crate::sdk::method_of(&self.request_text), self.ready()) {
                ui.add_space(4.0);
                let text = format!("Files needed: {}", crate::footprint::summary(&crate::footprint::needed(method), &self.sizes));
                if ui
                    .link(RichText::new(text).color(BLUE).size(12.5))
                    .on_hover_text("List the files and sizes for every function")
                    .clicked()
                {
                    self.open_files();
                }
            }
            ui.add_space(8.0);

            let mut format = false;
            let mut clear = false;
            let mut copy_request = false;
            let mut copied: Option<&str> = None;
            ui.columns(2, |columns| {
                panel(
                    &mut columns[0],
                    "JSON-In",
                    |ui| {
                        copy_request = copy_button(ui, "copy_in", "Copy", true);
                        format = ui.add(secondary("<>  Format")).clicked();
                    },
                    |ui| json_editor(ui, "json_in", &mut self.request_text),
                );
                panel(
                    &mut columns[1],
                    "JSON-Out",
                    |ui| {
                        clear = ui.add(secondary("Clear")).clicked();
                        // What is copied is what is shown.
                        if copy_button(ui, "copy_out", "Copy", true) {
                            ui.ctx().copy_text(self.response_text.clone());
                            copied = Some("JSON-Out");
                        }
                    },
                    |ui| {
                        let mut shown = self.response_text.as_str();
                        json_editor(ui, "json_out", &mut shown);
                    },
                );
            });
            if copy_request {
                ui.ctx().copy_text(self.request_text.clone());
                copied = Some("JSON-In");
            }
            if let Some(what) = copied {
                self.status = format!("{what} copied to the clipboard");
            }
            if format {
                // Text that is not valid JSON is left exactly as typed.
                self.error_for = self.request_text.clone();
                match serde_json::from_str::<Value>(self.request_text.trim()) {
                    Ok(value) => {
                        self.request_text = serde_json::to_string_pretty(&value).unwrap_or_default();
                        self.request_error = None;
                    }
                    Err(error) => self.request_error = Some(json_error(&error)),
                }
            }
            if clear {
                self.response_text.clear();
                if self.awaiting.is_none() {
                    self.sent = None;
                }
            }
        });
        if let Some(entry) = example {
            self.load_example(&entry);
        }
        if run {
            self.run_request(false);
        }
    }

    fn open_files(&mut self) {
        self.sizes = self.sdk_dir().map(|folder| crate::footprint::sizes(&folder)).unwrap_or_default();
        self.show_files = true;
    }

    /// Lists the SDK files each function needs, with their sizes in the SDK folder.
    fn files_window(&mut self, ctx: &egui::Context) {
        use crate::footprint::{needed, size, summary, union, Needed};
        if !self.show_files {
            return;
        }
        let sizes = &self.sizes;
        let table = |ui: &mut egui::Ui, id: &str, files: &[Needed]| {
            egui::Grid::new(id).num_columns(3).spacing([18.0, 4.0]).striped(true).show(ui, |ui| {
                for file in files {
                    ui.label(RichText::new(&file.file).monospace().size(12.5));
                    match sizes.get(&file.file) {
                        Some(bytes) => ui.label(size(*bytes)),
                        None => ui.label(RichText::new("not downloaded").color(MUTED)),
                    };
                    ui.label(RichText::new(file.purpose).color(SLATE));
                    ui.end_row();
                }
            });
        };
        let mut open = true;
        let most = (ctx.screen_rect().size() - egui::vec2(60.0, 80.0)).max(egui::vec2(360.0, 260.0));
        egui::Window::new("Files needed")
            .open(&mut open)
            .collapsible(false)
            .default_width(680.0_f32.min(most.x))
            .max_size(most)
            .anchor(egui::Align2::CENTER_CENTER, [0.0, 0.0])
            .show(ctx, |ui| {
                ui.spacing_mut().interact_size.y = 18.0;
                ui.label(
                    RichText::new("What to ship with an integration. Every total includes the SDK core files, so totals of several functions do not add up. Sizes are those in your SDK folder.")
                        .color(SLATE),
                );
                ui.separator();
                egui::ScrollArea::vertical().max_height(most.y - 130.0).auto_shrink([false, true]).show(ui, |ui| {
                    if let Some(method) = crate::sdk::method_of(&self.request_text) {
                        let files = needed(method);
                        ui.label(bold(&format!("{}: {}", self.catalog.method_label(method), summary(&files, sizes)), 15.0).color(INK));
                        ui.add_space(4.0);
                        table(ui, "files_selected", &files);
                        ui.add_space(10.0);
                        ui.separator();
                    }
                    for module in &self.catalog.modules {
                        let all = union(module.methods.iter().map(|m| m.id));
                        let title = format!("{}: {}", module_title(&module.name), summary(&all, sizes));
                        egui::CollapsingHeader::new(bold(&title, 14.0).color(INK)).id_salt(("files", &module.name)).show(ui, |ui| {
                            table(ui, &format!("files_{}", module.name), &all);
                            ui.add_space(8.0);
                            egui::Grid::new(format!("functions_{}", module.name)).num_columns(3).spacing([18.0, 4.0]).striped(true).show(ui, |ui| {
                                for method in &module.methods {
                                    let files = needed(method.id);
                                    let extra: Vec<&str> = files.iter().filter(|f| !f.purpose.starts_with("SDK core")).map(|f| f.file.as_str()).collect();
                                    ui.label(&method.name);
                                    ui.label(summary(&files, sizes));
                                    ui.label(
                                        RichText::new(if extra.is_empty() { "core only".to_string() } else { format!("core + {}", extra.join(", ")) })
                                            .color(SLATE)
                                            .size(12.0),
                                    );
                                    ui.end_row();
                                }
                            });
                        });
                    }
                });
            });
        self.show_files = open;
    }

    /// Lists the SDK's modules as setup reported them: which loaded, which did not, and what
    /// the SDK documentation says the code of each failure means.
    fn modules_window(&mut self, ctx: &egui::Context) {
        if !self.show_modules {
            return;
        }
        let mut open = true;
        let most = (ctx.screen_rect().size() - egui::vec2(60.0, 80.0)).max(egui::vec2(360.0, 260.0));
        egui::Window::new("SDK modules")
            .open(&mut open)
            .collapsible(false)
            .default_width(620.0_f32.min(most.x))
            .max_size(most)
            .anchor(egui::Align2::CENTER_CENTER, [0.0, 0.0])
            .show(ctx, |ui| {
                let missing = self.modules.iter().filter(|m| !m.loaded()).count();
                let summary = crate::sdk::setup_summary(&self.modules);
                ui.horizontal_wrapped(|ui| {
                    dot(ui, if missing == 0 { GREEN } else { AMBER });
                    ui.label(bold(if missing == 0 { "Setup complete" } else { "Setup partly complete" }, 15.0).color(INK));
                    ui.label(RichText::new(summary).color(SLATE));
                });
                if let Some(folder) = self.sdk_dir() {
                    ui.label(RichText::new(format!("SDK folder: {}", folder.display())).color(MUTED).size(12.5));
                }
                if missing > 0 {
                    ui.add_space(4.0);
                    ui.label(RichText::new("The SDK started and the loaded modules work. Methods of a module that is not available fail when they are run.").color(SLATE));
                }
                ui.separator();
                egui::ScrollArea::vertical().max_height(most.y - 150.0).show(ui, |ui| {
                    egui::Grid::new("sdk_modules").num_columns(3).spacing([16.0, 6.0]).striped(true).show(ui, |ui| {
                        for module in &self.modules {
                            ui.label(RichText::new(&module.name).monospace());
                            ui.label(module.version.as_deref().unwrap_or(""));
                            if module.loaded() {
                                ui.label(RichText::new("Loaded").color(GREEN));
                            } else {
                                ui.vertical(|ui| {
                                    ui.set_max_width(330.0);
                                    ui.label(RichText::new("Not available").color(AMBER));
                                    ui.add(egui::Label::new(RichText::new(crate::codes::describe(module.code)).color(SLATE).size(12.5)).wrap());
                                });
                            }
                            ui.end_row();
                        }
                    });
                    if self.modules.is_empty() {
                        ui.label(RichText::new("The SDK has not reported its modules yet.").color(MUTED));
                    }
                });
            });
        self.show_modules = open;
    }

    /// Asks before running a method that changes the endpoint.
    fn confirm_dialog(&mut self, ctx: &egui::Context) {
        let Some(method) = self.confirm else { return };
        let mut run = false;
        let mut cancel = false;
        egui::Window::new("Run this request?")
            .collapsible(false)
            .resizable(false)
            .anchor(egui::Align2::CENTER_CENTER, [0.0, 0.0])
            .show(ctx, |ui| {
                let effect = if method == ACTIVE_SCAN {
                    "sends packets to its target to look for devices"
                } else {
                    "changes the endpoint"
                };
                ui.label(format!("{} {effect}.", self.catalog.method_label(method)));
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
                if ui
                    .add(egui::Label::new(bold("⏴ Home", 14.0).color(BLUE)).sense(egui::Sense::click()))
                    .on_hover_cursor(egui::CursorIcon::PointingHand)
                    .clicked()
                {
                    self.view = View::Home;
                }
                ui.separator();
                for (view, text) in [
                    (View::Device, "Device profile"),
                    (View::License, "License"),
                    (View::Log, "Call log"),
                    (View::Developer, "Method reference"),
                ] {
                    let colour = if self.view == view { INK } else { BLUE };
                    if ui
                        .add(egui::Label::new(RichText::new(text).color(colour)).sense(egui::Sense::click()))
                        .on_hover_cursor(egui::CursorIcon::PointingHand)
                        .clicked()
                    {
                        self.view = view;
                    }
                    ui.add_space(8.0);
                }
            });
        });
    }

    /// What is known about one product. Drawn beside the console in a wide window and in
    /// the console's place in a smaller one.
    fn product_details(&mut self, ui: &mut egui::Ui, signature: i64) {
        let Some(product) = self.products.iter().find(|p| p.signature == signature).cloned() else {
            return;
        };
        let mut refresh = false;
        let mut open_developer = false;
        let mut close = false;

        ui.add_space(6.0);
        ui.horizontal(|ui| {
            ui.with_layout(egui::Layout::right_to_left(egui::Align::Center), |ui| {
                close = ui.button("Close").on_hover_text("Back to the API console").clicked();
                ui.with_layout(egui::Layout::left_to_right(egui::Align::Center), |ui| {
                    ui.add(egui::Label::new(RichText::new(&product.name).heading()).truncate()).on_hover_text(&product.name);
                });
            });
        });
        egui::Grid::new("product_facts").num_columns(2).spacing([12.0, 4.0]).show(ui, |ui| {
            let mut fact = |name: &str, value: String| {
                ui.label(RichText::new(name).weak());
                ui.add(egui::Label::new(value).wrap());
                ui.end_row();
            };
            fact("Vendor", product.vendor.clone());
            fact("Version", product.version.clone().unwrap_or_else(|| "…".into()));
            fact("Signature", format!("{} ({})", product.signature, product.sig_name));
            let names: Vec<String> = product.categories.iter().map(|&c| self.catalog.category_name(c)).collect();
            fact("Categories", names.join(", "));
        });
        ui.add_space(4.0);
        ui.horizontal_wrapped(|ui| {
            refresh = ui.button("Refresh").clicked();
            open_developer = ui.button("Run a method on this product…").clicked();
        });
        ui.separator();

        egui::ScrollArea::vertical().id_salt("product_details").auto_shrink([false, false]).show(ui, |ui| {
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
        self.developer.ticket = None;
        self.developer.answered = None;
        self.developer.running = false;
    }

    /// The method, product and parameters the Method reference page would send now.
    fn reference_request(&self) -> (i64, Option<i64>, String) {
        let method = self.developer.method;
        let core = self.catalog.method(method).is_some_and(|m| m.group == Group::Core);
        let params = match serde_json::from_str::<Value>(self.developer.params.trim()) {
            Ok(value) => value.to_string(),
            Err(_) => self.developer.params.trim().to_string(),
        };
        (method, if core { None } else { self.developer.signature }, params)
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
                        .filter(|m| m.group == group && !m.deprecated)
                        .filter(|m| needle.is_empty() || m.friendly_name.to_lowercase().contains(&needle) || m.name.to_lowercase().contains(&needle) || m.id.to_string().contains(&needle))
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
        // A reply is shown only with the method, product and parameters it was sent for.
        if self.developer.answered.as_ref().is_some_and(|answered| *answered != self.reference_request()) {
            self.developer.answered = None;
            self.developer.last = None;
            self.developer.ticket = None;
            self.developer.running = false;
        }

        let Some(method) = self.catalog.method(self.developer.method).cloned() else { return };
        let changes_system = self.catalog.changes_system(method.id, &self.developer.params);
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
                                add_param(&mut self.developer.params, param);
                            }
                            ui.label(RichText::new(&param.name).monospace().strong());
                            ui.label(RichText::new(&param.kind).weak());
                            ui.label(plain_text(&param.desc));
                        });
                    }
                }

                ui.add_space(6.0);
                ui.strong("Parameters (JSON object)");
                ui.add(egui::TextEdit::multiline(&mut self.developer.params).code_editor().desired_rows(4).desired_width(f32::INFINITY));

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
                        if let (false, Some(name)) = (record.call.ok(), crate::codes::name(record.call.code as i64)) {
                            ui.label(RichText::new(name).weak());
                        }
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
                Ok(params) if crate::sdk::reserved_in(&params).is_some() => {
                    let field = crate::sdk::reserved_in(&params).unwrap_or_default();
                    self.developer.error = Some(format!("The parameters cannot set \"{field}\". Choose the method on the left and the product above."));
                }
                Ok(params) if params.is_object() => {
                    self.developer.error = None;
                    self.developer.running = true;
                    self.developer.confirmed = false;
                    self.developer.last = None;
                    let (_, signature, _) = self.reference_request();
                    self.developer.answered = Some(self.reference_request());
                    let ticket = self.ticket();
                    self.developer.ticket = Some(ticket);
                    self.invoke(Tag::Reference(ticket), method.id, signature, &params, true);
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
                            // Read from the request that was sent, whatever page sent it.
                            let signature = crate::sdk::signature_of(&record.call.request);
                            ui.label(signature.map_or(String::new(), |s| s.to_string()));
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
    /// Runs however the window is closed, Quit in the macOS menu included.
    fn on_exit(&mut self, _gl: Option<&eframe::glow::Context>) {
        self.engine.stop(std::time::Duration::from_secs(2));
        // The clean-up the SDK libraries do as a program ends crashes on macOS. Nothing is left
        // to save by now, so end without it.
        #[cfg(unix)]
        {
            extern "C" {
                fn _exit(code: i32) -> !;
            }
            unsafe { _exit(0) }
        }
    }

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
    // Each face is a file and its place in that file: one file can hold a whole family.
    type Face = (&'static str, u32);
    let pairs: &[(Face, Face)] = if cfg!(windows) {
        &[
            (("C:/Windows/Fonts/segoeui.ttf", 0), ("C:/Windows/Fonts/seguisb.ttf", 0)),
            (("C:/Windows/Fonts/arial.ttf", 0), ("C:/Windows/Fonts/arialbd.ttf", 0)),
        ]
    } else if cfg!(target_os = "macos") {
        // The system's San Francisco holds its weights in a form the window library cannot use.
        &[
            (("/System/Library/Fonts/HelveticaNeue.ttc", 0), ("/System/Library/Fonts/HelveticaNeue.ttc", 1)),
            (("/System/Library/Fonts/Supplemental/Arial.ttf", 0), ("/System/Library/Fonts/Supplemental/Arial Bold.ttf", 0)),
        ]
    } else {
        &[
            (("/usr/share/fonts/truetype/dejavu/DejaVuSans.ttf", 0), ("/usr/share/fonts/truetype/dejavu/DejaVuSans-Bold.ttf", 0)),
            (
                ("/usr/share/fonts/truetype/liberation/LiberationSans-Regular.ttf", 0),
                ("/usr/share/fonts/truetype/liberation/LiberationSans-Bold.ttf", 0),
            ),
            (("/usr/share/fonts/dejavu/DejaVuSans.ttf", 0), ("/usr/share/fonts/dejavu/DejaVuSans-Bold.ttf", 0)),
        ]
    };
    let face = |(path, index): Face| {
        std::fs::read(path).map(|font| egui::FontData {
            index,
            ..egui::FontData::from_owned(font)
        })
    };
    let mut fonts = egui::FontDefinitions::default();
    let fallback = fonts.families.get(&egui::FontFamily::Proportional).cloned().unwrap_or_default();
    let mut bold_family = fallback.clone();
    for &(regular, heavy) in pairs {
        if let (Ok(regular), Ok(heavy)) = (face(regular), face(heavy)) {
            fonts.font_data.insert("ui".into(), regular.into());
            fonts.font_data.insert("ui-bold".into(), heavy.into());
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
        use egui::{
            FontFamily::{Monospace, Proportional},
            FontId, TextStyle,
        };
        style.text_styles.insert(TextStyle::Body, FontId::new(14.0, Proportional));
        style.text_styles.insert(TextStyle::Button, FontId::new(14.0, Proportional));
        style.text_styles.insert(TextStyle::Small, FontId::new(12.0, Proportional));
        style.text_styles.insert(TextStyle::Heading, FontId::new(22.0, Proportional));
        style.text_styles.insert(TextStyle::Monospace, FontId::new(13.5, Monospace));
    });
}

/// A white box with a thin border and rounded corners.
fn card() -> egui::Frame {
    egui::Frame::new()
        .fill(egui::Color32::WHITE)
        .stroke(egui::Stroke::new(1.0_f32, BORDER))
        .corner_radius(8.0)
        .inner_margin(egui::Margin::symmetric(16, 12))
}

fn primary_button(ui: &mut egui::Ui, text: &str, enabled: bool, least: egui::Vec2) -> egui::Response {
    let fill = if enabled { PRIMARY } else { egui::Color32::from_rgb(0x9d, 0xbd, 0xf7) };
    let button = egui::Button::new(bold(text, 15.0).color(egui::Color32::WHITE))
        .fill(fill)
        .stroke(egui::Stroke::NONE)
        .corner_radius(7.0)
        .min_size(least);
    let response = ui.add(button);
    // It only looks greyed out; this says so to screen readers and test tools.
    response.widget_info(|| egui::WidgetInfo::labeled(egui::WidgetType::Button, enabled, text));
    if enabled {
        response.on_hover_cursor(egui::CursorIcon::PointingHand)
    } else {
        response.on_hover_cursor(egui::CursorIcon::NotAllowed)
    }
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
        (true, true) => egui::Button::new(bold("✔  Copied", 13.5).color(GREEN))
            .fill(egui::Color32::WHITE)
            .stroke(egui::Stroke::new(1.0_f32, GREEN))
            .corner_radius(6.0),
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
    egui::Button::new(bold(text, 13.5).color(INK))
        .fill(egui::Color32::WHITE)
        .stroke(egui::Stroke::new(1.0_f32, BORDER))
        .corner_radius(6.0)
}

fn dot(ui: &mut egui::Ui, colour: egui::Color32) {
    let (rect, _) = ui.allocate_exact_size(egui::vec2(14.0, 14.0), egui::Sense::hover());
    ui.painter().circle_filled(rect.center(), 6.0, colour);
}

/// One entry of the left-hand navigation.
fn nav_item(ui: &mut egui::Ui, icon: &str, title: &str, selected: bool, warning: bool) -> egui::Response {
    let (rect, response) = ui.allocate_exact_size(egui::vec2(ui.available_width(), 40.0), egui::Sense::click());
    let painter = ui.painter();
    if selected {
        painter.rect_filled(rect, 7.0, CHIP);
    } else if response.hovered() {
        painter.rect_filled(rect, 7.0, egui::Color32::from_rgb(0xec, 0xf1, 0xf9));
    }
    let colour = if selected { BLUE } else { SLATE };
    painter.text(rect.left_center() + egui::vec2(26.0, 0.0), egui::Align2::CENTER_CENTER, icon, egui::FontId::proportional(17.0), colour);
    const INDENT: f32 = 52.0;
    let family = if selected { egui::FontFamily::Name("bold".into()) } else { egui::FontFamily::Proportional };
    let ink = if warning { SLATE } else { INK };
    // The fonts differ in width from system to system: a title too long for its row is drawn smaller.
    let room = rect.width() - INDENT - if warning { 26.0 } else { 8.0 };
    let mut size = 15.0;
    let mut galley = painter.layout_no_wrap(title.to_string(), egui::FontId::new(size, family.clone()), ink);
    while galley.size().x > room && size > 10.0 {
        size -= 0.5;
        galley = painter.layout_no_wrap(title.to_string(), egui::FontId::new(size, family.clone()), ink);
    }
    painter.galley(egui::pos2(rect.left() + INDENT, rect.center().y - galley.size().y / 2.0), galley, ink);
    if warning {
        painter.text(rect.right_center() - egui::vec2(14.0, 0.0), egui::Align2::CENTER_CENTER, "⚠", egui::FontId::proportional(14.0), AMBER);
    }
    // Drawn by hand, so its name has to be given to screen readers and test tools.
    response.widget_info(|| egui::WidgetInfo::selected(egui::WidgetType::SelectableLabel, true, selected, title));
    response.on_hover_cursor(egui::CursorIcon::PointingHand)
}

/// One method under the open module on the left. A name too long for one line wraps onto a
/// second, so it is always shown whole. The selected method is blue and bold with a bar at
/// its left, which sets it apart from the selected module's filled row.
fn method_item(ui: &mut egui::Ui, name: &str, selected: bool) -> egui::Response {
    const INDENT: f32 = 36.0;
    let font = if selected {
        egui::FontId::new(13.0, egui::FontFamily::Name("bold".into()))
    } else {
        egui::FontId::proportional(13.0)
    };
    let colour = if selected { BLUE } else { SLATE };
    let width = ui.available_width();
    let galley = ui.painter().layout(name.to_string(), font, colour, (width - INDENT - 6.0).max(60.0));
    let height = (galley.size().y + 10.0).max(26.0);
    let (rect, response) = ui.allocate_exact_size(egui::vec2(width, height), egui::Sense::click());
    let painter = ui.painter().with_clip_rect(rect);
    if selected {
        painter.rect_filled(rect, 6.0, egui::Color32::from_rgb(0xec, 0xf1, 0xf9));
        let bar = egui::Rect::from_min_max(rect.left_top() + egui::vec2(22.0, 5.0), rect.left_bottom() + egui::vec2(25.0, -5.0));
        painter.rect_filled(bar, 1.5, BLUE);
    } else if response.hovered() {
        painter.rect_filled(rect, 6.0, egui::Color32::from_rgb(0xf1, 0xf4, 0xf9));
    }
    painter.galley(egui::pos2(rect.left() + INDENT, rect.center().y - galley.size().y / 2.0), galley, colour);
    // Drawn by hand, so its name has to be given to screen readers and test tools.
    response.widget_info(|| egui::WidgetInfo::selected(egui::WidgetType::SelectableLabel, true, selected, name));
    response.on_hover_cursor(egui::CursorIcon::PointingHand)
}

/// The least size of Update SDK and Rescan, wide enough for either on every system, so that the
/// two are the same.
const HEADER_BUTTON: egui::Vec2 = egui::vec2(142.0, 38.0);

/// The search field of the product row, as tall as the lists beside it.
fn search_box(ui: &mut egui::Ui, text: &mut String) {
    egui::Frame::new()
        .stroke(egui::Stroke::new(1.0_f32, BORDER))
        .corner_radius(6.0)
        .inner_margin(egui::Margin::symmetric(10, 0))
        .show(ui, |ui| {
            // The outline adds a point above and below.
            ui.spacing_mut().interact_size.y -= 2.0;
            ui.horizontal(|ui| {
                ui.label(RichText::new("🔍").color(SLATE));
                ui.add(egui::TextEdit::singleline(text).hint_text("Search products").frame(false).desired_width(f32::INFINITY));
            });
        });
}

/// A message on a line of its own, as wide as the space it is in, wrapping as needed.
fn message_box(ui: &mut egui::Ui, text: &str, colour: egui::Color32, fill: egui::Color32) {
    egui::Frame::new()
        .fill(fill)
        .stroke(egui::Stroke::new(1.0_f32, BORDER))
        .corner_radius(6.0)
        .inner_margin(egui::Margin::symmetric(12, 8))
        .show(ui, |ui| {
            ui.set_width(ui.available_width());
            ui.add(egui::Label::new(RichText::new(text).color(colour).size(13.5)).wrap());
        });
}

/// Whether a library serves only modules this tool leaves off its list.
fn not_offered(library: &str) -> bool {
    let library = library.to_ascii_lowercase();
    ["libwainfection", "libwadriver", "libwadlp"].iter().any(|name| library.starts_with(name))
}

/// The SDK library a module on the left is served by, where it is one that can be missing.
/// (The SDK package keeps each in a folder of its own: diagnostics, advancedbrowser, netscan.)
fn module_library(module: &str) -> Option<&'static str> {
    match module {
        "DIAGNOSTIC" => Some("libwacollector"),
        "PRIVACY" => Some("libwaadbrowser"),
        "NETWORK SCAN" => Some("libwanetscan"),
        _ => None,
    }
}

/// Why a module's methods will not work, when the SDK reported its library as not loaded.
fn module_problem(modules: &[crate::sdk::ModuleState], module: &str) -> Option<String> {
    let library = module_library(module)?;
    let state = modules.iter().find(|m| !m.loaded() && m.name.to_ascii_lowercase().starts_with(library))?;
    // "Not deployed": the file is not there. On Windows, Update SDK downloads it.
    let advice = if state.code == -9 && cfg!(windows) { "Press Update SDK to download it.\n" } else { "" };
    Some(format!("{} is not available, so these methods will fail.\n{advice}{}", state.name, crate::codes::describe(state.code)))
}

/// The product to select for the list the search and category leave: the current one if it is
/// still listed, else the one selected before the list emptied, else the first. None when
/// the list is empty.
fn resolve_selection(shown: &[i64], selected: Option<i64>, preferred: Option<i64>) -> Option<i64> {
    let listed = |candidate: Option<i64>| candidate.filter(|s| shown.contains(s));
    listed(selected).or_else(|| listed(preferred)).or_else(|| shown.first().copied())
}

/// Whether two request texts are the same request; how they are laid out does not count.
fn same_request(a: &str, b: &str) -> bool {
    match (serde_json::from_str::<Value>(a), serde_json::from_str::<Value>(b)) {
        (Ok(a), Ok(b)) => a == b,
        _ => a.trim() == b.trim(),
    }
}

/// A JSON error with the line and column it was found at.
fn json_error(error: &serde_json::Error) -> String {
    let text = error.to_string();
    // serde ends its message with " at line L column C"; say where first, in plain words.
    let what = text.split(" at line ").next().unwrap_or(&text);
    format!("JSON-In is not valid JSON at line {}, column {}: {what}.", error.line(), error.column())
}

/// Checks the text of JSON-In and returns the method it asks for.
fn check_request(text: &str) -> Result<i64, String> {
    let request = serde_json::from_str::<Value>(text.trim()).map_err(|error| json_error(&error))?;
    request
        .get("input")
        .and_then(|input| input.get("method"))
        .and_then(Value::as_i64)
        .ok_or_else(|| "JSON-In needs an \"input\" object with a numeric \"method\".".to_string())
}

/// Where a scan stands.
#[derive(Debug, PartialEq)]
enum ScanState {
    Initializing,
    Detecting,
    ReadingVersions {
        done: usize,
        total: usize,
    },
    Complete,
    /// Finished, but this many product versions could not be read.
    CompleteWithErrors(usize),
    Failed(String),
    NotScanned,
}

struct ScanFacts {
    /// The SDK is starting.
    starting: bool,
    /// Product detection is under way.
    detecting: bool,
    versions_left: usize,
    versions_total: usize,
    version_errors: usize,
    error: Option<String>,
    /// A scan has finished at some point, now or in an earlier run.
    scanned: bool,
}

/// A scan is complete only when detection and every version lookup have come back.
fn scan_state(facts: &ScanFacts) -> ScanState {
    if facts.starting {
        ScanState::Initializing
    } else if facts.detecting {
        ScanState::Detecting
    } else if let Some(error) = &facts.error {
        ScanState::Failed(error.clone())
    } else if facts.versions_left > 0 {
        ScanState::ReadingVersions {
            done: facts.versions_total.saturating_sub(facts.versions_left),
            total: facts.versions_total,
        }
    } else if facts.version_errors > 0 {
        ScanState::CompleteWithErrors(facts.version_errors)
    } else if facts.scanned {
        ScanState::Complete
    } else {
        ScanState::NotScanned
    }
}

/// "DEVICE INFO" as "Device info"; names with their own capitals are kept.
fn module_title(name: &str) -> String {
    match name {
        "OESIS Framework CORE" => "OESIS Framework Core".into(),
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
        "PATCH MANAGEMENT" => "🔧",
        "VULNERABILITY" => "🐛",
        "DIAGNOSTIC" => "📈",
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
    egui::Frame::new()
        .fill(egui::Color32::WHITE)
        .stroke(egui::Stroke::new(1.0_f32, BORDER))
        .corner_radius(8.0)
        .show(ui, |ui| {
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
            egui::Frame::new()
                .fill(GUTTER)
                .inner_margin(egui::Margin {
                    left: 10,
                    right: 12,
                    top: 10,
                    bottom: 10,
                })
                .show(ui, |ui| {
                    ui.set_min_height(ui.available_height());
                    ui.add(egui::Label::new(RichText::new(numbers).font(font.clone()).color(MUTED)).extend().selectable(false));
                });
            egui::Frame::new()
                .inner_margin(egui::Margin {
                    left: 12,
                    right: 10,
                    top: 10,
                    bottom: 10,
                })
                .show(ui, |ui| {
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
        job.append(
            piece,
            0.0,
            egui::TextFormat {
                font_id: font.clone(),
                color: colour,
                ..Default::default()
            },
        );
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
        let code = record.call.code as i64;
        // Not a fault: the SDK lists the product under a category whose method this
        // product's signature does not implement.
        if code == -12 {
            ui.label(RichText::new("Not implemented by the SDK for this product (return code -12).").color(MUTED));
            return;
        }
        ui.colored_label(ui.visuals().error_fg_color, format!("Return code {code}"));
        if let Some(meaning) = crate::codes::meaning(code) {
            ui.label(RichText::new(meaning).weak());
        }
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
fn add_param(params: &mut String, param: &crate::catalog::Param) {
    let mut root = match serde_json::from_str::<Value>(params.trim()) {
        Ok(value @ Value::Object(_)) => value,
        _ => json!({}),
    };
    // A name such as "filter.start_time" is a field inside "filter". Where the outer input is
    // an array of objects, it is a field of the array's first one.
    let mut path: Vec<&str> = param.name.split('.').collect();
    let last = path.pop().unwrap_or_default();
    // The documentation writes "<name>" for a name of the caller's choosing.
    let free = |part: &&str| part.contains('<') || part.contains("&lt;");
    if !path.iter().any(free) && !free(&last) {
        let mut at = Some(&mut root);
        for part in path {
            at = at.and_then(first_object).map(|object| object.entry(part).or_insert_with(|| json!({})));
        }
        if let Some(object) = at.and_then(first_object) {
            object.entry(last).or_insert_with(|| placeholder(param));
        }
    }
    *params = serde_json::to_string_pretty(&root).unwrap_or_else(|_| "{}".into());
}

/// The object itself, or the first object of an array, which is added to an empty array.
fn first_object(value: &mut Value) -> Option<&mut serde_json::Map<String, Value>> {
    match value {
        Value::Object(object) => Some(object),
        Value::Array(list) => {
            if list.is_empty() {
                list.push(json!({}));
            }
            list[0].as_object_mut()
        }
        _ => None,
    }
}

/// A first value for an input: one the documentation names if it lists the words allowed,
/// otherwise an empty one of the right type.
fn placeholder(param: &crate::catalog::Param) -> Value {
    let kind = param.kind.to_ascii_lowercase();
    if kind.starts_with("array") {
        json!([])
    } else if kind.contains("bool") {
        json!(false)
    } else if kind.contains("number") || kind.contains("int") {
        json!(0)
    } else if kind.contains("object") {
        json!({})
    } else {
        json!(allowed_word(&plain_text(&param.desc)).unwrap_or_default())
    }
}

/// The warning for a method that works only with products of some categories, when `product`
/// is in none of them, and the first of those categories.
fn category_warning(method: &str, needed: &[&crate::catalog::Category], product: Option<&Product>) -> Option<(String, i64)> {
    let first = needed.first()?;
    if product.is_some_and(|p| needed.iter().any(|c| p.categories.contains(&c.id))) {
        return None;
    }
    let names = needed.iter().map(|c| c.friendly_name.as_str()).collect::<Vec<_>>().join(" or ");
    let chosen = match product {
        Some(product) => format!("{} ({}) is not one.", product.name, product.signature),
        None => "No product is selected.".to_string(),
    };
    Some((format!("{method} will not work: it needs a supported product in the {names} category. {chosen}"), first.id))
}

/// The first of the quoted words a description lists ("Should be 'enable' or 'disable'"), or
/// 'default' where that is one of them.
fn allowed_word(description: &str) -> Option<String> {
    let mut words = Vec::new();
    for quote in ['\'', '"'] {
        for word in description.split(quote).skip(1).step_by(2) {
            if !word.is_empty() && word.len() <= 24 && word.chars().all(|c| c.is_ascii_alphanumeric() || c == '_' || c == '.') {
                words.push(word.to_string());
            }
        }
        if !words.is_empty() {
            break;
        }
    }
    words.iter().find(|word| *word == "default").or(words.first()).cloned()
}

/// The message for the first file `method` needs that is not in the SDK folder.
fn missing_file(folder: &std::path::Path, method: &str, mut needed: impl Iterator<Item = String>) -> Option<String> {
    let file = needed.find(|file| !folder.join(file).is_file())?;
    Some(if folder.join(update::PENDING).join(&file).is_file() {
        format!("{method} needs {file}, which has been downloaded. Close the tool and start it again to use it.")
    } else {
        format!("{method} will not work yet: it needs {file}, which is not in the SDK folder. Press Update SDK to download it, then restart the tool.")
    })
}

/// What a failed request's return code means, in words, and which inputs were left blank.
fn failure_note(code: i64, request: &str) -> Option<String> {
    if code >= 0 {
        return None;
    }
    let meaning = match code {
        -26 if crate::sdk::method_of(request) == Some(ACTIVE_SCAN) => {
            "The scan could not use its target. Give one: an address (192.168.1.10) or a network (192.168.1.0/24) in ipv4, or a computer name in dns. Leave out the inputs you do not use.".to_string()
        }
        -1066 => "The driver catalogue does not cover this computer's manufacturer. Virtual machines are not covered.".to_string(),
        -1067 => "The driver catalogue covers this computer's manufacturer, but not this model.".to_string(),
        -1026 => "The SDK does not support this function for the chosen product. Choose another product.".to_string(),
        _ => crate::codes::meaning(code)?,
    };
    // "Invalid input" is most often an input the example left for the user.
    let blank = if code == -20 { blank_inputs(request) } else { Vec::new() };
    Some(if blank.is_empty() { meaning } else { format!("{meaning} Fill in: {}.", blank.join(", ")) })
}

/// The names of the inputs a request leaves blank.
fn blank_inputs(request: &str) -> Vec<String> {
    fn walk(value: &Value, name: &str, found: &mut Vec<String>) {
        match value {
            Value::String(text) if text.is_empty() => found.push(name.to_string()),
            Value::Object(object) => object.iter().for_each(|(key, value)| walk(value, key, found)),
            Value::Array(list) => list.iter().for_each(|value| walk(value, name, found)),
            _ => {}
        }
    }
    let mut found = Vec::new();
    walk(&serde_json::from_str(request).unwrap_or(Value::Null), "", &mut found);
    found
}

#[cfg(test)]
mod tests {
    use super::*;

    // Bug 01: a search that matches nothing leaves no product selected.
    #[test]
    fn an_empty_list_selects_nothing() {
        assert_eq!(resolve_selection(&[], Some(3039), Some(3039)), None);
        assert_eq!(resolve_selection(&[], None, None), None);
    }

    #[test]
    fn the_selection_follows_the_list() {
        // Still listed: kept.
        assert_eq!(resolve_selection(&[41, 3039, 4172], Some(3039), Some(3039)), Some(3039));
        // Hidden by the search: the first match.
        assert_eq!(resolve_selection(&[41, 4172], Some(3039), Some(3039)), Some(41));
        // The search is cleared after matching nothing: the product from before comes back.
        assert_eq!(resolve_selection(&[41, 3039, 4172], None, Some(3039)), Some(3039));
        // Nothing to go back to: the first.
        assert_eq!(resolve_selection(&[41, 4172], None, Some(3039)), Some(41));
        assert_eq!(resolve_selection(&[41, 4172], None, None), Some(41));
    }

    // Bug 02: a reply is shown only with the request it answers.
    #[test]
    fn requests_are_compared_by_content() {
        let sent = "{\"input\":{\"method\":100,\"signature\":3624}}";
        assert!(same_request(sent, "{\n  \"input\": {\n    \"method\": 100,\n    \"signature\": 3624\n  }\n}"));
        assert!(!same_request(sent, "{\"input\":{\"method\":100,\"signature\":4121}}"));
        assert!(!same_request(sent, "{\"input\":{\"method\":30002}}"));
        // Text that is not JSON yet is another request.
        assert!(!same_request(sent, "{\"input\":{\"method\":100,\"signature\":3624}"));
        assert!(same_request(" {oops ", "{oops"));
    }

    // Bug 05: the error says where, and goes when the text is put right.
    #[test]
    fn json_errors_give_line_and_column() {
        let error = check_request("{\n  \"input\": {\n    \"method\": 1\n  }\n").unwrap_err();
        assert!(error.contains("line 5, column 0") || error.contains("line 4, column 3"), "{error}");
        assert!(error.starts_with("JSON-In is not valid JSON at line "), "{error}");
        let error = check_request("{\n  \"input\": {\n    \"method\": 1,,\n  }\n}").unwrap_err();
        assert!(error.contains("line 3, column 17"), "{error}");
        assert_eq!(check_request("{\"input\":{\"method\":1}}"), Ok(1));
        assert!(check_request("{\"input\":{}}").unwrap_err().contains("numeric \"method\""));
        assert!(check_request("[]").unwrap_err().contains("numeric \"method\""));
    }

    // Bug 09: complete only when everything has come back.
    #[test]
    fn a_scan_is_complete_only_when_versions_are_read() {
        let facts = |starting, detecting, left, errors, error: Option<&str>| ScanFacts {
            starting,
            detecting,
            versions_left: left,
            versions_total: 91,
            version_errors: errors,
            error: error.map(str::to_string),
            scanned: true,
        };
        assert_eq!(scan_state(&facts(true, false, 0, 0, None)), ScanState::Initializing);
        assert_eq!(scan_state(&facts(false, true, 0, 0, None)), ScanState::Detecting);
        assert_eq!(scan_state(&facts(false, false, 64, 0, None)), ScanState::ReadingVersions { done: 27, total: 91 });
        assert_eq!(scan_state(&facts(false, false, 1, 3, None)), ScanState::ReadingVersions { done: 90, total: 91 });
        assert_eq!(scan_state(&facts(false, false, 0, 0, None)), ScanState::Complete);
        assert_eq!(scan_state(&facts(false, false, 0, 3, None)), ScanState::CompleteWithErrors(3));
        assert_eq!(
            scan_state(&facts(false, false, 0, 0, Some("Detection failed with code -5."))),
            ScanState::Failed("Detection failed with code -5.".into())
        );
        let never = ScanFacts {
            scanned: false,
            ..facts(false, false, 0, 0, None)
        };
        assert_eq!(scan_state(&never), ScanState::NotScanned);
    }

    // SDK setup: a module that did not load is flagged on the module it serves.
    #[test]
    fn unavailable_modules_are_flagged() {
        let modules = [
            crate::sdk::ModuleState {
                name: "libwaapi.dll".into(),
                version: Some("4.3.7137.0".into()),
                code: 0,
            },
            crate::sdk::ModuleState {
                name: "libwanetscan.dll".into(),
                version: None,
                code: -9,
            },
        ];
        let problem = module_problem(&modules, "NETWORK SCAN").expect("flagged");
        assert_eq!(problem.contains("Press Update SDK"), cfg!(windows));
        assert!(problem.contains("libwanetscan.dll") && problem.contains("WAAPI_ERROR_COMPONENT_NOT_DEPLOYED"), "{problem}");
        assert_eq!(module_problem(&modules, "COMPLIANCE"), None);
        assert_eq!(module_problem(&modules, "PRIVACY"), None);
    }

    fn example(params: &[(&str, &str, &str)]) -> Value {
        let mut text = "{}".to_string();
        for (name, kind, desc) in params {
            let param = crate::catalog::Param {
                name: name.to_string(),
                kind: kind.to_string(),
                desc: desc.to_string(),
                optional: false,
            };
            add_param(&mut text, &param);
        }
        serde_json::from_str(&text).unwrap()
    }

    #[test]
    fn examples_use_a_word_the_documentation_allows() {
        let operation = "The operation to be done. Should be <code>'enable'</code> or <code>'disable'</code>.";
        assert_eq!(example(&[("operation", "string", operation)]), json!({"operation": "enable"}));
        // Not the full scan, where there is a default.
        assert_eq!(allowed_word("'full' for full system scans, 'default' for a default scan").as_deref(), Some("default"));
        assert_eq!(allowed_word("Use \"generic\" for framework-agnostic reporting").as_deref(), Some("generic"));
        assert_eq!(allowed_word("The vendor's file, and the user's path"), None);
        assert_eq!(allowed_word("Path to the installer"), None);
    }

    #[test]
    fn examples_nest_the_fields_of_an_object() {
        let request = example(&[("filter", "object", ""), ("filter.start_time", "string", ""), ("delete_all", "boolean", "")]);
        assert_eq!(request, json!({"filter": {"start_time": ""}, "delete_all": false}));
        let request = example(&[("cookies", "array<object>", ""), ("cookies.cookie_name", "string", ""), ("cookies.cookie_url", "string", "")]);
        assert_eq!(request, json!({"cookies": [{"cookie_name": "", "cookie_url": ""}]}));
        assert_eq!(example(&[("include", "object", ""), ("include.&lt;name&gt;", "boolean", "")]), json!({"include": {}}));
    }

    #[test]
    fn a_product_of_the_wrong_category_is_warned_about() {
        let catalog = Catalog::load();
        let id = |name: &str| catalog.categories.iter().find(|c| c.friendly_name == name).unwrap().id;
        let product = |categories: Vec<i64>| -> Product {
            serde_json::from_value(json!({"signature": 41, "name": "Google Chrome", "vendor": "Google", "sig_name": "Google Chrome", "categories": categories, "version": null})).unwrap()
        };
        let warn = |method: i64, product: Option<&Product>| category_warning("M", &catalog.categories_for(method), product);

        let (text, category) = warn(1015, Some(&product(vec![id("Browser")]))).expect("SetFirewallState on a browser");
        assert!(text.contains("Firewall category") && text.contains("Google Chrome (41) is not one"), "{text}");
        assert_eq!(category, id("Firewall"));
        assert!(warn(1015, None).unwrap().0.contains("No product is selected"));
        assert_eq!(warn(1015, Some(&product(vec![id("Browser"), id("Firewall")]))), None);
        // Any product will do for GetVersion and Uninstall.
        assert_eq!(warn(100, Some(&product(vec![]))), None);
        assert_eq!(warn(40000, Some(&product(vec![]))), None);
        // The categories the SDK documentation gives.
        assert_eq!(warn(1016, None).unwrap().1, id("Patch Management"));
        assert_eq!(warn(1033, None).unwrap().1, id("Encryption"));
    }

    #[test]
    fn a_missing_file_is_named_until_it_is_there() {
        let folder = std::env::temp_dir().join(format!("oesis-missing-{}", std::process::id()));
        std::fs::create_dir_all(folder.join(update::PENDING)).unwrap();
        let message = || missing_file(&folder, "M", ["driv.dat".to_string()].into_iter());
        assert!(message().unwrap().contains("needs driv.dat, which is not in the SDK folder. Press Update SDK"));
        std::fs::write(folder.join(update::PENDING).join("driv.dat"), "x").unwrap();
        assert!(message().unwrap().contains("start it again"));
        std::fs::write(folder.join("driv.dat"), "x").unwrap();
        assert_eq!(message(), None);
        std::fs::remove_dir_all(&folder).unwrap();
        assert_eq!(crate::sdk::required_data(50902), cfg!(windows).then_some("patch_driver_firmware.dat"));
        assert_eq!(crate::sdk::required_data(100), None);
    }

    #[test]
    fn a_failure_is_put_in_words() {
        assert_eq!(failure_note(0, "{}"), None);
        assert!(failure_note(-1066, "{}").unwrap().contains("Virtual machines are not covered"));
        assert!(failure_note(-20, r#"{"input":{"method":50301,"path":""}}"#).unwrap().ends_with("Fill in: path."));
        assert!(failure_note(-1026, "{}").unwrap().contains("Choose another product"));
        assert!(failure_note(-26, r#"{"input":{"method":97771,"ipv4":""}}"#).unwrap().contains("192.168.1.0/24"));
        assert!(!failure_note(-26, r#"{"input":{"method":1}}"#).unwrap().contains("ipv4"));
        assert_eq!(failure_note(-987_654, "{}"), None);
    }

    #[test]
    fn blank_inputs_are_named() {
        assert_eq!(blank_inputs(r#"{"input":{"method":50301,"path":"","filter":{"start_time":""},"timeout":0}}"#), ["path", "start_time"]);
        assert!(blank_inputs(r#"{"input":{"method":1}}"#).is_empty());
    }
}
