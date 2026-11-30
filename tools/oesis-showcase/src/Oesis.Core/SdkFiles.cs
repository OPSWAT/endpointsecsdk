namespace Oesis.Core;

/// <summary>One file of an OESIS deployment: what it is for and how often OPSWAT publishes it.</summary>
public sealed record SdkFile(
    string Name,
    long Bytes,
    DateTime Modified,
    bool IsData,                 // true: a data file. false: an engine file (code).
    bool Core,                   // needed whatever you use
    bool Posture,
    bool Patch,                  // vulnerability and patch (VAPM)
    bool AppRemover,
    string Purpose)
{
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
/// Which library belongs to which module is from the SDK documentation ("Binaries" in
/// docs/html/c_sdk.html). You only need to ship the files of the modules you use.
/// </summary>
public static class SdkFiles
{
    public const string EngineCadence = "Engine file: released about every 2 weeks";
    public const string DataCadence = "Data file: published about every 4 hours, update at least daily";

    // name without extension -> (data?, core, posture, patch, appremover, endpoint detection, centralized, purpose)
    private static readonly Dictionary<string, (bool Data, bool Core, bool Posture, bool Patch, bool Remover, bool Endpoint, bool Central, string Purpose)> Known =
        new(StringComparer.OrdinalIgnoreCase)
        {
            ["libwaapi"] = (false, true, true, true, true, true, true, "The entry point: the only library your code loads"),
            ["libwautils"] = (false, true, true, true, true, true, true, "Required by libwaapi"),
            ["libwaheap"] = (false, true, true, true, true, true, true, "Required by libwaapi"),
            ["wa_3rd_party_host_32"] = (false, true, true, true, true, true, true, "Helper process, 32-bit. Required by libwautils and libwalocal"),
            ["wa_3rd_party_host_64"] = (false, true, true, true, true, true, true, "Helper process, 64-bit. Required by libwautils and libwalocal"),
            ["libwalocal"] = (false, false, true, true, true, true, false, "Manageability, vulnerability and removal methods"),
            ["libwadeviceinfo"] = (false, false, true, false, false, false, false, "Device information methods"),
            ["libwaaddon"] = (false, false, true, false, false, false, false, "Add-on methods that extend the core"),
            ["libwavmodapi"] = (false, false, false, true, false, true, false, "The vulnerability and patch module"),
            ["libwaremoval"] = (false, false, false, false, true, false, false, "The removal module (AppRemover)"),
            ["libwaresource"] = (true, true, true, true, true, true, true, "Product definitions: what the engine can detect, offline"),
            ["v2mod.dat"] = (true, false, false, true, false, true, false, "Vulnerability database for applications (GetProductVulnerability)"),
            ["patch.dat"] = (true, false, false, true, false, false, false, "Patch database: the latest installer of each application"),
            ["ap_checksum.dat"] = (true, false, false, true, false, false, false, "Checksums the SDK uses to verify downloaded installers"),
            ["wuov2.dat"] = (true, false, false, true, false, true, false, "Windows Update offline data: missing operating-system patches"),
            ["wuov2_delta.dat"] = (true, false, false, true, false, true, false, "The latest changes to wuov2.dat"),
            ["wiv-lite.dat"] = (true, false, false, true, false, true, false, "Operating-system vulnerability database"),
            ["vmod.dat"] = (true, false, false, true, false, false, false, "Older vulnerability database"),
        };

    /// <summary>The deployment files in the SDK folder, engine files first. Log files are left out.</summary>
    public static IReadOnlyList<SdkFile> Read(SdkLocation sdk)
    {
        var files = new List<SdkFile>();
        foreach (FileInfo file in new DirectoryInfo(sdk.SdkDirectory).GetFiles())
        {
            // Libraries are named by platform (libwaapi.dll, libwaapi.so, libwaapi.dylib); data files keep their name.
            string key = file.Extension.ToLowerInvariant() is ".dll" or ".so" or ".dylib" or ".exe" or ""
                ? Path.GetFileNameWithoutExtension(file.Name)
                : file.Name;
            if (!Known.TryGetValue(key, out var known)) continue;

            files.Add(new SdkFile(file.Name, file.Length, file.LastWriteTime, known.Data, known.Core, known.Posture,
                                  known.Patch, known.Remover, known.Purpose)
            {
                ForEndpointDetection = known.Endpoint,
                ForCentralizedDetection = known.Central,
            });
        }
        return [.. files.OrderBy(f => f.IsData).ThenByDescending(f => f.Core).ThenBy(f => f.Name, StringComparer.OrdinalIgnoreCase)];
    }

    /// <summary>
    /// The catalogue files a server needs for centralized detection of application and
    /// operating-system CVEs (see CentralizedDetection.cs and CentralizedOsDetection.cs). They are part of analog.zip and are refreshed daily.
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
}
