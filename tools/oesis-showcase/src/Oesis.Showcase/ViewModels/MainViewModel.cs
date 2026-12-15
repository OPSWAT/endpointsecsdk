using System.Collections.ObjectModel;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Windows.Input;
using Avalonia.Media;
using Avalonia.Threading;
using Oesis.Core;

namespace Oesis.Showcase.ViewModels;

/// <summary>
/// Everything the window shows. ScanAsync() is the part to read: it is the order in
/// which a real product would call the SDK.
/// </summary>
public sealed partial class MainViewModel : ObservableObject, IDisposable
{
    private OesisClient? _oesis;

    public MainViewModel()
    {
        ScanCommand = new RelayCommand(() => _ = ScanAsync());
        SendCommand = new RelayCommand(() => _ = SendConsoleRequestAsync());
        ToggleCallsCommand = new RelayCommand(() => ShowCalls = !ShowCalls);
        UpdateSdkCommand = new RelayCommand(() => _ = UpdateSdkAsync());
        OpenEvidenceCommand = new RelayCommand<ScoreRow>(OpenEvidence);
        InspectCveCommand = new RelayCommand<CveRow>(InspectCve);
        ViewCatalogEntryCommand = new RelayCommand<CveRow>(ViewCatalogEntry);
        CancelConsoleCommand = new RelayCommand(() => ConsoleConfirming = false);
        SavePolicyCommand = new RelayCommand(SavePolicy);
        AskRollbackCommand = new RelayCommand(() => { if (SelectedProduct is { CanRollBack: true } p) p.ConfirmingRollback = true; });
        CancelRollbackCommand = new RelayCommand(() => { if (SelectedProduct is { } p) p.ConfirmingRollback = false; });
        ConfirmRollbackCommand = new RelayCommand(() => _ = RollBackSelectedAsync());
        OpenAnalogFolderCommand = new RelayCommand(() => OpenFolder(AnalogFolder));
        OpenSupportChartFolderCommand = new RelayCommand(() => OpenFolder(SupportChartFolder));
        AskRemovalCommand = new RelayCommand(() => RemovalConfirming = SelectedRemoval?.CanRemove == true);
        CancelRemovalCommand = new RelayCommand(() => RemovalConfirming = false);
        ConfirmRemovalCommand = new RelayCommand(() => _ = RemoveSelectedAsync());
        RefreshLogCommand = new RelayCommand(RefreshLog);
        OpenLogFolderCommand = new RelayCommand(OpenLogFolder);
        ReloadPolicyCommand = new RelayCommand(ReloadPolicy);
        AskDriverInstallCommand = new RelayCommand(() => DriverConfirming = SelectedDriverPatch is not null);
        CancelDriverInstallCommand = new RelayCommand(() => DriverConfirming = false);
        ConfirmDriverInstallCommand = new RelayCommand(() => _ = InstallSelectedDriverAsync());
        AskInstallCommand = new RelayCommand(() => { if (SelectedProduct is { } p) p.ConfirmingInstall = true; });
        CancelInstallCommand = new RelayCommand(() => { if (SelectedProduct is { } p) p.ConfirmingInstall = false; });
        ConfirmInstallCommand = new RelayCommand(() => _ = InstallSelectedAsync());
    }

    // ---- Launch, scan and update ----------------------------------------------------

    /// <summary>
    /// What happens when the app opens:
    ///   1. the previous scan is shown at once, from the replies saved on disk
    ///   2. a newer SDK build and newer data are downloaded if there are any (unless turned off)
    ///   3. the device is scanned again in the background, and when the whole scan is done
    ///      what is on screen is replaced in one go
    /// </summary>
    public async Task StartAsync(bool updateSdk)
    {
        Problem = "";
        try
        {
            // Reading files is kept off the UI thread, so the window answers from the first moment.
            SdkLocation sdk = await Task.Run(SdkLocation.Find);
            _ = Task.Run(() => LoadCatalog(sdk));       // the catalogue is files, not SDK calls, so it loads alongside
            await Task.Run(() => Methods.LoadFrom(sdk)); // every method in the SDK documentation, for the console
            ShowConsoleCategories();
            ShowBuild(sdk);
            ShowCatalogFolders(sdk);

            // The saved scan can be tens of megabytes of JSON.
            if (await Task.Run(() => OesisClient.FromCache(sdk)) is { } saved)
            {
                DateTime when = File.GetLastWriteTime(OesisClient.CacheFile);
                saved.CallCompleted += ShowCall;
                await Task.Run(() => Scan(saved, show: true));
                _showingResults = true;
                Status = $"Showing the scan from {when:g}.";
                DataAsOf = $"Saved scan from {when:yyyy-MM-dd HH:mm}";
                OesisLog.Write($"Opened with the scan saved at {when:g}");
            }
            _ = OpenOsPageAsync(); // the saved operating-system results, for the OS Patches page
        }
        catch (OesisException problem)
        {
            Problem = problem.Message;
            Status = "The SDK could not be started";
            ScanFinished?.Invoke();
            return;
        }

        // Scan first, so the app is ready; then look for an update, and again every hour.
        await RefreshAsync(updateSdk: false);
        if (updateSdk) StartUpdateChecks();
    }

    // ---- Looking for updates in the background -------------------------------------------

    private DispatcherTimer? _updateTimer;

    private string _updateCheckStatus = "Not checked yet in this session.";
    /// <summary>What the last automatic check found, and when the next one is.</summary>
    public string UpdateCheckStatus { get => _updateCheckStatus; private set => Set(ref _updateCheckStatus, value); }

    /// <summary>Checks now, then every hour while the app is open.</summary>
    private void StartUpdateChecks()
    {
        _updateTimer ??= new DispatcherTimer(TimeSpan.FromHours(1), DispatcherPriority.Background, (_, _) => _ = CheckForUpdateAsync());
        _updateTimer.Start();
        _ = CheckForUpdateAsync();
    }

    /// <summary>
    /// The quick check: is analog.zip on the server still the size that was downloaded? Only when
    /// it has changed is the SDK downloader run, followed by a new scan.
    /// </summary>
    public async Task CheckForUpdateAsync()
    {
        SdkLocation sdk;
        try { sdk = SdkLocation.Find(); }
        catch (OesisException) { return; }

        // analog.zip is the large one and the one asked about; compliance.zip is checked as well,
        // so an update is still noticed when the server will not answer for analog.zip.
        UpdateCheck[] checks =
        [
            await SdkUpdater.CheckFileAsync(sdk, "analog.zip"),
            await SdkUpdater.CheckFileAsync(sdk, "compliance.zip"),
        ];
        string next = $"Next check at {DateTime.Now.AddHours(1):HH:mm}.";
        static string Megabytes(long bytes) => $"{bytes / 1048576.0:N1} MB";

        string found = string.Join("  ", checks.Select(check =>
            !check.Checked ? $"{check.File}: could not be checked. {check.Message}" :
            check.Changed ? $"{check.File}: changed, {Megabytes(check.ServerBytes)} on the server and {Megabytes(check.DownloadedBytes)} downloaded." :
            $"{check.File}: unchanged at {Megabytes(check.ServerBytes)}."));
        OesisLog.Write($"Update check: {found}");

        if (!checks.Any(check => check.Checked && check.Changed))
        {
            UpdateCheckStatus = $"Automatic check at {DateTime.Now:HH:mm}.  {found}  {next}";
            return;
        }

        string change = found;
        if (SdkUpdater.FindDownloader(sdk) is null)
        {
            UpdateCheckStatus = $"Automatic check at {DateTime.Now:HH:mm}: newer data is available.  {change}  " +
                                $"but this machine has no SDK downloader to fetch it. {next}";
            return;
        }
        if (IsBusy)
        {
            UpdateCheckStatus = $"Automatic check at {DateTime.Now:HH:mm}: newer data is available.  {change}  It will be fetched at the next check, because a scan is running. {next}";
            return;
        }

        UpdateCheckStatus = $"Automatic check at {DateTime.Now:HH:mm}: newer data is available.  {change}  Downloading it and scanning again…";
        await RefreshAsync(updateSdk: true);
        UpdateCheckStatus = $"Updated at {DateTime.Now:HH:mm} after the automatic check found newer data. {next}";
    }

    /// <summary>"Scan again": scan the device and show the new results.</summary>
    public Task ScanAsync() => RefreshAsync(updateSdk: false);

    /// <summary>"Update SDK and data": download the latest SDK and analog.zip, then scan.</summary>
    public Task UpdateSdkAsync() => RefreshAsync(updateSdk: true);

    public ICommand UpdateSdkCommand { get; }

    /// <summary>
    /// Where what is on screen came from and when: the saved scan, or a scan just made.
    /// Always visible in the status bar.
    /// </summary>
    private string _dataAsOf = "No scan yet";
    public string DataAsOf { get => _dataAsOf; private set => Set(ref _dataAsOf, value); }

    private bool _showingResults;

    private async Task RefreshAsync(bool updateSdk)
    {
        if (IsBusy) return;
        IsBusy = true;
        Problem = "";
        try
        {
            SdkLocation sdk = SdkLocation.Find();
            if (updateSdk) await UpdateSdkFilesAsync(sdk);
            ShowBuild(sdk);

            OesisClient oesis = await Task.Run(() => StartSdk(sdk));
            oesis.ClearSession();

            // With results already on screen, scan quietly and swap everything in at the end.
            bool quietly = _showingResults;
            await Task.Run(() => Scan(oesis, show: !quietly));
            oesis.SaveCache();
            OesisLog.TrimSdkDebugLog(); // the SDK's debug log grows fast; keep the newest 10 MB
            if (quietly && OesisClient.FromCache(sdk) is { } fresh) await Task.Run(() => Scan(fresh, show: true));

            _showingResults = true;
            Status = $"Scan finished at {DateTime.Now:t}";
            DataAsOf = $"Scanned {DateTime.Now:yyyy-MM-dd HH:mm}";
            OesisLog.Write("Scan finished");

            // The operating system is scanned after the applications, on its own: it takes about a
            // minute and a half, and the rest of the app is ready without it. Its results are saved too.
            _ = ScanOperatingSystemAsync();
        }
        catch (Exception problem) when (problem is OesisException or DllNotFoundException or IOException or JsonException)
        {
            Problem = problem.Message;
            Status = "The SDK could not be started";
            OesisLog.Write($"Scan failed: {problem.Message}");
        }
        finally
        {
            IsBusy = false;
            Progress = 0;
            ScanFinished?.Invoke();
        }
    }

    /// <summary>Loads the SDK and hands it the licence, once. Runs on a background thread.</summary>
    private OesisClient StartSdk(SdkLocation sdk)
    {
        // The SDK reads its debug-log setting only in wa_api_setup. When the setting has changed,
        // shut the SDK down and set it up again. (Not on macOS and Linux: see ProcessExit.)
        if (_oesis is not null && _sdkDebugAtSetup != OesisLog.SdkDebugEnabled && !ProcessExit.Contained)
        {
            _oesis.Dispose();
            _oesis = null;
        }
        if (_oesis is not null) return _oesis;

        Report("Starting the OESIS SDK…");
        _sdkDebugAtSetup = OesisLog.SdkDebugEnabled;
        var oesis = new OesisClient(sdk);
        oesis.CallCompleted += ShowCall;

        OesisCall setup = oesis.Setup();
        if (!setup.Succeeded) throw new OesisException(Licensing.DescribeSetupFailure(setup, sdk));

        // The licence can be accepted and still have run out for some or all modules.
        LicenseStatus licence = oesis.GetLicenseStatus();
        OnUi(() =>
        {
            LicenseNote = licence.Summary;
            if (licence.HasExpiredModules)
                Problem = $"{licence.Summary} Expired for: {string.Join(", ", licence.ExpiredModules)}. " +
                          "Those parts of the SDK return errors until the licence is renewed. Contact oem@opswat.com.";
        });
        return _oesis = oesis;
    }

    /// <summary>Adds a call to the SDK calls panel, newest first.</summary>
    private void ShowCall(OesisCall call) => OnUi(() =>
    {
        Calls.Insert(0, new CallRow(call));
        while (Calls.Count > 1500) Calls.RemoveAt(Calls.Count - 1);
    });

    /// <summary>
    /// Downloads the latest SDK and analog.zip with the repository's SDK downloader. The download
    /// can be over 1 GB when the data has changed, and is skipped for files that have not changed.
    /// If it fails, the SDK already on this machine is used.
    /// </summary>
    private async Task UpdateSdkFilesAsync(SdkLocation sdk)
    {
        if (SdkUpdater.FindDownloader(sdk) is not string script)
        {
            OesisLog.Write("SDK update skipped: sdk-downloader/script was not found next to the SDK");
            return;
        }

        // The SDK libraries cannot be replaced while they are loaded.
        _oesis?.Dispose();
        _oesis = null;

        Status = "Checking for a newer SDK and data…";
        try
        {
            bool updated = await SdkUpdater.RunAsync(script, line =>
            {
                OesisLog.Write($"sdk-downloader: {line}");
                if (!line.StartsWith("Prettified", StringComparison.Ordinal)) OnUi(() => Status = $"Updating the SDK: {line}");
            });
            OesisLog.Write(updated ? "SDK update finished" : "SDK update did not finish; using the SDK already on this machine");
            if (updated)
            {
                _catalog = []; // read the new catalogue and method list
                _ = Task.Run(() => LoadCatalog(sdk));
                Methods.LoadFrom(sdk);
                ShowConsoleCategories();
            }
        }
        catch (OesisException problem)
        {
            OesisLog.Write($"SDK update skipped: {problem.Message}");
        }
    }

    /// <summary>
    /// The scan: the order in which a real product would call the SDK. Runs on a background thread.
    /// With show: false the calls are made and recorded, but the screen is left alone.
    /// </summary>
    private void Scan(OesisClient oesis, bool show)
    {
        void Ui(Action action) { if (show) OnUi(action); }
        void Say(string status, double progress = 0)
        {
            if (!oesis.IsFromCache) Report(show ? status : $"Refreshing in the background: {status}", progress);
        }

        // 2. What is this device?
        Say("Reading device information…");
        OperatingSystemInfo? os = oesis.GetOperatingSystem();
        DeviceModel model = oesis.GetModel();
        JsonNode? hardware = oesis.GetHardware();
        GeoLocation? location = oesis.GetLocation();
        Ui(() => ShowDevice(os, model, hardware, location));

        // 3. Load the offline vulnerability and patch data that ships with the SDK.
        Say("Loading vulnerability and patch data…");
        oesis.LoadVulnerabilityDatabase();
        oesis.LoadPatchDatabase();

        // 4. One call for the overall security score.
        Say("Calculating the security score…");
        SecurityScore score = oesis.GetSecurityScore();
        Ui(() => ShowScore(score));

        // 5. Which applications are installed?
        Say("Detecting installed applications…");
        IReadOnlyList<Product> products = oesis.Detect();
        var rows = products.Select(p => new ProductRow(p)).ToList();
        Ui(() =>
        {
            Products.Clear();
            AllCves.Clear();
            foreach (ProductRow row in rows) Products.Add(row);
            ShowProductCategories();
            RefreshVisibleProducts();
            ShowConsoleApplications();
        });

        // 6. Ask each security product about its state and compare with a policy.
        Say("Checking security posture…");
        IReadOnlyList<PostureCheck> posture = oesis.CheckPosture(products);
        Ui(() =>
        {
            PostureChecks.Clear();
            foreach (PostureCheck check in posture) PostureChecks.Add(new PostureRow(check));
            Changed(nameof(PostureSummary));
            // The vulnerability and patch controls have no data until step 9 has finished.
            ShowCompliance(new ComplianceFacts(posture, null, null, null, null));
        });

        // 7. Browser extensions.
        Say("Listing browser extensions…");
        var extensions = products
            .Where(p => p.Categories.Contains(6)) // Browser
            .SelectMany(browser => oesis.GetBrowserExtensions(browser))
            .ToArray();
        Ui(() =>
        {
            Extensions.Clear();
            foreach (BrowserExtension extension in extensions) Extensions.Add(extension);
        });

        // 8. BIOS, installed drivers, and the updates available for this model (Windows only).
        Say("Reading the BIOS and drivers…");
        DriverScan drivers = oesis.ScanDrivers();
        DriverVulnerabilityScan driverCves = oesis.ScanDriverVulnerabilities();
        Ui(() => ShowDriverVulnerabilities(driverCves));
        Ui(() =>
        {
            BiosFacts.Clear();
            if (drivers.Bios is { } bios)
            {
                BiosFacts.Add(new Fact("BIOS vendor", bios.Vendor));
                BiosFacts.Add(new Fact("BIOS version", bios.Version));
                BiosFacts.Add(new Fact("BIOS release date", bios.ReleaseDate));
                BiosFacts.Add(new Fact("Model", $"{bios.Model} ({bios.ModelCode})"));
            }
            InstalledDrivers.Clear();
            foreach (InstalledDriver driver in drivers.Drivers) InstalledDrivers.Add(driver);
            DriverPatches.Clear();
            foreach (DriverPatch patch in drivers.Patches) DriverPatches.Add(new DriverRow(patch));
            DriverMessage = drivers.Message;
            Changed(nameof(HasDriverPatches)); Changed(nameof(InstalledDriversHeading));
        });

        // 9. For each application: version, known CVEs, latest installer.
        for (int i = 0; i < rows.Count; i++)
        {
            ProductRow row = rows[i];
            int signature = row.Product.Signature;
            Say($"Checking {row.Name}…", (i + 1.0) / rows.Count);

            string version = oesis.GetVersion(signature);
            // The operating system's updater is not asked here: its CVEs are the operating system's,
            // and the OS Patches page asks for them, after loading the OS databases.
            ProductVulnerabilities found = OsPatches.IsOsUpdater(signature)
                ? new ProductVulnerabilities([], OsUpdaterNote)
                : oesis.GetVulnerabilities(signature);
            LatestInstaller? installer = oesis.GetLatestInstaller(signature, out string installerJson);

            Ui(() =>
            {
                row.Version = version;
                row.CveProblem = found.Problem;
                row.Cves = found.Cves.Select(c => new CveRow(c, row.Name) { Owner = row }).ToArray();
                row.VulnerabilityJson = found.Json;
                row.InstallerJson = installerJson;
                row.Installer = installer;
                AllCves.AddRange(row.Cves); // all at once: see BulkCollection
                RefreshCounts();
            });
        }

        // 10. Everything is known now: evaluate the compliance framework in full.
        Ui(() =>
        {
            RefreshVisibleProducts();
            ShowRollbackTargets();
            ShowRemovalRows();
            ShowDetectionRows();
            ShowCompliance(new ComplianceFacts(
                posture,
                ApplicationsScanned: Products.Count,
                CriticalCves: AllCves.Count(c => c.Severity == "CRITICAL"),
                ImportantCves: AllCves.Count(c => c.Severity == "IMPORTANT"),
                UpdatesAvailable: UpdateCount));
        });
    }

    /// <summary>Shown in place of a GetProductVulnerability reply for the operating system's updater.</summary>
    public const string OsUpdaterNote =
        "GetProductVulnerability is not called on this page for the operating system's updater\n" +
        "(the Windows Update Agent, or APT on Linux).\n\n" +
        "Its CVEs are the operating system's. The OS Patches page asks for them, with this product's\n" +
        "signature, after loading the operating-system databases.";

    /// <summary>Raised on the UI thread each time a scan ends.</summary>
    public event Action? ScanFinished;

    // ---- Navigation and status ------------------------------------------------------

// The pages, grouped the way the SDK is sold: posture (the Compliance module), VAPM
    // (vulnerability and patch management), and the tools a developer integrating the SDK uses.
    public string[] TopPages { get; } = ["Overview"];
    public string[] PosturePages { get; } = ["Compliance", "Access policy", "Browsers", "Location", "Device"];
    // Endpoint detection: how it works, then what it finds on this device.
    public string[] EndpointPages { get; } = ["Endpoint Detection", "Applications", "Vulnerabilities", "OS Patches", "BIOS and drivers"];
    public string[] CentralPages { get; } = ["Centralized Detection"];
    // The catalogs: what OESIS knows, whatever is on this device.
    public string[] CatalogPages { get; } = ["Posture Catalog", "Patch Catalog", "Vulnerability Catalog"];
    public string[] AppRemoverPages { get; } = ["AppRemover"];
    public string[] DeveloperPages { get; } = ["Console", "Build", "Logs"];

    /// <summary>The section the selected page belongs to, for the breadcrumb.</summary>
    public string SelectedGroup =>
        PosturePages.Contains(SelectedPage) ? "Posture" :
        EndpointPages.Contains(SelectedPage) ? "Endpoint detection" :
        CentralPages.Contains(SelectedPage) ? "Centralized detection" :
        CatalogPages.Contains(SelectedPage) ? "Catalog" :
        AppRemoverPages.Contains(SelectedPage) ? "Removal" :
        DeveloperPages.Contains(SelectedPage) ? "Developer" : "Workspace";

    /// <summary>The trail shown before the page name at the top, e.g. "Workspace  /  Posture".</summary>
    public string Breadcrumb => SelectedGroup == "Workspace" ? "Workspace" : $"Workspace   /   {SelectedGroup}";

    /// <summary>The page picked in the search box at the top; choosing one goes to it.</summary>
    private string? _searchedPage;
    public string? SearchedPage
    {
        get => _searchedPage;
        set
        {
            Set(ref _searchedPage, value);
            if (value is not null && Pages.Contains(value)) SelectedPage = value;
        }
    }

    // The sections of the side bar start minimized; click a heading to open or close it.
    private bool _postureExpanded, _endpointExpanded, _centralExpanded, _catalogExpanded, _appRemoverExpanded, _developerExpanded;
    public bool PostureExpanded { get => _postureExpanded; set => Set(ref _postureExpanded, value); }
    public bool EndpointExpanded { get => _endpointExpanded; set => Set(ref _endpointExpanded, value); }
    public bool CentralExpanded { get => _centralExpanded; set => Set(ref _centralExpanded, value); }
    public bool CatalogExpanded { get => _catalogExpanded; set => Set(ref _catalogExpanded, value); }
    public bool AppRemoverExpanded { get => _appRemoverExpanded; set => Set(ref _appRemoverExpanded, value); }
    public bool DeveloperExpanded { get => _developerExpanded; set => Set(ref _developerExpanded, value); }

    /// <summary>Every page, in the order of the side bar.</summary>
    public string[] Pages => [.. TopPages, .. PosturePages, .. EndpointPages, .. CentralPages, .. CatalogPages, .. AppRemoverPages, .. DeveloperPages];

    private string _selectedPage = "Overview";
    public string SelectedPage
    {
        get => _selectedPage;
        set
        {
            Set(ref _selectedPage, value ?? _selectedPage);
            if (_selectedPage == "Logs") RefreshLog();
            if (_selectedPage == "Vulnerability Catalog") _ = LoadCveCatalogAsync();
            if (_selectedPage == "OS Patches") _ = OpenOsPageAsync();

            Changed(nameof(SelectedGroup)); Changed(nameof(Breadcrumb));

            // Open the section the page is in.
            if (PosturePages.Contains(_selectedPage)) PostureExpanded = true;
            if (EndpointPages.Contains(_selectedPage)) EndpointExpanded = true;
            if (CentralPages.Contains(_selectedPage)) CentralExpanded = true;
            if (CatalogPages.Contains(_selectedPage)) CatalogExpanded = true;
            if (AppRemoverPages.Contains(_selectedPage)) AppRemoverExpanded = true;
            if (DeveloperPages.Contains(_selectedPage)) DeveloperExpanded = true;
        }
    }

    // ---- Build: which SDK and data are on this machine ------------------------------

    public ObservableCollection<BuildComponent> BuildComponents { get; } = [];

    /// <summary>Which zone the times on the Build page are in.</summary>
    public string BuildTimeZone => BuildUseLocalTime ? $"Times are local: {BuildInfo.LocalZone}" : "Times are GMT (UTC+00:00)";

    private string _buildLastChecked = "";
    public string BuildLastChecked { get => _buildLastChecked; private set => Set(ref _buildLastChecked, value); }

    private SdkLocation? _buildSdk;

    /// <summary>Show times in this machine's local time (the default) or in GMT.</summary>
    private bool _buildUseLocalTime = true;
    public bool BuildUseLocalTime
    {
        get => _buildUseLocalTime;
        set { Set(ref _buildUseLocalTime, value); Changed(nameof(BuildTimeZone)); if (_buildSdk is not null) ShowBuild(_buildSdk); }
    }

    /// <summary>The deployment files on the Build page, and the size of each module.</summary>
    public ObservableCollection<DeploymentFileRow> DeploymentFiles { get; } = [];
    public ObservableCollection<ModuleSize> ModuleSizes { get; } = [];

    private void ShowDeploymentFiles(SdkLocation sdk)
    {
        try
        {
            IReadOnlyList<SdkFile> files = SdkFiles.Read(sdk);
            DeploymentFiles.Clear();
            foreach (SdkFile file in files) DeploymentFiles.Add(new DeploymentFileRow(file, BuildUseLocalTime));

            // Each module's total includes the core files it cannot run without.
            ModuleSizes.Clear();
            ModuleSizes.Add(ModuleSize.Of("CORE (ALWAYS)", files.Where(f => f.Core)));
            ModuleSizes.Add(ModuleSize.Of("POSTURE", files.Where(f => f.Posture)));
            // Vulnerability is a range: from the compact database to the full one with the Windows OS data.
            ModuleSizes.Add(ModuleSize.OfRange("VULNERABILITY",
                files.Where(f => f.Vulnerability || f.VulnerabilityCompact),
                files.Where(f => f.Vulnerability || f.VulnerabilityFull || f.OsData),
                ""));
            ModuleSizes.Add(ModuleSize.Of("PATCH", files.Where(f => f.Patch)));
            ModuleSizes.Add(ModuleSize.Of("APPREMOVER", files.Where(f => f.AppRemover)));
            ShowRunSdkTotals();
        }
        catch (IOException problem)
        {
            OesisLog.Write($"The SDK files could not be listed: {problem.Message}");
        }
    }

    private void ShowBuild(SdkLocation sdk)
    {
        _buildSdk = sdk;
        ShowDeploymentFiles(sdk);
        try
        {
            BuildInfo build = BuildInfo.Read(sdk, BuildUseLocalTime);
            BuildLastChecked = build.LastChecked;
            BuildComponents.Clear();
            foreach (BuildComponent component in build.Components) BuildComponents.Add(component);
        }
        catch (Exception problem) when (problem is IOException or JsonException or KeyNotFoundException)
        {
            BuildLastChecked = $"The build information could not be read: {problem.Message}";
        }
    }

    // ---- Licence ------------------------------------------------------------------------

    private string _licenseNote = "";
    /// <summary>When the licence runs out, shown on the Build page.</summary>
    public string LicenseNote { get => _licenseNote; private set => Set(ref _licenseNote, value); }

    // ---- Vulnerability Catalog: every CVE in the OESIS catalogue ----------------------

    private IReadOnlyList<CveRow> _allCatalogCves = [];
    private bool _cveCatalogLoading;

    private IReadOnlyList<CveRow> _cveCatalog = [];
    public IReadOnlyList<CveRow> CveCatalog { get => _cveCatalog; private set => Set(ref _cveCatalog, value); }

    public IReadOnlyList<string> CveSeverities { get; } = ["All severities", "CRITICAL", "IMPORTANT", "MODERATE", "LOW"];

    private string _cveCatalogSeverity = "All severities";
    public string CveCatalogSeverity
    {
        get => _cveCatalogSeverity;
        set { if (value is null) return; Set(ref _cveCatalogSeverity, value); RefreshCveCatalog(); }
    }

    private string _cveCatalogSearch = "";
    public string CveCatalogSearch { get => _cveCatalogSearch; set { Set(ref _cveCatalogSearch, value ?? ""); RefreshCveCatalog(); } }

    private bool _cveCatalogExploitedOnly;
    public bool CveCatalogExploitedOnly { get => _cveCatalogExploitedOnly; set { Set(ref _cveCatalogExploitedOnly, value); RefreshCveCatalog(); } }

    private string _cveCatalogMessage = "";
    public string CveCatalogMessage { get => _cveCatalogMessage; private set { Set(ref _cveCatalogMessage, value); Changed(nameof(HasCveCatalogMessage)); } }
    public bool HasCveCatalogMessage => CveCatalogMessage != "";

    public int CveCatalogTotal => _allCatalogCves.Count;
    public int CveCatalogCritical => _allCatalogCves.Count(c => c.Severity == "CRITICAL");
    public int CveCatalogExploited => _allCatalogCves.Count(c => c.Cve.KnownExploited);
    public int CveCatalogShown => CveCatalog.Count;

    private CveRow? _selectedCatalogCve;
    public CveRow? SelectedCatalogCve
    {
        get => _selectedCatalogCve;
        set { Set(ref _selectedCatalogCve, value); Changed(nameof(HasSelectedCatalogCve)); }
    }
    public bool HasSelectedCatalogCve => SelectedCatalogCve is not null;

    /// <summary>Reads cves.json the first time the page is opened. It is large, so this takes a few seconds.</summary>
    public Task LoadCveCatalogAsync() => _cveCatalogTask ??= ReadCveCatalogAsync();

    private Task? _cveCatalogTask; // one read, shared by everyone who asks while it is running

    private async Task ReadCveCatalogAsync()
    {
        _cveCatalogLoading = true;
        CveCatalogMessage = "Reading the CVE catalogue (about 250 MB)…";
        try
        {
            SdkLocation sdk = SdkLocation.Find();
            Dictionary<int, string> productNames = _catalog
                .GroupBy(row => row.Entry.ProductId)
                .ToDictionary(group => group.Key, group => group.First().Entry.Product);

            CveRow[] rows = await Task.Run(() => CveCatalogReader.Load(sdk, productNames)
                .OrderByDescending(cve => cve.Published ?? DateTime.MinValue)
                .Select(cve => new CveRow(cve, string.Join(", ", cve.Products)))
                .ToArray());

            _ = Task.Run(ReleaseMemory);
            _allCatalogCves = rows;
            CveCatalogMessage = rows.Length == 0
                ? "cves.json was not found. Run the SDK downloader to get OPSWAT-SDK/extract/analog/server."
                : "";
            Changed(nameof(CveCatalogTotal)); Changed(nameof(CveCatalogCritical)); Changed(nameof(CveCatalogExploited));
            RefreshCveCatalog();
            await _cveCatalogRefresh;
        }
        catch (Exception problem) when (problem is OesisException or IOException or JsonException or OutOfMemoryException)
        {
            CveCatalogMessage = $"The CVE catalogue could not be read: {problem.Message}";
            _cveCatalogTask = null; // allow another try
        }
        finally
        {
            _cveCatalogLoading = false;
        }
    }

    private int _cveCatalogRequest;

    /// <summary>
    /// Filters the 120,000 CVEs of the catalogue. Searching their descriptions takes a noticeable
    /// time, so it is done off the UI thread, a moment after the last key press.
    /// </summary>
    private void RefreshCveCatalog() => _cveCatalogRefresh = FilterCveCatalogAsync();

    private Task _cveCatalogRefresh = Task.CompletedTask, _logRefresh = Task.CompletedTask;

    /// <summary>Completes when the searches that run in the background have shown their results.</summary>
    public Task SearchesSettled => Task.WhenAll(_cveCatalogRefresh, _logRefresh);

    private async Task FilterCveCatalogAsync()
    {
        int request = ++_cveCatalogRequest;
        string search = CveCatalogSearch.Trim(), severity = CveCatalogSeverity;
        bool exploitedOnly = CveCatalogExploitedOnly;
        IReadOnlyList<CveRow> all = _allCatalogCves;

        await Task.Delay(200);
        if (request != _cveCatalogRequest) return; // something newer was asked for

        CveRow[] shown = await Task.Run(() => all
            .Where(row => severity == "All severities" || row.Severity == severity)
            .Where(row => !exploitedOnly || row.Cve.KnownExploited)
            .Where(row => search == "" ||
                          row.Id.Contains(search, StringComparison.OrdinalIgnoreCase) ||
                          row.ProductName.Contains(search, StringComparison.OrdinalIgnoreCase) ||
                          row.Description.Contains(search, StringComparison.OrdinalIgnoreCase))
            .ToArray());
        if (request != _cveCatalogRequest) return;
        CveCatalog = shown;
        Changed(nameof(CveCatalogShown));
    }

    // ---- The folders the catalogs are read from --------------------------------------

    private string _analogFolder = "";
    /// <summary>The analog catalogue JSON files: products, CVE associations, patch charts.</summary>
    public string AnalogFolder { get => _analogFolder; private set => Set(ref _analogFolder, value); }

    private string _supportChartFolder = "";
    /// <summary>The support chart (moby.json) the Posture Catalog is read from.</summary>
    public string SupportChartFolder { get => _supportChartFolder; private set => Set(ref _supportChartFolder, value); }

    public ICommand OpenAnalogFolderCommand { get; }
    public ICommand OpenSupportChartFolderCommand { get; }

    private void ShowCatalogFolders(SdkLocation sdk)
    {
        AnalogFolder = sdk.CatalogDirectory ?? "Not downloaded";
        SupportChartFolder = sdk.SupportChartFile is string file ? Path.GetDirectoryName(file)! : "Not downloaded";
    }

    private static void OpenFolder(string folder)
    {
        try
        {
            if (Directory.Exists(folder))
                System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(folder) { UseShellExecute = true });
        }
        catch (Exception problem) when (problem is System.ComponentModel.Win32Exception or IOException)
        {
            OesisLog.Write($"The folder {folder} could not be opened: {problem.Message}");
        }
    }

    // ---- Logs -----------------------------------------------------------------------

    public string LogFile => LogSource == "App log" ? OesisLog.File : OesisLog.SdkDebugFolder;

    private string _logText = "";
    public string LogText { get => _logText; private set => Set(ref _logText, value); }

    private string _logSize = "";
    public string LogSize { get => _logSize; private set => Set(ref _logSize, value); }

    public ICommand RefreshLogCommand { get; }
    public ICommand OpenLogFolderCommand { get; }

    /// <summary>The app's own log of SDK calls, or the SDK's internal debug log.</summary>
    public IReadOnlyList<string> LogSources { get; } = ["App log", "SDK debug log (v4Debug)"];

    private string _logSource = "App log";
    public string LogSource
    {
        get => _logSource;
        set { if (value is null) return; Set(ref _logSource, value); Changed(nameof(LogFile)); RefreshLog(); }
    }

    /// <summary>
    /// Whether the SDK writes its debug log. On Windows a change applies at once: the SDK is
    /// restarted with the new setting. On macOS and Linux it applies the next time the app starts.
    /// </summary>
    public bool SdkDebugLogging
    {
        get => OesisLog.SdkDebugEnabled;
        set
        {
            if (value == OesisLog.SdkDebugEnabled) return;
            OesisLog.SdkDebugEnabled = value;
            Changed();
            _ = ApplySdkDebugSettingAsync();
        }
    }

    private bool _sdkDebugAtSetup;

    private string _sdkDebugNote = "";
    /// <summary>Says what happened when the box was ticked or cleared.</summary>
    public string SdkDebugNote { get => _sdkDebugNote; private set => Set(ref _sdkDebugNote, value); }

    private async Task ApplySdkDebugSettingAsync()
    {
        string state = OesisLog.SdkDebugEnabled ? "on" : "off";
        if (ProcessExit.Contained)
        {
            SdkDebugNote = $"SDK debug logging will be {state} the next time the app starts.";
            return;
        }
        if (_oesis is null || IsBusy)
        {
            // No SDK running yet, or a scan is using it: StartSdk applies the setting next time.
            SdkDebugNote = $"SDK debug logging will be {state} from the next scan.";
            return;
        }

        IsBusy = true;
        try
        {
            SdkLocation sdk = SdkLocation.Find();
            await Task.Run(() => StartSdk(sdk));
            SdkDebugNote = $"SDK debug logging is {state}. The SDK was restarted at {DateTime.Now:T}.";
            OesisLog.Write($"SDK debug logging turned {state}; the SDK was restarted");
        }
        catch (Exception problem) when (problem is OesisException or DllNotFoundException or IOException or JsonException)
        {
            SdkDebugNote = $"The SDK could not be restarted: {problem.Message}";
        }
        finally
        {
            IsBusy = false;
            RefreshLog();
        }
    }

    private string _logSearch = "";
    public string LogSearch { get => _logSearch; set { Set(ref _logSearch, value ?? ""); RefreshLog(); } }

    private int _logRequest;

    /// <summary>
    /// Shows the log for the chosen source and search. The log is up to 10 MB, so it is read
    /// and searched off the UI thread, a moment after the last key press: typing in the search
    /// box must never make the window wait.
    /// </summary>
    private void RefreshLog() => _logRefresh = ShowLogAsync();

    private async Task ShowLogAsync()
    {
        int request = ++_logRequest;
        string source = LogSource, search = LogSearch.Trim();

        await Task.Delay(200);
        if (request != _logRequest) return; // something newer was asked for

        var (text, size) = await Task.Run(() => ReadLog(source, search));
        if (request != _logRequest) return;
        LogText = text;
        LogSize = size;
    }

    private static (string Text, string Size) ReadLog(string source, string search)
    {
        if (source != "App log")
        {
            // The SDK encrypts its own log, so list the files instead of showing their contents.
            return (OesisLog.DescribeSdkDebugLog(),
                    search == "" ? "Kept to about 10 MB after each scan." : "Search works on the app log only.");
        }

        string everything = OesisLog.ReadAll();
        double megabytes = everything.Length / 1024.0 / 1024.0;
        const int shown = 150_000; // characters; the newest part

        if (search == "")
        {
            return (everything.Length <= shown ? everything : everything[^shown..],
                    $"{megabytes:F1} MB of about 10 MB. The newest entries are at the bottom.");
        }

        // Search: keep the lines that contain the text, whatever its case.
        string[] matches = everything
            .Split('\n')
            .Where(line => line.Contains(search, StringComparison.OrdinalIgnoreCase))
            .ToArray();
        string found = string.Join('\n', matches);
        return (found.Length <= shown ? found : found[^shown..],
                $"{matches.Length:N0} lines contain \"{search}\"" + (found.Length > shown ? " (showing the newest)" : "") + ".");
    }

    private static void OpenLogFolder()
    {
        try
        {
            Directory.CreateDirectory(OesisLog.DataFolder);
            System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(OesisLog.DataFolder) { UseShellExecute = true });
        }
        catch (Exception problem) when (problem is System.ComponentModel.Win32Exception or IOException)
        {
            OesisLog.Write($"The log folder could not be opened: {problem.Message}");
        }
    }

    private string _status = "";
    public string Status { get => _status; private set => Set(ref _status, value); }

    private string _problem = "";
    public string Problem { get => _problem; private set { Set(ref _problem, value); Changed(nameof(HasProblem)); } }
    public bool HasProblem => Problem != "";

    private bool _isBusy;
    public bool IsBusy { get => _isBusy; private set => Set(ref _isBusy, value); }

    private double _progress;
    public double Progress { get => _progress; private set => Set(ref _progress, value); }

    public ICommand ScanCommand { get; }

    // ---- Overview: security score ---------------------------------------------------

    public ObservableCollection<ScoreRow> ScoreCategories { get; } = [];

    private int _scoreTotal;
    public int ScoreTotal { get => _scoreTotal; private set => Set(ref _scoreTotal, value); }

    private int _scoreMaximum = 100;
    public int ScoreMaximum { get => _scoreMaximum; private set => Set(ref _scoreMaximum, value); }

    private string _scoreStatus = "";
    public string ScoreStatus { get => _scoreStatus; private set => Set(ref _scoreStatus, value); }

    public string ScoreOutOf => $"out of {ScoreMaximum}";
    public double ScoreAngle => ScoreMaximum == 0 ? 0 : 360.0 * ScoreTotal / ScoreMaximum;
    public IBrush ScoreBrush => Palette.ForStatus(ScoreStatus);

    // ---- Overview: what lowered the score ------------------------------------------------

    /// <summary>The score bar: the points earned, then one part per category that lost points.</summary>
    private IReadOnlyList<Segment> _scoreSegments = [];
    public IReadOnlyList<Segment> ScoreSegments { get => _scoreSegments; private set => Set(ref _scoreSegments, value); }

    /// <summary>The categories that lost points, largest loss first.</summary>
    public ObservableCollection<ScoreRow> Deductions { get; } = [];
    public bool HasNoDeductions => HasScore && ScoreCategories.Count > 0 && Deductions.Count == 0;

    /// <summary>"All 8" and "Needs attention 2": which control rows the Overview lists.</summary>
    public ObservableCollection<string> ControlFilters { get; } = [];

    private string? _controlFilter;
    public string? ControlFilter
    {
        get => _controlFilter;
        set { if (value is null) return; Set(ref _controlFilter, value); ShowVisibleControls(); }
    }

    public ObservableCollection<ScoreRow> VisibleControls { get; } = [];

    private void ShowScoreBreakdown()
    {
        Deductions.Clear();
        foreach (ScoreRow row in ScoreCategories.Where(r => r.NeedsAttention).OrderByDescending(r => r.Deduction)) Deductions.Add(row);
        Changed(nameof(HasNoDeductions));

        // Earned points first, then each deduction in its own colour.
        ScoreSegments = [new Segment(ScoreTotal, Palette.Accent), .. Deductions.Select(d => new Segment(d.Deduction, d.DeductionBrush))];

        bool attentionOnly = ControlFilter?.StartsWith("Needs", StringComparison.Ordinal) == true;
        ControlFilters.Clear();
        ControlFilters.Add($"All {ScoreCategories.Count}");
        ControlFilters.Add($"Needs attention {Deductions.Count}");
        _controlFilter = ControlFilters[attentionOnly ? 1 : 0];
        Changed(nameof(ControlFilter));
        ShowVisibleControls();
    }

    private void ShowVisibleControls()
    {
        bool attentionOnly = ControlFilter?.StartsWith("Needs", StringComparison.Ordinal) == true;
        VisibleControls.Clear();
        foreach (ScoreRow row in ScoreCategories.Where(r => !attentionOnly || r.NeedsAttention)) VisibleControls.Add(row);
    }

    /// <summary>Opens the page that holds the evidence for a score category, and selects the score call.</summary>
    public ICommand OpenEvidenceCommand { get; }

    private void OpenEvidence(ScoreRow row)
    {
        SelectedCall = Calls.FirstOrDefault(c => c.Call.Method == 111) ?? SelectedCall;
        if (row.EvidencePage == "Applications") OnlyFindings = row.Category.Name == "patch_management" && row.NeedsAttention;
        SelectedPage = row.EvidencePage;
    }

    /// <summary>"WINDOWS ENDPOINT", "MACOS ENDPOINT" or "LINUX ENDPOINT", above the device name.</summary>
    public string EndpointLabel =>
        OperatingSystem.IsWindows() ? "WINDOWS ENDPOINT" : OperatingSystem.IsMacOS() ? "MACOS ENDPOINT" : "LINUX ENDPOINT";

    // ---- Vulnerabilities: from a finding to its SDK call ------------------------------------

    public int CriticalCount => AllCves.Count(c => c.Severity == "CRITICAL");

    /// <summary>Opens the SDK inspector on the GetProductVulnerability call that reported this finding.</summary>
    public ICommand InspectCveCommand { get; }

    /// <summary>Opens the Vulnerability Catalog on this CVE.</summary>
    public ICommand ViewCatalogEntryCommand { get; }

    private void InspectCve(CveRow finding)
    {
        if (finding.Owner is { } application) SelectCallFor(application.Product.Signature);
        InspectorTab = "Response";
        ShowCalls = true;
    }

    private void ViewCatalogEntry(CveRow finding)
    {
        CveCatalogSearch = finding.Id;
        SelectedPage = "Vulnerability Catalog";
    }

    // ---- SDK inspector: request or response of the selected call ----------------------------

    public IReadOnlyList<string> InspectorTabs { get; } = ["Request", "Response"];

    private string _inspectorTab = "Response";
    public string InspectorTab
    {
        get => _inspectorTab;
        set { if (value is null) return; Set(ref _inspectorTab, value); Changed(nameof(InspectorText)); }
    }

    public string InspectorText => SelectedCall is null ? "" : InspectorTab == "Request" ? SelectedCall.Request : SelectedCall.Response;

    private string _scoreProblem = "";
    /// <summary>Why there is no security score, or "" when there is one.</summary>
    public string ScoreProblem { get => _scoreProblem; private set { Set(ref _scoreProblem, value); Changed(nameof(HasScore)); } }
    public bool HasScore => ScoreProblem == "";

    private void ShowScore(SecurityScore score)
    {
        ScoreCategories.Clear();
        ScoreProblem = score.Problem;
        if (!score.IsAvailable)
        {
            ScoreTotal = 0;
            ScoreStatus = "";
            Changed(nameof(ScoreOutOf)); Changed(nameof(ScoreAngle)); Changed(nameof(ScoreBrush));
            ShowScoreBreakdown();
            return;
        }

        ScoreTotal = score.Total;
        ScoreMaximum = score.Maximum;
        ScoreStatus = ScoreRow.Words(score.Status);
        foreach (ScoreCategory category in score.Categories) ScoreCategories.Add(new ScoreRow(category));
        ShowScoreBreakdown();
        Changed(nameof(ScoreOutOf)); Changed(nameof(ScoreAngle)); Changed(nameof(ScoreBrush));
    }

    // ---- Applications and vulnerabilities -------------------------------------------

    public ObservableCollection<ProductRow> Products { get; } = [];
    public ObservableCollection<ProductRow> VisibleProducts { get; } = [];
    public BulkCollection<CveRow> AllCves { get; } = [];

    private CveRow? _selectedCve;
    public CveRow? SelectedCve
    {
        get => _selectedCve;
        set { Set(ref _selectedCve, value); Changed(nameof(HasSelectedCve)); }
    }
    public bool HasSelectedCve => SelectedCve is not null;

    private string _search = "";
    public string Search { get => _search; set { Set(ref _search, value ?? ""); RefreshVisibleProducts(); } }

    // The product categories found on this device, for the category filter.
    private const string AllCategories = "All categories";
    public ObservableCollection<string> ProductCategories { get; } = [AllCategories];

    private string _categoryFilter = AllCategories;
    public string CategoryFilter
    {
        get => _categoryFilter;
        set { if (value is null) return; Set(ref _categoryFilter, value); RefreshVisibleProducts(); }
    }

    private void ShowProductCategories()
    {
        ProductCategories.Clear();
        ProductCategories.Add(AllCategories);
        var found = Products
            .SelectMany(p => p.Product.Categories)
            .Distinct()
            .Select(Oesis.Core.Products.CategoryName)
            .OrderBy(name => name);
        foreach (string name in found) ProductCategories.Add(name);
        CategoryFilter = AllCategories;
    }

    private bool _onlyFindings;
    public bool OnlyFindings { get => _onlyFindings; set { Set(ref _onlyFindings, value); RefreshVisibleProducts(); } }

    private ProductRow? _selectedProduct;
    public ProductRow? SelectedProduct
    {
        get => _selectedProduct;
        set
        {
            Set(ref _selectedProduct, value);
            Changed(nameof(HasSelectedProduct)); Changed(nameof(SelectedProductJson));
            if (value is not null) SelectCallFor(value.Product.Signature);
        }
    }
    public bool HasSelectedProduct => SelectedProduct is not null;

    /// <summary>Which SDK reply the Applications page shows for the selected application.</summary>
    public IReadOnlyList<string> ProductJsonSources { get; } = ["GetProductVulnerability (50505)", "GetLatestInstaller (50300)"];

    private string _productJsonSource = "GetProductVulnerability (50505)";
    public string ProductJsonSource
    {
        get => _productJsonSource;
        set { if (value is null) return; Set(ref _productJsonSource, value); Changed(nameof(SelectedProductJson)); }
    }

    public string SelectedProductJson =>
        SelectedProduct is null ? "" :
        ProductJsonSource.StartsWith("GetLatestInstaller", StringComparison.Ordinal) ? SelectedProduct.InstallerJson : SelectedProduct.VulnerabilityJson;

    public int ProductCount => Products.Count;
    public int VulnerableCount => Products.Count(p => p.HasCves);
    public int CveCount => AllCves.Count;
    public int UpdateCount => Products.Count(p => p.PatchState == "Update available");

    private void RefreshVisibleProducts()
    {
        ProductRow? selected = SelectedProduct;
        VisibleProducts.Clear();
        var findingsFirst = Products
            .OrderByDescending(p => p.CveCount)
            .ThenByDescending(p => p.PatchState == "Update available")
            .ThenBy(p => p.Name, StringComparer.OrdinalIgnoreCase);
        foreach (ProductRow row in findingsFirst)
        {
            bool matches = Search == "" ||
                row.Name.Contains(Search, StringComparison.OrdinalIgnoreCase) ||
                row.Vendor.Contains(Search, StringComparison.OrdinalIgnoreCase);
            bool inCategory = CategoryFilter == AllCategories ||
                row.Product.Categories.Any(c => Oesis.Core.Products.CategoryName(c) == CategoryFilter);
            if (matches && inCategory && (!OnlyFindings || row.HasFindings)) VisibleProducts.Add(row);
        }
        if (selected is not null && VisibleProducts.Contains(selected)) SelectedProduct = selected;
        RefreshCounts();
    }

    private void RefreshCounts()
    {
        Changed(nameof(ProductCount)); Changed(nameof(VulnerableCount));
        Changed(nameof(CveCount)); Changed(nameof(UpdateCount)); Changed(nameof(CriticalCount));
    }

    // ---- Patch install -------------------------------------------------------------

    public ICommand AskInstallCommand { get; }
    public ICommand CancelInstallCommand { get; }
    public ICommand ConfirmInstallCommand { get; }

    /// <summary>Download, verify and install the latest version of the selected application.</summary>
    // ---- Rollback ----------------------------------------------------------------

    private IReadOnlyList<RollbackTarget> _rollbackTargets = [];

    public ICommand AskRollbackCommand { get; }
    public ICommand CancelRollbackCommand { get; }
    public ICommand ConfirmRollbackCommand { get; }

    /// <summary>Gives each installed application its approved rollback version, if the catalogue has one.</summary>
    private void ShowRollbackTargets()
    {
        foreach (ProductRow row in Products)
        {
            // The newest approved version for this signature.
            row.Rollback = _rollbackTargets
                .Where(target => target.Signatures.Contains(row.Product.Signature))
                .OrderByDescending(target => target.ReleaseDate.Length >= 10 ? target.ReleaseDate[6..] + target.ReleaseDate[..5] : target.ReleaseDate)
                .FirstOrDefault();
        }
    }

    /// <summary>Download the approved earlier version, verify it, then uninstall and reinstall.</summary>
    private async Task RollBackSelectedAsync()
    {
        if (IsBusy || SelectedProduct is not { Rollback: { } target } row) return;
        row.ConfirmingRollback = false;
        if (_oesis is null)
        {
            row.InstallStatus = "The SDK is still starting. Try again in a moment.";
            return;
        }

        IsBusy = true;
        try
        {
            row.InstallStatus = $"Downloading {row.Name} {target.Version}…";
            string folder = Path.Combine(Path.GetTempPath(), "oesis-showcase");
            string file = await Patching.DownloadVerifiedAsync(target.Url, [target.Sha256], folder);

            row.InstallStatus = "Verified the SHA-256. Removing the current version and installing the earlier one…";
            InstallResult result = await Task.Run(() => _oesis.RollBack(row.Product.Signature, target, file));
            row.InstallStatus = result.Message;
            OesisLog.Write($"Rollback of {row.Name} to {target.Version}: {result.Message}");

            row.Version = await Task.Run(() => _oesis.GetVersion(row.Product.Signature));
            RefreshCounts();
        }
        catch (Exception problem) when (problem is OesisException or HttpRequestException or IOException or UriFormatException)
        {
            row.InstallStatus = problem.Message;
        }
        finally
        {
            IsBusy = false;
        }
    }

    private async Task InstallSelectedAsync()
    {
        if (_oesis is null || IsBusy || SelectedProduct is not { Installer: { } installer } row) return;
        row.ConfirmingInstall = false;
        IsBusy = true;
        try
        {
            row.InstallStatus = "Downloading the installer…";
            string folder = Path.Combine(Path.GetTempPath(), "oesis-showcase");
            string file = await Patching.DownloadAsync(installer, folder);

            row.InstallStatus = "Verified the SHA-256. Installing…";
            InstallResult result = await Task.Run(() => _oesis.Install(installer, file));
            row.InstallStatus = result.Message;

            if (result.Succeeded)
            {
                row.Version = await Task.Run(() => _oesis.GetVersion(installer.Signature));
                RefreshCounts();
            }
        }
        catch (Exception problem) when (problem is OesisException or HttpRequestException or IOException)
        {
            row.InstallStatus = problem.Message;
        }
        finally
        {
            IsBusy = false;
        }
    }

    // ---- Export ---------------------------------------------------------------------

    /// <summary>The applications list as CSV text.</summary>
    public string BuildCsv()
    {
        static string Cell(string text) => "\"" + text.Replace("\"", "\"\"") + "\"";

        var lines = new List<string> { "Application,Vendor,Signature,Categories,Installed version,Latest known,Patch,CVE count,CVEs" };
        foreach (ProductRow row in Products)
        {
            lines.Add(string.Join(",",
                Cell(row.Name), Cell(row.Vendor), row.Product.Signature, Cell(row.Categories), Cell(row.Version),
                Cell(row.LatestVersion), Cell(row.PatchState), row.CveCount, Cell(string.Join(" ", row.Cves.Select(c => c.Id)))));
        }
        return string.Join(Environment.NewLine, lines) + Environment.NewLine;
    }

    // ---- Compliance ----------------------------------------------------------------

    public string ComplianceTitle => PciDss.Title;
    public ObservableCollection<ControlRow> ComplianceControls { get; } = [];

    public string ComplianceSummary =>
        $"{ComplianceControls.Count(c => c.Control.Status == ControlStatus.Pass)} of {ComplianceControls.Count} controls pass";

    private void ShowCompliance(ComplianceFacts facts)
    {
        ComplianceControls.Clear();
        foreach (ComplianceControl control in PciDss.Evaluate(facts)) ComplianceControls.Add(new ControlRow(control));
        Changed(nameof(ComplianceSummary));
        ShowAccess(facts);
    }

    // ---- Access policy --------------------------------------------------------------

    /// <summary>The sample policy file next to the app. The page edits it; "Save policy" writes it back.</summary>
    public string PolicyFile { get; } = Path.Combine(AppContext.BaseDirectory, "sample-policy.json");

    public ObservableCollection<CheckRow> AccessChecks { get; } = [];
    public ObservableCollection<DecisionRow> AccessDecisions { get; } = [];

    /// <summary>The policy being edited: one row per resource, with a tick box per posture check.</summary>
    public ObservableCollection<PolicyResourceRow> PolicyResources { get; } = [];

    private string _policyName = "";
    public string PolicyName { get => _policyName; private set => Set(ref _policyName, value); }

    private string _policyStatus = "";
    public string PolicyStatus { get => _policyStatus; private set => Set(ref _policyStatus, value); }

    private decimal? _policyDefinitionDays = Posture.MaxDefinitionAgeDays;
    public decimal? PolicyDefinitionDays
    {
        get => _policyDefinitionDays;
        set { Set(ref _policyDefinitionDays, value); EvaluateAccess(); }
    }

    private decimal? _policyScanDays = Posture.MaxScanAgeDays;
    public decimal? PolicyScanDays
    {
        get => _policyScanDays;
        set { Set(ref _policyScanDays, value); EvaluateAccess(); }
    }

    public ICommand SavePolicyCommand { get; }
    public ICommand ReloadPolicyCommand { get; }

    private ComplianceFacts? _facts;
    private bool _policyLoaded;

    private void ShowAccess(ComplianceFacts facts)
    {
        _facts = facts;
        if (!_policyLoaded) LoadPolicy();
        EvaluateAccess();
    }

    /// <summary>Reads the policy file into the editor.</summary>
    private void LoadPolicy()
    {
        try
        {
            PosturePolicy policy = PosturePolicy.Load(PolicyFile);
            _policyLoaded = false; // so the setters below do not evaluate a half-loaded policy
            PolicyName = policy.Name;
            PolicyDefinitionDays = policy.DefinitionMaxAgeDays > 0 ? policy.DefinitionMaxAgeDays : Posture.MaxDefinitionAgeDays;
            PolicyScanDays = policy.ScanMaxAgeDays > 0 ? policy.ScanMaxAgeDays : Posture.MaxScanAgeDays;

            PolicyResources.Clear();
            foreach (ProtectedResource resource in policy.Resources)
            {
                var toggles = AccessPolicy.KnownChecks
                    .Select(check => new RequirementToggle(check.Id, check.Name, resource.Requires.Contains(check.Id), EvaluateAccess))
                    .ToArray();
                PolicyResources.Add(new PolicyResourceRow(resource, toggles));
            }
            _policyLoaded = true;
            PolicyStatus = "";
        }
        catch (Exception problem) when (problem is IOException or JsonException or OesisException)
        {
            PolicyName = $"The policy file could not be read: {problem.Message}";
        }
    }

    /// <summary>The policy as it stands in the editor.</summary>
    private PosturePolicy EditedPolicy() => new(
        PolicyName,
        (int)(PolicyDefinitionDays ?? Posture.MaxDefinitionAgeDays),
        (int)(PolicyScanDays ?? Posture.MaxScanAgeDays),
        PolicyResources.Select(row => row.Resource with
        {
            Requires = row.Requirements.Where(r => r.IsRequired).Select(r => r.Id).ToArray(),
        }).ToArray());

    /// <summary>Applies the edited policy to this device's findings. Runs again on every edit.</summary>
    private void EvaluateAccess()
    {
        if (!_policyLoaded || _facts is null) return;

        PosturePolicy policy = EditedPolicy();
        IReadOnlyList<CheckResult> checks = AccessPolicy.EvaluateChecks(_facts, policy);

        AccessChecks.Clear();
        foreach (CheckResult check in checks) AccessChecks.Add(new CheckRow(check));
        AccessDecisions.Clear();
        for (int i = 0; i < policy.Resources.Count; i++)
        {
            AccessDecision decision = AccessPolicy.Decide(policy.Resources[i], checks);
            AccessDecisions.Add(new DecisionRow(decision));

            // The same decision beside the resource's tick boxes in the editor, with how the
            // device does on every check, so the effect of a tick can be seen before making it.
            PolicyResourceRow row = PolicyResources[i]; // the policy was built from these rows, in this order
            row.Decision = decision;
            foreach (RequirementToggle toggle in row.Requirements)
                toggle.Check = checks.FirstOrDefault(check => check.Id == toggle.Id);
        }
        PolicyStatus = "";
    }

    private void SavePolicy()
    {
        try
        {
            EditedPolicy().Save(PolicyFile);
            PolicyStatus = "Saved.";
        }
        catch (Exception problem) when (problem is IOException or UnauthorizedAccessException)
        {
            PolicyStatus = $"Could not save: {problem.Message}";
        }
    }

    private void ReloadPolicy()
    {
        LoadPolicy();
        EvaluateAccess();
        PolicyStatus = "Reloaded from the file.";
    }

    // ---- AppRemover -----------------------------------------------------------------

    /// <summary>The installed applications, with whether the support chart says AppRemover can remove each.</summary>
    private IReadOnlyList<RemovalRow> _removalRows = [];
    public IReadOnlyList<RemovalRow> RemovalRows { get => _removalRows; private set => Set(ref _removalRows, value); }

    public int RemovableCount => RemovalRows.Count(r => r.CanRemove);

    /// <summary>Called when a scan has been shown and when the catalogue has loaded: it needs both.</summary>
    private void ShowRemovalRows()
    {
        Dictionary<int, CatalogRow> chart = _chartBySignature;

        RemovalRows = Products
            .Select(product => new RemovalRow(product, chart.GetValueOrDefault(product.Product.Signature)))
            .OrderByDescending(row => row.CanRemove)
            .ThenBy(row => row.Name, StringComparer.OrdinalIgnoreCase)
            .ToArray();
        Changed(nameof(RemovableCount));
    }

    private RemovalRow? _selectedRemoval;
    public RemovalRow? SelectedRemoval
    {
        get => _selectedRemoval;
        set
        {
            Set(ref _selectedRemoval, value);
            RemovalConfirming = false;
            Changed(nameof(HasSelectedRemoval)); Changed(nameof(RemovalQuestion));
        }
    }
    public bool HasSelectedRemoval => SelectedRemoval is not null;

    private bool _removalConfirming;
    public bool RemovalConfirming { get => _removalConfirming; private set => Set(ref _removalConfirming, value); }

    private string _removalStatus = "";
    public string RemovalStatus { get => _removalStatus; private set => Set(ref _removalStatus, value); }

    public string RemovalQuestion => SelectedRemoval is { } row ? $"Uninstall {row.Name} {row.Version} from this device?" : "";

    public ICommand AskRemovalCommand { get; }
    public ICommand CancelRemovalCommand { get; }
    public ICommand ConfirmRemovalCommand { get; }

    /// <summary>Uninstall the selected application with method 40000.</summary>
    private async Task RemoveSelectedAsync()
    {
        if (IsBusy || SelectedRemoval is not { } row) return;
        RemovalConfirming = false;
        if (_oesis is null)
        {
            RemovalStatus = "The SDK is still starting. Try again in a moment.";
            return;
        }

        IsBusy = true;
        try
        {
            RemovalStatus = $"Uninstalling {row.Name}…";
            RemovalResult result = await Task.Run(() => _oesis.Uninstall(row.Signature));
            RemovalStatus = result.Succeeded ? $"{row.Name} was removed. Scan again to refresh the lists." : result.Message;
            OesisLog.Write($"Uninstall {row.Name} (signature {row.Signature}): {result.Message}");
        }
        finally
        {
            IsBusy = false;
        }
    }

    // ---- Driver, BIOS and firmware update install ----------------------------------

    private DriverRow? _selectedDriverPatch;
    public DriverRow? SelectedDriverPatch
    {
        get => _selectedDriverPatch;
        set
        {
            Set(ref _selectedDriverPatch, value);
            DriverConfirming = false;
            Changed(nameof(HasSelectedDriverPatch)); Changed(nameof(DriverInstallQuestion));
        }
    }
    public bool HasSelectedDriverPatch => SelectedDriverPatch is not null;

    private bool _driverConfirming;
    public bool DriverConfirming { get => _driverConfirming; private set => Set(ref _driverConfirming, value); }

    private string _driverInstallStatus = "";
    public string DriverInstallStatus { get => _driverInstallStatus; private set => Set(ref _driverInstallStatus, value); }

    public string DriverInstallQuestion => SelectedDriverPatch is { } row
        ? $"Download and install {row.Title} ({row.Versions})?" + (row.Patch.RebootRequired ? " The device will need a restart." : "")
        : "";

    public ICommand AskDriverInstallCommand { get; }
    public ICommand CancelDriverInstallCommand { get; }
    public ICommand ConfirmDriverInstallCommand { get; }

    /// <summary>Download the selected update, verify its SHA-256, then install it with method 50903.</summary>
    private async Task InstallSelectedDriverAsync()
    {
        if (_oesis is null || IsBusy || SelectedDriverPatch is not { } row) return;
        DriverConfirming = false;
        IsBusy = true;
        try
        {
            DriverInstallStatus = "Downloading the update…";
            string folder = Path.Combine(Path.GetTempPath(), "oesis-showcase");
            string file = await Patching.DownloadVerifiedAsync(row.Patch.DownloadUrl, [row.Patch.Sha256], folder);

            DriverInstallStatus = "Verified the SHA-256. Installing…";
            DriverInstallResult result = await Task.Run(() => _oesis.InstallDriverUpdate(row.Patch, file));
            DriverInstallStatus = result.Message;
        }
        catch (Exception problem) when (problem is OesisException or HttpRequestException or IOException or UriFormatException)
        {
            DriverInstallStatus = problem.Message;
        }
        finally
        {
            IsBusy = false;
        }
    }

    // ---- Catalogs: everything the SDK supports ---------------------------------------

    private IReadOnlyList<CatalogRow> _catalog = [];

    public IReadOnlyList<string> CatalogPlatforms { get; } = ["All platforms", "Windows", "macOS", "Linux"];

    private string _catalogPlatform = OperatingSystem.IsWindows() ? "Windows" : OperatingSystem.IsMacOS() ? "macOS" : "Linux";
    public string CatalogPlatform
    {
        get => _catalogPlatform;
        set { if (value is null) return; Set(ref _catalogPlatform, value); RefreshCatalogs(); }
    }

    /// <summary>The product categories in the support chart, for the category filter of both catalogs.</summary>
    public ObservableCollection<string> CatalogCategories { get; } = [AllCategories];

    private string _catalogCategory = AllCategories;
    public string CatalogCategory
    {
        get => _catalogCategory;
        set { if (value is null) return; Set(ref _catalogCategory, value); RefreshCatalogs(); }
    }

    private string _catalogSearch = "";
    public string CatalogSearch { get => _catalogSearch; set { Set(ref _catalogSearch, value ?? ""); RefreshCatalogs(); } }

    private string _catalogMessage = "Reading the catalogue…";
    public string CatalogMessage { get => _catalogMessage; private set { Set(ref _catalogMessage, value); Changed(nameof(HasCatalogMessage)); } }
    public bool HasCatalogMessage => CatalogMessage != "";
    public string CatalogPublished { get; private set; } = "";

    /// <summary>Posture Catalog: every product signature and the methods it answers.</summary>
    private IReadOnlyList<CatalogRow> _postureCatalog = [];
    public IReadOnlyList<CatalogRow> PostureCatalog { get => _postureCatalog; private set => Set(ref _postureCatalog, value); }

    /// <summary>Patch Catalog: the products the SDK can find CVEs in, patch or remove.</summary>
    private IReadOnlyList<CatalogRow> _vapmCatalog = [];
    public IReadOnlyList<CatalogRow> VapmCatalog { get => _vapmCatalog; private set => Set(ref _vapmCatalog, value); }

    private CatalogRow? _selectedPostureEntry;
    public CatalogRow? SelectedPostureEntry
    {
        get => _selectedPostureEntry;
        set { Set(ref _selectedPostureEntry, value); Changed(nameof(HasSelectedPostureEntry)); }
    }
    public bool HasSelectedPostureEntry => SelectedPostureEntry is not null;

    private CatalogRow? _selectedVapmEntry;
    public CatalogRow? SelectedVapmEntry
    {
        get => _selectedVapmEntry;
        set { Set(ref _selectedVapmEntry, value); Changed(nameof(HasSelectedVapmEntry)); PatchSize = SizeNotChecked; }
    }
    public bool HasSelectedVapmEntry => SelectedVapmEntry is not null;

    // The catalogue has no size for a patch, so the size is asked from the download server.
    private const string SizeNotChecked = "Not in the catalogue. Use Check size to ask the download server.";
    private string _patchSize = SizeNotChecked;
    public string PatchSize { get => _patchSize; private set => Set(ref _patchSize, value); }

    public ICommand CheckPatchSizeCommand => new RelayCommand(async () =>
    {
        if (SelectedVapmEntry?.Patch?.Main is not { Url.Length: > 0 } package) return;
        CatalogRow asked = SelectedVapmEntry;
        PatchSize = "Asking the download server…";
        string answer;
        try
        {
            long? bytes = await PatchCatalog.GetSizeAsync(package.Url);
            answer = bytes is null
                ? "The download server did not give a size."
                : $"{bytes.Value / 1024.0 / 1024.0:F1} MB ({bytes.Value:N0} bytes), from the download server just now";
        }
        catch (Exception problem) when (problem is HttpRequestException or TaskCanceledException or InvalidOperationException or UriFormatException)
        {
            answer = $"The download server could not be asked: {problem.Message}";
        }
        if (ReferenceEquals(SelectedVapmEntry, asked)) PatchSize = answer; // still the same product
    });

    // Totals for the chosen platform.
    public int PostureProductCount { get; private set; }
    public int PostureSignatureCount { get; private set; }
    public int PostureVendorCount { get; private set; }
    public int PostureCertifiedCount { get; private set; }
    public int VapmCveCount { get; private set; }
    public int VapmAutoPatchCount { get; private set; }
    public int VapmBackgroundCount { get; private set; }
    public int VapmFreshInstallCount { get; private set; }
    public int VapmAppRemoverCount { get; private set; }
    public int VapmRollbackCount { get; private set; }

    // How many CVE mappings the catalogue has, for the two vulnerability pages. A mapping ties a
    // CVE to a third-party application or patch, or to an operating system or its patch.
    public string TotalMappingCount { get; private set; } = "…";
    public string TotalMappingDetail { get; private set; } = "Counting the catalogue…";
    public string ThirdPartyMappingCount { get; private set; } = "…";
    public string ThirdPartyMappingDetail { get; private set; } = "Counting the catalogue…";
    public string ThirdPartyMappingTip { get; private set; } = "";
    public string SystemMappingCount { get; private set; } = "…";
    public string SystemMappingDetail { get; private set; } = "Counting the catalogue…";
    public string SystemMappingTip { get; private set; } = "";

    private CveMappings? _thirdPartyMappings;
    private SystemCveMappings? _systemMappings;
    private bool _systemMappingsCounted;

    private void ShowCveMappings(CveMappings? mappings)
    {
        _thirdPartyMappings = mappings;
        ShowMappings();
    }

    /// <summary>Third-party and system-level mappings, each on its own card, and the two together.</summary>
    private void ShowMappings()
    {
        const string missing = "The catalogue files are not on this machine";
        int thirdParty = 0;
        if (_thirdPartyMappings is not { } apps)
        {
            ThirdPartyMappingCount = "0";
            ThirdPartyMappingDetail = missing;
            ThirdPartyMappingTip = "";
        }
        else
        {
            // Every mapping in the catalogue, repeats included; the distinct counts are in the tooltip.
            thirdParty = apps.AllApplicationMappings + apps.PatchMappings;
            ThirdPartyMappingCount = thirdParty.ToString("N0");
            ThirdPartyMappingDetail = $"{apps.AllApplicationMappings:N0} CVE-to-application + {apps.PatchMappings:N0} CVE-to-patch";
            ThirdPartyMappingTip =
                $"CVE-to-application (vuln_associations.json): {apps.AllApplicationMappings:N0} mappings in {apps.AssociationRecords:N0} records; " +
                $"{apps.ApplicationMappings:N0} distinct pairs of {apps.MappedCves:N0} CVEs and {apps.MappedApplications:N0} applications.\n" +
                $"CVE-to-patch (patch_aggregation_v2.json): {apps.PatchMappings:N0} links; {apps.PatchedCves:N0} distinct CVEs on " +
                $"{apps.PatchesWithCves:N0} of {apps.PatchRecords:N0} patch records.\nNot limited to this device.";
        }

        if (_systemMappings is { } system)
        {
            SystemMappingCount = system.All.ToString("N0");
            SystemMappingDetail = $"{system.AssociationRecords:N0} CVE-to-operating-system + {system.PatchLinks:N0} CVE-to-system-patch";
            SystemMappingTip =
                $"CVE-to-operating-system (vuln_system_associations.json): {system.AssociationRecords:N0} records = Windows {system.WindowsRecords:N0} + " +
                $"Linux {system.LinuxRecords:N0} + macOS {system.MacRecords:N0}; {system.AssociatedCves:N0} distinct CVEs. " +
                $"The Windows records carry {system.WindowsKbLinks:N0} CVE-to-KB article links.\n" +
                $"CVE-to-system-patch (patch_system_aggregation_v2.json): {system.PatchLinks:N0} links; {system.PatchedCves:N0} distinct CVEs on " +
                $"{system.PatchesWithCves:N0} of {system.PatchRecords:N0} system patches.\nNot limited to this device.";
            TotalMappingCount = (thirdParty + system.All).ToString("N0");
            TotalMappingDetail = $"{thirdParty:N0} third-party + {system.All:N0} system";
        }
        else if (_systemMappingsCounted)
        {
            SystemMappingCount = "0";
            SystemMappingDetail = missing;
            SystemMappingTip = "";
            TotalMappingCount = thirdParty.ToString("N0");
            TotalMappingDetail = $"{thirdParty:N0} third-party; the system files are not on this machine";
        }
        else
        {
            // The system files are over 1 GB and are counted after the page is ready.
            SystemMappingCount = TotalMappingCount = "…";
            SystemMappingDetail = "Counting the operating-system files (over 1 GB)…";
            TotalMappingDetail = $"{thirdParty:N0} third-party + system, still being counted";
        }

        foreach (string name in new[] { nameof(TotalMappingCount), nameof(TotalMappingDetail), nameof(ThirdPartyMappingCount), nameof(ThirdPartyMappingDetail),
                     nameof(ThirdPartyMappingTip), nameof(SystemMappingCount), nameof(SystemMappingDetail), nameof(SystemMappingTip) })
            Changed(name);
    }

    /// <summary>Runs on a background thread, after the catalogue pages are ready: reads the 1 GB file as a stream.</summary>
    private void CountSystemMappings(SdkLocation sdk)
    {
        SystemCveMappings? counted = null;
        try
        {
            counted = CentralizedOsDetection.CountSystemMappings(sdk);
            if (counted is not null)
                OesisLog.Write($"System mappings: {counted.AssociationRecords:N0} associations (Windows {counted.WindowsRecords:N0}, Linux {counted.LinuxRecords:N0}, " +
                               $"macOS {counted.MacRecords:N0}; {counted.AssociatedCves:N0} CVEs; {counted.WindowsKbLinks:N0} KB links), " +
                               $"{counted.PatchLinks:N0} patch links ({counted.PatchedCves:N0} CVEs on {counted.PatchesWithCves:N0} of {counted.PatchRecords:N0} patches)");
        }
        catch (Exception problem) when (problem is IOException or JsonException or UnauthorizedAccessException)
        {
            OesisLog.Write($"System mappings could not be counted: {problem.Message}");
        }
        ReleaseMemory();
        OnUi(() =>
        {
            _systemMappings = counted;
            _systemMappingsCounted = true;
            ShowMappings();
        });
    }

    /// <summary>Runs on a background thread: the catalogue files are large.</summary>
    private void LoadCatalog(SdkLocation sdk)
    {
        if (_catalog.Count > 0) return;
        try
        {
            Catalog? catalog = CatalogReader.Load(sdk);
            IReadOnlyList<RollbackTarget> rollbackTargets = Rollback.ReadTargets(sdk);
            Dictionary<int, CatalogPatch> patches = PatchCatalog.ReadLatest(sdk);
            CatalogRow[] rows = catalog?.Products
                .Select(p => new CatalogRow(p)
                {
                    Patch = patches.GetValueOrDefault(p.Signature),
                    RollbackTargets = [.. rollbackTargets.Where(t => t.Signatures.Contains(p.Signature)).DistinctBy(t => t.Version)],
                })
                .ToArray() ?? [];
            ReleaseMemory();
            OnUi(() =>
            {
                if (catalog is null)
                {
                    CatalogMessage = "The support chart was not found. Run the SDK downloader to get OPSWAT-SDK/extract/compliance.";
                    return;
                }
                _catalog = rows;
                ShowCveMappings(catalog.Mappings);
                _rollbackTargets = rollbackTargets;
                ShowRollbackTargets();
                CatalogCategories.Clear();
                CatalogCategories.Add(AllCategories);
                foreach (string category in rows.SelectMany(r => r.Entry.Categories).Distinct().OrderBy(c => c))
                    CatalogCategories.Add(category);
                CatalogCategory = AllCategories;
                string published = BuildInfo.SupportChartPublished(SdkLocation.Find());
                CatalogPublished = published == ""
                    ? $"Support chart dated {catalog.Published} (time zone not stated in the file)"
                    : $"Support chart published {published}, local time";
                Changed(nameof(CatalogPublished));
                CatalogMessage = "";
                RefreshCatalogs();
                IndexSupportChart();
                ShowRemovalRows();
                ShowConsoleApplications();
            });
        }
        catch (Exception problem) when (problem is IOException or JsonException or KeyNotFoundException or InvalidOperationException)
        {
            OnUi(() => CatalogMessage = $"The catalogue could not be read: {problem.Message}");
        }

        // Last, because it is the slow one: the system-level mappings. The pages above are already showing.
        CountSystemMappings(sdk);
    }

    private void RefreshCatalogs()
    {
        CatalogRow[] onPlatform = _catalog
            .Where(row => CatalogPlatform == "All platforms" || row.Platform == CatalogPlatform)
            .ToArray();
        CatalogRow[] vapm = onPlatform.Where(row => row.Entry.InVapmCatalog).ToArray();

        PostureProductCount = onPlatform.Select(r => (r.Entry.Product, r.Platform)).Distinct().Count();
        PostureSignatureCount = onPlatform.Length;
        PostureVendorCount = onPlatform.Select(r => r.Vendor).Distinct().Count();
        PostureCertifiedCount = onPlatform.Count(r => r.Certification != "");
        VapmCveCount = vapm.Count(r => r.Entry.CveDetection);
        VapmAutoPatchCount = vapm.Count(r => r.Entry.AutoPatching);
        VapmBackgroundCount = vapm.Count(r => r.Entry.BackgroundPatching);
        VapmFreshInstallCount = vapm.Count(r => r.Entry.FreshInstall);
        VapmAppRemoverCount = vapm.Count(r => r.Entry.AppRemover);
        VapmRollbackCount = vapm.Count(r => r.CanRollBack);
        foreach (string name in new[] { nameof(PostureProductCount), nameof(PostureSignatureCount), nameof(PostureVendorCount),
                     nameof(PostureCertifiedCount), nameof(VapmCveCount), nameof(VapmAutoPatchCount), nameof(VapmBackgroundCount),
                     nameof(VapmFreshInstallCount), nameof(VapmAppRemoverCount), nameof(VapmRollbackCount) }) Changed(name);

        bool Matches(CatalogRow row) =>
            (CatalogCategory == AllCategories || row.Entry.Categories.Contains(CatalogCategory)) &&
            (CatalogSearch == "" ||
             row.Name.Contains(CatalogSearch, StringComparison.OrdinalIgnoreCase) ||
             row.Vendor.Contains(CatalogSearch, StringComparison.OrdinalIgnoreCase) ||
             row.Categories.Contains(CatalogSearch, StringComparison.OrdinalIgnoreCase));

        PostureCatalog = onPlatform.Where(Matches).ToArray();
        VapmCatalog = vapm.Where(Matches).ToArray();
    }

    // ---- Location -------------------------------------------------------------------

    private GeoLocation? _location;
    public bool HasLocation => _location is not null;
    public bool HasNoLocation => _location is null;
    public string LocationCountry => _location?.Country ?? "";
    public string LocationHeading => _location is null ? "" : $"{_location.Country} ({_location.CountryCode})";
    public string LocationCoordinates => _location is null ? "" : $"{_location.Latitude}, {_location.Longitude}";
    public double Latitude => Number(_location?.Latitude);
    public double Longitude => Number(_location?.Longitude);

    private void ShowLocation(GeoLocation? location)
    {
        _location = location;
        Changed(nameof(HasLocation)); Changed(nameof(HasNoLocation)); Changed(nameof(LocationCountry));
        Changed(nameof(LocationHeading)); Changed(nameof(LocationCoordinates));
        Changed(nameof(Latitude)); Changed(nameof(Longitude));
    }

    private static double Number(string? text) =>
        double.TryParse(text, System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out double value) ? value : 0;

    // ---- Posture, browsers, drivers -------------------------------------------------

    public ObservableCollection<PostureRow> PostureChecks { get; } = [];
    public ObservableCollection<BrowserExtension> Extensions { get; } = [];
    public ObservableCollection<DriverRow> DriverPatches { get; } = [];
    public ObservableCollection<InstalledDriver> InstalledDrivers { get; } = [];
    public ObservableCollection<Fact> BiosFacts { get; } = [];
    public string InstalledDriversHeading => $"Installed drivers: {InstalledDrivers.Count}";

    public string PostureSummary =>
        $"{PostureChecks.Count(c => c.Check.Passed)} of {PostureChecks.Count} checks passed";

    private string _driverMessage = "";
    public string DriverMessage { get => _driverMessage; private set { Set(ref _driverMessage, value); Changed(nameof(HasDriverMessage)); } }
    public bool HasDriverMessage => DriverMessage != "";
    public bool HasDriverPatches => DriverPatches.Count > 0;

    // ---- Device ---------------------------------------------------------------------

    public ObservableCollection<Fact> DeviceFacts { get; } = [];
    public ObservableCollection<HardwareGroup> Hardware { get; } = [];

    private string _deviceTitle = "";
    public string DeviceTitle { get => _deviceTitle; private set => Set(ref _deviceTitle, value); }

    private string _deviceSubtitle = "";
    public string DeviceSubtitle { get => _deviceSubtitle; private set => Set(ref _deviceSubtitle, value); }

    private void ShowDevice(OperatingSystemInfo? os, DeviceModel model, JsonNode? hardware, GeoLocation? location)
    {
        DeviceTitle = $"{model.Manufacturer} {model.Model}".Trim();
        DeviceSubtitle = os is null ? "" : $"{os.Name}  ·  {os.Version}";

        DeviceFacts.Clear();
        Hardware.Clear();
        if (os is not null)
        {
            DeviceFacts.Add(new Fact("Operating system", os.Name));
            DeviceFacts.Add(new Fact("Version", os.Version));
            DeviceFacts.Add(new Fact("Build", os.Build));
            DeviceFacts.Add(new Fact("Architecture", os.Architecture));
            DeviceFacts.Add(new Fact("Computer type", ScoreRow.Words(os.ComputerType)));
        }
        DeviceFacts.Add(new Fact("Manufacturer", model.Manufacturer));
        DeviceFacts.Add(new Fact("Model", model.Model));
        DeviceFacts.Add(new Fact("Virtual machine", model.IsVirtual ? "Yes" : "No"));
        ShowLocation(location);

        // The hardware reply differs per platform, so show whatever the SDK returned.
        if (hardware is not JsonObject components) return;
        string[] bookkeeping = ["method", "code", "timing", "timestamp"];
        foreach (var (key, value) in components)
        {
            if (bookkeeping.Contains(key)) continue;
            if (value is JsonArray items)
            {
                Hardware.Add(new HardwareGroup(ScoreRow.Words(key), items.Select(Describe).ToArray()));
            }
            else if (value is JsonValue)
            {
                DeviceFacts.Add(new Fact(ScoreRow.Words(key), value.ToString()));
            }
        }
    }

    /// <summary>One hardware item as a title and a line of details.</summary>
    private static Fact Describe(JsonNode? item)
    {
        if (item is not JsonObject properties) return new Fact(item?.ToString() ?? "", "");

        string title = (properties["description"] ?? properties["name"] ?? properties["model"])?.ToString() ?? "";
        var details = properties
            .Where(p => p.Value is JsonValue && p.Key is not ("description" or "name" or "model"))
            .Select(p => $"{ScoreRow.Words(p.Key)}: {p.Value}")
            .Concat(properties
                .Where(p => p.Value is JsonArray { Count: > 0 })
                .Select(p => $"{ScoreRow.Words(p.Key)}: {string.Join(", ", ((JsonArray)p.Value!).Select(v => v?.ToString()))}"));
        string line = string.Join("  ·  ", details.Take(5));
        return title == "" ? new Fact(line, "") : new Fact(title, line);
    }

    // ---- SDK calls panel ------------------------------------------------------------

    public ObservableCollection<CallRow> Calls { get; } = [];

    private CallRow? _selectedCall;
    public CallRow? SelectedCall
    {
        get => _selectedCall;
        set { Set(ref _selectedCall, value); Changed(nameof(HasSelectedCall)); Changed(nameof(InspectorText)); }
    }
    public bool HasSelectedCall => SelectedCall is not null;

    private bool _showCalls; // the panel starts minimized; the strip on the right edge expands it
    public bool ShowCalls { get => _showCalls; set => Set(ref _showCalls, value); }

    public ICommand ToggleCallsCommand { get; }

    /// <summary>Shows the vulnerability call that produced a product's row.</summary>
    private void SelectCallFor(int signature)
    {
        string marker = $"\"signature\": {signature}";
        SelectedCall = Calls.FirstOrDefault(c => c.Call.Method == 50505 && HasMarker(c.Request, marker)) ?? SelectedCall;

        static bool HasMarker(string request, string marker)
        {
            int at = request.IndexOf(marker, StringComparison.Ordinal);
            return at >= 0 && (at + marker.Length >= request.Length || !char.IsDigit(request[at + marker.Length]));
        }
    }

    // ---- Console: try any method ----------------------------------------------------

    /// <summary>Core, Posture, VAPM, AppRemover, ...: which group of methods the console lists.</summary>
    public ObservableCollection<string> ConsoleCategories { get; } = [AllMethods, .. Methods.Categories];

    /// <summary>The first category: every method, whatever module it belongs to.</summary>
    public const string AllMethods = "All";

    /// <summary>How the method and application pickers are ordered: by name, or by method id and signature id.</summary>
    public IReadOnlyList<string> ConsoleSorts { get; } = ["Alphabetical", "By ID (method id, signature id)"];

    private string _consoleSort = "Alphabetical";
    public string ConsoleSort
    {
        get => _consoleSort;
        set
        {
            if (value is null) return;
            Set(ref _consoleSort, value);
            ShowConsoleMethods(select: ConsoleMethod.Id);
            ShowConsoleApplications();
        }
    }
    private bool ConsoleSortById => ConsoleSort != "Alphabetical";

    private string _consoleCategory = Methods.Vapm;
    public string ConsoleCategory
    {
        get => _consoleCategory;
        set
        {
            if (value is null) return;
            Set(ref _consoleCategory, value);
            ShowConsoleMethods(select: null);
        }
    }

    /// <summary>Called when the full method list has been read from the SDK documentation.</summary>
    private void ShowConsoleCategories()
    {
        int selected = ConsoleMethod.Id;
        ConsoleCategories.Clear();
        ConsoleCategories.Add(AllMethods);
        foreach (string category in Methods.Categories) ConsoleCategories.Add(category);
        Changed(nameof(ConsoleCategory));
        ShowConsoleMethods(select: selected);
        Changed(nameof(ConsoleMethodCount));
    }

    private void ShowConsoleMethods(int? select)
    {
        if (_syncingConsole) return;
        _syncingConsole = true;
        try
        {
            ConsoleMethods.Clear();
            // "All" lists every method once: a few are filed under two categories.
            IEnumerable<SdkMethod> methods = ConsoleCategory == AllMethods
                ? Methods.All.DistinctBy(m => m.Id)
                : Methods.All.Where(m => m.Category == ConsoleCategory);
            methods = ConsoleSortById ? methods.OrderBy(m => m.Id) : methods.OrderBy(m => m.Name, StringComparer.OrdinalIgnoreCase);

            foreach (SdkMethod method in methods)
            {
                // With the box ticked, leave out the methods the chosen application does not support.
                bool supported = !ConsoleOnlySupportedMethods || ConsoleProduct is null || !method.NeedsSignature ||
                                 Supports(ConsoleProduct, method);
                if (supported) ConsoleMethods.Add(method);
            }
        }
        finally
        {
            _syncingConsole = false;
        }
        ConsoleMethod = ConsoleMethods.FirstOrDefault(m => m.Id == select) ?? ConsoleMethods.FirstOrDefault() ?? ConsoleMethod;
    }

    // ---- Which method works with which application ------------------------------------
    //
    // Not every method works with every product: GetRealTimeProtectionState only makes sense
    // for an antimalware product, GetFirewallState for a firewall, GetPlugins for a browser.
    // The support chart lists, for each product signature, the methods it answers
    // ("enabled_controls"). The console uses that list in both directions.

    private Dictionary<int, CatalogRow> _chartBySignature = [];
    private HashSet<string> _chartMethods = [];
    private bool _syncingConsole;

    /// <summary>
    /// The installed applications that can be chosen: all of them, or with the box ticked only
    /// the ones the support chart lists for the chosen method.
    /// </summary>
    public ObservableCollection<ProductRow> ConsoleApplications { get; } = [];

    private bool _consoleOnlySupportingApplications;
    /// <summary>When ticked, the application list shows only what the support chart lists for the chosen method.</summary>
    public bool ConsoleOnlySupportingApplications
    {
        get => _consoleOnlySupportingApplications;
        set { Set(ref _consoleOnlySupportingApplications, value); ShowConsoleApplications(); }
    }

    /// <summary>The heading of the application picker, which says when the method does not use one.</summary>
    public string ConsoleApplicationLabel => ConsoleMethod.NeedsSignature ? "APPLICATION" : "APPLICATION  ·  NOT USED BY THIS METHOD";

    private bool _consoleOnlySupportedMethods;
    /// <summary>When ticked, the method list shows only what the chosen application supports.</summary>
    public bool ConsoleOnlySupportedMethods
    {
        get => _consoleOnlySupportedMethods;
        set { Set(ref _consoleOnlySupportedMethods, value); ShowConsoleMethods(select: ConsoleMethod.Id); }
    }

    /// <summary>Whether the chosen method needs Administrator for the chosen application, from the support chart.</summary>
    public string ConsoleAdminNote =>
        ConsoleProduct is { } application && ConsoleMethod.NeedsSignature &&
        _chartBySignature.TryGetValue(application.Product.Signature, out CatalogRow? chart) && chart.Entry.AdminMethods is not null
            ? chart.NeedsAdmin(ConsoleMethod.Name)
                ? $"{ConsoleMethod.Name} needs Administrator for {application.Name}."
                : $"{ConsoleMethod.Name} works as a standard user for {application.Name}."
            : "";

    private string _consoleSupportNote = "";
    public string ConsoleSupportNote { get => _consoleSupportNote; private set => Set(ref _consoleSupportNote, value); }

    /// <summary>Indexes the support chart for this platform. Called when the catalogue has loaded.</summary>
    private void IndexSupportChart()
    {
        string platform = OperatingSystem.IsWindows() ? "Windows" : OperatingSystem.IsMacOS() ? "macOS" : "Linux";
        _chartBySignature = _catalog
            .Where(row => row.Platform == platform)
            .GroupBy(row => row.Entry.Signature)
            .ToDictionary(group => group.Key, group => group.First());
        _chartMethods = [.. _catalog.SelectMany(row => row.Entry.Methods)];
    }

    /// <summary>
    /// Does the support chart say this application answers this method? Methods the chart does not
    /// track per product (the VAPM ones, such as GetProductVulnerability) count as supported.
    /// </summary>
    private bool Supports(ProductRow application, SdkMethod method) =>
        !_chartMethods.Contains(method.Name) ||
        (_chartBySignature.TryGetValue(application.Product.Signature, out CatalogRow? chart) && chart.Entry.Methods.Contains(method.Name));

    /// <summary>
    /// Fills the application picker. Every installed application can be chosen, because the
    /// support chart is a guide and a developer may want to see what the SDK answers for any
    /// product; the box limits the list to the applications the chart lists for the method.
    /// </summary>
    private void ShowConsoleApplications()
    {
        if (_syncingConsole) return;
        _syncingConsole = true;
        ProductRow? previous = ConsoleProduct;
        try
        {
            ConsoleApplications.Clear();
            IEnumerable<ProductRow> applications = Products.Where(a =>
                !ConsoleOnlySupportingApplications || !ConsoleMethod.NeedsSignature || Supports(a, ConsoleMethod));
            applications = ConsoleSortById
                ? applications.OrderBy(a => a.Product.Signature)
                : applications.OrderBy(a => a.Name, StringComparer.OrdinalIgnoreCase);
            foreach (ProductRow application in applications) ConsoleApplications.Add(application);
        }
        finally
        {
            _syncingConsole = false;
        }
        ConsoleProduct = previous is not null && ConsoleApplications.Contains(previous) ? previous : ConsoleApplications.FirstOrDefault();

        int supporting = Products.Count(a => Supports(a, ConsoleMethod));
        ConsoleSupportNote =
            !ConsoleMethod.NeedsSignature ? "" :
            !_chartMethods.Contains(ConsoleMethod.Name) ? "The support chart does not limit this method to particular products." :
            $"{supporting} of {Products.Count} installed applications support {ConsoleMethod.Name}, according to the support chart." +
            (ConsoleOnlySupportingApplications ? "" : " All of them are listed; for the others the SDK usually answers that the method is not supported.");
    }

    /// <summary>The page of the SDK method reference for the chosen method.</summary>
    public Uri ConsoleDocumentation => ConsoleMethod.Documentation;
    public string ConsoleDocumentationLabel => $"Open the documentation for {ConsoleMethod.Name}";

    public string ConsoleMethodCount => $"{Methods.All.Select(m => m.Id).Distinct().Count()} methods";

    /// <summary>The inputs the chosen method accepts, from the SDK documentation.</summary>
    public string ConsoleInputs => ConsoleMethod.Inputs == "" ? "This method takes no inputs besides the ones in the request." : ConsoleMethod.Inputs;

    /// <summary>True while the console is asking before running a method that changes the device.</summary>
    private bool _consoleConfirming;
    public bool ConsoleConfirming { get => _consoleConfirming; private set => Set(ref _consoleConfirming, value); }

    public string ConsoleWarning => $"{ConsoleMethod.Name} can change this device. Run it?";

    public ICommand CancelConsoleCommand { get; }

    /// <summary>The methods of the chosen category. Any other method can be typed into the request.</summary>
    public ObservableCollection<SdkMethod> ConsoleMethods { get; } = [.. Methods.All.Where(m => m.Category == Methods.Vapm)];

    private SdkMethod _consoleMethod = Methods.All.First(m => m.Id == 50505);
    public SdkMethod ConsoleMethod
    {
        get => _consoleMethod;
        set
        {
            if (value is null) return;
            Set(ref _consoleMethod, value);
            ConsoleConfirming = false;
            ShowConsoleApplications();
            Changed(nameof(ConsoleAdminNote));
            Changed(nameof(ConsoleApplicationLabel));
            Changed(nameof(ConsolePurpose)); Changed(nameof(ConsoleInputs)); Changed(nameof(ConsoleWarning)); Changed(nameof(ConsoleDocumentation)); Changed(nameof(ConsoleDocumentationLabel));
            BuildConsoleRequest();
        }
    }

    private ProductRow? _consoleProduct;
    public ProductRow? ConsoleProduct
    {
        get => _consoleProduct;
        set
        {
            Set(ref _consoleProduct, value);
            BuildConsoleRequest();
            Changed(nameof(ConsoleAdminNote));
            if (ConsoleOnlySupportedMethods) ShowConsoleMethods(select: ConsoleMethod.Id);
        }
    }

    public string ConsolePurpose => ConsoleMethod.NeedsSignature
        ? $"{ConsoleMethod.Purpose}. This method needs an application."
        : $"{ConsoleMethod.Purpose}. This method does not use an application.";

    /// <summary>Writes the request for the chosen method and application. It can still be edited by hand.</summary>
    private void BuildConsoleRequest() =>
        ConsoleRequest = ConsoleMethod.Request(ConsoleProduct?.Product.Signature ?? 0);

    private string _consoleRequest = Methods.All.First(m => m.Id == 50505).Request(0);
    public string ConsoleRequest { get => _consoleRequest; set => Set(ref _consoleRequest, value ?? ""); }

    private string _consoleResponse = "";
    public string ConsoleResponse { get => _consoleResponse; private set => Set(ref _consoleResponse, value); }

    public ICommand SendCommand { get; }

    private async Task SendConsoleRequestAsync()
    {
        if (_oesis is null)
        {
            ConsoleResponse = "The SDK is still starting. Try again in a moment.";
            return;
        }
        int method;
        try { method = JsonNode.Parse(ConsoleRequest)?["input"]?["method"]?.GetValue<int>() ?? -1; }
        catch (Exception problem) when (problem is JsonException or InvalidOperationException or FormatException)
        {
            ConsoleResponse = "This is not a valid request:\n" + problem.Message;
            return;
        }

        // Ask first when the method in the request is not a read-only one (or is not a known method).
        bool changesDevice = Methods.All.FirstOrDefault(m => m.Id == method)?.ChangesDevice ?? true;
        if (changesDevice && !ConsoleConfirming)
        {
            ConsoleConfirming = true;
            return;
        }
        ConsoleConfirming = false;

        string request = ConsoleRequest;
        OesisCall call = await Task.Run(() => _oesis.InvokeRaw(request));
        ConsoleResponse = $"Return code {call.ReturnCode}  ·  {call.Elapsed.TotalMilliseconds:F0} ms\n\n{call.ResponseJson}";
        // The call is added to the list by a queued UI action; select it once that has run.
        Dispatcher.UIThread.Post(() => SelectedCall = Calls.FirstOrDefault(), DispatcherPriority.Background);
    }

    // ---- Helpers --------------------------------------------------------------------

    /// <summary>
    /// Gives back the memory used to read the large catalogue files. They are hundreds of megabytes,
    /// read once, and .NET does not return such large blocks promptly by itself; on a machine with
    /// little free memory that makes everything slow. Call it off the UI thread.
    /// </summary>
    private static void ReleaseMemory()
    {
        System.Runtime.GCSettings.LargeObjectHeapCompactionMode = System.Runtime.GCLargeObjectHeapCompactionMode.CompactOnce;
        GC.Collect();
    }

    private void Report(string status, double progress = 0) => OnUi(() => { Status = status; Progress = progress; });

    private static void OnUi(Action action) => Dispatcher.UIThread.Post(action);

    public void Dispose() => _oesis?.Dispose();
}
