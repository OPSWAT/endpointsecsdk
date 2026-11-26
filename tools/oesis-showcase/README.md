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
2. Folders next to the app: `sdk/` for the SDK client files and `license/` for `license.cfg` and `pass_key.txt`. This is how a downloaded build is set up.
3. The repository layout: `OPSWAT-SDK/client/<os>/<arch>/` and `eval-license/` under the folder that contains the file `sdkroot`.

## Download a build

Self-contained builds need no .NET installation. Build them with:

```
dotnet publish src/Oesis.Showcase -c Release -r win-x64   --self-contained -p:PublishSingleFile=true -p:IncludeNativeLibrariesForSelfExtract=true -o dist/win-x64
dotnet publish src/Oesis.Showcase -c Release -r linux-x64 --self-contained -p:PublishSingleFile=true -p:IncludeNativeLibrariesForSelfExtract=true -o dist/linux-x64
```

Zip each `dist/<platform>` folder and attach it to a GitHub release. To use a build:

1. Unzip it.
2. Put the SDK client files for that platform in a folder `sdk` next to the app (the contents of `OPSWAT-SDK/client/windows/x64`, for example).
3. Put `license.cfg` and `pass_key.txt` in a folder `license` next to the app.
4. Start `OesisShowcase.exe` (Windows) or `./OesisShowcase` (Linux).

The builds contain no SDK and no licence. The catalog pages, the full Console method list and the Build page also need the SDK's `extract` folder; without it they say what is missing and the rest of the app works.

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
| Posture | Posture Catalog | The support chart: every product the SDK recognises, its categories, certification, the methods it answers and which of them need Administrator | none: reads the catalogue files |
| Vulnerability & patch | Applications | Installed products with categories, CVEs, the raw `GetProductVulnerability` and `GetLatestInstaller` replies, patch install, rollback, CSV export | 0, 100, 50505, 50300, 50301, 40000 |
| Vulnerability & patch | Vulnerabilities | Every CVE that applies to an installed version: installed version, finding and available update side by side, CVSS, EPSS, weakness, dates, fix, references, a link to tri.opswat.com, and "Inspect SDK call" | 50520, 50505 |
| Vulnerability & patch | BIOS and drivers | BIOS version, installed drivers with the patch available for each, and a button to install an update (Windows) | 50900, 50901, 50902, 50903 |
| Vulnerability & patch | Patch Catalog | The products the SDK can patch, remove or find CVEs in, with platform and category filters | none: reads the catalogue files |
| Vulnerability & patch | Vulnerability Catalog | Every CVE in the OESIS catalogue (about 120,000), searchable, with details and affected products | none: reads the catalogue files |
| Removal | AppRemover | The installed applications the SDK can uninstall silently, with an Uninstall action | 40000 |
| Developer | Console | Choose a category (Core, Posture, VAPM, AppRemover, Device, Advanced), a method and an application; run it; read the reply. Lists every method in the SDK documentation, with a link to each method's documentation | any |
| Developer | Build | The SDK engine build for Windows, macOS and Linux, the analog and compliance data dates, the licence expiry, and when updates were last checked for, in local time or GMT | 2 |
| Developer | Logs | The app's log of every SDK call, with search, and the SDK's own debug log | none |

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
- **Updates.** At launch, and when you press **Update SDK and data**, the app runs the repository's SDK downloader to fetch the latest SDK and `analog.zip`, then scans. Files that have not changed are not downloaded again. If the update fails, the SDK already on the machine is used. `--no-update` skips the check at launch.
- **App log.** Every SDK call with its request and reply, plus updates and scans. It is always on and is kept to about 10 MB. The licence and pass key are never written to it.
- **SDK debug log (v4Debug).** The engine's own trace, which the SDK encrypts for OPSWAT support. It is off until you tick **SDK debug logging** on the Logs page, because it makes scans slower; it is kept to about 10 MB.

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

- Choose a method, and the Application list shows only the installed applications that support it.
- Tick **Only methods this application supports**, and the Method list shows only what the chosen application answers.

Some methods need Administrator (root on macOS and Linux) for some products and not for others; for example `GetLastScanTime` needs it for Windows Defender. The detailed support chart (`extract/<os>/docs/support_charts/raw_json.js`) records this per product and method as `admin_required`. The Posture Catalog marks those methods and the Console says whether the chosen method needs Administrator for the chosen application.

The operating system patch methods (`GetMissingPatches` and its siblings) belong to the Compliance module, so the Console lists them under both Posture and VAPM.

The VAPM methods (`GetProductVulnerability`, `GetLatestInstaller` and so on) are not listed per product in the chart, so they are offered for every application; the Patch Catalog page shows which products have CVE and patch coverage. In your own product, do the same as `Posture.cs`: pick products by category from `DetectProducts`, then call the methods for that category. The code that reads the chart is `Oesis.Core/Catalog.cs`, and the filter is `Supports` in `ViewModels/MainViewModel.cs`.

## Known SDK issue on macOS and Linux

Once `GetSecurityScore` (method 111) has run, the SDK engine cannot shut down normally on macOS and Linux: `wa_api_teardown` ends in SIGABRT, and skipping it gives SIGSEGV in libstdc++ as the process exits. The results are complete and correct; only the exit faults. The app and the CLI contain it the same way OESIS Lite does: on those platforms they do not tear the SDK down at exit, save what they need, and end the process with `_exit()`. See `Oesis.Core/ProcessExit.cs`. Windows is not affected.

## Platforms

The code is the same for Windows, macOS and Linux. The UI is [Avalonia](https://avaloniaui.net/) (MIT licence), restored from NuGet on first build. The icons are [Lucide](https://lucide.dev/) (ISC licence, in `Assets/icons/LICENSE.txt`). The location map is drawn from Natural Earth country outlines (public domain) bundled with the app, so no map service is contacted.

| Platform | Status |
|----------|--------|
| Windows x64 | Tested. The install, rollback and uninstall actions have been built but not run from the app |
| Linux x64 (Ubuntu 24.04) | Builds and runs; scans and the catalog pages have been checked |
| macOS | Builds from the same source; not yet tested |
