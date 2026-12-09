using System.Collections.ObjectModel;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Windows.Input;
using Avalonia.Media;
using Oesis.Core;

namespace Oesis.Showcase.ViewModels;

/// <summary>One operating-system patch on the OS Patches page, with the CVEs it removes.</summary>
public sealed record SystemPatchRow(string Id, string Title, string Category, string Severity, string State, IReadOnlyList<OsVulnerability> Fixes)
{
    public int CveCount => Fixes.Count;
    public string CveText => Fixes.Count == 0 ? "" : $"{Fixes.Count} CVE{(Fixes.Count == 1 ? "" : "s")}";
    public IBrush StateBrush => State == "Missing" ? Palette.Warning : Palette.Good;
    public string Heading => $"{Id}  ·  {State}{(Severity == "" ? "" : "  ·  " + Severity)}";
    public IReadOnlyList<SystemCveRow> Cves { get; } = [.. Fixes.Select(v => new SystemCveRow(v))];
}

/// <summary>One CVE of the operating system.</summary>
public sealed record SystemCveRow(OsVulnerability Finding)
{
    public string Id => Finding.Cve.Id;
    public string Severity => Finding.Cve.Severity;
    public IBrush SeverityBrush => Palette.ForStatus(Finding.Cve.Severity);
    public string Cvss => Finding.Cve.CvssScore;
    public string FixedBy => Finding.FixKeys.Count == 0 ? "Not named"
        : string.Join(", ", Finding.FixKeys) + (Finding.FixedIn == "" ? "" : $"  (fixed in {Finding.FixedIn})");
    public string Published => Finding.Cve.Published?.ToString("yyyy-MM-dd") ?? "";
    public string Description => Finding.Cve.Description;
    public Uri TriUrl => new($"https://tri.opswat.com/vulnerabilities/{Finding.Cve.Id}");
}

/// <summary>One CVE in the BIOS, firmware or a driver.</summary>
public sealed record DriverCveRow(DriverCve Cve)
{
    public string Id => Cve.Id;
    public string Severity => Cve.Severity == "" ? "Not rated" : Cve.Severity;
    public IBrush SeverityBrush => Palette.ForStatus(Cve.Severity);
    public string Category => Cve.Category;
    public string FixedBy => Cve.FixedByPatches.Count == 0 ? "No missing patch reaches the fix" : string.Join(", ", Cve.FixedByPatches);
    public string Published => Cve.Published?.ToString("yyyy-MM-dd") ?? "";
    public string Description => Cve.Description;
    public Uri TriUrl => new($"https://tri.opswat.com/vulnerabilities/{Cve.Id}");
}

// The OS Patches page: the operating system assessed through its own updater.
// The SDK calls are in Oesis.Core/OsScan.cs; this file shows what they returned.
public sealed partial class MainViewModel
{
    /// <summary>Missing patches, and updates the SDK names as the fix for a CVE, each with its CVEs.</summary>
    public ObservableCollection<SystemPatchRow> SystemPatches { get; } = [];
    public ObservableCollection<SystemPatchRow> SystemInstalled { get; } = [];
    public ObservableCollection<SystemCveRow> SystemCves { get; } = [];

    public ICommand ScanOperatingSystemCommand => new RelayCommand(() => _ = ScanOperatingSystemAsync());

    private OsScan? _osScan;
    private bool _osScanLoaded;

    private bool _isScanningOs;
    public bool IsScanningOs { get => _isScanningOs; private set { Set(ref _isScanningOs, value); Changed(nameof(CanScanOs)); } }
    public bool CanScanOs => !IsScanningOs;

    private string _osScanStatus = "Not scanned yet. The scan asks the operating system's updater and takes about a minute and a half.";
    public string OsScanStatus { get => _osScanStatus; private set => Set(ref _osScanStatus, value); }

    public string SystemName => _osScan is null ? "Not scanned" : _osScan.OsName;
    public string SystemVersion => _osScan?.OsVersion ?? "";
    public string SystemAgent => _osScan is null || _osScan.Replies.AgentSignature == 0 ? "Not found" : _osScan.Replies.AgentName;
    public string SystemAgentDetail => _osScan is null || _osScan.Replies.AgentSignature == 0 ? "" : $"Signature {_osScan.Replies.AgentSignature}: every call below uses it";
    public int SystemMissingCount => _osScan?.Missing.Count ?? 0;
    public int SystemInstalledCount => _osScan?.Installed.Count ?? 0;
    public int SystemCveCount => _osScan?.Vulnerabilities.Count ?? 0;
    public string SystemPatchHeading => $"{SystemPatches.Count} patch{(SystemPatches.Count == 1 ? "" : "es")} to install, with the CVEs each removes";

    private SystemPatchRow? _selectedSystemPatch;
    public SystemPatchRow? SelectedSystemPatch
    {
        get => _selectedSystemPatch;
        set { Set(ref _selectedSystemPatch, value); Changed(nameof(HasSelectedSystemPatch)); }
    }
    public bool HasSelectedSystemPatch => SelectedSystemPatch is not null;

    /// <summary>
    /// Shows the saved OS scan, if there is one. Called at launch, so the page has the last
    /// results at once, like the rest of the app; a new scan then replaces them in the background.
    /// </summary>
    private async Task OpenOsPageAsync()
    {
        if (_osScanLoaded) return;
        _osScanLoaded = true;

        OsScan? saved = await Task.Run(() => OsScanReplies.Load() is { } replies ? OperatingSystemScan.Read(replies) : null);
        if (saved is not null && _osScan is null)
        {
            ShowOsScan(saved);
            OsScanStatus = $"Showing the scan saved {saved.Replies.Scanned:yyyy-MM-dd HH:mm}. {saved.Replies.Note}".Trim();
        }
    }

    /// <summary>
    /// Scans the operating system with live SDK calls; they appear in the SDK inspector as they
    /// are made. It runs after every device scan and from the button on the page. One scan at a
    /// time: asking while one is running gives back the one that is running.
    /// </summary>
    public Task ScanOperatingSystemAsync() =>
        _osScanTask is { IsCompleted: false } running ? running : _osScanTask = RunOsScanAsync();

    private Task? _osScanTask;

    private async Task RunOsScanAsync()
    {
        if (_oesis is not { } oesis)
        {
            OsScanStatus = "The SDK is not running, so the operating system cannot be scanned now. Use Scan again first.";
            return;
        }

        IsScanningOs = true;
        _osScanLoaded = true;
        OsScanStatus = (_osScan is null ? "Scanning" : $"Showing the scan saved {_osScan.Replies.Scanned:yyyy-MM-dd HH:mm}; scanning again") +
                       ": asking the updater for missing and installed patches, then for the CVEs. About a minute and a half…";
        try
        {
            OsScan scan = await Task.Run(() =>
            {
                OsScanReplies replies = OperatingSystemScan.Run(oesis);
                replies.Save();
                return OperatingSystemScan.Read(replies);
            });
            ShowOsScan(scan);
            OsScanStatus = $"Scanned at {scan.Replies.Scanned:HH:mm:ss}. {scan.Replies.Note}".Trim();
        }
        catch (Exception problem) when (problem is OesisException or IOException or JsonException)
        {
            OsScanStatus = $"The operating system could not be scanned: {problem.Message}";
        }
        finally
        {
            IsScanningOs = false;
        }
    }

    private void ShowOsScan(OsScan scan)
    {
        _osScan = scan;

        // A patch and its CVEs: the SDK names, for each CVE, the update that fixes it. The updater's
        // own missing list often has only the newest update, or nothing while Windows has not yet
        // offered it, so an update named as a fix is listed too.
        // On Linux the fix is a newer package, so the CVEs are grouped by the affected package.
        var byKb = scan.Vulnerabilities
            .SelectMany(v => v.FixKeys.Select(key => (Kb: key, Finding: v)))
            .GroupBy(pair => pair.Kb)
            .ToDictionary(group => group.Key, group => group.Select(pair => pair.Finding).ToArray());

        var patches = new List<SystemPatchRow>();
        var listed = new HashSet<string>();
        foreach (OsPatch patch in scan.Missing)
        {
            listed.Add(patch.FixKey);
            patches.Add(new SystemPatchRow(patch.Id, patch.Title, patch.Category, patch.Severity, "Missing",
                byKb.GetValueOrDefault(patch.FixKey) ?? []));
        }
        foreach (var (key, findings) in byKb.Where(pair => !listed.Contains(pair.Key)))
            patches.Add(new SystemPatchRow(key, key.StartsWith("KB", StringComparison.Ordinal)
                    ? "Named by GetProductVulnerability as the fix; not in the updater's missing list"
                    : $"Affected package; fixed in {findings[0].FixedIn}. The updater's sources offer no newer package yet",
                "", "", "Missing", findings));

        // The patches that remove CVEs come first.
        SystemPatches.Clear();
        foreach (SystemPatchRow row in patches.OrderByDescending(p => p.CveCount)) SystemPatches.Add(row);

        SystemInstalled.Clear();
        foreach (OsPatch patch in scan.Installed)
            SystemInstalled.Add(new SystemPatchRow(patch.Id, patch.Title, patch.Category, patch.Severity, "Installed", []));

        SystemCves.Clear();
        foreach (OsVulnerability finding in scan.Vulnerabilities) SystemCves.Add(new SystemCveRow(finding));

        SelectedSystemPatch = SystemPatches.FirstOrDefault(p => p.CveCount > 0) ?? SystemPatches.FirstOrDefault();
        foreach (string name in new[] { nameof(SystemName), nameof(SystemVersion), nameof(SystemAgent), nameof(SystemAgentDetail),
                     nameof(SystemMissingCount), nameof(SystemInstalledCount), nameof(SystemCveCount), nameof(SystemPatchHeading) })
            Changed(name);
    }

    // ---- BIOS, firmware and driver vulnerabilities (method 50904), on the BIOS and drivers page ----

    public ObservableCollection<DriverCveRow> DriverCves { get; } = [];

    private string _driverCveMessage = "";
    public string DriverCveMessage { get => _driverCveMessage; private set => Set(ref _driverCveMessage, value); }

    private string _driverCveCoverage = "";
    /// <summary>Which manufacturers and machine types the SDK's driver CVE data covers.</summary>
    public string DriverCveCoverage { get => _driverCveCoverage; private set => Set(ref _driverCveCoverage, value); }
    public bool HasDriverCves => DriverCves.Count > 0;
    public string DriverCveHeading => HasDriverCves
        ? $"{DriverCves.Count} open CVE{(DriverCves.Count == 1 ? "" : "s")} in the BIOS, firmware and drivers"
        : "BIOS, FIRMWARE AND DRIVER VULNERABILITIES";

    private void ShowDriverVulnerabilities(DriverVulnerabilityScan scan)
    {
        DriverCves.Clear();
        foreach (DriverCve cve in scan.Cves.OrderByDescending(c => c.Severity is "critical" or "important").ThenBy(c => c.Id))
            DriverCves.Add(new DriverCveRow(cve));
        DriverCveMessage = scan.Message != "" || scan.Vendor == "" ? scan.Message
            : $"Matched for {scan.Vendor}, machine type {scan.MachineType}, from driv.dat.";
        DriverCveCoverage = scan.Coverage;
        Changed(nameof(HasDriverCves)); Changed(nameof(DriverCveHeading));
    }

    /// <summary>One of the SDK's replies from the OS scan, for the raw JSON window: "missing", "installed" or "vulnerabilities".</summary>
    public CveJsonView OsReply(string which)
    {
        if (_osScan is not { } scan)
            return new CveJsonView("Not scanned yet", "", "Scan the operating system first.", "", null);

        int signature = scan.Replies.AgentSignature;
        var (title, method, json, summary) = which switch
        {
            "missing" => ("Missing patches", "GetMissingPatches (method 1013)", scan.Replies.MissingJson,
                $"•  {scan.Missing.Count} patches the updater says are not installed\n•  Each entry has: {Fields(scan.Replies.MissingJson)}"),
            "installed" => ("Installed patches", "GetInstalledPatches (method 1023)", scan.Replies.InstalledJson,
                $"•  {scan.Installed.Count} patches installed\n•  By category: {Counts(scan.Installed.Select(p => p.Category))}\n•  Each entry has: {Fields(scan.Replies.InstalledJson)}"),
            _ => ("Operating-system vulnerabilities", "GetProductVulnerability (method 50505)", scan.Replies.VulnerabilityJson,
                $"•  {scan.Vulnerabilities.Count} CVEs for the installed build\n•  By OPSWAT severity: {Counts(scan.Vulnerabilities.Select(v => v.Cve.Severity))}\n" +
                $"•  Fixed by: {Counts(scan.Vulnerabilities.SelectMany(v => v.FixKeys))}"),
        };

        const int shown = 60_000;
        string text = json.Length <= shown ? json : json[..shown] + $"\n\n… {json.Length - shown:N0} more characters not shown here. Copy JSON copies the whole reply.";
        return new CveJsonView(title, $"{scan.OsName}  ·  the result of {method} for signature {signature} ({scan.Replies.AgentName})", text, summary, null) { FullJson = json };

        static string Counts(IEnumerable<string> values)
        {
            string[] groups = [.. values.Select(v => v == "" ? "not stated" : v).GroupBy(v => v).OrderByDescending(g => g.Count()).Select(g => $"{g.Count()} {g.Key.ToLowerInvariant()}")];
            return groups.Length == 0 ? "none" : string.Join(", ", groups);
        }
        static string Fields(string reply)
        {
            try
            {
                return (JsonNode.Parse(reply)?["result"]?["patches"] as JsonArray)?.FirstOrDefault() is JsonObject first
                    ? string.Join(", ", first.Select(p => p.Key)) : "nothing: the list is empty";
            }
            catch (JsonException) { return "the reply could not be read"; }
        }
    }
}
