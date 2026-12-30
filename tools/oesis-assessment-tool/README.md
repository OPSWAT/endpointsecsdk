# OESIS Endpoint Assessment Tool (Rust)

A cross-platform Rust port of `OESISEndpointAssessmentTool` from the OESIS V4 testing harness.
One small executable that runs on Windows, macOS and Linux, with a native window and a
command-line mode. It talks to the OESIS Framework SDK through the four `libwaapi` exports
(`wa_api_setup`, `wa_api_invoke`, `wa_api_free`, `wa_api_teardown`).

![The API console with a GetVersion request for Google Chrome and its reply](docs/console.png)

## What it does

The home screen is an API console:

- **Left:** the SDK's modules (OESIS Framework Core, Compliance, Cleanup, Device info,
  Patch management, Vulnerability, Diagnostic, Privacy, Network scan). Pick a method to
  fill the console.
- **Top:** Rescan, Update SDK, and a menu with the other pages.
- **Product row:** pick the product the request is for; filter the list by category or search.
  A method that only works with some kinds of product (SetFirewallState needs a firewall, for
  example) shows a warning naming the category, with a button that lists those products.
- **API Console:** *Example inputs* lists the chosen module's methods and fills **JSON-In**
  with a ready request. Edit it, press **Run request**, and the reply appears in **JSON-Out**.
  A method that changes the endpoint (run, terminate, uninstall, update, delete...) asks first.
  **Documentation** opens the method's page on the OPSWAT documentation site.
  Methods the documentation marks as deprecated are not listed; their requests can still be typed.
  The example for NetscanPerformActiveScan scans this computer only: put an address, or a network
  such as `192.168.1.0/24`, in `ipv4` to scan others.

Each product shows its signature ID, the number the SDK knows it by, and its installed version:

![The product list filtered to browsers](docs/product-list.png)

The **...** menu opens Device profile, License, Call log, Method reference (descriptions and
parameters of each method), SDK modules (what the SDK loaded, and why a module did not) and
details of the selected product. **Files needed** lists the SDK libraries and data files each
function needs, with their sizes and a total, for deciding what to ship; the console shows the
total for the function in JSON-In. The menu also turns request logging to a file on and off.

The call log lists the SDK calls of this session with their return code, time and memory use:

![The call log with four calls](docs/call-log.png)

SDK calls run on a worker thread, so the window stays responsive during a scan.

### Saved applications

The detected applications are saved after each scan
(`%LOCALAPPDATA%\OPSWAT\oesis-assessment-tool\products.json`, `~/Library/Caches/...` on macOS,
`~/.cache/...` on Linux). The next start shows them at once and refreshes them in the background.

### Updating the SDK and the Analog catalogue

**Update SDK** (or `oesis-assessment-tool update`) downloads the latest SDK for this platform and
the catalogue data (`v2mod.dat`, `patch.dat` and the other client data files from `analog.zip`,
plus `libwaresource` from `compliance.zip`) into the SDK folder. It needs `download_token.txt`
in the licence folder. An archive whose size has not changed since the last update is skipped,
and only the client files are kept; the archives are deleted after unpacking. `analog.zip` is
over 1 GB, so the first update takes a while.

If the SDK is loaded, the new files wait in `<sdk folder>/.update` and replace the old ones when
the tool restarts. With no SDK at all, the start-up error page offers **Download the SDK**, which
puts it in a folder `sdk` next to the program.

Vulnerabilities come from `v2mod.dat`, and on Linux and macOS also from `liv.dat` and `mav.dat`,
which cover the system's own packages. The tool loads them by itself.

If a download token may not fetch `analog.zip`, the data files are fetched one by one instead,
and the tool names any the token does not cover. On Windows the driver data
(`patch_driver_firmware.dat`, `driv.dat`) is included; DetectDriverFirmwarePatches and
GetDriverFirmwareVulnerabilities load it by themselves. They cover physical computers of
supported manufacturers, not virtual machines, and detection can take many minutes.

## Not ported yet

The original's dedicated screens for removal, manageability, advanced browser, process / file /
connection multi-scanning, the collector and self-certification reports, proxy and MetaDefender
key settings, and the bundled support chart. Their SDK methods can be run from the console.

## Download and run (Windows x64)

[`bin/oesis-assessment-tool.exe`](bin/oesis-assessment-tool.exe) is ready to run; there is nothing
to install. It holds only the tool. The OESIS SDK and a licence are not in this repository. Put
them next to the program:

```
oesis-assessment-tool.exe
sdk\        the SDK client files (libwaapi.dll and the files that come with it)
license\    license.cfg and pass_key.txt, and download_token.txt if you have one
```

With `download_token.txt` in `license`, `sdk` can be left out: the first screen offers
**Download the SDK**. For an evaluation licence or a download token, contact `oem@opswat.com`.

In a clone of this repository the program can be run where it is. It uses `eval-license/` and the
SDK fetched by the [SDK downloader](../../sdk-downloader/README.md).

The program is not signed, so Windows SmartScreen may warn the first time a downloaded copy runs.

## Build

```
cargo build --release
```

The result is `target/release/oesis-assessment-tool` (`.exe` on Windows). On Linux, eframe needs
the usual windowing development packages (for example `libxkbcommon-dev` and `libwayland-dev` or
the X11 equivalents).

`publish.ps1` builds the copy in `bin`. That copy needs no Visual C++ runtime and holds no file
paths from the machine it was built on. Run it and check in the result when the tool changes.

## SDK and licence

The tool looks for the SDK client files and the licence in this order:

1. `--sdk-dir` / `--license-dir` (command-line mode), or `OESIS_SDK_DIR` / `OESIS_LICENSE_DIR`.
2. Folders `sdk` and `license` next to the executable.
3. The executable's own folder.
4. This repository's layout: `OPSWAT-SDK/client/<platform>` and `eval-license/`, as produced by
   the [SDK downloader](../../sdk-downloader/README.md).

The licence folder must hold `license.cfg` and `pass_key.txt`.

Many SDK methods need Administrator or root; see [Administrator rights](#administrator-rights).

## Command line

```
oesis-assessment-tool                                   open the window
oesis-assessment-tool gui --view developer --signature 41
oesis-assessment-tool gui --run GetVersion              open, then run a method from the module list
oesis-assessment-tool update                            download the latest SDK and Analog data
oesis-assessment-tool sdk-info                          modules and versions the SDK reports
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
| `src/catalog.rs` | Categories and methods, from `assets/*.json` (the original tool's definitions and module lists, plus newer categories). |
| `src/model.rs` | Parses detected products. |
| `src/update.rs` | Downloads the SDK and Analog catalogue data; applies a waiting update at start. |
| `src/cache.rs` | The saved list of detected applications. |
| `src/cli.rs` | Command-line mode. |
| `src/app.rs` | The window (egui / eframe). |

## Method lists

The modules on the left list every method alphabetically. At start the tool downloads the
method list behind the SDK documentation website
(`https://software.opswat.com/OESIS_V4/html/data/auto_methods.js`) and rebuilds the lists and
the example payloads from it, so a method added to the documentation appears without a new
build. The last download is kept in the cache folder (`methods.js`) and used when the website
cannot be reached; with no download at all the built-in lists are used. The line under the
version in the sidebar says which one is in use. New methods are placed in a module by their
method number. Infection, Anti-screen capture and Anti-keylogger are no longer sold and are
left off. The Documentation link beside Run request opens the page of the method in JSON-In.

## Administrator rights

The tool needs administrator rights. Started without them on Windows, it starts itself again
elevated, so Windows shows its elevation prompt; if the prompt is declined the tool says so
and does not run. On macOS and Linux it exits with a message unless run as root (`sudo`).

`--no-elevate` (or the environment variable `OESIS_NO_ELEVATE=1`) skips the requirement, for
testing. The status line then reads "Running without administrator rights", and methods that
need those rights fail with the SDK's access error.

Use the command-line mode from a terminal that is already elevated: started from an ordinary
terminal, the elevated copy is a separate process and its output does not come back to that
terminal.

## Command-line checks and exit codes

The command line is checked in full before the SDK is looked for or started, so a mistake is
reported at once. Each command accepts only its own options; an unknown option, an extra value,
a missing value or a value of the wrong kind ends with exit code 2 and the command's usage.

- `invoke`: `--params` must be a JSON object and cannot contain `method` or `signature`; name
  the method after `invoke` and the product with `--signature`.
- `--sdk-dir` and `--license-dir` (and `OESIS_SDK_DIR` / `OESIS_LICENSE_DIR`) are used as given.
  If the SDK or the licence is not in that folder the tool stops with an error; it does not
  fall back to another folder. The SDK folder in use is printed on the error stream.
- Exit codes: 0 success, 1 the SDK could not be found or started, or it returned an error,
  2 the command line was not understood.
- `sdk-info` prints the setup reply and then says whether setup was complete. Modules the SDK
  could not load are named with the documented meaning of their code; the same list is in the
  window under "SDK modules".

## Tests

`cargo test` runs the unit tests (command-line checks, SDK folder choice, request building,
product selection, request and reply matching, JSON errors, scan states, module status). They
need no SDK. `cargo fmt` uses the width in `rustfmt.toml`.

`tests/ui_test.ps1` (Windows) clicks through the real window with UI Automation and checks each
press on the screen and in the request log. It needs the SDK, a licence and a signed-in desktop,
and takes about 70 seconds. It sends only read-only requests.

`tests/ui_test.py` does the same on Linux and macOS: `python3 tests/ui_test.py <program>`, run in
the desktop session as the signed-in user. Linux needs `python3-gi` and AT-SPI, which a GNOME
desktop has. On macOS the program it is run from, such as Terminal, must be allowed under System
Settings > Privacy & Security > Accessibility.
