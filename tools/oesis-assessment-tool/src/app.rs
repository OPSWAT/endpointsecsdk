//! The window.

use std::collections::{BTreeMap, HashMap};
use std::time::Instant;

use eframe::egui::{self, RichText};
use egui_extras::{Column, TableBuilder};
use serde_json::{json, Value};

use crate::catalog::{plain_text, Catalog, Group};
use crate::engine::{Engine, Event, Record, Request, Tag};
use crate::model::{self, Product};
use crate::sdk::{build_request, SdkLocation};

const TITLE: &str = "OESIS Endpoint Assessment Tool";

/// Methods shown on the Device page (only those the catalogue knows are requested).
const DEVICE_METHODS: &[i64] = &[1, 4, 6, 30001, 30002, 30003, 30004, 30005, 30006];

/// How the window starts: which page, and which product to select once detection finishes.
#[derive(Default)]
pub struct Startup {
    pub view: Option<String>,
    pub signature: Option<i64>,
}

pub fn run(startup: Startup) -> Result<(), String> {
    let view = match startup.view.as_deref().map(str::to_ascii_lowercase).as_deref() {
        None | Some("products") => View::Products,
        Some("developer") => View::Developer,
        Some("device") => View::Device,
        Some("license") => View::License,
        Some("log") => View::Log,
        Some(other) => return Err(format!("Unknown view \"{other}\". Use products, developer, device, license or log.")),
    };
    let select = startup.signature;
    let options = eframe::NativeOptions {
        viewport: egui::ViewportBuilder::default().with_inner_size([1240.0, 780.0]).with_min_inner_size([820.0, 520.0]),
        ..Default::default()
    };
    eframe::run_native(TITLE, options, Box::new(move |cc| Ok(Box::new(App::new(cc, view, select))))).map_err(|e| e.to_string())
}

#[derive(Clone, Copy, PartialEq)]
enum View {
    Products,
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
    engine: Engine,
    setup: Setup,
    view: View,
    pending: usize,

    products: Vec<Product>,
    scanning: bool,
    scan_started: Instant,
    scan_summary: String,
    scan_error: Option<String>,
    category_filter: i64,
    search: String,
    selected: Option<i64>,
    select_on_scan: Option<i64>,
    details: HashMap<i64, BTreeMap<i64, Record>>,

    developer: Developer,
    device: BTreeMap<i64, Record>,
    device_requested: bool,
    license: Option<Record>,
    log: Vec<Record>,
    log_selected: Option<usize>,
}

impl App {
    fn new(cc: &eframe::CreationContext<'_>, view: View, select: Option<i64>) -> Self {
        let ctx = cc.egui_ctx.clone();
        let engine = Engine::start(move || ctx.request_repaint());
        engine.send(Request::Setup);
        Self {
            catalog: Catalog::load(),
            engine,
            setup: Setup::Starting,
            view,
            select_on_scan: select,
            pending: 0,
            products: Vec::new(),
            scanning: false,
            scan_started: Instant::now(),
            scan_summary: String::new(),
            scan_error: None,
            category_filter: 0,
            search: String::new(),
            selected: None,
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
        }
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
        self.invoke(Tag::Detect, 0, None, &json!({ "category": 0 }), true);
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
                    self.setup = Setup::Ready(location);
                    self.scan();
                    self.invoke(Tag::License, 2, None, &Value::Null, true);
                }
                Event::Setup(Err(message)) => self.setup = Setup::Failed(message),
                Event::Call(record) => self.handle_record(record),
            }
        }
    }

    fn handle_record(&mut self, record: Record) {
        if record.tag != Tag::Setup {
            self.pending = self.pending.saturating_sub(1);
        }
        match &record.tag {
            Tag::Setup => {}
            Tag::Detect => {
                self.scanning = false;
                if record.call.ok() {
                    self.products = model::parse_detected(&record.call.result().unwrap_or(Value::Null));
                    self.scan_summary = format!(
                        "{} products detected in {:.1} s",
                        self.products.len(),
                        self.scan_started.elapsed().as_secs_f32()
                    );
                    self.details.clear();
                    if let Some(signature) = self.select_on_scan.take() {
                        self.selected = Some(signature);
                        self.developer.signature = Some(signature);
                        if self.view == View::Developer {
                            self.select_method(100);
                        }
                    }
                    if let Some(selected) = self.selected {
                        if self.products.iter().any(|p| p.signature == selected) {
                            self.request_details(selected);
                        } else {
                            self.selected = None;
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
            Tag::Developer => {
                self.developer.running = false;
                self.developer.last = Some(record.clone());
            }
        }
        self.log.push(record);
    }

    // ---------------------------------------------------------------- top bar and navigation

    fn top_bar(&mut self, ctx: &egui::Context) {
        egui::TopBottomPanel::top("top").show(ctx, |ui| {
            ui.add_space(4.0);
            ui.horizontal(|ui| {
                ui.heading(TITLE);
                ui.separator();
                if ui.add_enabled(self.ready() && !self.scanning, egui::Button::new("⟳ Rescan")).clicked() {
                    self.scan();
                }
                if self.scanning {
                    ui.spinner();
                    ui.label("Scanning…");
                } else if let Some(error) = &self.scan_error {
                    ui.colored_label(ui.visuals().error_fg_color, error);
                } else {
                    ui.label(&self.scan_summary);
                }
                ui.with_layout(egui::Layout::right_to_left(egui::Align::Center), |ui| {
                    if self.pending > 0 {
                        ui.label(format!("{} SDK calls waiting", self.pending));
                        ui.spinner();
                    }
                });
            });
            ui.add_space(4.0);
        });
    }

    fn navigation(&mut self, ctx: &egui::Context) {
        egui::SidePanel::left("nav").resizable(false).exact_width(150.0).show(ctx, |ui| {
            ui.add_space(8.0);
            let mut item = |ui: &mut egui::Ui, view: View, text: &str| {
                let selected = self.view == view;
                if ui.add_sized([134.0, 30.0], egui::SelectableLabel::new(selected, text)).clicked() {
                    self.view = view;
                }
            };
            item(ui, View::Products, "Products");
            item(ui, View::Developer, "Developer");
            item(ui, View::Device, "Device");
            item(ui, View::License, "License");
            item(ui, View::Log, "Call log");
        });
    }

    // ---------------------------------------------------------------- products

    fn products_view(&mut self, ctx: &egui::Context) {
        if let Some(signature) = self.selected {
            self.product_panel(ctx, signature);
        }

        egui::CentralPanel::default().show(ctx, |ui| {
            ui.horizontal(|ui| {
                ui.label("Category");
                let current = if self.category_filter == 0 {
                    "All products".to_string()
                } else {
                    self.catalog.category_name(self.category_filter)
                };
                egui::ComboBox::from_id_salt("category").selected_text(current).width(190.0).show_ui(ui, |ui| {
                    ui.selectable_value(&mut self.category_filter, 0, "All products");
                    for category in self.catalog.categories.iter().filter(|c| c.id != 0) {
                        let count = self.products.iter().filter(|p| p.categories.contains(&category.id)).count();
                        if count > 0 {
                            let text = format!("{} ({count})", category.friendly_name);
                            ui.selectable_value(&mut self.category_filter, category.id, text);
                        }
                    }
                });
                ui.add(egui::TextEdit::singleline(&mut self.search).hint_text("Search name or vendor").desired_width(240.0));
                if !self.search.is_empty() && ui.button("Clear").clicked() {
                    self.search.clear();
                }
            });
            ui.separator();

            let needle = self.search.to_lowercase();
            let rows: Vec<usize> = self
                .products
                .iter()
                .enumerate()
                .filter(|(_, p)| self.category_filter == 0 || p.categories.contains(&self.category_filter))
                .filter(|(_, p)| {
                    needle.is_empty() || p.name.to_lowercase().contains(&needle) || p.vendor.to_lowercase().contains(&needle)
                })
                .map(|(i, _)| i)
                .collect();

            if self.products.is_empty() {
                ui.add_space(20.0);
                if self.scanning || matches!(self.setup, Setup::Starting) {
                    ui.label("Detecting installed products…");
                } else if self.ready() {
                    ui.label("No products detected.");
                }
                return;
            }

            let mut clicked: Option<i64> = None;
            TableBuilder::new(ui)
                .striped(true)
                .resizable(true)
                .sense(egui::Sense::click())
                .cell_layout(egui::Layout::left_to_right(egui::Align::Center))
                .column(Column::initial(280.0).at_least(120.0).clip(true))
                .column(Column::initial(200.0).at_least(80.0).clip(true))
                .column(Column::initial(130.0).at_least(60.0).clip(true))
                .column(Column::initial(80.0).at_least(60.0))
                .column(Column::remainder().clip(true))
                .header(22.0, |mut header| {
                    for title in ["Product", "Vendor", "Version", "Signature", "Categories"] {
                        header.col(|ui| {
                            ui.strong(title);
                        });
                    }
                })
                .body(|body| {
                    body.rows(22.0, rows.len(), |mut row| {
                        let product = &self.products[rows[row.index()]];
                        row.set_selected(self.selected == Some(product.signature));
                        row.col(|ui| {
                            ui.label(&product.name);
                        });
                        row.col(|ui| {
                            ui.label(&product.vendor);
                        });
                        row.col(|ui| {
                            ui.label(product.version.as_deref().unwrap_or("…"));
                        });
                        row.col(|ui| {
                            ui.label(product.signature.to_string());
                        });
                        row.col(|ui| {
                            let names: Vec<String> = product.categories.iter().map(|&c| self.catalog.category_name(c)).collect();
                            ui.label(names.join(", "));
                        });
                        if row.response().clicked() {
                            clicked = Some(product.signature);
                        }
                    });
                });

            if let Some(signature) = clicked {
                self.selected = Some(signature);
                if !self.details.contains_key(&signature) {
                    self.request_details(signature);
                }
            }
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
            self.selected = None;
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
                        if ui.button("Copy response").clicked() {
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
                    if ui.button("Copy request").clicked() {
                        ui.ctx().copy_text(record.call.request.clone());
                    }
                    if ui.button("Copy response").clicked() {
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
                .column(Column::remainder())
                .header(22.0, |mut header| {
                    for title in ["#", "Method", "Signature", "Code", "Time"] {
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
        egui::CentralPanel::default().show(ctx, |ui| {
            ui.add_space(20.0);
            ui.heading("The OESIS SDK could not be started");
            ui.add_space(8.0);
            ui.colored_label(ui.visuals().error_fg_color, message);
            ui.add_space(12.0);
            retry = ui.button("Try again").clicked();
        });
        if retry {
            self.setup = Setup::Starting;
            self.engine.send(Request::Setup);
        }
    }
}

impl eframe::App for App {
    fn update(&mut self, ctx: &egui::Context, _frame: &mut eframe::Frame) {
        self.handle_events();
        self.top_bar(ctx);
        self.navigation(ctx);

        if let Setup::Failed(message) = &self.setup {
            if self.view != View::License {
                self.setup_failed_view(ctx, message.clone());
                return;
            }
        }
        match self.view {
            View::Products => self.products_view(ctx),
            View::Developer => self.developer_view(ctx),
            View::Device => self.device_view(ctx),
            View::License => self.license_view(ctx),
            View::Log => self.log_view(ctx),
        }
    }
}

// -------------------------------------------------------------------- shared widgets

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
