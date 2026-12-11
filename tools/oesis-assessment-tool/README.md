# OESIS Endpoint Assessment Tool (Rust)

A cross-platform Rust port of `OESISEndpointAssessmentTool` from the OESIS V4 testing harness.
One small executable that runs on Windows, macOS and Linux, with a native window and a
command-line mode. It talks to the OESIS Framework SDK through the four `libwaapi` exports
(`wa_api_setup`, `wa_api_invoke`, `wa_api_free`, `wa_api_teardown`).

## What it does

| Page | What you get |
|------|--------------|
| Products | Every product the SDK detects, with vendor, version, signature and categories. Filter by category or search. Select a product to see its running state, install directories, product info and the read-only state methods for its categories (real-time protection, definitions, firewall, encryption, antiphishing, default browser, agent state...). |
| Developer | Every SDK method with its description and parameters. Pick a product, edit the JSON parameters, run it, and see the request and the reply. Methods that change the endpoint (run, terminate, uninstall, update, delete...) need a tick before they run. |
| Device | OS information, device identity, active user, PC model, CPU and RAM, components, disk space, password protection, virtual machine check. |
| License | The SDK and licence folders in use and the licence the SDK reports. |
| Call log | Every SDK call made this session, with return code, time, request and reply. |

SDK calls run on a worker thread, so the window stays responsive during a scan.

## Not ported yet

The original also has removal, manageability, advanced browser, process / file / connection
multi-scanning, the collector and self-certification reports, proxy and MetaDefender key
settings, and the bundled support chart. Their SDK methods can be run from the Developer page;
the dedicated screens are not there yet.

## Build

```
cargo build --release
```

The result is `target/release/oesis-assessment-tool` (`.exe` on Windows). On Linux, eframe needs
the usual windowing development packages (for example `libxkbcommon-dev` and `libwayland-dev` or
the X11 equivalents).

## SDK and licence

The tool looks for the SDK client files and the licence in this order:

1. `--sdk-dir` / `--license-dir` (command-line mode), or `OESIS_SDK_DIR` / `OESIS_LICENSE_DIR`.
2. Folders `sdk` and `license` next to the executable.
3. The executable's own folder.
4. This repository's layout: `OPSWAT-SDK/client/<platform>` and `eval-license/`, as produced by
   the [SDK downloader](../../sdk-downloader/README.md).

The licence folder must hold `license.cfg` and `pass_key.txt`.

Many SDK methods need Administrator or root. The tool does not elevate itself; start it elevated
when you need those methods.

## Command line

```
oesis-assessment-tool                                   open the window
oesis-assessment-tool gui --view developer --signature 41
oesis-assessment-tool scan [--category N]               products and versions as JSON
oesis-assessment-tool invoke <method> [--signature N] [--params JSON]
oesis-assessment-tool os-info
oesis-assessment-tool license
oesis-assessment-tool methods
oesis-assessment-tool categories
```

`<method>` is a number (`100`), a WAAPI name (`WAAPI_MID_COMMON_GET_VERSION`) or a friendly name
(`GetVersion`). The exit code is 0 on success and non-zero otherwise (1 when the SDK returns an error, 2 for a
usage or setup problem in the JSON commands).

On Windows the program is a GUI executable, so a console does not wait for it. Pipe or redirect
the output (`... scan > products.json`, `... scan | Out-String`) to capture it reliably.

## Layout

| File | Purpose |
|------|---------|
| `src/sdk.rs` | Loads `libwaapi`, finds the SDK and licence, wide-string conversion (UTF-16 on Windows, UTF-32 elsewhere). |
| `src/engine.rs` | The worker thread that owns the SDK; urgent requests jump ahead of background ones. |
| `src/catalog.rs` | Categories and methods, from `assets/*.json` (the original tool's definitions plus newer categories). |
| `src/model.rs` | Parses detected products. |
| `src/cli.rs` | Command-line mode. |
| `src/app.rs` | The window (egui / eframe). |
