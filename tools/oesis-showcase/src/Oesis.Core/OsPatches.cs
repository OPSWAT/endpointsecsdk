using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

namespace Oesis.Core;

/// <summary>One patch-management product on the device, with the OS patches it reports.</summary>
public sealed record PatchAgent(int Signature, string Name, JsonArray MissingPatches, JsonArray InstalledPatches);

/// <summary>
/// What the endpoint knows about its operating system and its patches. In centralized
/// detection this is the second half of the inventory the endpoint sends to the server.
/// </summary>
public sealed record OsDetails(JsonObject OsInfo, IReadOnlyList<PatchAgent> Agents)
{
    public int OsType => Number("os_type");
    public int OsId => Number("os_id");
    public string Name => OsInfo["name"]?.ToString() ?? "";
    public string Version => OsInfo["version"]?.ToString() ?? "";
    /// <summary>Windows: build and revision, for example "26100.9911".</summary>
    public string Build => OsInfo["build"]?.ToString() ?? "";

    private int Number(string name) =>
        OsInfo[name] is JsonValue value && value.TryGetValue(out int number) ? number : 0;

    public JsonObject ToJson() => new()
    {
        ["os_info"] = OsInfo.DeepClone(),
        ["methods"] = new JsonObject { ["os_info"] = 1, ["missing_patches"] = 1013, ["installed_patches"] = 1023 },
        ["products"] = new JsonArray(Agents.Select(agent => (JsonNode)new JsonObject
        {
            ["signature_id"] = agent.Signature,
            ["name"] = agent.Name,
            ["missing_patches"] = agent.MissingPatches.DeepClone(),
            ["installed_patches"] = agent.InstalledPatches.DeepClone(),
        }).ToArray()),
    };
}

/// <summary>One CVE of the operating system, with the KB updates that fix it when known.</summary>
public sealed record OsCve(string Id, IReadOnlyList<string> FixedByKbs);

/// <summary>
/// OESIS patch management for the operating system: which OS patches are missing or installed,
/// and, on Windows, which CVEs the operating system has.
///
/// There are two ways to get the OS CVEs, the same two as for applications:
///
///   On the endpoint   load the OS databases (wuov2.dat and wiv-lite.dat, about 65 MB) and
///                     ask GetProductVulnerability (50505) for the Windows Update Agent.
///   On a server       the endpoint sends GetOSInfo (1), GetMissingPatches (1013) and
///                     GetInstalledPatches (1023); the server works out the CVEs from the
///                     catalogue (see CentralizedOsDetection.cs).
///
/// From tools/python-vapm-scanner: scan-ca-osdetails.py and scan-ea-osdetails.py.
/// </summary>
public static partial class OsPatches
{
    /// <summary>The Windows Update Agent. On Windows it is the product that knows the OS patches.</summary>
    public const int WindowsUpdateAgent = 1103;

    /// <summary>APT, the updater the SDK finds on Debian and Ubuntu.</summary>
    public const int LinuxApt = 200041;

    /// <summary>True for the products that answer for the operating system rather than for themselves.</summary>
    public static bool IsOsUpdater(int signature) => signature is WindowsUpdateAgent or LinuxApt;

    /// <summary>
    /// The request for GetMissingPatches (1013) and GetInstalledPatches (1023).
    ///
    /// Windows: "timeout": 0 means no time limit, and mode 0 asks the online update service.
    /// Linux and macOS: a timeout of 0 means "give up at once" and the reply is an empty list, so
    /// it is left out. Mode 1 reads the package sources the machine already has (a few seconds);
    /// mode 0 also fetches a changelog for every package, which takes minutes.
    /// </summary>
    internal static JsonObject PatchRequest(int signature) => OperatingSystem.IsWindows()
        ? new JsonObject { ["signature"] = signature, ["timeout"] = 0, ["retry_internet_services"] = true, ["mode"] = 0 }
        : new JsonObject { ["signature"] = signature, ["mode"] = 1 };

    private const int PatchManagementCategory = 12;

    /// <summary>
    /// The endpoint half of centralized OS detection: OS information and, for each
    /// patch-management product, the missing and installed patches. No database is loaded.
    /// The two patch calls ask the operating system's update service and can take 20 seconds each.
    /// </summary>
    public static OsDetails ReadOsDetails(this OesisClient oesis)
    {
        JsonObject osInfo = oesis.Invoke(1, "GetOSInfo").Result as JsonObject ?? [];

        OesisCall detect = oesis.Invoke(0, "DetectProducts", new JsonObject { ["category"] = PatchManagementCategory });
        IEnumerable<JsonNode> products = (detect.Result?["detected_products"] as JsonArray)?.Where(p => p is not null).Select(p => p!) ?? [];

        // On Windows only the Windows Update Agent answers GetMissingPatches for the OS;
        // the other agents (RMM, Intune and so on) do not.
        if (OperatingSystem.IsWindows())
            products = products.Where(p => p["signature"]?.GetValue<int>() == WindowsUpdateAgent);

        var agents = new List<PatchAgent>();
        foreach (JsonNode product in products)
        {
            int signature = product["signature"]?.GetValue<int>() ?? 0;
            agents.Add(new PatchAgent(
                signature,
                product["product"]?["name"]?.ToString() ?? product["sig_name"]?.ToString() ?? "",
                oesis.GetPatches(1013, "GetMissingPatches", signature),
                oesis.GetPatches(1023, "GetInstalledPatches", signature)));
        }
        return new OsDetails((JsonObject)osInfo.DeepClone(), agents);
    }

    /// <summary>Method 1013 (GetMissingPatches) or 1023 (GetInstalledPatches) for one product.</summary>
    private static JsonArray GetPatches(this OesisClient oesis, int method, string name, int signature)
    {
        OesisCall call = oesis.Invoke(method, name, PatchRequest(signature));
        return call.Result?["patches"] is JsonArray patches ? (JsonArray)patches.DeepClone() : [];
    }

    /// <summary>
    /// Endpoint detection, step 1 (Windows): load the OS patch database (wuov2.dat, method
    /// 50302) and the OS vulnerability database (wiv-lite.dat, method 50520).
    /// Loading wuov2.dat replaces the application patch database, so call
    /// <see cref="Patching.LoadPatchDatabase"/> again afterwards if you still need it.
    /// </summary>
    public static bool LoadOsDatabases(this OesisClient oesis)
    {
        string patches = oesis.Sdk.DataFile("wuov2.dat"), vulnerabilities = oesis.Sdk.DataFile("wiv-lite.dat");
        if (!File.Exists(patches) || !File.Exists(vulnerabilities)) return false;

        return oesis.Invoke(50302, "LoadPatchDatabase", new JsonObject { ["dat_input_source_file"] = patches }).Succeeded
            && oesis.Invoke(50520, "ConsumeOfflineVmodDatabase", new JsonObject { ["dat_input_source_file"] = vulnerabilities }).Succeeded;
    }

    /// <summary>
    /// Endpoint detection, step 2 (Windows): method 50505 for the Windows Update Agent gives the
    /// CVEs of the operating system. "skip_extra_installed_os_patches_checks" asks for the full
    /// list, the same view the server catalogue gives.
    /// </summary>
    public static IReadOnlyList<OsCve> GetOsVulnerabilities(this OesisClient oesis)
    {
        OesisCall call = oesis.Invoke(50505, "GetProductVulnerability", new JsonObject
        {
            ["signature"] = WindowsUpdateAgent,
            ["skip_extra_installed_os_patches_checks"] = true,
        });
        if (call.Result?["cves"] is not JsonArray cves) return [];

        return cves
            .Where(cve => cve is not null)
            .Select(cve => new OsCve(cve!["cve"]?.ToString() ?? "", KbsThatFix(cve)))
            .Where(cve => cve.Id != "")
            .ToArray();
    }

    // The fix for a CVE is in "details.resolution": text such as "Install KB5094126 to fix this
    // vulnerability", and sometimes a list of patches with a kb_id.
    internal static string[] KbsThatFix(JsonNode cve)
    {
        var kbs = new SortedSet<string>();
        foreach (JsonNode? resolution in cve["details"]?["resolution"] as JsonArray ?? [])
        {
            foreach (Match match in KbNumber().Matches(resolution?["text"]?.ToString() ?? "")) kbs.Add(match.Groups[1].Value);
            foreach (JsonNode? patch in resolution?["patches"] as JsonArray ?? [])
            {
                string id = (patch?["kb_id"] ?? patch?["patch_id"] ?? patch?["id"])?.ToString().ToUpperInvariant().Replace("KB", "").Trim() ?? "";
                if (id != "" && id.All(char.IsDigit)) kbs.Add(id);
            }
        }
        return [.. kbs];
    }

    [GeneratedRegex(@"KB(\d+)", RegexOptions.IgnoreCase)]
    internal static partial Regex KbNumber();
}
