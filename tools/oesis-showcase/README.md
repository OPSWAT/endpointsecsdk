# OESIS Explorer

<img src="docs/app-icon.png" width="72" align="right" alt="">

**Inspect a device. See the SDK calls behind every finding.**

OESIS Explorer is a desktop app that shows what the OESIS Framework SDK can tell you about an endpoint: its security posture, installed applications, vulnerabilities, patches, drivers and removable software. Every number on screen can be followed to the exact SDK request and reply that produced it.

It is written to be read. The SDK code is a small library, `Oesis.Core`, that you can copy into your own product. It runs on Windows, macOS and Linux from one codebase.

![Overview](docs/overview.png)

## Contents

- [Run it](#run-it)
- [Download a build](#download-a-build)
- [What each page shows](#what-each-page-shows)
- [From a finding to its SDK call](#from-a-finding-to-its-sdk-call)
- [Licence and SDK errors](#licence-and-sdk-errors)
- [Opening from the last scan, updates and logs](#opening-from-the-last-scan-updates-and-logs)
- [Actions that change the device](#actions-that-change-the-device)
- [Command line](#command-line)
- [How it is built](#how-it-is-built)
- [Which methods work with which product](#which-methods-work-with-which-product)
- [Testing every page](#testing-every-page)
- [Known SDK issue on macOS and Linux](#known-sdk-issue-on-macos-and-linux)
- [Platforms](#platforms)

## Run it

You need the [.NET 9 SDK](https://dotnet.microsoft.com/download/dotnet/9.0) and nothing else.

1. Download the OESIS SDK and put your licence files in place, as described in the [repository README](../../README.md): run `get-started.bat` (or the [SDK downloader](../../sdk-downloader/README.md)) so that `OPSWAT-SDK/` is populated, with `license.cfg` and `pass_key.txt` in `eval-license/`.
2. From this folder:

   ```
   dotnet run --project src/Oesis.Showcase
   ```

Or open `OesisShowcase.sln` in Visual Studio 2022 (17.12 or later), set **Oesis.Showcase** as the startup project and press F5. Visual Studio Code and JetBrains Rider open the same solution.

The first scan takes a minute or two, because the app asks the SDK about each installed product in turn. After that the app opens with the last scan straight away.

Options: `--no-update` skips the SDK update check at launch.

### Where the SDK and licence are looked for

In this order:

1. The folders named by the environment variables `OESIS_SDK_DIR` (the folder containing `libwaapi`) and `OESIS_LICENSE_DIR`.
2. Folders next to the app: `sdk/` for the SDK client files and `license/` for `license.cfg` and `pass_key.txt`.
3. The layout the SDK downloader produces: `OPSWAT-SDK/client/<os>/<arch>/` and `eval-license/` under the folder that contains the file `sdkroot`. That folder is the repository root, or an unzipped evaluator package (below).

When something is missing, the app lists each missing file and the folder it belongs in, in a box at the top of the window. `--self-test` then exits with code 2 and a report that begins `NOT ASSESSED`.

## Download a build

Evaluator packages need no .NET installation and no clone of this repository. Build them with:

```
python packaging/package.py                 # win-x64 and linux-x64
python packaging/package.py win-x64         # one platform
python packaging/package.py --native        # a native build for the platform this runs on
```

`--native` compiles the app ahead of time to machine code instead of bundling the .NET runtime: the ZIP is about half the size (about 20 MB instead of 41 MB for Windows) and the app is `OesisShowcase.exe` with three graphics libraries beside it. A native build can only be made on its own platform and needs that platform's C++ build tools (Visual Studio with "Desktop development with C++" on Windows). It writes `OESIS-Explorer-<version>-<platform>-native.zip`. The records the app saves as JSON use generated code for this reason: see `Oesis.Core/StoredJson.cs`.

This needs the .NET 9 SDK and Python 3. It publishes self-contained single-file builds and writes, in `dist/` (git-ignored):

```
OESIS-Explorer-<version>-win-x64.zip
OESIS-Explorer-<version>-linux-x64.zip
SHA256SUMS.txt
```

The version is `<Version>` in `Directory.Build.props`. Each ZIP unpacks to one folder:

```
OESIS-Explorer-<version>-<platform>/
  START-HERE.txt             what to do, in three steps
  OesisShowcase.exe          the app (OesisShowcase on Linux)
  get-started.bat            runs the SDK downloader (get-started.sh on Linux)
  eval-license/              the evaluator puts license.cfg, pass_key.txt and download_token.txt here
  sdk-downloader/script/src  this repository's SDK downloader
  sdkroot                    marks the folder as the root for the downloader and the app
  sample-policy.json
```

The evaluator copies the three files from their evaluation package into `eval-license`, runs `get-started`, and starts the app. The downloader creates `OPSWAT-SDK` beside the app (about 1.7 GB to download, about 7 GB on disk), which is rule 3 above, so the app, the catalog pages and "Update SDK and data" work as they do in the repository. The downloader needs Python 3 with `requests`; `get-started.bat` offers to install Python with winget when it is missing.

The packages never contain the OESIS SDK, the catalog or licence material. `package.py` adds files by name only, then checks the finished ZIP and refuses to keep it if it holds `license.cfg`, `pass_key.txt`, `download_token.txt`, `download_status.json`, a log, an SDK library or a data file. The SDK downloader does not print the download token and saves its links in `download_status.json` without it.

The catalog pages, the full Console method list and the Build page need `OPSWAT-SDK/extract`; without it they say which file is missing and the rest of the app works. `START-HERE.txt` lists which pages those are.

## What each page shows

The side bar has Overview and four sections that open and close.

| Section | Page | What it shows | SDK methods |
|---------|------|---------------|-------------|
| | Overview | The device, its security score, what lowered the score, inventory totals, and one row per security control. Each deduction and control opens its evidence | 111 |
| Posture | Compliance | PCI DSS endpoint controls with the evidence behind each verdict, and the security product checks they are built from. "No data" is kept apart from "fail" | 1000, 1001, 1002, 1004, 1007, 1009 |
| Posture | Access policy | An editable device posture policy deciding application, file and network (VPN) access: tick what each resource requires, including "PCI DSS compliant", and see the decision change | none: uses the scan's findings |
| Posture | Browsers | Extensions installed in each browser | 2000 |
| Posture | Location | Country, coordinates and a map of where the device is | 30011 |
| Posture | Device | Operating system, model, hardware | 1, 30001, 30003, 30006 |
| Catalog | Posture Catalog | The support chart: every product the SDK recognises, its categories, certification, the methods it answers and which of them need Administrator | none: reads the catalogue files |
| Endpoint detection | Applications | Installed products with categories, CVEs, the raw `GetProductVulnerability` and `GetLatestInstaller` replies, patch install, rollback, CSV export | 0, 100, 50505, 50300, 50301, 40000 |
| Endpoint detection | Vulnerabilities | Every CVE that applies to an installed version: installed version, finding and available update side by side, CVSS, EPSS, weakness, dates, fix, references, a link to tri.opswat.com, and "Inspect SDK call" | 50520, 50505 |
| Endpoint detection | BIOS and drivers | BIOS version, installed drivers with the patch available for each, and a button to install an update (Windows) | 50900, 50901, 50902, 50903 |
| Endpoint detection | OS Patches | The operating system assessed through its own updater: the patches to install with the CVEs each removes, every installed patch, and the OS CVEs with the update that fixes each. The three SDK replies can be opened as raw JSON. The last scan is saved and shown when the page opens | `DetectProducts` 0 (category 12), `GetMissingPatches` 1013, `GetInstalledPatches` 1023, `LoadPatchDatabase` 50302, `ConsumeOfflineVmodDatabase` 50520, `GetProductVulnerability` 50505 |
| Endpoint detection | Endpoint Detection | Finding CVEs on the endpoint, step by step with live SDK calls: a picture of the workflow (endpoint, your server, your database) that animates as it runs, and the files and databases the endpoint needs with their sizes | `ConsumeOfflineVmodDatabase` 50520, `DetectProducts` 0, `GetVersion` 100, `GetProductVulnerability` 50505 |
| Centralized detection | Centralized Detection | The same result worked out on a server: the endpoint sends a small inventory and an emulated partner server matches it against the catalogue files, consolidates and stores it in a database. Shows each step, the script it corresponds to, the files needed on each side, and a comparison with endpoint detection | endpoint: `DetectProducts` 0, `GetVersion` 100. Server: none, it reads the catalogue files |
| Catalog | Patch Catalog | The products the SDK can patch, remove or find CVEs in, with platform and category filters. For each: the latest patch's version, release date, download URL and SHA-256, and whether rollback is supported. The catalogue has no download size, so **Check size** asks the vendor's download server | none: reads the catalogue files |
| Catalog | Vulnerability Catalog | Every CVE in the OESIS catalogue (about 120,000), searchable, with details and affected products | none: reads the catalogue files |
| Removal | AppRemover | The installed applications the SDK can uninstall silently, with an Uninstall action | 40000 |
| Developer | Console | Choose a category (All, Core, Posture, VAPM, AppRemover, Device, Advanced), a method and an application; run it; read the reply. The method and application lists sort alphabetically or by method id and signature id. Lists every method in the SDK documentation, with a link to each method's documentation | any |
| Developer | Build | The SDK engine build for Windows, macOS and Linux, the analog and compliance data dates, the licence expiry, and when updates were last checked for, in local time or GMT | 2 |
| Developer | Logs | The app's log of every SDK call, with search, and the SDK's own debug log | none |

**Help**, beside **Scan again**, opens a window with four tabs: what the tool is and how to use it, what each page shows, ideas for building the same features into your own product (each naming the pages and SDK calls behind it), and prompts to paste into Claude to learn the SDK or start an integration. The text is in `src/Oesis.Showcase/ViewModels/Help.cs`.

Every table sorts when you click a column heading, and its columns can be dragged to a new position or resized. `Ctrl+K` puts the cursor in the page search box at the top.

![Compliance](docs/compliance.png)

![Access policy](docs/access-policy.png)

![Applications](docs/applications.png)

## From a finding to its SDK call

The **SDK inspector** (top right) lists every call the app has made: the method, how long it took, the JSON request, the JSON reply, and the source file and method in `Oesis.Core` that made the call. Closing the inspector only hides it; calls are still recorded.

On the Vulnerabilities page, select a finding and press **Inspect SDK call** to open the inspector on the `GetProductVulnerability` call that reported it.

![A finding with the SDK inspector open](docs/finding-inspector.png)

The Console lets you run any method yourself:

![Console](docs/console.png)

## Licence and SDK errors

A problem with the SDK or the licence is shown in a red panel above every page, and the command line prints the same message and exits with code 1.

| Situation | What you see |
|-----------|--------------|
| `license.cfg`, `pass_key.txt` or both are missing | "No licence: ... not found in *folder*", naming the missing file and the folder |
| `license.cfg` is not a licence file | "*path* is not a valid OESIS licence file" |
| `pass_key.txt` is empty | "*path* is empty" |
| The pass key belongs to another licence | "The pass key does not match the licence (WAAPI_ERROR_LICENSE_MISMATCH, code -3)" |
| The SDK rejects the licence | "The SDK did not accept the licence (WAAPI_ERROR_LICENSE_MISSING, code -2)" |
| The licence has expired | "The licence has expired (code -8)", or after start-up "The licence expired on *date*. Expired for: *modules*" |
| The SDK files are missing | "The OESIS SDK was not found at *path*" |

The Build page shows when the licence runs out. Contact oem@opswat.com for an evaluation licence or a renewal.

## Opening from the last scan, updates and logs

- **Last scan.** The app saves every SDK reply of a scan and opens with it next time, so the pages are filled within seconds. It then scans again in the background and replaces what is on screen in one go when the new scan is complete. The status bar always says which scan you are looking at: "Saved scan from ..." or "Scanned ...".
- **Updates.** After the first scan, and then every hour, the app asks the download server how large `analog.zip` and `compliance.zip` are (an HTTP `HEAD` request, or a request for one byte where the server refuses `HEAD`) and compares the sizes with what was downloaded. Only when one has changed does it run the repository's SDK downloader and scan again. The Build page shows what the last check found. **Update SDK and data** runs the downloader at once. Files that have not changed are not downloaded again. If the update fails, the SDK already on the machine is used. `--no-update` turns the automatic checks off. See `Oesis.Core/SdkUpdater.cs`.
- **App log.** Every SDK call with its request and reply, plus updates and scans. It is always on and is kept to about 10 MB. The licence and pass key are never written to it.
- **SDK debug log (v4Debug).** The engine's own trace, which the SDK encrypts for OPSWAT support. It is off until you tick **SDK debug logging** on the Logs page, because it makes scans slower; it is kept to about 10 MB. The SDK reads this setting only in `wa_api_setup`, so on Windows ticking the box restarts the SDK and the change applies at once; on macOS and Linux it applies the next time the app starts.

The saved scan and the logs are in `%LOCALAPPDATA%\OesisShowcase` on Windows and `~/.local/share/OesisShowcase` on Linux and macOS.

## Actions that change the device

Scanning only reads information. These actions change the device, and each asks for confirmation first:

| Action | Page | What it does |
|--------|------|--------------|
| Install update | Applications | Downloads the installer, checks its SHA-256 against the SDK's value, then installs it (method 50301) |
| Roll back | Applications | Shown when the catalogue has an approved earlier version. Downloads and verifies that installer, uninstalls the current version (method 40000) and installs the earlier one (method 50301 with `enable_rollback`). Settings and data are not kept |
| Install selected update | BIOS and drivers | Downloads, verifies and installs a driver, BIOS or firmware update (method 50903) |
| Uninstall | AppRemover | Uninstalls the selected application (method 40000) |
| Run, for a method that is not read-only | Console | Sends the request you wrote |

All of them need the app to be run as Administrator (root on macOS and Linux).

## Command line

The same library, without a window:

```
dotnet run --project src/Oesis.Cli -- report                  # scan this device, print JSON
dotnet run --project src/Oesis.Cli -- invoke 100 signature=41 # call one method
dotnet run --project src/Oesis.Cli -- methods                 # list every SDK method by category
dotnet run --project src/Oesis.Cli -- update                  # download the latest SDK and analog.zip
dotnet run --project src/Oesis.Cli -- install 41              # show the update the SDK has for a product
dotnet run --project src/Oesis.Cli -- install 41 --yes        # download, verify and install it
```

## How it is built

```
src/
  Oesis.Core/          The SDK code. No UI, no dependencies. Copy this.
    OesisNative.cs       The four C functions exported by libwaapi
    OesisClient.cs       Setup, Invoke, Dispose; saves a scan's replies and can answer from them
    SdkLocation.cs       Finds the SDK, the licence and the catalogue files
    Licensing.cs         Licence expiry (method 2) and what each licence error means
    Products.cs          Method 0, 100
    Compliance.cs        Method 111
    Posture.cs           Method 1000, 1001, 1002, 1004, 1007, 1009 and an example policy
    Frameworks.cs        Maps the findings to PCI DSS controls (pass, fail or no data)
    AccessPolicy.cs      Device posture deciding access to a resource; reads sample-policy.json
    Vulnerabilities.cs   Method 50520, 50505
    Patching.cs          Method 50302, 50300, 50301
    Rollback.cs          Approved rollback versions and how to roll back
    Drivers.cs           Method 50900, 50901, 50902, 50903
    Removal.cs           Method 40000 (AppRemover)
    Browsers.cs          Method 2000
    DeviceInfo.cs        Method 1, 30001, 30003, 30006, 30011
    Catalog.cs           Reads the support chart: every supported product
    CentralizedDetection.cs  Server-side CVE matching from the catalogue files, no SDK call
    CentralizedOsDetection.cs  Server-side operating-system CVEs: Windows updates, macOS versions, Linux packages
    OsPatches.cs         Operating-system patches and CVEs on the endpoint
    OsScan.cs            One scan of the operating system: missing and installed patches, and its CVEs
    SdkFiles.cs          Which SDK files each module needs, engine against data
    PatchCatalog.cs      Reads the latest patch per product: version, date, URL, SHA-256
    CveCatalog.cs        Reads the catalogue's CVE file
    Methods.cs           Every SDK method, read from the SDK documentation and grouped by module
    BuildInfo.cs         Which SDK build and data are installed, and when last checked
    SdkUpdater.cs        Runs the SDK downloader to update the SDK and analog.zip
    OesisLog.cs          The log file, capped at about 10 MB
    ProcessExit.cs       Ends the process safely on macOS and Linux
  Oesis.Showcase/      The desktop app (Avalonia UI)
    ViewModels/MainViewModel.cs   Start here: Scan() is the order of SDK calls
    Views/*.axaml                 One file per page
    MainWindow.axaml              The shell: side bar, top bar, SDK inspector, status bar
    Palette.cs, App.axaml         Colours and shared styles
    Assets/                       Icons (Lucide, ISC licence), artwork, the offline world map
  Oesis.Cli/           The command-line tool
```

The whole SDK is one function that takes JSON and returns JSON:

```csharp
using var oesis = new OesisClient(SdkLocation.Find());
oesis.Setup();                                   // wa_api_setup with your licence

OesisCall call = oesis.Invoke(100, "GetVersion", // wa_api_invoke
    new JsonObject { ["signature"] = 41 });      // {"input": {"method": 100, "signature": 41}}

Console.WriteLine(call.ResponseJson);
```

Each capability file wraps calls like this in a named method, for example `oesis.GetVulnerabilities(signature)`. To add a method, copy one of them and change the method number and inputs. The full method list is in the [OESIS API documentation](https://software.opswat.com/OESIS_V4/api_documentation/).

If you integrate in C++, Go or Python, the JSON requests and replies are identical; use the SDK inspector or the Console page to see them.

## Which methods work with which product

Not every method works with every product. `GetRealTimeProtectionState` only makes sense for an antimalware product, `GetFirewallState` for a firewall, `GetEncryptionState` for a disk encryption product, `GetPlugins` for a browser. Calling a method on a product that does not support it returns an error code, not data.

The SDK's support chart (`moby.json`, shown on the Posture Catalog page) lists the methods each product signature answers, as `enabled_controls`. The Console uses it in both directions:

- Choose a method, and the note under the pickers says how many installed applications support it. Every installed application can still be chosen; tick **Only applications that support this method** to list only those.
- Tick **Only methods this application supports**, and the Method list shows only what the chosen application answers.

Some methods need Administrator (root on macOS and Linux) for some products and not for others; for example `GetLastScanTime` needs it for Windows Defender. The detailed support chart (`extract/<os>/docs/support_charts/raw_json.js`) records this per product and method as `admin_required`. The Posture Catalog marks those methods and the Console says whether the chosen method needs Administrator for the chosen application.

The operating system patch methods (`GetMissingPatches` and its siblings) belong to the Compliance module, so the Console lists them under both Posture and VAPM.

The VAPM methods (`GetProductVulnerability`, `GetLatestInstaller` and so on) are not listed per product in the chart, so they are offered for every application; the Patch Catalog page shows which products have CVE and patch coverage. In your own product, do the same as `Posture.cs`: pick products by category from `DetectProducts`, then call the methods for that category. The code that reads the chart is `Oesis.Core/Catalog.cs`, and the filter is `Supports` in `ViewModels/MainViewModel.cs`.

## Testing every page

The app tests itself, the same way on Windows, macOS and Linux:

```
dotnet run --project src/Oesis.Showcase -- --self-test results
```

(or `OesisShowcase --self-test results` with a downloaded build). It opens the real window, waits for the scan, visits every page, and compares what it sees with the expected results for the platform it is running on. It exits with 0 when every check passed, 1 when a check failed and 2 when the test could not run. It needs the SDK, the licence and the `extract` folder in place, as for a normal run. It skips the SDK update check and only reads: nothing is installed, removed or rolled back, and the one Console request it sends is `GetOSInfo`.

The `results` folder gets:

| File | What it is |
|------|------------|
| `report.txt` | One line per check, pass or FAIL with the reason. Read this first |
| `report.json` | The same, plus every value the test observed |
| `<page>.png` | A picture of every page, and `finding-inspector.png` |
| `page-text.json` | The text each page showed |

What it checks on every page: exactly one page is showing, it has a real size and some text, no text looks like a programming error (a type name, `NaN`, a binding expression), no table heading is cut off, and Avalonia logged no warning. On the Overview it checks that the numbers drawn are the numbers of the scan. Then the checks from the expected results: row counts, which details open, which SDK calls failed.

### Expected results per platform

The SDK does not support the same things everywhere, so each platform has its own file in `src/Oesis.Showcase/SelfTest/Expected/`, built into the app:

| File | Status |
|------|--------|
| `windows.json` | Verified on Windows 11, SDK 4.3.6960.0 |
| `linux.json` | Verified on Ubuntu 24.04, SDK 4.3.5785.0 |
| `macos.json` | Not verified: no Mac was available. It holds only the checks that do not depend on the platform |

What differs, as verified:

| | Windows | Linux |
|---|---------|-------|
| Security score (method 111) | A score out of 100 with its categories | No score: the SDK returns -11 and the card shows its message |
| Location (method 30011) | Found | Not found: the SDK returns -12 |
| BIOS and drivers | Installed drivers and BIOS facts | "Driver and firmware scanning is available on Windows only." |
| AppRemover | Some installed applications can be removed | None: the support chart lists no AppRemover products |
| SDK calls that may fail | 1002, 2000, 50300, 50902 | 111, 1007, 2000, 30011, 50300 |

A check is one line, for example `{ "id": "inventory.applications", "min": 1 }`. The rules are `equals`, `min`, `max`, `contains`, `notContains`, `matches`, `includes` and `subsetOf`; `note` is printed next to the result. To test against a file of your own, add `--expected my-file.json`. Values the test observed that no check covers are listed at the end of `report.txt`, which is where to start when filling in `macos.json`. The code is `SelfTest/SelfTest.cs`; to observe something new, add an `Observe(...)` line there and a check to each file.

## Giving a demo

- **Tour.** The **Tour** button in the top bar walks through ten stops in the order a demo tells the story: the score, why it is what it is, the SDK call behind a finding, what can be patched, the two detection modes, access decisions, the Console and what you would ship. Each stop opens its page, selects something worth showing and gives a line to say. The stops are `BuildTour` in `ViewModels/MainViewModel.Showcase.cs`; edit them to tell your own story.
- **Access policy that reacts.** Tick **Watch** on the Access policy page. The security products are asked again every 20 seconds, so turning off the firewall or real-time protection changes a decision while you talk.
- **Copy as code.** Select any call in the SDK inspector and copy it as C#, Python or C++.
- **Sizing sheet.** On the Build page, tick the modules a partner needs and choose **Copy sizing sheet** for the files, sizes and update schedule as text.

## Endpoint detection and centralized detection

There are two ways to find the CVEs of the applications on a device, and the app shows both.

| | Endpoint detection | Centralized detection |
|---|---|---|
| Where CVEs are matched | On the endpoint, inside the SDK | On your server, in your own code |
| On the endpoint | The SDK and its databases: `v2mod.dat` for applications, `wuov2.dat` and `wiv-lite.dat` for the operating system | The SDK only |
| SDK calls | `ConsumeOfflineVmodDatabase`, `LoadPatchDatabase`, `DetectProducts`, `GetVersion`, `GetProductVulnerability` | `DetectProducts`, `GetVersion`; for the operating system `GetOSInfo`, `GetMissingPatches`, `GetInstalledPatches` |
| What the endpoint sends | The finished result | A few kilobytes: applications and versions, the operating system and its updates |
| On the server | Nothing from OPSWAT | The catalogue files from `analog.zip`, refreshed daily |
| When a new CVE is published | Each endpoint needs the new database, then scans again | The server matches the inventories it already has |

Both pages draw the workflow as a picture (endpoint, your server, your database) and animate the part that is working while a run is in progress. The server and the database are emulated: the server steps run inside the app, and the database is a JSON file. Everything the emulated server writes is under `partner-server` in the app's data folder: the inventory it received, `ca-result.json` or `ea-result.json`, and `database/endpoint_vulnerabilities.json`.

Both modes cover the installed applications and the operating system.

- **Applications.** The server side is `Oesis.Core/CentralizedDetection.cs`, a C# version of `scan-ca-third-party.py` and `map_ca_third_party.py` in `tools/python-vapm-scanner/centralized-assessment`. Like the Python script, it compares versions by their numbers and skips CVEs that apply to one release channel only, so the two modes can differ for some products.
- **Operating system.** The endpoint side is `Oesis.Core/OsPatches.cs` and the server side is `Oesis.Core/CentralizedOsDetection.cs`, from `scan-ca-osdetails.py`, `scan-ea-osdetails.py` and `map_ca_osdetails.py`. On Windows the server follows the update history: CVEs fixed by the missing updates, less those fixed by updates they replace and by what is installed. It reads `kb_info.json` and `vuln_system_associations.json`; the second is about 1 GB and is read as a stream, a few megabytes at a time. The macOS (version ranges) and Linux (package versions) matching is ported too, but has only been run on Windows. Endpoint detection of operating-system CVEs is shown for Windows only.

The operating-system steps make live SDK calls (`GetMissingPatches` and `GetInstalledPatches` take about 20 seconds each, the endpoint's own OS lookup about a minute), so a run takes one to two minutes.

## Which files to deploy

The Build page lists the SDK files on this platform with their sizes and the modules that need them, and totals them for Posture, Patch and AppRemover. There are two kinds:

- **Engine files** are the SDK's code (`libwaapi` and the module libraries). OPSWAT releases them about every 2 weeks.
- **Data files** are what the engine knows: `libwaresource` and the `.dat` databases. OPSWAT publishes them about every 4 hours; fetch them at least daily.

The mapping of library to module is from the SDK documentation ("Binaries" in `docs/html/c_sdk.html`) and is in `Oesis.Core/SdkFiles.cs`.

## Operating-system patches on Linux

`GetMissingPatches` (method 1013) takes different options on Linux. On Windows `"timeout": 0` means no time limit; with APT (signature 200041) it means give up at once, and the reply is an empty list with return code 0. The app leaves `timeout` out on Linux and macOS and uses `"mode": 1`, which reads the package sources the machine already has and answers in a few seconds. `"mode": 0` gives the same packages with release dates, but fetches a changelog for every package and takes about three minutes for 136 packages. Root is not needed. See `OsPatches.PatchRequest`.

A Linux CVE names no KB number. Its fix is a newer package, so the OS Patches page sets each CVE beside the installed package it affects and shows the version the fix arrived in.

## Known SDK issue on macOS and Linux

Once `GetSecurityScore` (method 111) has run, the SDK engine cannot shut down normally on macOS and Linux: `wa_api_teardown` ends in SIGABRT, and skipping it gives SIGSEGV in libstdc++ as the process exits. The results are complete and correct; only the exit faults. The app and the CLI contain it the same way OESIS Lite does: on those platforms they do not tear the SDK down at exit, save what they need, and end the process with `_exit()`. See `Oesis.Core/ProcessExit.cs`. Windows is not affected.

## Platforms

The code is the same for Windows, macOS and Linux. The UI is [Avalonia](https://avaloniaui.net/) (MIT licence), restored from NuGet on first build. The icons are [Lucide](https://lucide.dev/) (ISC licence, in `Assets/icons/LICENSE.txt`). The location map is drawn from Natural Earth country outlines (public domain) bundled with the app, so no map service is contacted.

| Platform | Status |
|----------|--------|
| Windows x64 | Tested. The install, rollback and uninstall actions have been built but not run from the app |
| Linux x64 (Ubuntu 24.04) | Builds and runs; scans and the catalog pages have been checked |
| macOS | Builds from the same source; not yet tested |
