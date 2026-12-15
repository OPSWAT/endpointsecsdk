using System.Text.Json;
using System.Text.Json.Nodes;

namespace Oesis.Core;

/// <summary>One operating-system patch, as GetMissingPatches or GetInstalledPatches reports it.</summary>
public sealed record OsPatch(string Id, string Title, string Category, string Severity, string Description, string Vendor)
{
    /// <summary>The KB number without "KB", for matching against a CVE's fix. "" when the patch has none (Linux, macOS).</summary>
    public string KbNumber => Id.StartsWith("KB", StringComparison.OrdinalIgnoreCase) && Id[2..].All(char.IsDigit) ? Id[2..] : "";

    /// <summary>What a CVE's fix is matched on: "KB5132061" on Windows, the package name on Linux.</summary>
    public string FixKey => KbNumber != "" ? "KB" + KbNumber : Id;
}

/// <summary>
/// One CVE of the operating system, with what fixes it when the SDK names it: KB numbers on
/// Windows; on Linux the installed packages that are affected (updating them is the fix) and
/// the version the fix arrived in, for example "libsoup3 3.7.3 or later".
/// </summary>
public sealed record OsVulnerability(Cve Cve, IReadOnlyList<string> FixedByKbs, IReadOnlyList<string> FixedByPackages, string FixedIn)
{
    /// <summary>The same keys as OsPatch.FixKey, so a CVE can be set beside the patch that removes it.</summary>
    public IReadOnlyList<string> FixKeys => [.. FixedByKbs.Select(kb => "KB" + kb), .. FixedByPackages];
}

/// <summary>
/// The SDK's replies from one scan of the operating system, exactly as returned. They are kept
/// (os-scan.json in the app's data folder) so the page can show the last scan without waiting.
/// </summary>
public sealed record OsScanReplies(
    DateTime Scanned,
    int AgentSignature,
    string AgentName,
    string OsInfoJson,
    string MissingJson,
    string InstalledJson,
    string VulnerabilityJson,
    string Note)
{
    public static string File => Path.Combine(OesisLog.DataFolder, "os-scan.json");

    public void Save()
    {
        Directory.CreateDirectory(OesisLog.DataFolder);
        System.IO.File.WriteAllText(File, JsonSerializer.Serialize(this, StoredJson.Default.OsScanReplies));
    }

    public static OsScanReplies? Load()
    {
        try
        {
            return System.IO.File.Exists(File) ? JsonSerializer.Deserialize(System.IO.File.ReadAllText(File), StoredJson.Default.OsScanReplies) : null;
        }
        catch (Exception problem) when (problem is JsonException or IOException)
        {
            return null;
        }
    }
}

/// <summary>What one scan of the operating system found.</summary>
public sealed record OsScan(
    OsScanReplies Replies,
    string OsName,
    string OsVersion,
    IReadOnlyList<OsPatch> Missing,
    IReadOnlyList<OsPatch> Installed,
    IReadOnlyList<OsVulnerability> Vulnerabilities);

/// <summary>
/// OESIS patch management for the operating system itself: which OS patches are missing, which
/// are installed, and which CVEs the OS has.
///
/// The operating system is assessed through its own updater, which the SDK detects as a
/// patch-management product: the Windows Update Agent on Windows (signature 1103), and the
/// software updater the SDK finds on macOS and Linux. The calls, in order:
///
///   1. DetectProducts (0), category 12       find the updater and its signature
///   2. GetMissingPatches (1013)              the patches the updater says are not installed
///   3. GetInstalledPatches (1023)            the patches that are
///   4. load the OS databases                 Windows: wuov2.dat (50302) and wiv-lite.dat (50520)
///   5. GetProductVulnerability (50505)       with the updater's signature: the CVEs of the OS,
///                                            each naming the update that fixes it
///
/// Steps 2 and 3 ask the operating system's update service and take about 20 seconds each on
/// Windows; step 5 takes up to a minute.
/// </summary>
public static class OperatingSystemScan
{
    private const int PatchManagementCategory = 12;

    /// <summary>Makes the calls above and returns the replies as the SDK gave them.</summary>
    public static OsScanReplies Run(OesisClient oesis)
    {
        OesisCall osInfo = oesis.Invoke(1, "GetOSInfo");

        // 1. The updater. On Windows only the Windows Update Agent answers for the OS; the other
        //    patch-management products found (RMM agents, Intune and so on) do not.
        OesisCall detect = oesis.Invoke(0, "DetectProducts", new JsonObject { ["category"] = PatchManagementCategory });
        JsonNode[] agents = [.. (detect.Result?["detected_products"] as JsonArray ?? []).Where(p => p is not null).Select(p => p!)];
        JsonNode? agent = OperatingSystem.IsWindows()
            ? agents.FirstOrDefault(p => p["signature"]?.GetValue<int>() == OsPatches.WindowsUpdateAgent)
            : agents.FirstOrDefault();
        if (agent is null)
        {
            return new OsScanReplies(DateTime.Now, 0, "", osInfo.ResponseJson, "", "", "",
                "The SDK found no software updater (patch-management product) on this device, so the operating system could not be assessed.");
        }

        int signature = agent["signature"]?.GetValue<int>() ?? 0;
        string name = agent["product"]?["name"]?.ToString() ?? agent["sig_name"]?.ToString() ?? "";

        // 2 and 3. Missing and installed patches.
        //          The options differ by platform: see OsPatches.PatchRequest.
        OesisCall missing = oesis.Invoke(1013, "GetMissingPatches", OsPatches.PatchRequest(signature));
        OesisCall installed = oesis.Invoke(1023, "GetInstalledPatches", OsPatches.PatchRequest(signature));

        // 4. The operating-system databases.
        string note = "";
        if (OperatingSystem.IsWindows())
        {
            if (!oesis.LoadOsDatabases()) note = "wuov2.dat or wiv-lite.dat could not be loaded, so the CVE list may be empty.";
        }
        else
        {
            // macOS and Linux keep their OS vulnerability data in mav.dat and liv.dat.
            string database = oesis.Sdk.DataFile(OperatingSystem.IsMacOS() ? "mav.dat" : "liv.dat");
            if (System.IO.File.Exists(database))
                oesis.Invoke(50520, "ConsumeOfflineVmodDatabase", new JsonObject { ["dat_input_source_file"] = database });
            else
                note = $"{Path.GetFileName(database)} is not in the SDK folder, so the CVE list may be empty.";
        }

        // 5. The CVEs of the operating system, asked of the updater's signature.
        var request = new JsonObject { ["signature"] = signature };
        if (OperatingSystem.IsWindows()) request["skip_extra_installed_os_patches_checks"] = true; // the full list
        OesisCall vulnerabilities = oesis.Invoke(50505, "GetProductVulnerability", request);

        // Loading wuov2.dat replaced the application patch database: put it back for the other pages.
        if (OperatingSystem.IsWindows()) oesis.LoadPatchDatabase();

        return new OsScanReplies(DateTime.Now, signature, name, osInfo.ResponseJson,
            missing.ResponseJson, installed.ResponseJson, vulnerabilities.ResponseJson, note);
    }

    /// <summary>Reads the replies into patches and CVEs. Used for a new scan and for a saved one.</summary>
    public static OsScan Read(OsScanReplies replies)
    {
        JsonNode? os = Result(replies.OsInfoJson);
        string build = os?["build"]?.ToString() ?? "";
        string version = build != "" ? $"{os?["version"]} (build {build})" : os?["version"]?.ToString() ?? "";

        OsVulnerability[] vulnerabilities = [.. (Result(replies.VulnerabilityJson)?["cves"] as JsonArray ?? [])
            .Where(cve => cve is not null)
            .Select(cve => new OsVulnerability(Vulnerabilities.Read(cve!), OsPatches.KbsThatFix(cve!), PackagesThatFix(cve!), FixedIn(cve!)))
            .Where(v => v.Cve.Id != "")
            .OrderByDescending(v => v.Cve.SeverityIndex)];

        return new OsScan(replies, os?["name"]?.ToString() ?? "", version,
            Patches(replies.MissingJson), Patches(replies.InstalledJson), vulnerabilities);
    }

    // { "result": { "patches": [ { "kb_id": "5135385", "title": "2026-11 Standalone Security Update (KB5135385)",
    //   "category": "security_update", "severity": "important", "description": "...", "vendor": "Microsoft Corporation" } ] } }
    // On Linux an entry is a package, and "kb_id" is the package and its version:
    //   { "product": "alsa-ucm-conf", "title": "alsa-ucm-conf", "kb_id": "alsa-ucm-conf/1.2.10-1ubuntu5.16",
    //     "version": "1.2.10-1ubuntu5.16", "installed_version": "1.2.10-1ubuntu5.14", "severity": "low", "category": "update" }
    // An installed package has no severity or category: the SDK says "unknown", shown here as blank.
    private static OsPatch[] Patches(string json) =>
        [.. (Result(json)?["patches"] as JsonArray ?? []).Where(p => p is not null).Select(p =>
        {
            string kb = (p!["kb_id"] ?? p["security_update_id"])?.ToString().ToUpperInvariant().Replace("KB", "").Trim() ?? "";
            bool windows = kb != "" && kb.All(char.IsDigit);
            string package = (p["product"] ?? p["package_name"] ?? p["name"])?.ToString() ?? "";
            string version = (p["package_version"] ?? p["version"])?.ToString() ?? "";
            string replaces = p["installed_version"]?.ToString() is { Length: > 0 } old ? $"  (installed: {old})" : "";
            string title = !windows && package != "" ? $"{package} {version}".Trim() + replaces
                : p["title"]?.ToString() is { Length: > 0 } text ? text : $"{package} {version}".Trim();
            string id = windows ? "KB" + kb : package != "" ? package : (p["title"] ?? p["id"])?.ToString() ?? "";
            return new OsPatch(id, title, Stated(p["category"]).Replace('_', ' '), Stated(p["severity"]),
                p["description"]?.ToString() ?? "", p["vendor"]?.ToString() ?? "");
        })];

    private static string Stated(JsonNode? value) => value?.ToString() is { } text && text != "unknown" ? text : "";

    // Linux: the fix for a CVE is a newer package. "details.resolution" names the installed
    // packages that are affected and the version the fix arrived in:
    //   { "product_name": "libsoup3", "higher_than_or_equal_to_version": "3.7.3",
    //     "affected_packages": [ { "name": "gir1.2-soup-3.0", "version": "3.4.4-5ubuntu0.11" } ] }
    private static string[] PackagesThatFix(JsonNode cve) =>
        [.. (cve["details"]?["resolution"] as JsonArray ?? [])
            .SelectMany(resolution => resolution?["affected_packages"] as JsonArray ?? [])
            .Select(package => package?["name"]?.ToString() ?? "")
            .Where(name => name != "").Distinct().Order()];

    private static string FixedIn(JsonNode cve) =>
        string.Join(", ", (cve["details"]?["resolution"] as JsonArray ?? [])
            .Where(resolution => resolution?["affected_packages"] is JsonArray && resolution["product_name"]?.ToString() is { Length: > 0 })
            .Select(resolution => resolution!["higher_than_or_equal_to_version"]?.ToString() is { Length: > 0 } version
                ? $"{resolution["product_name"]} {version} or later"
                : $"a newer {resolution["product_name"]} package")
            .Distinct());

    private static JsonNode? Result(string json)
    {
        if (json == "") return null;
        try { return JsonNode.Parse(json)?["result"]; }
        catch (JsonException) { return null; }
    }
}
