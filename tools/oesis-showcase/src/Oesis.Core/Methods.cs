using System.Net;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

namespace Oesis.Core;

/// <summary>An SDK method the console can build a request for.</summary>
public sealed record SdkMethod(
    string Category,
    int Id,
    string Name,
    string Purpose,
    bool NeedsSignature,
    string ExtraInputs = "",
    bool ChangesDevice = false,
    string Inputs = "")
{
    public string Label => $"{Id}  {Name}";

    /// <summary>
    /// This method's page in the online API documentation. Page names are the method name with
    /// a dash at each lower-to-upper case change: GetUninstallHive -> get-uninstall-hive,
    /// GetOSInfo -> get-osinfo. A few add-on methods have no page, so those open the front page.
    /// </summary>
    public Uri Documentation
    {
        get
        {
            const string site = "https://software.opswat.com/OESIS_V4/api_documentation/";
            bool hasPage = Id is not ((>= 97770 and <= 97773) or (>= 120001 and <= 120013));
            return new Uri(hasPage ? $"{site}api/{Regex.Replace(Name, "(?<=[a-z0-9])(?=[A-Z])", "-").ToLowerInvariant()}" : site);
        }
    }

    /// <summary>The JSON request for this method, for the given product when it needs one.</summary>
    public string Request(int signature)
    {
        var input = new JsonObject { ["method"] = Id };
        if (NeedsSignature) input["signature"] = signature;
        if (ExtraInputs != "")
        {
            foreach (var (key, value) in JsonNode.Parse(ExtraInputs)!.AsObject()) input[key] = value?.DeepClone();
        }
        return new JsonObject { ["input"] = input }.ToJsonString(new JsonSerializerOptions { WriteIndented = true });
    }
}

/// <summary>
/// Every method of the SDK, grouped the way the SDK is licensed and documented:
///
///   Core        what is installed, and what is this device
///   Posture     is the device protected (the Compliance module)
///   VAPM        vulnerabilities and patches (Vulnerability And Patch Management)
///   AppRemover  uninstall and clean up products (the Removal module)
///   Device      hardware, power, password policy, location
///   Advanced    everything else: browser data, infection scan, diagnostics, drivers
///
/// The full list comes from the SDK's own documentation, which the SDK downloader puts in
/// OPSWAT-SDK/extract/&lt;platform&gt;/docs/html/data/auto_methods.js. When that file is not
/// there, a short built-in list is used. Reference:
/// https://software.opswat.com/OESIS_V4/html/c_method.html
/// </summary>
public static class Methods
{
    public const string Core = "Core";
    public const string Posture = "Posture";
    public const string Vapm = "VAPM";
    public const string AppRemover = "AppRemover";
    public const string Device = "Device";
    public const string Advanced = "Advanced";

    /// <summary>The methods the console offers: the built-in list until LoadFrom finds the full one.</summary>
    public static IReadOnlyList<SdkMethod> All { get; private set; } = BuiltIn();

    public static IReadOnlyList<string> Categories =>
        new[] { Core, Posture, Vapm, AppRemover, Device, Advanced }.Where(c => All.Any(m => m.Category == c)).ToArray();

    /// <summary>Replaces the built-in list with every method in the SDK's documentation, if it is present.</summary>
    public static void LoadFrom(SdkLocation sdk)
    {
        if (sdk.MethodReferenceFile is not string file) return;

        // The file is JavaScript: "var G_METHODS = [ {...}, {...} ];". The array is plain JSON.
        string text = File.ReadAllText(file);
        int start = text.IndexOf('['), end = text.LastIndexOf(']');
        if (start < 0 || end < start || JsonNode.Parse(text[start..(end + 1)]) is not JsonArray documented) return;

        SdkMethod[] methods = documented.Select(m => Describe(m!)).ToArray();

        // The operating system patch methods belong to the Compliance module, so they are part of
        // Posture as well as VAPM. They are listed under both.
        SdkMethod[] alsoPosture = methods
            .Where(m => m.Id is 1013 or 1014 or 1016 or 1023)
            .Select(m => m with { Category = Posture })
            .ToArray();

        All = [.. methods.Concat(alsoPosture).OrderBy(m => m.Id)];
    }

    private static SdkMethod Describe(JsonNode documented)
    {
        int id = documented["id"]!.GetValue<int>();
        string name = documented["friendly_name"]?.ToString() ?? id.ToString();
        JsonArray inputs = documented["in_params"] as JsonArray ?? [];

        // Required inputs go into the request with an empty value of the right type, ready to fill in.
        var required = new JsonObject();
        foreach (JsonNode? input in inputs.Where(i => i?["optional"]?.GetValue<bool>() == false))
        {
            required[input!["name"]!.ToString()] = input["type"]?.ToString() switch
            {
                "number" => 0,
                "boolean" => false,
                "object" => new JsonObject(),
                string type when type.StartsWith("array") => new JsonArray(),
                _ => "",
            };
        }
        // Keep the sensible defaults of the built-in list, e.g. "download": 0 for GetLatestInstaller.
        string defaults = BuiltIn().FirstOrDefault(m => m.Id == id)?.ExtraInputs ?? "";
        if (defaults != "")
        {
            foreach (var (key, value) in JsonNode.Parse(defaults)!.AsObject()) required[key] = value?.DeepClone();
        }

        return new SdkMethod(
            Category: CategoryOf(id),
            Id: id,
            Name: name,
            Purpose: FirstSentence(documented["brief"]?.ToString() ?? ""),
            NeedsSignature: TakesSignature(id),
            ExtraInputs: required.Count == 0 ? "" : required.ToJsonString(),
            ChangesDevice: !ReadOnlyPrefixes.Any(prefix => name.StartsWith(prefix, StringComparison.Ordinal)),
            Inputs: string.Join("\n", inputs.Select(i =>
                $"{i!["name"]} ({i["type"]}{(i["optional"]?.GetValue<bool>() == true ? ", optional" : "")}): {PlainText(i["desc"]?.ToString() ?? "")}")));
    }

    // Method ids are grouped by module.
    private static string CategoryOf(int id) => id switch
    {
        1013 or 1014 or 1016 or 1023 => Vapm,       // operating system patches
        < 1000 or 100001 => Core,
        < 29000 => Posture,
        >= 30000 and < 40000 => Device,
        >= 40000 and < 50000 => AppRemover,
        >= 50000 and < 60000 => Vapm,
        _ => Advanced,
    };

    // Methods that act on one product take its signature.
    private static bool TakesSignature(int id) => id switch
    {
        >= 100 and <= 110 => true,
        1024 or 1032 or 1035 => false,
        >= 1000 and < 3000 => true,
        >= 40000 and < 50000 => true,
        >= 70000 and < 80000 => true,
        50300 or 50301 or 50500 or 50501 or 50502 or 50503 or 50505 => true,
        _ => false,
    };

    // A method whose name starts with one of these only reads. Anything else may change the device.
    private static readonly string[] ReadOnlyPrefixes =
        ["Get", "Is", "Detect", "Discover", "Query", "List", "Collect", "Load", "Consume", "Retrieve", "Definitions", "Diagnose"];

    private static string PlainText(string html) =>
        WebUtility.HtmlDecode(Regex.Replace(html, "<[^>]+>", "")).Trim();

    private static string FirstSentence(string html)
    {
        string text = PlainText(html);
        int stop = text.IndexOf(". ", StringComparison.Ordinal);
        return (stop > 0 ? text[..stop] : text.TrimEnd('.')).Trim();
    }

    private static SdkMethod[] BuiltIn() =>
    [
        new(Core, 0, "DetectProducts", "List the supported products installed on the device", false),
        new(Core, 1, "GetOSInfo", "Operating system name, version and build", false),
        new(Core, 100, "GetVersion", "Installed version of a product", true),
        new(Core, 101, "GetRunningState", "Is a product running", true),
        new(Core, 109, "GetProductInfo", "Vendor, categories and supported methods of a product", true),

        new(Posture, 111, "GetSecurityScore", "Overall security score and its categories", false, """{"force_refresh": true}"""),
        new(Posture, 1000, "GetRealTimeProtectionState", "Is an antimalware product's real-time protection on", true),
        new(Posture, 1001, "GetDefinitionState", "Age of an antimalware product's definitions", true),
        new(Posture, 1002, "GetThreats", "Threats an antimalware product has found", true),
        new(Posture, 1004, "GetLastScanTime", "When an antimalware product last scanned", true),
        new(Posture, 1007, "GetFirewallState", "Is a firewall product enabled", true),
        new(Posture, 1009, "GetEncryptionState", "Encryption state of each disk", true),
        new(Posture, 2000, "GetPlugins", "Extensions installed in a browser", true),
        new(Posture, 1013, "GetMissingPatches", "Operating system patches that are not installed", true),

        new(Vapm, 50505, "GetProductVulnerability", "Known CVEs in the installed version of a product", true),
        new(Vapm, 50300, "GetLatestInstaller", "Latest installer for a product: URL and SHA-256", true, """{"download": 0}"""),
        new(Vapm, 50500, "GetProductPatchLevel", "Is a product on its latest version", true),
        new(Vapm, 1013, "GetMissingPatches", "Operating system patches that are not installed", true),
        new(Vapm, 50901, "CollectDeviceInventory", "BIOS, model and every device with its driver (Windows)", false),
        new(Vapm, 50902, "DetectDriverFirmwarePatches", "Driver, BIOS and firmware updates for this model (Windows)", false),

        new(AppRemover, 40000, "Uninstall", "Uninstall a product", true, """{"type": "auto"}""", ChangesDevice: true),
        new(AppRemover, 40001, "TerminateProduct", "Stop a product's processes", true, ChangesDevice: true),
        new(AppRemover, 40002, "Eliminate", "Remove what an uninstall left behind", true, ChangesDevice: true),
        new(AppRemover, 40003, "Restore", "Restore what Eliminate removed", true, ChangesDevice: true),

        new(Device, 30001, "GetPCModel", "Device manufacturer and model", false),
        new(Device, 30003, "GetPCComponents", "Hardware inventory", false),
        new(Device, 30006, "IsCurrentDeviceVirtual", "Is this a virtual machine", false),
        new(Device, 30011, "GetGeoLocation", "Device location from the operating system", false),
    ];
}
