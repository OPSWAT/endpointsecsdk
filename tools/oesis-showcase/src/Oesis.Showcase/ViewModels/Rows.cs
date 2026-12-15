using System.Text.Json.Nodes;
using Avalonia.Media;
using Oesis.Core;

namespace Oesis.Showcase.ViewModels;

/// <summary>One installed application, filled in as the scan progresses.</summary>
public sealed class ProductRow(Product product) : ObservableObject
{
    private string _version = "";
    private IReadOnlyList<CveRow> _cves = [];
    private LatestInstaller? _installer;
    private string _installStatus = "";
    private bool _confirmingInstall;

    public Product Product { get; } = product;
    public string Name => Product.Name;
    public string Vendor => Product.Vendor;
    public string Categories => Product.CategoryNames;
    public string SignatureText => $"Signature {Product.Signature}";

    /// <summary>How the application appears in the console's picker.</summary>
    public string Label => $"{Product.Name}  ({Product.Signature})";

    private string _installerJson = "";

    /// <summary>The SDK's reply to GetLatestInstaller (method 50300) for this application, as returned.</summary>
    public string InstallerJson { get => _installerJson; set => Set(ref _installerJson, value); }

    private string _vulnerabilityJson = "";

    /// <summary>The SDK's reply to GetProductVulnerability (method 50505) for this application, as returned.</summary>
    public string VulnerabilityJson
    {
        get => _vulnerabilityJson;
        // A text box with hundreds of thousands of characters makes the window stop responding
        // while it lays them out, so a long reply is cut. The whole reply is in the app log.
        set => Set(ref _vulnerabilityJson, value.Length <= 40_000
            ? value
            : value[..40_000] + $"\n\n… {value.Length - 40_000:N0} more characters not shown. The whole reply is in the app log (Logs page).");
    }

    public string Version
    {
        get => _version;
        set
        {
            Set(ref _version, value);
            Changed(nameof(PatchState)); Changed(nameof(PatchBrush)); Changed(nameof(CanInstall));
            Changed(nameof(CanRollBack)); Changed(nameof(RollbackNote)); Changed(nameof(RollbackQuestion));
        }
    }

    public IReadOnlyList<CveRow> Cves
    {
        get => _cves;
        set
        {
            Set(ref _cves, value);
            Changed(nameof(CveCount)); Changed(nameof(CveText)); Changed(nameof(CveBrush)); Changed(nameof(HasCves));
        }
    }

    public LatestInstaller? Installer
    {
        get => _installer;
        set
        {
            Set(ref _installer, value);
            Changed(nameof(LatestVersion)); Changed(nameof(PatchState)); Changed(nameof(PatchBrush));
            Changed(nameof(InstallerUrl)); Changed(nameof(InstallerSha256)); Changed(nameof(HasInstaller));
            Changed(nameof(CanInstall)); Changed(nameof(InstallQuestion));
        }
    }

    private string? _cveProblem;

    /// <summary>
    /// Why the SDK could not check this application for CVEs, or null when it did. Such an
    /// application is not assessed, which is not the same as having no CVEs.
    /// </summary>
    public string? CveProblem
    {
        get => _cveProblem;
        set
        {
            Set(ref _cveProblem, value);
            Changed(nameof(CveText)); Changed(nameof(CveCountText)); Changed(nameof(NoCvesText));
        }
    }

    public int CveCount => Cves.Count;
    public bool HasCves => CveCount > 0;
    public string CveText => CveProblem is not null ? "Not assessed" : CveCount == 0 ? "None" : CveCount == 1 ? "1 CVE" : $"{CveCount} CVEs";
    public string CveCountText => CveProblem is not null ? "NOT ASSESSED" : CveCount.ToString();
    public string NoCvesText => CveProblem is null
        ? "None found in the installed version."
        : $"Not assessed: {CveProblem}. This does not mean the application has no CVEs.";
    public IBrush CveBrush => CveCount == 0 ? Palette.Muted : Palette.ForStatus(Cves[0].Severity);

    public bool HasInstaller => Installer is not null;
    public string LatestVersion => Installer?.Version ?? "";
    public string InstallerUrl => Installer?.Url ?? "";
    public string InstallerSha256 => Installer?.FirstSha256 ?? "";

    /// <summary>"Up to date", "Update available" or "" when the SDK has no patch for this product.</summary>
    public string PatchState =>
        Installer is null || Version == "" ? "" :
        IsOlder(Version, Installer.Version) ? "Update available" : "Up to date";

    public IBrush PatchBrush => PatchState == "Update available" ? Palette.Warning : Palette.Good;

    public bool CanInstall => PatchState == "Update available" && Installer is { Url.Length: > 0 };

    /// <summary>True while the app is asking "are you sure?" before installing.</summary>
    public bool ConfirmingInstall { get => _confirmingInstall; set => Set(ref _confirmingInstall, value); }

    public string InstallStatus { get => _installStatus; set => Set(ref _installStatus, value); }

    public string InstallQuestion => $"Download and install {Name} {LatestVersion} on this device?";

    public bool HasFindings => HasCves || PatchState == "Update available";

    /// <summary>Compares dotted versions number by number, so "2.53.24" equals "2.53.24.0".</summary>
    // ---- Rollback: an earlier version OPSWAT has approved for this product ----

    private RollbackTarget? _rollback;
    public RollbackTarget? Rollback
    {
        get => _rollback;
        set
        {
            Set(ref _rollback, value);
            Changed(nameof(CanRollBack)); Changed(nameof(RollbackNote)); Changed(nameof(RollbackQuestion)); Changed(nameof(RollbackLabel));
        }
    }

    /// <summary>True when an approved earlier version exists and is older than what is installed.</summary>
    public bool CanRollBack => Rollback is not null && Version != "" && IsOlder(Rollback.Version, Version);

    public string RollbackLabel => Rollback is null ? "Roll back" : $"Roll back to {Rollback.Version}";

    public string RollbackNote =>
        Rollback is null ? "No approved rollback version in the catalogue" :
        CanRollBack ? $"Approved rollback version: {Rollback.Version} (released {Rollback.ReleaseDate})" :
        $"Approved rollback version {Rollback.Version} is not older than the installed version";

    public string RollbackQuestion => Rollback is null ? "" :
        $"Roll {Name} back from {Version} to {Rollback.Version}? It is uninstalled and reinstalled; its settings and data are not kept.";

    private bool _confirmingRollback;
    public bool ConfirmingRollback { get => _confirmingRollback; set => Set(ref _confirmingRollback, value); }

    private static bool IsOlder(string installed, string latest)
    {
        long[] a = Numbers(installed), b = Numbers(latest);
        if (a.Length == 0 || b.Length == 0) return false; // not a dotted number: cannot tell

        for (int i = 0; i < Math.Max(a.Length, b.Length); i++)
        {
            long left = i < a.Length ? a[i] : 0, right = i < b.Length ? b[i] : 0;
            if (left != right) return left < right;
        }
        return false;

        static long[] Numbers(string version)
        {
            string[] parts = version.Split('.');
            return parts.All(p => long.TryParse(p, out _)) ? parts.Select(long.Parse).ToArray() : [];
        }
    }
}

/// <summary>One CVE, with the product it was found in.</summary>
public sealed record CveRow(Cve Cve, string ProductName)
{
    /// <summary>The installed application this CVE was found in. Null in the Vulnerability Catalog.</summary>
    public ProductRow? Owner { get; init; }

    public string Id => Cve.Id;
    public string Severity => Cve.Severity;
    public string Description { get; } = string.Join(' ', Cve.Description.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries)); // one line
    public IBrush SeverityBrush => Palette.ForStatus(Cve.Severity);
    public int SeverityRank => Cve.SeverityIndex;

    // The details the SDK's vulnerability data holds for this CVE.
    public string CvssScore => Cve.CvssScore;
    public string Cvss => Cve.CvssScore == "" ? "Not scored" : $"{Cve.CvssScore} {Cve.CvssSeverity}   {Cve.CvssVector}".Trim();
    public string Epss => double.TryParse(Cve.EpssScore, System.Globalization.CultureInfo.InvariantCulture, out double score) ? $"{score:P1}" : "";
    public string EpssDetail => Epss == "" ? "Not available"
        : $"{Epss} chance of exploitation in the next 30 days" +
          (double.TryParse(Cve.EpssPercentile, System.Globalization.CultureInfo.InvariantCulture, out double percentile) ? $" (higher than {percentile:P0} of CVEs)" : "");
    public string Cwe => Cve.Cwe == "" ? "Not classified" : Cve.Cwe;
    public string FixedIn => Cve.FixedIn == "" ? "Not listed" : Cve.FixedIn;
    public string Published => Cve.Published?.ToString("yyyy-MM-dd") ?? "Unknown";
    public string Modified => Cve.Modified?.ToString("yyyy-MM-dd") ?? "Unknown";
    public IReadOnlyList<Uri> References { get; } = (Cve.References ?? [])
        .Select(url => Uri.TryCreate(url, UriKind.Absolute, out Uri? link) ? link : null)
        .Where(link => link is not null && link.Scheme is "https" or "http")
        .Select(link => link!)
        .ToArray();

    // Only filled in for the Vulnerability Catalog.
    public string Exploited => Cve.KnownExploited ? "Yes" : "";
    public string ExploitedDetail => Cve.KnownExploited ? "Known to be exploited (CISA KEV)" : "";
    public string AffectedProducts => Cve.Products.Count == 0 ? "None of the products in the support chart" : string.Join(",  ", Cve.Products);

    // The chain shown for a finding: what is installed -> the finding -> the update that fixes it.
    public string InstalledText => Owner is null ? ProductName : $"{Owner.Name} {Owner.Version}".Trim();
    public string UpdateText =>
        Owner is { PatchState: "Update available" } ? $"{Owner.Name} {Owner.LatestVersion}" :
        Cve.FixedIn != "" ? Cve.FixedIn :
        Owner is { HasInstaller: true } ? "The installed version is the latest the SDK knows" : "No update listed by the SDK";
    public string FindingHeading => $"{ProductName} finding details";
    public string InstalledVersion => Owner?.Version ?? "";
    public string State => Owner is { PatchState: "Update available" } ? "Update available" : "";

    /// <summary>This CVE on OPSWAT's threat intelligence site.</summary>
    public Uri TriUrl => new($"https://tri.opswat.com/vulnerabilities/{Cve.Id}");
}

/// <summary>One category of the security score.</summary>
public sealed record ScoreRow(ScoreCategory Category)
{
    public string Name => Words(Category.Name);
    public int Score => Category.Score;
    public int MaxScore => Category.MaxScore;
    public string ScoreText => $"{Category.Score} / {Category.MaxScore}";
    public IBrush Brush => Palette.ForStatus(Category.Status);

    public string Title => Category.Name switch
    {
        "anti_malware" => "Antimalware",
        "antiphishing" => "Antiphishing",
        "unwanted_apps" => "Unwanted apps",
        var name => Words(name),
    };

    public Avalonia.Media.Imaging.Bitmap Icon => Icons.ForScoreCategory(Category.Name);

    /// <summary>Points lost in this category; the Overview lists these as deductions.</summary>
    public int Deduction => Math.Max(0, Category.MaxScore - Category.Score);
    public bool NeedsAttention => Deduction > 0;
    public string DeductionText => $"{Title}  −{Deduction}";
    public IBrush DeductionBrush => Category.Score == 0 ? Palette.Bad : Palette.Warning;

    /// <summary>The page that holds the evidence behind this category.</summary>
    public string EvidencePage => Category.Name switch
    {
        "vulnerabilities" => "Vulnerabilities",
        "antiphishing" => "Browsers",
        "patch_management" or "backup" or "unwanted_apps" => "Applications",
        _ => "Compliance",
    };

    /// <summary>What the SDK found, in a few words. Falls back to the raw details for unknown categories.</summary>
    public string Finding
    {
        get
        {
            if (Category.Details is not JsonObject d) return "No details reported";
            bool Flag(string key) => d[key]?.ToString() == "true";
            string Number(string key) => d[key]?.ToString() ?? "0";

            return Category.Name switch
            {
                "anti_malware" => Flag("has_active_threats") ? "Threats detected"
                    : !Flag("rtp_enabled") ? "Real-time protection is off"
                    : !Flag("definitions_up_to_date") ? "Definitions are out of date"
                    : !Flag("scan_in_time") ? "No recent scan"
                    : "Protected and up to date",
                "antiphishing" => $"{Number("browsers_protected")} of {Number("browsers_detected")} browsers protected",
                "encryption" => Flag("fully_encrypted") ? "All disks encrypted"
                    : Flag("system_drive_encrypted") ? "System drive encrypted" : "Not encrypted",
                "backup" => $"{Number("products_detected")} backup products detected",
                "vulnerabilities" => $"{Number("total_cves")} known CVEs in installed software",
                "patch_management" => Number("required_patches") == "0" ? "No required patches reported" : $"{Number("required_patches")} required patches missing",
                "firewall" => Flag("any_enabled")
                    ? $"{(d["products"] as JsonArray)?.FirstOrDefault()?["name"] ?? "Firewall"} enabled" : "Firewall is off",
                "unwanted_apps" => Number("pua_count") == "0" ? "No unwanted applications identified" : $"{Number("pua_count")} unwanted applications",
                _ => Summary,
            };
        }
    }

    /// <summary>The SDK's details for this category as one readable line.</summary>
    public string Summary
    {
        get
        {
            if (Category.Details is not JsonObject details) return "";
            var parts = new List<string>();
            foreach (var (key, value) in details)
            {
                if (value is JsonValue scalar)
                {
                    parts.Add($"{Words(key)}: {(scalar.TryGetValue(out bool flag) ? (flag ? "yes" : "no") : scalar.ToString())}");
                }
                else if (value is JsonArray items && key is "products" or "browsers")
                {
                    var names = items.Select(i => i?["name"]?.ToString()).Where(n => n is not null).Take(4);
                    parts.Insert(0, string.Join(", ", names));
                }
            }
            return string.Join("  ·  ", parts.Where(p => p != ""));
        }
    }

    /// <summary>"anti_malware" -> "Anti malware".</summary>
    public static string Words(string key)
    {
        string text = key.Replace('_', ' ');
        return text.Length == 0 ? text : char.ToUpperInvariant(text[0]) + text[1..];
    }
}

/// <summary>One control of the compliance framework.</summary>
public sealed record ControlRow(ComplianceControl Control)
{
    public string Id => Control.Id;
    public string Title => Control.Title;
    public string Description => Control.Description;
    public string Evidence => Control.Evidence;
    public string Result => Control.Status switch { ControlStatus.Pass => "Pass", ControlStatus.Fail => "Fail", _ => "No data" };
    public IBrush Brush => Control.Status switch { ControlStatus.Pass => Palette.Good, ControlStatus.Fail => Palette.Bad, _ => Palette.Muted };
}

/// <summary>One product signature in the Posture or VAPM catalog.</summary>
public sealed record CatalogRow(SupportedProduct Entry)
{
    public string Name => Entry.SignatureName;
    public string Vendor => Entry.Vendor;
    public string Platform => Entry.Platform;
    public string Heading => $"Signature {Entry.Signature}  ·  {Entry.Platform}  ·  {Entry.Vendor}";
    public string Categories => string.Join(", ", Entry.Categories);
    public int MethodCount => Entry.Methods.Count;
    /// <summary>The supported methods, each marked when it needs Administrator for this product.</summary>
    public string Methods => string.Join(",  ", Entry.Methods.OrderBy(m => m)
        .Select(m => Entry.AdminMethods?.Contains(m) == true ? $"{m} (Administrator)" : m));

    public string AdminSummary =>
        Entry.AdminMethods is null ? "Not known: the detailed support chart (raw_json.js) is not on this machine" :
        Entry.AdminMethods.Count == 0 ? "None: every supported method works as a standard user" :
        $"{Entry.AdminMethods.Count} of {Entry.Methods.Count} methods: {string.Join(",  ", Entry.AdminMethods)}";

    public string AdminCount => Entry.AdminMethods is null ? "" : Entry.AdminMethods.Count.ToString();

    public bool NeedsAdmin(string method) => Entry.AdminMethods?.Contains(method) == true;

    /// <summary>"Platinum" or "Gold" when OPSWAT has certified this product, else "".</summary>
    public string Certification =>
        Entry.Certifications.Any(c => c.EndsWith("platinum")) ? "Platinum" :
        Entry.Certifications.Any(c => c.EndsWith("gold")) ? "Gold" : "";
    public IBrush CertificationBrush => Certification == "Platinum" ? Palette.Accent : Palette.Warning;
    public string CertificationDetail => Entry.Certifications.Count == 0 ? "Not certified" : string.Join(",  ", Entry.Certifications);

    public string TestedVersions => Entry.TestedVersions.Count == 0
        ? "None listed"
        : $"{Entry.TestedVersions.Count} versions, most recently {string.Join(",  ", Entry.TestedVersions.TakeLast(8))}";

    public string CveDetection => Yes(Entry.CveDetection);
    public string AutoPatching => Yes(Entry.AutoPatching);
    public string BackgroundPatching => Yes(Entry.BackgroundPatching);
    public string FreshInstall => Yes(Entry.FreshInstall);
    public string AppRemover => Yes(Entry.AppRemover);

    /// <summary>"Background", "Automatic", "Manual" or "": the best kind of patching the SDK offers for this product.</summary>
    public string PatchKind =>
        Entry.BackgroundPatching ? "Background" : Entry.AutoPatching ? "Automatic" : Entry.ManualPatching ? "Manual" : "";
    public int KnownCves => Entry.KnownCves;

    public string PatchSummary =>
        (Entry.AutoPatching ? "Automatic patching" : Entry.ManualPatching ? "Manual patching only" : "No patching") +
        (Entry.BackgroundPatching ? "  ·  installs in the background" : "") +
        (Entry.FreshInstall ? "  ·  can be installed when absent" : "");
    public string PatchTested => Entry.PatchTestedVersion == "" ? "Not listed" : Entry.PatchTestedVersion;
    public string PatchNote => Entry.PatchNote == "" ? "None" : Entry.PatchNote;
    public string CveSummary => Entry.CveDetection ? $"Yes: {Entry.KnownCves:N0} known CVEs for this product" : "No";
    public string AppRemoverSummary => !Entry.AppRemover
        ? "Not supported"
        : Entry.AppRemoverVersions.Count == 0 ? "Supported" : $"Supported for versions {string.Join(", ", Entry.AppRemoverVersions.TakeLast(10))}";

    // ---- The newest patch in the catalogue (patch_aggregation_v2.json), when there is one ----

    public CatalogPatch? Patch { get; init; }
    public bool HasPatch => Patch is not null;
    public string PatchVersion => Patch?.Version ?? "";
    /// <summary>Year-month-day, so the column sorts by date.</summary>
    public string PatchDate => Patch?.Released?.ToString("yyyy-MM-dd") ?? "";
    public string PatchLatest => Patch is null ? "No patch record in the catalogue for this signature"
        : $"{Patch.Version}, released {(PatchDate == "" ? "on a date the catalogue does not give" : PatchDate)}";
    public string PatchUrl => Patch?.Main?.Url is { Length: > 0 } url ? url : "Not listed";
    public string PatchHash => Patch?.Main?.Sha256 is { Length: > 0 } hash ? hash : "Not listed";
    public string PatchPackages => Patch is null ? "" : Patch.Packages.Count <= 1 || Patch.Main is null
        ? ""
        : $"Shown: {Describe(Patch.Main)}. The catalogue has {Patch.Packages.Count} packages for this patch, one per language or architecture.";

    // ---- Rollback: the earlier versions OPSWAT has approved as rollback targets (is_rollback_target) ----

    public IReadOnlyList<RollbackTarget> RollbackTargets { get; init; } = [];
    public bool CanRollBack => RollbackTargets.Count > 0;
    public string RollbackSupport => CanRollBack ? "Yes" : "";
    public string RollbackSummary => !CanRollBack
        ? "Not supported: the catalogue has no approved rollback target for this signature"
        : $"Supported: {RollbackTargets.Count} approved target version{(RollbackTargets.Count == 1 ? "" : "s")}, " +
          string.Join(", ", RollbackTargets.Take(6).Select(t => t.ReleaseDate == "" ? t.Version : $"{t.Version} ({t.ReleaseDate})")) +
          (RollbackTargets.Count > 6 ? ", …" : "");

    // More of the patch record. Each is "" when there is no patch, so the grid column stays empty.
    public string PatchReboot => Patch?.RequiresRestart ?? "";
    public string PatchRebootDetail => Patch is null ? "" :
        Words(Patch.RequiresRestart) + (Patch.RestartType is "" or "unspecified" ? "" : $"  ·  restart type: {Patch.RestartType}");
    public string PatchArchitectures => Patch is null ? "" : Patch.Architectures.Count == 0 ? "Not stated" : string.Join(", ", Patch.Architectures);
    public string PatchInstallNotes => Patch is null ? "" :
        $"Close the application first: {Words(Patch.RequiresCloseFirst)}  ·  uninstall the old version first: {Words(Patch.RequiresUninstallFirst)}  ·  " +
        $"background install: {Words(Patch.BackgroundPatching)}  ·  fresh install: {Words(Patch.FreshInstallable)}";
    public string PatchRecord => Patch is null ? "" :
        $"{Patch.PatchId}  ·  source: {Words(Patch.DataSource)}  ·  last changed {(Patch.LastModified == "" ? "not stated" : Patch.LastModified)}" +
        (Patch.CvesResolved > 0 ? $"  ·  resolves {Patch.CvesResolved} listed CVEs" : "");
    public Uri? PatchEulaUrl => Uri.TryCreate(Patch?.Eula, UriKind.Absolute, out Uri? link) && link.Scheme.StartsWith("http") ? link : null;
    public bool HasPatchEula => PatchEulaUrl is not null;

    /// <summary>Every installer of the patch: architecture, language, URL and SHA-256. The first 12 are shown.</summary>
    public IReadOnlyList<PackageRow> PatchPackageRows => Patch is null ? [] : [.. Patch.Packages.Take(12).Select(p => new PackageRow(p))];
    public string PatchPackagesHeading => Patch is null ? "" : Patch.Packages.Count <= 12
        ? $"ALL {Patch.Packages.Count} PACKAGES OF THIS PATCH"
        : $"THE FIRST 12 OF {Patch.Packages.Count} PACKAGES OF THIS PATCH";

    private static string Words(string value) => value == "" ? "not stated" : value;

    /// <summary>The vendor's release notes, when the catalogue links to them.</summary>
    public Uri? PatchNotesUrl => Uri.TryCreate(Patch?.ReleaseNotes, UriKind.Absolute, out Uri? link) && link.Scheme.StartsWith("http") ? link : null;
    public bool HasPatchNotes => PatchNotesUrl is not null;

    private static string Describe(PatchPackage package) =>
        string.Join(", ", new[] { string.Join("/", package.Architectures), string.Join("/", package.Languages.Take(3)) }.Where(part => part != "")) is { Length: > 0 } text
            ? text : "the first package";

    private static string Yes(bool value) => value ? "Yes" : "";
}

/// <summary>One SDK file on the Build page: its size, kind, and the modules that need it.</summary>
public sealed record DeploymentFileRow(SdkFile File, bool UseLocalTime = true)
{
    public string Name => File.Name;
    public long Bytes => File.Bytes;
    public string Size => File.Bytes >= 1048576 ? $"{File.Bytes / 1048576.0:F1} MB" : $"{File.Bytes / 1024.0:F0} KB";
    public string Kind => File.IsData ? "Data, 4 hours" : "Engine, 2 weeks";
    /// <summary>Engine files: the SDK version and the file's build. Data files have no version, only a release time.</summary>
    public string Version => File.Version;
    /// <summary>When OPSWAT released this copy of the file. Sorts by date.</summary>
    public string Released => File.Released is not { } time ? "" :
        UseLocalTime ? time.ToLocalTime().ToString("yyyy-MM-dd HH:mm") : time.ToUniversalTime().ToString("yyyy-MM-dd HH:mm") + " GMT";
    public string Posture => File.Posture ? "Yes" : "";
    /// <summary>"Yes" for the libraries; for the databases, which size of Vulnerability uses them.</summary>
    public string Vulnerability =>
        File.Vulnerability ? "Yes" : File.VulnerabilityCompact ? "Compact" : File.VulnerabilityFull ? "Full" : File.OsData ? "With OS" : "";
    public string Patch => File.Patch ? "Yes" : "";
    public string AppRemover => File.AppRemover ? "Yes" : "";
    public string Purpose => File.FoundIn == "" ? File.Purpose : $"{File.Purpose}. Found in {File.FoundIn}, not in the SDK folder";
}

/// <summary>How much one module needs on disk, core files included, split into engine and data.</summary>
public sealed record ModuleSize(string Module, string Total, string Engine, string Data, string Note, string Files)
{
    /// <summary>A module that comes in sizes: the smallest and the largest set of files.</summary>
    public static ModuleSize OfRange(string module, IEnumerable<SdkFile> smallest, IEnumerable<SdkFile> largest, string note)
    {
        ModuleSize low = Of(module, smallest), high = Of(module, largest);
        return new ModuleSize(module, $"{low.Total.Replace(" MB", "")} to {high.Total}", low.Engine,
            $"{low.Data.Replace(" MB", "")} to {high.Data}", note, $"Smallest: {low.Files}. Largest: {high.Files}");
    }

    public static ModuleSize Of(string module, IEnumerable<SdkFile> files, string note = "")
    {
        SdkFile[] list = [.. files];
        static string Megabytes(long bytes) => $"{bytes / 1048576.0:F0} MB";
        // Each card names its data files: libwaresource, which every module needs, and its own databases.
        string data = string.Join(", ", list.Where(f => f.IsData).Select(f => f.Name));
        return new ModuleSize(module, Megabytes(list.Sum(f => f.Bytes)),
            Megabytes(list.Where(f => !f.IsData).Sum(f => f.Bytes)), Megabytes(list.Where(f => f.IsData).Sum(f => f.Bytes)),
            note, data);
    }
}

/// <summary>One installer file of a patch, for the list on the Patch Catalog page.</summary>
public sealed record PackageRow(PatchPackage Package)
{
    public string Target =>
        (Package.Architectures.Count == 0 ? "any architecture" : string.Join("/", Package.Architectures)) + "  ·  " +
        (Package.Languages.Count == 0 ? "any language" : string.Join(", ", Package.Languages.Take(6)) + (Package.Languages.Count > 6 ? ", …" : ""));
    public string Url => Package.Url == "" ? "No download URL listed" : Package.Url;
    public string Sha256 => Package.Sha256 == "" ? "No SHA-256 listed" : Package.Sha256;
}

/// <summary>One installed application on the AppRemover page, with what the support chart says about removing it.</summary>
public sealed record RemovalRow(ProductRow Product, CatalogRow? Chart)
{
    public string Name => Product.Name;
    public string Vendor => Product.Vendor;
    public string Version => Product.Version;
    public int Signature => Product.Product.Signature;
    public bool CanRemove => Chart?.Entry.AppRemover == true;
    public string Support => CanRemove ? "Supported" : Chart is null ? "Not in the chart" : "Not supported";
    public IBrush SupportBrush => CanRemove ? Palette.Good : Palette.Muted;
    public string Detail => $"Signature {Signature}  ·  installed version {Version}  ·  " +
        (Chart is null ? "This product is not in the support chart." : $"AppRemover: {Chart.AppRemoverSummary}");
}

/// <summary>One tick box of the policy editor: does this resource require this check?</summary>
public sealed class RequirementToggle(string id, string name, bool required, Action changed) : ObservableObject
{
    private bool _isRequired = required;

    public string Id { get; } = id;
    public string Name { get; } = name;

    public bool IsRequired
    {
        get => _isRequired;
        set { Set(ref _isRequired, value); changed(); }
    }

    private CheckResult? _check;
    /// <summary>How this device does on the check, whether or not the resource requires it.</summary>
    public CheckResult? Check
    {
        get => _check;
        set { Set(ref _check, value); Changed(nameof(Mark)); Changed(nameof(MarkBrush)); Changed(nameof(Tip)); }
    }
    /// <summary>✓ passes, ✕ fails, ? could not be verified.</summary>
    public string Mark => Check?.Status switch { CheckStatus.Pass => "✓", CheckStatus.Fail => "✕", null => "", _ => "?" };
    public IBrush MarkBrush => Check?.Status switch { CheckStatus.Pass => Palette.Good, CheckStatus.Fail => Palette.Bad, _ => Palette.Warning };
    public string Tip => Check is null ? Name : $"{Check.Name}: {Check.Status switch { CheckStatus.Pass => "this device passes", CheckStatus.Fail => "this device fails", _ => "could not be verified" }}. {Check.Detail}";
}

/// <summary>
/// One resource in the policy editor: a tick box per posture check, and beside them the
/// decision those ticks lead to on this device, so a change and its consequence are seen together.
/// </summary>
public sealed class PolicyResourceRow(ProtectedResource resource, IReadOnlyList<RequirementToggle> requirements) : ObservableObject
{
    public ProtectedResource Resource { get; } = resource;
    public IReadOnlyList<RequirementToggle> Requirements { get; } = requirements;
    public string Name => Resource.Name;
    public string Type => Resource.Type;

    private AccessDecision? _decision;
    /// <summary>What AccessPolicy.Decide says for the ticks as they are now, saved or not.</summary>
    public AccessDecision? Decision
    {
        get => _decision;
        set { _decision = value; Changed(); Changed(nameof(Verdict)); Changed(nameof(VerdictLine)); Changed(nameof(VerdictBrush)); Changed(nameof(Reason)); }
    }

    /// <summary>"Allowed" or "Blocked": a word, so the verdict does not rest on colour alone.</summary>
    public string Verdict => Decision is null ? "Not decided yet" : Decision.Granted ? "Allowed" : "Blocked";
    public string VerdictLine => $"{Name} — {Verdict}";
    public IBrush VerdictBrush => Decision is null ? Palette.Muted : Decision.Granted ? Palette.Good : Palette.Bad;
    public string Reason => Decision?.Reason ?? "Waiting for the scan to finish.";
}

/// <summary>One named posture check of the access policy.</summary>
public sealed record CheckRow(CheckResult Check)
{
    public string Name => Check.Name;
    public string Detail => Check.Detail;
    public string Result => Check.Status switch { CheckStatus.Pass => "Pass", CheckStatus.Fail => "Fail", _ => "Unknown" };
    public IBrush Brush => Check.Status switch { CheckStatus.Pass => Palette.Good, CheckStatus.Fail => Palette.Bad, _ => Palette.Muted };
}

/// <summary>Whether the device may reach one resource of the access policy.</summary>
public sealed record DecisionRow(AccessDecision Decision)
{
    public string Name => Decision.Resource.Name;
    public string Type => Decision.Resource.Type.ToUpperInvariant();
    public string Description => Decision.Resource.Description;
    public string Verdict => Decision.Granted ? "Access allowed" : "Access blocked";
    public IBrush Brush => Decision.Granted ? Palette.Good : Palette.Bad;
    public string Reason => Decision.Reason;
    public IReadOnlyList<CheckRow> Requirements { get; } = Decision.Checks.Select(c => new CheckRow(c)).ToArray();
}

/// <summary>One posture check and whether it passed.</summary>
public sealed record PostureRow(PostureCheck Check)
{
    public string Area => Check.Area;
    public string Product => Check.Product;
    public string Rule => Check.Check;
    public string Detail => Check.Detail;
    public string Result => Check.Passed ? "Pass" : "Fail";
    public IBrush Brush => Check.Passed ? Palette.Good : Palette.Bad;
}

/// <summary>One driver or firmware update.</summary>
public sealed record DriverRow(DriverPatch Patch)
{
    public string Title => Patch.Title;
    public string Kind => $"{Patch.Category}  ·  {Patch.Component}";
    public string Versions => $"{Patch.CurrentVersion}  →  {Patch.TargetVersion}";
    public string Severity => Patch.Severity;
    public IBrush SeverityBrush => Palette.ForStatus(Patch.Severity);
    public string Reboot => Patch.RebootRequired ? "Restart needed" : "";
}

/// <summary>A label and a value, for the device page.</summary>
public sealed record Fact(string Label, string Value);

/// <summary>A group of hardware items, e.g. "Network adapters".</summary>
public sealed record HardwareGroup(string Title, IReadOnlyList<Fact> Items);

/// <summary>One SDK call in the "SDK calls" panel.</summary>
public sealed record CallRow(OesisCall Call)
{
    public string MethodText => Call.Method < 0 ? "setup" : Call.Method.ToString();
    public string MethodLabel => Call.Method < 0 ? "wa_api_setup" : $"Method {Call.Method}";
    public string Name => Call.Name;
    public string Timing => $"{Call.Elapsed.TotalMilliseconds:F0} ms";
    public IBrush Brush => Call.Succeeded ? Palette.Good : Palette.Warning;

    /// <summary>"OK", or the SDK's own explanation of a negative return code.</summary>
    public string ResultText => Call.Succeeded
        ? "OK"
        : $"Code {Call.ReturnCode}: {Call.Error?["description"]?.ToString() ?? "no description"}";
    public string Source => $"Oesis.Core/{Call.SourceFile}  →  {Call.SourceMember}()";
    public string Request => Call.RequestJson;

    /// <summary>Very large replies are cut so the text box stays responsive.</summary>
    public string Response => Call.ResponseJson.Length <= 60_000
        ? Call.ResponseJson
        : Call.ResponseJson[..60_000] + $"\n\n… {Call.ResponseJson.Length - 60_000:N0} more characters not shown";
}
