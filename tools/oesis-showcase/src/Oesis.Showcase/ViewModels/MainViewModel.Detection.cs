using System.Collections.ObjectModel;
using System.Diagnostics;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Windows.Input;
using Avalonia.Media;
using Oesis.Core;

namespace Oesis.Showcase.ViewModels;

/// <summary>One step of a detection run, shown as a line that goes from waiting to running to done.</summary>
public sealed class StepRow(int number, int stage, string where, string title, string explains, string script = "") : ObservableObject
{
    public int Number { get; } = number;
    /// <summary>Which part of the workflow picture lights up: 1 endpoint, 2 sending, 3 server, 4 database.</summary>
    public int Stage { get; } = stage;
    /// <summary>"Endpoint", "Network", "Server" or "Database": where this step happens.</summary>
    public string Where { get; } = where;
    public string Title { get; } = title;
    public string Explains { get; } = explains;
    /// <summary>The script a partner's server would run for this step, or the SDK method on the endpoint.</summary>
    public string Script { get; } = script;
    public bool HasScript => Script != "";
    public IBrush WhereBrush => Where switch { "Server" or "Database" => Palette.Accent, "Network" => Palette.Warning, _ => Palette.Good };

    private string _state = "Waiting";
    public string State
    {
        get => _state;
        set { Set(ref _state, value); Changed(nameof(StateBrush)); Changed(nameof(Mark)); }
    }
    public IBrush StateBrush => State switch
    {
        "Done" => Palette.Good, "Running" => Palette.Accent, "Failed" => Palette.Bad, _ => Palette.Muted,
    };
    public string Mark => State switch { "Done" => "✓", "Running" => "●", "Failed" => "✕", _ => "○" };

    private string _result = "";
    /// <summary>What the step found, with real numbers from this device.</summary>
    public string Result { get => _result; set => Set(ref _result, value); }

    private string _took = "";
    public string Took { get => _took; set => Set(ref _took, value); }
}

/// <summary>One application, with the CVE count each detection mode found for it.</summary>
public sealed class DetectionRow(string name, int signature, int productId) : ObservableObject
{
    public string Name { get; } = name;
    public int Signature { get; } = signature;
    public int ProductId { get; } = productId;

    private string _version = "";
    public string Version { get => _version; set => Set(ref _version, value); }

    private int? _endpoint, _central;
    public int? EndpointCves { get => _endpoint; set { Set(ref _endpoint, value); Changed(nameof(Compared)); } }
    public int? CentralCves { get => _central; set { Set(ref _central, value); Changed(nameof(Compared)); } }

    private string _latest = "", _patch = "";
    public string Latest { get => _latest; set => Set(ref _latest, value); }
    /// <summary>"Missing", "Current" or "" when the patch catalogue does not list the product.</summary>
    public string Patch { get => _patch; set => Set(ref _patch, value); }

    public string Compared =>
        EndpointCves is not { } endpoint || CentralCves is not { } central ? "" :
        endpoint == central ? "Same" :
        central > endpoint ? $"Server +{central - endpoint}" : $"Endpoint +{endpoint - central}";
}

/// <summary>One missing operating-system update, with the CVEs each detection mode says it would remove.</summary>
public sealed class OsPatchRow(string kb) : ObservableObject
{
    public string Kb { get; } = "KB" + kb;

    private string _title = "";
    public string Title { get => _title; set => Set(ref _title, value); }

    private int? _endpoint, _central;
    public int? EndpointCves { get => _endpoint; set => Set(ref _endpoint, value); }
    public int? CentralCves { get => _central; set => Set(ref _central, value); }
}

/// <summary>One file a detection mode needs, for the "Files needed" lists.</summary>
public sealed record NeededFile(string Where, string Name, long Bytes, string Kind, string Purpose)
{
    public string Size => Bytes >= 1048576 ? $"{Bytes / 1048576.0:F1} MB" : $"{Bytes / 1024.0:F0} KB";
}

// The two detection pages: Endpoint Detection and Centralized Detection. Both find the CVEs of
// the installed applications and end with the result in a database; they differ in where the
// OPSWAT data sits and where the CVEs are matched. Each page runs its steps one at a time and
// lights up the matching part of the workflow picture (WorkflowDiagram.cs).
//
// The work itself is in Oesis.Core: Vulnerabilities.cs (endpoint) and CentralizedDetection.cs
// (server). The "server" and the "database" are emulated here: the server steps run in this
// app, and the database is a JSON file in the app's data folder.
public sealed partial class MainViewModel
{
    public ObservableCollection<StepRow> EndpointSteps { get; } = [];
    public ObservableCollection<StepRow> CentralSteps { get; } = [];
    public ObservableCollection<DetectionRow> DetectionRows { get; } = [];
    /// <summary>The missing operating-system updates either mode found.</summary>
    public ObservableCollection<OsPatchRow> OsPatchRows { get; } = [];

    private const int OsRow = -1; // the operating system's line in the comparison table

    private string _osWorking = "Run either detection to see the operating system's CVEs and missing updates.";
    /// <summary>How the server reached its answer for the operating system.</summary>
    public string OsWorking { get => _osWorking; private set => Set(ref _osWorking, value); }

    private DetectionRow OsDetectionRow(string name, string version)
    {
        DetectionRow? row = DetectionRows.FirstOrDefault(r => r.Signature == OsRow);
        if (row is null) DetectionRows.Insert(0, row = new DetectionRow("Operating system", OsRow, 0));
        row.Version = version;
        return row;
    }

    private OsPatchRow OsPatch(string kb, string title)
    {
        OsPatchRow? row = OsPatchRows.FirstOrDefault(r => r.Kb == "KB" + kb);
        if (row is null) OsPatchRows.Add(row = new OsPatchRow(kb));
        if (title != "" && (row.Title == "" || row.Title.StartsWith("Cumulative update KB"))) row.Title = title;
        return row;
    }

    /// <summary>What must be on the endpoint for endpoint detection.</summary>
    public ObservableCollection<NeededFile> EndpointModeFiles { get; } = [];
    /// <summary>What must be on the endpoint, and on the server, for centralized detection.</summary>
    public ObservableCollection<NeededFile> CentralModeFiles { get; } = [];

    public ICommand RunEndpointDetectionCommand => new RelayCommand(() => _ = RunEndpointDetectionAsync());
    public ICommand RunCentralDetectionCommand => new RelayCommand(() => _ = RunCentralDetectionAsync());
    public ICommand OpenPartnerServerFolderCommand => new RelayCommand(() =>
    {
        Directory.CreateDirectory(PartnerServerFolder);
        OpenFolder(PartnerServerFolder);
    });

    /// <summary>Where the emulated partner server keeps its consolidated results and its database.</summary>
    public static string PartnerServerFolder => Path.Combine(OesisLog.DataFolder, "partner-server");

    private bool _isDetecting;
    public bool IsDetecting { get => _isDetecting; private set => Set(ref _isDetecting, value); }

    // Which part of each page's picture is active: 0 none, 1 endpoint, 2 sending, 3 server, 4 database, 5 finished.
    private int _endpointStage, _centralStage;
    public int EndpointStage { get => _endpointStage; private set => Set(ref _endpointStage, value); }
    public int CentralStage { get => _centralStage; private set => Set(ref _centralStage, value); }

    private WorkflowFacts _workflowFacts = new();
    public WorkflowFacts WorkflowFacts { get => _workflowFacts; private set => Set(ref _workflowFacts, value); }

    private string _endpointSummary = "Not run yet. The counts in the table are from the last scan.";
    public string EndpointSummary { get => _endpointSummary; private set => Set(ref _endpointSummary, value); }

    private string _centralSummary = "Not run yet. Run it to see the inventory collected, then your server and the database work through their steps.";
    public string CentralSummary { get => _centralSummary; private set => Set(ref _centralSummary, value); }

    private string _endpointFilesTotal = "", _centralFilesTotal = "";
    public string EndpointFilesTotal { get => _endpointFilesTotal; private set => Set(ref _endpointFilesTotal, value); }
    public string CentralFilesTotal { get => _centralFilesTotal; private set => Set(ref _centralFilesTotal, value); }

    private string _inventoryJson = "";
    /// <summary>The small file the endpoint would send to the server.</summary>
    public string InventoryJson { get => _inventoryJson; private set => Set(ref _inventoryJson, value); }

    /// <summary>Fills the comparison table and the file lists. Called when a scan has finished.</summary>
    private void ShowDetectionRows()
    {
        var known = DetectionRows.ToDictionary(row => row.Signature);
        DetectionRows.Clear();
        if (known.TryGetValue(OsRow, out DetectionRow? os)) DetectionRows.Add(os); // the operating system stays on top
        foreach (ProductRow product in Products)
        {
            // Keep what a centralized run found for this application, so the two stay side by side.
            DetectionRow row = known.GetValueOrDefault(product.Product.Signature)
                ?? new DetectionRow(product.Name, product.Product.Signature, product.Product.ProductId);
            row.Version = product.Version;
            row.EndpointCves = product.Cves.Count;
            DetectionRows.Add(row);
        }
        if (EndpointSteps.Count == 0) ResetEndpointSteps();
        if (CentralSteps.Count == 0) ResetCentralSteps();
        ShowDetectionFiles();
    }

    /// <summary>Lists the files each mode needs, with their sizes, and puts the totals in the picture.</summary>
    private void ShowDetectionFiles()
    {
        try
        {
            SdkLocation sdk = SdkLocation.Find();
            IReadOnlyList<SdkFile> files = SdkFiles.Read(sdk);
            var catalogue = SdkFiles.ServerCatalogue(sdk);

            static string Kind(SdkFile file) => file.IsData ? "Data, every 4 hours" : "Engine, every 2 weeks";
            static string Megabytes(long bytes) => bytes >= 1073741824 ? $"{bytes / 1073741824.0:F1} GB" : $"{bytes / 1048576.0:F0} MB";

            // Endpoint detection has two parts with very different sizes: third-party applications,
            // and the Windows operating system detected offline from wuov2.dat and wiv-lite.dat.
            EndpointModeFiles.Clear();
            foreach (SdkFile file in files.Where(f => f.ForEndpointDetection).OrderBy(f => f.OsData))
                EndpointModeFiles.Add(new NeededFile(
                    file.OsData ? "Windows OS, offline" : file.VulnerabilityFull ? "Third-party applications" : "Both",
                    file.Name, file.Bytes, Kind(file), file.Purpose));

            CentralModeFiles.Clear();
            foreach (SdkFile file in files.Where(f => f.ForCentralizedDetection))
                CentralModeFiles.Add(new NeededFile("Endpoint", file.Name, file.Bytes, Kind(file), file.Purpose));
            foreach (var file in catalogue)
                CentralModeFiles.Add(new NeededFile("Server", file.Name, file.Bytes, "Catalogue, daily", file.Purpose));

            long endpointMode = files.Where(f => f.ForEndpointDetection).Sum(f => f.Bytes);
            long endpointData = files.Where(f => f.ForEndpointDetection && f.IsData).Sum(f => f.Bytes);
            long centralMode = files.Where(f => f.ForCentralizedDetection).Sum(f => f.Bytes);
            long centralData = files.Where(f => f.ForCentralizedDetection && f.IsData).Sum(f => f.Bytes);
            long server = catalogue.Sum(f => f.Bytes);

            long osOffline = files.Where(f => f.ForEndpointDetection && f.OsData).Sum(f => f.Bytes);
            long thirdParty = endpointMode - osOffline;
            long thirdPartyData = endpointData - osOffline;

            EndpointFilesTotal = $"Third-party application detection: {Megabytes(thirdParty)} on the endpoint ({Megabytes(thirdParty - thirdPartyData)} engine, " +
                                 $"{Megabytes(thirdPartyData)} data). Windows offline OS detection adds {Megabytes(osOffline)} of data " +
                                 $"({string.Join(", ", files.Where(f => f.ForEndpointDetection && f.OsData).Select(f => f.Name))}). " +
                                 $"Both together: {Megabytes(endpointMode)}. Nothing on the server.";
            CentralFilesTotal = $"{Megabytes(centralMode)} on the endpoint when the SDK collects the inventory ({Megabytes(centralData)} of it data), " +
                                $"or nothing when you supply an inventory you already have. {Megabytes(server)} of catalogue files on the server.";

            WorkflowFacts = WorkflowFacts with
            {
                EndpointThirdParty = Megabytes(thirdParty),
                EndpointOsOffline = Megabytes(osOffline),
                EndpointFilesForCentralMode = Megabytes(centralMode),
                ServerCatalogue = Megabytes(server),
            };
        }
        catch (Exception problem) when (problem is OesisException or IOException)
        {
            EndpointFilesTotal = CentralFilesTotal = $"The SDK files could not be listed: {problem.Message}";
        }
    }

    // ---- Endpoint detection -------------------------------------------------------------

    private void ResetEndpointSteps()
    {
        EndpointSteps.Clear();
        EndpointSteps.Add(new StepRow(1, 1, "Endpoint", "Load the vulnerability database",
            "v2mod.dat must be on the endpoint and kept up to date.", "ConsumeOfflineVmodDatabase (50520)"));
        EndpointSteps.Add(new StepRow(2, 1, "Endpoint", "Detect the installed applications",
            "Lists every supported application on the device.", "DetectProducts (0)"));
        EndpointSteps.Add(new StepRow(3, 1, "Endpoint", "Read each version",
            "Once per application.", "GetVersion (100)"));
        EndpointSteps.Add(new StepRow(4, 1, "Endpoint", "Match the CVEs on the endpoint",
            "Once per application. The SDK matches the version against the database it loaded. This is the calculation.",
            "GetProductVulnerability (50505)"));
        EndpointSteps.Add(new StepRow(5, 1, "Endpoint", "Load the OS databases",
            "The OS patch and OS vulnerability databases must also be on the endpoint.",
            "LoadPatchDatabase (50302) wuov2.dat,  ConsumeOfflineVmodDatabase (50520) wiv-lite.dat"));
        EndpointSteps.Add(new StepRow(6, 1, "Endpoint", "Match the OS CVEs on the endpoint",
            "Asked of the Windows Update Agent (signature 1103). The SDK checks the installed updates itself; this can take a minute.",
            "GetProductVulnerability (50505)"));
        EndpointSteps.Add(new StepRow(7, 2, "Network", "Send the finished result to your server",
            "The endpoint already has the full answer. Your agent sends it over its own channel; in this demo nothing leaves the device."));
        EndpointSteps.Add(new StepRow(8, 3, "Server", "Consolidate",
            "Your server only receives and stores: it needs no OPSWAT data. Here it writes the result file your database loader reads.",
            "your ingest script  ->  ea-result.json"));
        EndpointSteps.Add(new StepRow(9, 4, "Database", "Store in your database",
            "One row per application. In this demo the database is a JSON file.", "database/endpoint_vulnerabilities.json"));
    }

    /// <summary>Runs endpoint detection again with live SDK calls, one step at a time.</summary>
    public async Task RunEndpointDetectionAsync()
    {
        if (IsDetecting || IsBusy) return;
        if (_oesis is not { } oesis)
        {
            EndpointSummary = "The SDK is not running, so this cannot be run now. Use Scan again first.";
            return;
        }

        IsDetecting = IsBusy = true;
        ResetEndpointSteps();
        void At(int stage) => EndpointStage = stage;
        try
        {
            await Step(EndpointSteps[0], At, () =>
                oesis.LoadVulnerabilityDatabase()
                    ? $"v2mod.dat loaded: {new FileInfo(oesis.Sdk.DataFile("v2mod.dat")).Length / 1048576.0:F0} MB on this endpoint"
                    : throw new OesisException("The SDK could not load v2mod.dat."));

            IReadOnlyList<Product> products = [];
            await Step(EndpointSteps[1], At, () =>
            {
                products = oesis.Detect();
                return $"{products.Count} applications";
            });

            var versions = new Dictionary<int, string>();
            await Step(EndpointSteps[2], At, () =>
            {
                foreach (Product product in products) versions[product.Signature] = oesis.GetVersion(product.Signature);
                return $"{products.Count} GetVersion calls";
            });

            var found = new Dictionary<int, string[]>();
            var all = new HashSet<string>();
            await Step(EndpointSteps[3], At, () =>
            {
                foreach (Product product in products)
                {
                    // The OS updater's CVEs are the operating system's: steps 5 and 6 ask for them.
                    found[product.Signature] = product.Signature == OsPatches.WindowsUpdateAgent
                        ? [] : oesis.GetVulnerabilities(product.Signature).Cves.Select(c => c.Id).ToArray();
                    all.UnionWith(found[product.Signature]);
                }
                return $"{products.Count} GetProductVulnerability calls, {all.Count:N0} distinct CVEs";
            });

            // The operating system: the same question, asked of the Windows Update Agent.
            IReadOnlyList<OsCve>? osCves = null; // null: not done on this platform
            OperatingSystemInfo? osInfo = null;
            bool windows = OperatingSystem.IsWindows();
            await Step(EndpointSteps[4], At, () =>
            {
                if (!windows) return "Shown for Windows only in this app";
                if (!oesis.LoadOsDatabases()) throw new OesisException("wuov2.dat or wiv-lite.dat could not be loaded.");
                long bytes = new FileInfo(oesis.Sdk.DataFile("wuov2.dat")).Length + new FileInfo(oesis.Sdk.DataFile("wiv-lite.dat")).Length;
                return $"wuov2.dat and wiv-lite.dat loaded: {bytes / 1048576.0:F0} MB on this endpoint";
            });
            await Step(EndpointSteps[5], At, () =>
            {
                if (!windows) return "Shown for Windows only in this app";
                osInfo = oesis.GetOperatingSystem();
                osCves = oesis.GetOsVulnerabilities();
                oesis.LoadPatchDatabase(); // put the application patch database back for the other pages
                string[] kbs = [.. osCves.SelectMany(c => c.FixedByKbs).Distinct().Order()];
                return $"{osCves.Count:N0} operating-system CVEs" + (kbs.Length == 0 ? "" : $", fixed by KB{string.Join(", KB", kbs)}");
            });
            if (osCves is not null) all.UnionWith(osCves.Select(c => c.Id));

            // The result as the endpoint would send it: one entry per application, and the operating system.
            var rows = products.Select(p => ResultRow(p.Signature, p.ProductId, p.Name, versions.GetValueOrDefault(p.Signature, ""),
                                                      found[p.Signature], latest: null, patchMissing: null)).ToList();
            if (osCves is not null)
                rows.Insert(0, ResultRow(OsPatches.WindowsUpdateAgent, 0, $"{osInfo?.Name} (operating system)", osInfo?.Build ?? "",
                                         osCves.Select(c => c.Id), latest: null, patchMissing: null));
            string result = ResultFile("endpoint", "GetProductVulnerability on the endpoint (v2mod.dat, wiv-lite.dat)", [.. rows], all.Count);
            string size = $"{Encoding.UTF8.GetByteCount(result) / 1024.0:F0} KB";

            await Step(EndpointSteps[6], At, () => $"{size} of results would be sent");
            WorkflowFacts = WorkflowFacts with { EndpointResult = size };

            await Step(EndpointSteps[7], At, () => $"Wrote {SaveOnServer("ea-result.json", result)}");
            await Step(EndpointSteps[8], At, () => $"{StoreInDatabase("endpoint", [.. rows])} rows stored");

            if (osCves is not null)
            {
                OsDetectionRow(osInfo?.Name ?? "Windows", osInfo?.Build ?? "").EndpointCves = osCves.Count;
                foreach (OsPatchRow row in OsPatchRows) row.EndpointCves = 0;
                foreach (var kb in osCves.SelectMany(c => c.FixedByKbs.Select(k => (Kb: k, c.Id))).GroupBy(x => x.Kb))
                    OsPatch(kb.Key, $"Security update KB{kb.Key}").EndpointCves = kb.Count();
            }

            foreach (DetectionRow row in DetectionRows)
            {
                if (versions.TryGetValue(row.Signature, out string? version)) row.Version = version;
                if (found.TryGetValue(row.Signature, out string[]? cves)) row.EndpointCves = cves.Length;
            }
            int vulnerable = found.Count(f => f.Value.Length > 0);
            EndpointSummary = $"Run at {DateTime.Now:T}: {all.Count:N0} distinct CVEs: {vulnerable} of {products.Count} applications have some" +
                              (osCves is null ? "" : $", and the operating system has {osCves.Count:N0}") +
                              ". All matched on the endpoint; the server only stored the result.";
            WorkflowFacts = WorkflowFacts with { EndpointDatabase = $"{rows.Count} rows, {all.Count:N0} CVEs stored" };
            EndpointStage = 5;
            ShowDetectionDifference();
        }
        catch (Exception problem) when (problem is OesisException or IOException)
        {
            EndpointSummary = $"Endpoint detection stopped: {problem.Message}";
            EndpointStage = 0;
        }
        finally
        {
            IsDetecting = IsBusy = false;
        }
    }

    // ---- Centralized detection ----------------------------------------------------------

    private void ResetCentralSteps()
    {
        // The server steps name the script and function that do the same work in
        // tools/python-vapm-scanner/centralized-assessment, which this C# code was written from.
        CentralSteps.Clear();
        CentralSteps.Add(new StepRow(1, 1, "Endpoint", "Detect the installed applications (optional)",
            "Steps 1 to 3 collect the inventory with the SDK, without a vulnerability database. They are optional: if you already have an " +
            "inventory of applications and versions, the server can start from that. It needs the catalogue's product ids, which products.json lists by name.",
            "DetectProducts (0)"));
        CentralSteps.Add(new StepRow(2, 1, "Endpoint", "Read each version (optional)",
            "Once per application.", "GetVersion (100)"));
        CentralSteps.Add(new StepRow(3, 1, "Endpoint", "Read the OS and its updates (optional)",
            "Live SDK calls: the OS, and the missing and installed updates the Windows Update Agent reports. No database is loaded. About 40 seconds.",
            "GetOSInfo (1),  GetMissingPatches (1013),  GetInstalledPatches (1023)"));
        CentralSteps.Add(new StepRow(4, 1, "Endpoint", "Build the inventory",
            "A small JSON file: the applications with their versions, and the OS with its updates. It contains no CVE data.",
            "scan-ca-endpoint-result.json"));
        CentralSteps.Add(new StepRow(5, 2, "Network", "Send the inventory to your server",
            "Your agent sends it over its own channel. In this demo both halves run in this app, so nothing leaves the device."));
        CentralSteps.Add(new StepRow(6, 3, "Server", "Load the vulnerability catalogue",
            "Every CVE with the products and version ranges it affects. A server reads it once and keeps it in memory.",
            "map_ca_third_party.py: build_pid_index()  <-  vuln_associations.json"));
        CentralSteps.Add(new StepRow(7, 3, "Server", "Match each application to its CVEs",
            "A CVE applies when the product id matches, the signature is in scope and the version is inside an affected range. This is the calculation.",
            "map_ca_third_party.py: cves_for_product()"));
        CentralSteps.Add(new StepRow(8, 3, "Server", "Look up the severity",
            "The details of each CVE: severity, CVSS, EPSS, dates and references.",
            "map_ca_third_party.py: build_cve_index()  <-  cves.json"));
        CentralSteps.Add(new StepRow(9, 3, "Server", "Find the latest versions",
            "The latest version of each product tells whether a patch is missing.",
            "map_ca_third_party.py: build_patch_indexes()  <-  patch_associations.json, patch_aggregation.json"));
        CentralSteps.Add(new StepRow(10, 3, "Server", "Load the OS catalogue",
            "The Windows update history (which update replaces which, what each build contains) and, from a 1 GB file, which CVEs each update fixes.",
            "map_ca_osdetails.py: load_kb_info_for_os(), build_kb_to_cves()  <-  kb_info.json, vuln_system_associations.json"));
        CentralSteps.Add(new StepRow(11, 3, "Server", "Work out the OS CVEs",
            "CVEs fixed by the missing updates, less those fixed by updates they replace and by what is installed. This is the calculation.",
            "map_ca_osdetails.py: detect_windows_cves()"));
        CentralSteps.Add(new StepRow(12, 3, "Server", "Consolidate",
            "One result file for the endpoint, in the same layout as endpoint detection produces.",
            "scan-ca.py  ->  ca-result.json"));
        CentralSteps.Add(new StepRow(13, 4, "Database", "Store in your database",
            "One row per application. In this demo the database is a JSON file.", "database/endpoint_vulnerabilities.json"));
    }

    /// <summary>
    /// Runs centralized detection one step at a time. The endpoint half uses the applications
    /// and versions of the last scan; the server half reads the catalogue files, with no SDK call.
    /// </summary>
    public async Task RunCentralDetectionAsync()
    {
        if (IsDetecting) return;
        IsDetecting = true;
        ResetCentralSteps();
        void At(int stage) => CentralStage = stage;
        try
        {
            SdkLocation sdk = SdkLocation.Find();
            ProductRow[] scanned = [.. Products];

            // -- On the endpoint --
            await Step(CentralSteps[0], At, () => $"{scanned.Length} applications (from the last scan)");
            await Step(CentralSteps[1], At, () => $"{scanned.Count(p => p.Version != "")} versions read");

            // The operating system needs live SDK calls: the scan on the other pages does not make them.
            OsDetails? os = null;
            OesisClient? sdkClient = _oesis;
            await Step(CentralSteps[2], At, () =>
            {
                if (sdkClient is null) return "Skipped: the SDK is not running. Use Scan again, then run this again";
                os = sdkClient.ReadOsDetails();
                return $"{os.Name}, build {os.Build}: {os.Agents.Sum(a => a.MissingPatches.Count)} missing and " +
                       $"{os.Agents.Sum(a => a.InstalledPatches.Count)} installed updates reported";
            });

            EndpointInventory inventory = null!;
            string json = "", size = "";
            await Step(CentralSteps[3], At, () =>
            {
                inventory = new EndpointInventory(CentralizedDetection.OsType, scanned
                    .Select(p => new InventoryProduct(p.Product.Signature, p.Product.ProductId, p.Name, p.Vendor, p.Version))
                    .ToArray());
                // The two halves in one file, as scan-ca-endpoint.py writes it.
                json = new JsonObject
                {
                    ["third_party"] = JsonNode.Parse(inventory.ToJson()),
                    ["osdetails"] = os?.ToJson(),
                }.ToJsonString(Indented);
                size = $"{Encoding.UTF8.GetByteCount(json) / 1024.0:F1} KB";
                return $"{size} of JSON";
            });
            InventoryJson = json;
            WorkflowFacts = WorkflowFacts with { Inventory = size };

            await Step(CentralSteps[4], At, () => $"{size} would leave the device. Received as {SaveOnServer("scan-ca-endpoint-result.json", json)}");

            // -- On your server --
            VulnIndex vulnerabilities = null!;
            await Step(CentralSteps[5], At, () =>
            {
                vulnerabilities = CentralizedDetection.LoadVulnerabilityIndex(sdk, inventory.OsType)
                    ?? throw new OesisException("vuln_associations.json was not found. Run the SDK downloader to get OPSWAT-SDK/extract/analog.");
                return $"{vulnerabilities.FileBytes / 1048576.0:F0} MB read: {vulnerabilities.Associations:N0} associations for this operating system, " +
                       $"covering {vulnerabilities.ByProductId.Count:N0} products";
            });

            MappedProduct[] mapped = [];
            var distinct = new HashSet<string>();
            await Step(CentralSteps[6], At, () =>
            {
                mapped = inventory.Products.Select(p => CentralizedDetection.Map(p, vulnerabilities, null)).ToArray();
                foreach (MappedProduct product in mapped) distinct.UnionWith(product.Cves);
                return $"{distinct.Count:N0} distinct CVEs in {mapped.Count(m => m.Cves.Count > 0)} of {mapped.Length} applications";
            });

            await Step(CentralSteps[7], At, () =>
            {
                Dictionary<string, string> severities = CentralizedDetection.LoadSeverities(sdk, distinct);
                if (severities.Count == 0) return distinct.Count == 0 ? "No CVEs to look up" : "cves.json was not found, so no severities";
                return string.Join(",  ", severities.Values
                    .GroupBy(severity => severity)
                    .OrderByDescending(group => group.Count())
                    .Select(group => $"{group.Count():N0} {group.Key.ToLowerInvariant()}"));
            });

            await Step(CentralSteps[8], At, () =>
            {
                LatestVersionIndex? patches = CentralizedDetection.LoadLatestVersions(sdk);
                if (patches is null) return "The patch files were not found, so no latest versions";
                mapped = mapped.Select(m => CentralizedDetection.Map(m.Product, vulnerabilities, patches)).ToArray();
                return $"{mapped.Count(m => m.PatchMissing == true)} applications are behind the latest version, " +
                       $"{mapped.Count(m => m.LatestVersion != "")} are in the patch catalogue";
            });

            // The operating system, on the server.
            KbInfo? kbInfo = null;
            OsAssociations? associations = null;
            OsDetectionResult? osResult = null;
            await Step(CentralSteps[9], At, () =>
            {
                if (os is null) return "Skipped: the endpoint sent no operating-system details";
                kbInfo = CentralizedOsDetection.LoadKbInfo(sdk, os.OsId);
                associations = CentralizedOsDetection.LoadAssociations(sdk, os)
                    ?? throw new OesisException("vuln_system_associations.json was not found. Run the SDK downloader to get OPSWAT-SDK/extract/analog.");
                return $"{associations.FileBytes / 1048576.0:F0} MB read: {associations.Records:N0} records for this platform" +
                       (os.OsType == 1 ? $", {associations.CvesByKb.Count:N0} updates with CVEs for this Windows release, " +
                                         $"{kbInfo?.KbsByBuild.Count ?? 0:N0} builds in the update history" : "");
            });
            await Step(CentralSteps[10], At, () =>
            {
                if (os is null || associations is null) return "Skipped";
                osResult = CentralizedOsDetection.Detect(os, kbInfo, associations);
                distinct.UnionWith(osResult.Cves);
                return $"{osResult.Cves.Count:N0} operating-system CVEs" +
                       (osResult.MissingPatches.Count == 0 ? "" : $", removed by KB{string.Join(", KB", osResult.MissingPatches.Select(p => p.Kb))}");
            });

            JsonObject[] rows = [];
            await Step(CentralSteps[11], At, () =>
            {
                var list = mapped.Select(m => ResultRow(m.Product.SignatureId, m.Product.ProductId, m.Product.Name, m.Product.Version,
                                                        m.Cves, m.LatestVersion, m.PatchMissing)).ToList();
                if (os is not null && osResult is not null)
                    list.Insert(0, ResultRow(os.Agents.FirstOrDefault()?.Signature ?? OsPatches.WindowsUpdateAgent, 0, $"{os.Name} (operating system)", os.Build != "" ? os.Build : os.Version,
                                             osResult.Cves, latest: null, patchMissing: osResult.MissingPatches.Count > 0));
                rows = [.. list];
                string result = ResultFile("centralized", "Analog catalogue on the server (vuln_associations, vuln_system_associations, kb_info)", rows, distinct.Count);
                return $"Wrote {SaveOnServer("ca-result.json", result)}";
            });

            await Step(CentralSteps[12], At, () => $"{StoreInDatabase("centralized", rows)} rows stored");

            if (os is not null && osResult is not null)
            {
                OsDetectionRow(os.Name, os.Build != "" ? os.Build : os.Version).CentralCves = osResult.Cves.Count;
                foreach (OsPatchRow row in OsPatchRows) row.CentralCves = 0;
                foreach (OsMissingPatch patch in osResult.MissingPatches) OsPatch(patch.Kb, patch.Title).CentralCves = patch.Cves.Count;
                OsWorking = string.Join("\n", osResult.Working);
            }

            var bySignature = mapped.ToDictionary(m => m.Product.SignatureId);
            foreach (DetectionRow row in DetectionRows)
            {
                if (!bySignature.TryGetValue(row.Signature, out MappedProduct? found)) continue;
                row.CentralCves = found.Cves.Count;
                row.Latest = found.LatestVersion;
                row.Patch = found.PatchMissing switch { true => "Missing", false => "Current", null => "" };
            }
            CentralSummary = $"Run at {DateTime.Now:T}: {distinct.Count:N0} distinct CVEs: {mapped.Count(m => m.Cves.Count > 0)} of {mapped.Length} applications have some" +
                             (osResult is null ? "" : $", and the operating system has {osResult.Cves.Count:N0}") +
                             ". All matched on the server from the inventory and the catalogue files, with no SDK call there.";
            WorkflowFacts = WorkflowFacts with { CentralDatabase = $"{rows.Length} rows, {distinct.Count:N0} CVEs stored" };
            CentralStage = 5;
            ShowDetectionDifference();
        }
        catch (Exception problem) when (problem is OesisException or IOException or JsonException or OutOfMemoryException)
        {
            CentralSummary = $"Centralized detection stopped: {problem.Message}";
            CentralStage = 0;
        }
        finally
        {
            _ = Task.Run(ReleaseMemory);
            IsDetecting = false;
        }
    }

    // ---- The emulated server and database -----------------------------------------------

    private static readonly JsonSerializerOptions Indented = new() { WriteIndented = true };

    /// <summary>One application of a result: the same fields in both modes.</summary>
    private static JsonObject ResultRow(int signature, int productId, string name, string version,
                                        IEnumerable<string> cves, string? latest, bool? patchMissing)
    {
        string[] list = [.. cves];
        return new JsonObject
        {
            ["signature_id"] = signature,
            ["product_id"] = productId,
            ["name"] = name,
            ["version"] = version,
            ["latest_version"] = string.IsNullOrEmpty(latest) ? null : latest,
            ["patch_missing"] = patchMissing,
            ["cve_count"] = list.Length,
            ["cves"] = new JsonArray(list.Select(cve => (JsonNode)cve).ToArray()),
        };
    }

    /// <summary>The consolidated result of one endpoint: ea-result.json or ca-result.json.</summary>
    private static string ResultFile(string mode, string source, JsonObject[] rows, int distinctCves) => new JsonObject
    {
        ["endpoint"] = Environment.MachineName,
        ["detection"] = mode,
        ["source"] = source,
        ["created"] = DateTime.Now.ToString("s"),
        ["total_products"] = rows.Length,
        ["total_vulnerable_products"] = rows.Count(r => r["cve_count"]!.GetValue<int>() > 0),
        ["total_cves"] = distinctCves,
        ["products"] = new JsonArray(rows.Select(r => r.DeepClone()).ToArray()),
    }.ToJsonString(Indented);

    /// <summary>Writes a file into the emulated server's folder and returns its name and size.</summary>
    private static string SaveOnServer(string name, string content)
    {
        Directory.CreateDirectory(PartnerServerFolder);
        File.WriteAllText(Path.Combine(PartnerServerFolder, name), content);
        return $"{name} ({Encoding.UTF8.GetByteCount(content) / 1024.0:F0} KB)";
    }

    /// <summary>
    /// The emulated database: one table, kept as a JSON file, with a row per endpoint,
    /// detection mode and application. A real server would run INSERT or UPSERT statements
    /// here. Rows of an earlier run of the same mode on this endpoint are replaced.
    /// </summary>
    private static int StoreInDatabase(string mode, JsonObject[] rows)
    {
        string folder = Path.Combine(PartnerServerFolder, "database");
        string file = Path.Combine(folder, "endpoint_vulnerabilities.json");
        Directory.CreateDirectory(folder);

        JsonArray table;
        try { table = File.Exists(file) ? JsonNode.Parse(File.ReadAllText(file)) as JsonArray ?? [] : []; }
        catch (JsonException) { table = []; }

        string endpoint = Environment.MachineName;
        var kept = table
            .Where(row => !(row?["endpoint"]?.ToString() == endpoint && row?["detection"]?.ToString() == mode))
            .Select(row => row!.DeepClone())
            .ToList();
        foreach (JsonObject row in rows)
        {
            var record = (JsonObject)row.DeepClone();
            record["endpoint"] = endpoint;
            record["detection"] = mode;
            record["stored"] = DateTime.Now.ToString("s");
            kept.Add(record);
        }
        File.WriteAllText(file, new JsonArray([.. kept]).ToJsonString(Indented));
        return rows.Length;
    }

    private string _detectionDifference = "";
    /// <summary>How the two modes compare on this device, once both have numbers.</summary>
    public string DetectionDifference { get => _detectionDifference; private set => Set(ref _detectionDifference, value); }

    private void ShowDetectionDifference()
    {
        DetectionRow[] both = DetectionRows.Where(row => row.EndpointCves is not null && row.CentralCves is not null).ToArray();
        if (both.Length == 0) { DetectionDifference = ""; return; }

        int same = both.Count(row => row.Compared == "Same");
        DetectionDifference = same == both.Length
            ? $"Both modes agree on all {both.Length} lines."
            : $"Both modes agree on {same} of {both.Length} lines. The others differ because the two modes read different data: " +
              "the endpoint uses v2mod.dat, the server uses vuln_associations.json. This sample's server code also skips CVEs that " +
              "apply to one release channel only, and compares versions by their numbers.";
    }

    /// <summary>
    /// Runs one step off the UI thread and shows it running, then done, with how long it took.
    /// It tells the workflow picture which part is working. A step stays on screen for at least
    /// 0.8 seconds so each one can be followed as it happens.
    /// </summary>
    private static async Task Step(StepRow step, Action<int> showStage, Func<string> work)
    {
        const int shownFor = 800; // milliseconds
        showStage(step.Stage);
        step.State = "Running";
        var timer = Stopwatch.StartNew();
        try
        {
            string result = await Task.Run(work);
            timer.Stop();
            if (timer.ElapsedMilliseconds < shownFor) await Task.Delay(shownFor - (int)timer.ElapsedMilliseconds);
            step.Result = result;
            step.Took = timer.ElapsedMilliseconds < 10 ? "under 10 ms" : $"{timer.Elapsed.TotalSeconds:F1} s";
            step.State = "Done";
        }
        catch (Exception problem)
        {
            step.Result = problem.Message;
            step.State = "Failed";
            throw;
        }
    }
}
