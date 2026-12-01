using System.Diagnostics;
using System.Text.Json;

namespace Oesis.Core;

/// <summary>The parts of the SDK a deployment can choose from. A file can belong to several.</summary>
[Flags]
public enum SdkModule
{
    None = 0,
    Core = 1,            // needed whatever you use
    Posture = 2,         // compliance: antimalware, firewall, encryption and so on
    Vulnerability = 4,   // which CVEs the installed applications have
    Patch = 8,           // the latest installer of each application, and installing it
    AppRemover = 16,
    OsData = 32,         // Vulnerability, largest choice: adds the Windows operating system (wuov2.dat)
    VulnerabilityCompact = 64, // Vulnerability, smallest choice: the compact database (v2mod-vuln-oft.dat)
    VulnerabilityFull = 128,   // Vulnerability, usual choice: the full database (v2mod.dat)
}

/// <summary>One file of an OESIS deployment: what it is for, its version and when OPSWAT released it.</summary>
public sealed record SdkFile(
    string Name,
    long Bytes,
    bool IsData,                 // true: a data file. false: an engine file (code).
    SdkModule Modules,
    string Purpose)
{
    public bool Core => Modules.HasFlag(SdkModule.Core);
    public bool Posture => Modules.HasFlag(SdkModule.Posture);
    public bool Vulnerability => Modules.HasFlag(SdkModule.Vulnerability);
    public bool Patch => Modules.HasFlag(SdkModule.Patch);
    public bool AppRemover => Modules.HasFlag(SdkModule.AppRemover);
    public bool OsData => Modules.HasFlag(SdkModule.OsData);
    public bool VulnerabilityCompact => Modules.HasFlag(SdkModule.VulnerabilityCompact);
    public bool VulnerabilityFull => Modules.HasFlag(SdkModule.VulnerabilityFull);

    /// <summary>Engine files: the SDK version and the file's own build, for example "4.3.6960.0 (2026.11.24.650)". Empty when not known.</summary>
    public string Version { get; init; } = "";

    /// <summary>When OPSWAT released this file: the SDK package for engine files, the catalogue's own time for data files.</summary>
    public DateTimeOffset? Released { get; init; }

    /// <summary>Where the file was found when it is not in the SDK folder, for example "analog/client".</summary>
    public string FoundIn { get; init; } = "";

    /// <summary>
    /// Needed on the endpoint to find application and operating-system CVEs there (endpoint
    /// detection): the core, the vulnerability module and its databases.
    /// </summary>
    public bool ForEndpointDetection { get; init; }

    /// <summary>
    /// Needed on the endpoint when a server finds the CVEs (centralized detection):
    /// only what DetectProducts and GetVersion need.
    /// </summary>
    public bool ForCentralizedDetection { get; init; }
}

/// <summary>
/// The files of an OESIS deployment, and which of them each module needs.
///
/// There are two kinds, and they are updated on different schedules:
///
///   Engine files   the SDK's code: libwaapi and the module libraries. OPSWAT releases a new
///                  engine about every two weeks.
///   Data files     what the engine knows: the product definitions (libwaresource) and the
///                  vulnerability and patch databases (*.dat). OPSWAT publishes these about
///                  every four hours; a deployment should fetch them at least daily.
///
/// Vulnerability and Patch are separate choices.
///
///   Patch          needs only the patch database, patch.dat.
///   Vulnerability  comes in three sizes, and you pick one:
///                    compact   v2mod-vuln-oft.dat (about 6 MB)
///                    full      v2mod.dat (about 26 MB)
///                    with OS   v2mod.dat plus the Windows operating-system data: wuov2.dat,
///                              its delta and wiv-lite.dat (about 66 MB more)
///
/// Which library belongs to which module is from the SDK documentation ("Binaries" in
/// docs/html/c_sdk.html). You only need to ship the files of the modules you use.
/// </summary>
public static class SdkFiles
{
    private const SdkModule Everywhere = SdkModule.Core | SdkModule.Posture | SdkModule.Vulnerability | SdkModule.Patch | SdkModule.AppRemover;
    private const SdkModule Vapm = SdkModule.Vulnerability | SdkModule.Patch;

    private sealed record KnownFile(bool IsData, SdkModule Modules, string Purpose, bool Endpoint = false, bool Central = false);

    // name without extension for libraries and programs, the full name for data files
    private static readonly Dictionary<string, KnownFile> Known = new(StringComparer.OrdinalIgnoreCase)
    {
        ["libwaapi"] = new(false, Everywhere, "The entry point: the only library your code loads", Endpoint: true, Central: true),
        ["libwautils"] = new(false, Everywhere, "Required by libwaapi", Endpoint: true, Central: true),
        ["libwaheap"] = new(false, Everywhere, "Required by libwaapi", Endpoint: true, Central: true),
        ["wa_3rd_party_host_32"] = new(false, Everywhere, "Helper process, 32-bit. Required by libwautils and libwalocal", Endpoint: true, Central: true),
        ["wa_3rd_party_host_64"] = new(false, Everywhere, "Helper process, 64-bit. Required by libwautils and libwalocal", Endpoint: true, Central: true),
        ["libwalocal"] = new(false, SdkModule.Posture | Vapm | SdkModule.AppRemover, "Manageability, vulnerability and removal methods", Endpoint: true),
        ["libwadeviceinfo"] = new(false, SdkModule.Posture, "Device information methods"),
        ["libwaaddon"] = new(false, SdkModule.Posture, "Add-on methods that extend the core"),
        ["libwavmodapi"] = new(false, Vapm, "The vulnerability and patch module", Endpoint: true),
        ["libwaremoval"] = new(false, SdkModule.AppRemover, "The removal module (AppRemover)"),
        ["libwaresource"] = new(true, Everywhere, "Product definitions: what the engine can detect, offline", Endpoint: true, Central: true),
        ["v2mod.dat"] = new(true, SdkModule.VulnerabilityFull, "Vulnerability database for applications, full (GetProductVulnerability)", Endpoint: true),
        ["v2mod-vuln-oft.dat"] = new(true, SdkModule.VulnerabilityCompact, "Vulnerability database for applications, compact"),
        ["patch.dat"] = new(true, SdkModule.Patch, "Patch database: the latest installer of each application"),
        ["ap_checksum.dat"] = new(true, SdkModule.None, "Installer checksums. Not counted in a module here"),
        ["wuov2.dat"] = new(true, SdkModule.OsData, "Windows Update offline data: missing operating-system patches", Endpoint: true),
        ["wuov2_delta.dat"] = new(true, SdkModule.OsData, "The latest changes to wuov2.dat", Endpoint: true),
        ["wiv-lite.dat"] = new(true, SdkModule.OsData, "Operating-system vulnerability database", Endpoint: true),
    };

    /// <summary>
    /// The deployment files, engine files first. They are read from the SDK folder; a data file
    /// that is not there is taken from the catalogue's client folder (analog/client). Log files are left out.
    /// </summary>
    public static IReadOnlyList<SdkFile> Read(SdkLocation sdk)
    {
        Dictionary<string, DateTimeOffset> dataReleased = DataReleaseTimes(sdk);
        DateTimeOffset? engineReleased = null;
        bool engineLooked = false;

        var files = new List<SdkFile>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        void Add(FileInfo file, string foundIn)
        {
            // Libraries are named by platform (libwaapi.dll, libwaapi.so, libwaapi.dylib); data files keep their name.
            bool program = file.Extension.ToLowerInvariant() is ".dll" or ".so" or ".dylib" or ".exe" or "";
            string key = program ? Path.GetFileNameWithoutExtension(file.Name) : file.Name;
            if (!Known.TryGetValue(key, out KnownFile? known) || !seen.Add(key)) return;

            string version = program ? VersionOf(file.FullName) : "";
            DateTimeOffset? released;
            if (!program)
                released = dataReleased.TryGetValue(file.Name, out DateTimeOffset when) ? when : null;
            else if (known.IsData)
                released = HeaderTime(sdk, "compliance"); // libwaresource comes in compliance.zip
            else
            {
                if (!engineLooked) { engineReleased = EngineReleased(sdk, version); engineLooked = true; }
                released = engineReleased;
            }

            files.Add(new SdkFile(file.Name, file.Length, known.IsData, known.Modules, known.Purpose)
            {
                Version = version,
                Released = released,
                FoundIn = foundIn,
                ForEndpointDetection = known.Endpoint,
                ForCentralizedDetection = known.Central,
            });
        }

        foreach (FileInfo file in new DirectoryInfo(sdk.SdkDirectory).GetFiles()) Add(file, "");
        if (AnalogClientFolder(sdk) is string client)
            foreach (FileInfo file in new DirectoryInfo(client).GetFiles("*.dat")) Add(file, "analog/client");

        return [.. files.OrderBy(f => f.IsData).ThenByDescending(f => f.Core).ThenBy(f => f.Name, StringComparer.OrdinalIgnoreCase)];
    }

    /// <summary>
    /// The catalogue files a server needs for centralized detection of application and
    /// operating-system CVEs (see CentralizedDetection.cs and CentralizedOsDetection.cs).
    /// They are part of analog.zip and are refreshed daily.
    /// </summary>
    public static IReadOnlyList<(string Name, long Bytes, string Purpose)> ServerCatalogue(SdkLocation sdk)
    {
        if (sdk.CatalogDirectory is not string folder) return [];
        return new (string Name, string Purpose)[]
            {
                ("vuln_associations.json", "Every CVE with the products and version ranges it affects"),
                ("cves.json", "The details of each CVE: severity, CVSS, EPSS, dates, references"),
                ("patch_associations.json", "Which patch belongs to which product"),
                ("patch_aggregation.json", "The latest version and installer of each patch"),
                ("kb_info.json", "Windows update history: which update replaces which, and what each build contains"),
                ("vuln_system_associations.json", "Operating-system CVEs: by Windows update, macOS version or Linux package"),
            }
            .Select(f => (f.Name, File: new FileInfo(Path.Combine(folder, f.Name)), f.Purpose))
            .Where(f => f.File.Exists)
            .Select(f => (f.Name, f.File.Length, f.Purpose))
            .ToArray();
    }

    // ---- Versions and release dates -----------------------------------------------------

    /// <summary>"4.3.6960.0 (2026.11.24.650)": the SDK version and the file's own build. Windows only; "" elsewhere.</summary>
    private static string VersionOf(string path)
    {
        if (!OperatingSystem.IsWindows()) return "";
        FileVersionInfo info = FileVersionInfo.GetVersionInfo(path);
        string product = info.ProductVersion ?? "", build = info.FileVersion ?? "";
        return product == "" ? build : build == "" || build == product ? product : $"{product} ({build})";
    }

    /// <summary>
    /// When each data file was released, from the catalogue's header:
    /// analog/header.json  { "oesis": [ {header}, { "files": { "v2mod.dat": { "published_time": "1795640154" } } } ] }
    /// </summary>
    private static Dictionary<string, DateTimeOffset> DataReleaseTimes(SdkLocation sdk)
    {
        var times = new Dictionary<string, DateTimeOffset>(StringComparer.OrdinalIgnoreCase);
        if (sdk.CatalogDirectory is not string server) return times;
        string header = Path.Combine(server, "..", "header.json");
        if (!File.Exists(header)) return times;

        try
        {
            using JsonDocument document = JsonDocument.Parse(File.ReadAllBytes(header));
            foreach (JsonElement part in document.RootElement.GetProperty("oesis").EnumerateArray())
            {
                if (!part.TryGetProperty("files", out JsonElement files)) continue;
                foreach (JsonProperty file in files.EnumerateObject())
                {
                    if (file.Value.TryGetProperty("published_time", out JsonElement time) &&
                        long.TryParse(time.ToString().Trim(), out long seconds))
                        times[file.Name] = DateTimeOffset.FromUnixTimeSeconds(seconds);
                }
            }
        }
        catch (Exception problem) when (problem is JsonException or IOException or KeyNotFoundException) { }
        return times;
    }

    /// <summary>The time a data package was built: extract/&lt;package&gt;/header.json, "timestamp".</summary>
    private static DateTimeOffset? HeaderTime(SdkLocation sdk, string package)
    {
        if (sdk.CatalogDirectory is not string server) return null;
        string header = Path.Combine(server, "..", "..", package, "header.json");
        if (!File.Exists(header)) return null;
        try
        {
            using JsonDocument document = JsonDocument.Parse(File.ReadAllBytes(header));
            foreach (JsonElement part in document.RootElement.GetProperty("oesis").EnumerateArray())
                if (part.TryGetProperty("header", out JsonElement head) && head.TryGetProperty("timestamp", out JsonElement time) && time.TryGetInt64(out long seconds))
                    return DateTimeOffset.FromUnixTimeSeconds(seconds);
        }
        catch (Exception problem) when (problem is JsonException or IOException or KeyNotFoundException) { }
        return null;
    }

    /// <summary>
    /// When the SDK package with this version was released, from the SDK downloader's record:
    /// download_status.json  { "files": { "windows/OESIS_V4_4_3_6960_0r_X.zip": { "server_last_modified": "Wed, 25 Nov 2026 07:14:14 GMT" } } }
    /// </summary>
    private static DateTimeOffset? EngineReleased(SdkLocation sdk, string version)
    {
        if (sdk.SdkRoot is not string root) return null;
        string status = Path.Combine(root, "download_status.json");
        if (!File.Exists(status)) return null;

        // "4.3.6960.0 (2026.11.24.650)" -> "_4_3_6960_", as it appears in the package name
        string wanted = "_" + string.Join("_", version.Split(' ')[0].Split('.').Take(3)) + "_";
        string platform = OperatingSystem.IsWindows() ? "windows/" : OperatingSystem.IsMacOS() ? "mac/" : "linux/";
        try
        {
            using JsonDocument document = JsonDocument.Parse(File.ReadAllBytes(status));
            JsonProperty[] packages = [.. document.RootElement.GetProperty("files").EnumerateObject().Where(f => f.Name.StartsWith(platform, StringComparison.Ordinal))];
            JsonProperty? package = packages.Where(f => wanted.Length > 2 && f.Name.Contains(wanted)).Cast<JsonProperty?>().FirstOrDefault()
                ?? packages.OrderBy(f => f.Value.TryGetProperty("updated_at", out JsonElement at) ? at.ToString() : "").Cast<JsonProperty?>().LastOrDefault();
            if (package is { } found && found.Value.TryGetProperty("server_last_modified", out JsonElement modified) &&
                DateTimeOffset.TryParse(modified.ToString(), out DateTimeOffset released))
                return released;
        }
        catch (Exception problem) when (problem is JsonException or IOException or KeyNotFoundException) { }
        return null;
    }

    private static string? AnalogClientFolder(SdkLocation sdk)
    {
        if (sdk.CatalogDirectory is not string server) return null;
        string client = Path.GetFullPath(Path.Combine(server, "..", "client"));
        return Directory.Exists(client) ? client : null;
    }
}
