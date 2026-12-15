using System.Text.Json;

namespace Oesis.Core;

/// <summary>
/// One product signature the SDK supports on one platform, from the SDK's support chart.
/// A product can have several signatures, for example one per major version or edition.
/// </summary>
public sealed record SupportedProduct(
    string Product,
    string Platform,
    int ProductId,
    int Signature,
    string SignatureName,
    string Vendor,
    IReadOnlyList<string> Categories,
    IReadOnlyList<string> Methods,          // the SDK methods this product answers, e.g. GetRealTimeProtectionState
    IReadOnlyList<string> Certifications,   // e.g. "Antimalware platinum"
    IReadOnlyList<string> TestedVersions,
    bool CveDetection,
    bool AutoPatching,
    bool ManualPatching,
    bool BackgroundPatching,
    bool FreshInstall,
    bool AppRemover,
    IReadOnlyList<string> AppRemoverVersions,
    int KnownCves,
    string PatchTestedVersion,
    string PatchNote)
{
    /// <summary>
    /// The supported methods that need Administrator (root on macOS and Linux) for this product,
    /// or null when the detailed support chart is not on this machine.
    /// </summary>
    public IReadOnlyList<string>? AdminMethods { get; init; }

    /// <summary>True when the SDK can find CVEs in, patch, or remove this product.</summary>
    public bool InVapmCatalog => CveDetection || AutoPatching || ManualPatching || AppRemover;
}

/// <summary>
/// How much the catalogue connects CVEs to applications and to patches.
/// A mapping is one pair: this CVE affects this application, or this patch resolves this CVE.
/// </summary>
public sealed record CveMappings(
    int AllApplicationMappings, // every (CVE, application) mapping in vuln_associations.json, repeats included:
                                // the same pair appears once per operating system and version range
    int ApplicationMappings,   // distinct (CVE, application) pairs in vuln_associations.json
    int MappedCves,            // distinct CVEs with at least one application
    int MappedApplications,    // distinct applications with at least one CVE
    int AssociationRecords,    // records in the file: one per CVE, application, operating system and version range
    int PatchMappings,         // (patch, CVE) pairs in patch_aggregation_v2.json
    int PatchedCves,           // distinct CVEs some patch resolves
    int PatchesWithCves,       // patch records that list the CVEs they resolve
    int PatchRecords);

/// <summary>
/// The system-level half of the mappings: CVEs tied to an operating system
/// (vuln_system_associations.json) and to an operating-system patch (patch_system_aggregation_v2.json).
/// Counting reads over 1 GB, so the result is kept (system-mappings.json in the app's data
/// folder) and reused until either file changes.
/// </summary>
public sealed record SystemCveMappings(
    int WindowsRecords,        // records in windows_vuln_system_associations: one per CVE
    int LinuxRecords,          // records in linux_vuln_system_associations
    int MacRecords,            // records in mac_vuln_system_associations
    int AssociatedCves,        // distinct CVE ids across the three
    int WindowsKbLinks,        // CVE-to-KB article links inside the Windows records
    int PatchLinks,            // (system patch, CVE) links in patch_system_aggregation_v2.json
    int PatchedCves,           // distinct CVEs some system patch resolves
    int PatchesWithCves,       // system patches that list CVEs
    int PatchRecords,          // system patches in the file
    string FilesKey)           // size and date of the two files this was counted from
{
    /// <summary>CVE-to-operating-system associations: Windows, Linux and macOS together.</summary>
    public int AssociationRecords => WindowsRecords + LinuxRecords + MacRecords;

    /// <summary>Every system-level mapping: associations and patch links.</summary>
    public int All => AssociationRecords + PatchLinks;

    public static string File => Path.Combine(OesisLog.DataFolder, "system-mappings.json");

    public void Save()
    {
        Directory.CreateDirectory(OesisLog.DataFolder);
        System.IO.File.WriteAllText(File, JsonSerializer.Serialize(this, StoredJson.Default.SystemCveMappings));
    }

    /// <summary>The saved count, when it was made from the files with this key.</summary>
    public static SystemCveMappings? Load(string filesKey)
    {
        try
        {
            SystemCveMappings? saved = System.IO.File.Exists(File)
                ? JsonSerializer.Deserialize(System.IO.File.ReadAllText(File), StoredJson.Default.SystemCveMappings) : null;
            return saved?.FilesKey == filesKey ? saved : null;
        }
        catch (Exception problem) when (problem is JsonException or IOException)
        {
            return null;
        }
    }
}

/// <summary>Everything the SDK supports, read from the catalogue files.</summary>
public sealed record Catalog(IReadOnlyList<SupportedProduct> Products, string Published)
{
    /// <summary>The CVE mappings in the catalogue, or null when its files are not on this machine.</summary>
    public CveMappings? Mappings { get; init; }
}

/// <summary>
/// The OESIS catalogue: every product the SDK can detect, assess, patch, remove or find
/// vulnerabilities in, on Windows, macOS and Linux.
///
/// This does not call the SDK. The catalogue is a set of JSON files the SDK downloader puts
/// under OPSWAT-SDK/extract. A server product reads the same files to answer "do we support
/// this application, and what can we do with it?" without an endpoint. Three files are used:
///
///   compliance/&lt;os&gt;/docs/moby/moby.json   the support chart: products, signatures, methods
///   analog/server/vuln_associations.json  which CVEs are known for which product
///   analog/server/ap_support_chart.json   patching notes: the version each patch was tested with
///   &lt;os&gt;/docs/support_charts/raw_json.js  per product and method: is Administrator required
/// </summary>
public static class CatalogReader
{
    public static Catalog? Load(SdkLocation sdk)
    {
        if (sdk.SupportChartFile is not string chartFile) return null;

        string? analog = sdk.CatalogDirectory;
        var applicationMappings = (All: 0, Pairs: 0, Cves: 0, Records: 0);
        Dictionary<int, int> cves = analog is null ? [] : CountCves(Path.Combine(analog, "vuln_associations.json"), out applicationMappings);
        var patchMappings = analog is null ? default : PatchCatalog.CountCveMappings(sdk);
        Dictionary<int, (string Version, string Note)> patchNotes = analog is null ? [] : ReadPatchNotes(analog);
        Dictionary<int, HashSet<string>>? adminMethods = ReadAdminMethods(sdk.SupportChartDetailFiles);

        // moby.json: { "timestamp": "...", "products": { "<name>": { "WINDOWS": { "product_id", "cve_detection",
        //             "signatures": [ { "signature_id", "categories", "enabled_controls", ... } ] }, "MAC": ..., "LINUX": ... } } }
        using JsonDocument file = JsonDocument.Parse(File.ReadAllBytes(chartFile));
        var products = new List<SupportedProduct>();

        foreach (JsonProperty product in file.RootElement.GetProperty("products").EnumerateObject())
        {
            foreach (JsonProperty platform in product.Value.EnumerateObject())
            {
                JsonElement entry = platform.Value;
                int productId = Number(entry, "product_id");
                bool cveDetection = Flag(entry, "cve_detection");

                foreach (JsonElement signature in entry.GetProperty("signatures").EnumerateArray())
                {
                    int id = Number(signature, "signature_id");
                    patchNotes.TryGetValue(id, out var patch);

                    products.Add(new SupportedProduct(
                        Product: product.Name,
                        Platform: platform.Name switch { "WINDOWS" => "Windows", "MAC" => "macOS", "LINUX" => "Linux", var other => other },
                        ProductId: productId,
                        Signature: id,
                        SignatureName: Text(signature, "signature_name"),
                        Vendor: Text(signature, "vendor_name"),
                        Categories: Strings(signature, "categories"),
                        Methods: Strings(signature, "enabled_controls"),
                        Certifications: Certifications(signature),
                        TestedVersions: Strings(signature, "versions"),
                        CveDetection: cveDetection,
                        AutoPatching: Flag(signature, "support_auto_patching"),
                        ManualPatching: Flag(signature, "support_manual_patching"),
                        BackgroundPatching: Flag(signature, "background_patching"),
                        FreshInstall: Flag(signature, "fresh_installable"),
                        AppRemover: Flag(signature, "support_app_remover"),
                        AppRemoverVersions: Strings(signature, "appremover_versions"),
                        KnownCves: cves.GetValueOrDefault(productId),
                        PatchTestedVersion: patch.Version ?? "",
                        PatchNote: patch.Note ?? "")
                    {
                        AdminMethods = adminMethods is null ? null
                            : adminMethods.TryGetValue(id, out HashSet<string>? needed) ? [.. needed.OrderBy(m => m)] : [],
                    });
                }
            }
        }

        string published = file.RootElement.TryGetProperty("timestamp", out JsonElement time) ? time.ToString() : "";
        return new Catalog([.. products.OrderBy(p => p.SignatureName, StringComparer.OrdinalIgnoreCase)], published)
        {
            Mappings = analog is null ? null : new CveMappings(
                applicationMappings.All, applicationMappings.Pairs, applicationMappings.Cves, cves.Count, applicationMappings.Records,
                patchMappings.Pairs, patchMappings.Cves, patchMappings.PatchesWithCves, patchMappings.Patches),
        };
    }

    // "certifications": [ { "category_name": "Antimalware", "certification": "platinum", "version": "4.0" }, ... ]
    private static string[] Certifications(JsonElement signature) =>
        signature.TryGetProperty("certifications", out JsonElement list) && list.ValueKind == JsonValueKind.Array
            ? list.EnumerateArray()
                .Select(c => $"{Text(c, "category_name")} {Text(c, "certification")}")
                .Distinct()
                .ToArray()
            : [];

    /// <summary>
    /// Which methods need Administrator, by signature id. Null when no detailed chart was found.
    /// raw_json.js is JavaScript: SUPPORT_CHARTS = { "categories": { "5": { "products": { "362": {
    ///   "signatures": { "477": { "methods": { "local": { "1004": { "name": "GetLastScanTime",
    ///   "meta_data": { "admin_required": true } } } } } } } } } } }
    /// </summary>
    private static Dictionary<int, HashSet<string>>? ReadAdminMethods(IReadOnlyList<string> files)
    {
        if (files.Count == 0) return null;

        var admin = new Dictionary<int, HashSet<string>>();
        foreach (string path in files)
        {
            string text = File.ReadAllText(path);
            int start = text.IndexOf('{'), end = text.LastIndexOf('}');
            if (start < 0 || end < start) continue;

            using JsonDocument chart = JsonDocument.Parse(text.AsMemory(start, end - start + 1));
            if (!chart.RootElement.TryGetProperty("categories", out JsonElement categories)) continue;

            foreach (JsonProperty category in categories.EnumerateObject())
            {
                if (!category.Value.TryGetProperty("products", out JsonElement products) || products.ValueKind != JsonValueKind.Object) continue;
                foreach (JsonProperty product in products.EnumerateObject())
                {
                    if (!product.Value.TryGetProperty("signatures", out JsonElement signatures) || signatures.ValueKind != JsonValueKind.Object) continue;
                    foreach (JsonProperty signature in signatures.EnumerateObject())
                    {
                        if (!int.TryParse(signature.Name, out int id)) continue;
                        if (!admin.TryGetValue(id, out HashSet<string>? needed)) admin[id] = needed = [];

                        if (!signature.Value.TryGetProperty("methods", out JsonElement groups) || groups.ValueKind != JsonValueKind.Object) continue;
                        foreach (JsonProperty group in groups.EnumerateObject())
                        {
                            if (group.Value.ValueKind != JsonValueKind.Object) continue;
                            foreach (JsonProperty method in group.Value.EnumerateObject())
                            {
                                bool required = method.Value.TryGetProperty("meta_data", out JsonElement meta) &&
                                                meta.ValueKind == JsonValueKind.Object && Flag(meta, "admin_required");
                                if (required) needed.Add(Text(method.Value, "name"));
                            }
                        }
                    }
                }
            }
        }
        return admin;
    }

    /// <summary>
    /// The version each patch was last tested with, and any note, by signature id.
    /// ap_support_chart.json: { "support_products": [ { "patch_id": { "1": { "tested_version", "comment", "signatures": [2819] } } } ] }
    /// </summary>
    private static Dictionary<int, (string, string)> ReadPatchNotes(string folder)
    {
        var notes = new Dictionary<int, (string, string)>();
        foreach (string name in new[] { "ap_support_chart.json", "ap_support_chart_mac.json" })
        {
            string path = Path.Combine(folder, name);
            if (!File.Exists(path)) continue;

            using JsonDocument file = JsonDocument.Parse(File.ReadAllBytes(path));
            foreach (JsonElement vendor in file.RootElement.GetProperty("support_products").EnumerateArray())
            {
                foreach (JsonProperty patch in vendor.GetProperty("patch_id").EnumerateObject())
                {
                    var note = (Text(patch.Value, "tested_version"), Text(patch.Value, "comment"));
                    foreach (JsonElement signature in patch.Value.GetProperty("signatures").EnumerateArray())
                        notes[signature.GetInt32()] = note;
                }
            }
        }
        return notes;
    }

    /// <summary>
    /// Counts the distinct CVEs known for each product id. vuln_associations.json is large
    /// (about 85 MB), so it is read as a stream of tokens instead of being loaded whole.
    /// Each association looks like: { "v4_pids": [101], "cve": "CVE-2009-3959", ... }
    /// </summary>
    private static Dictionary<int, int> CountCves(string path, out (int All, int Pairs, int Cves, int Records) mappings)
    {
        var cvesByProduct = new Dictionary<int, HashSet<string>>();
        mappings = default;
        if (!File.Exists(path)) return [];
        int records = 0, all = 0;

        var reader = new Utf8JsonReader(File.ReadAllBytes(path));
        var products = new List<int>();
        string? cve = null;

        while (reader.Read())
        {
            if (reader.TokenType == JsonTokenType.PropertyName && reader.ValueTextEquals("v4_pids"))
            {
                products.Clear();
                reader.Read(); // [
                while (reader.Read() && reader.TokenType == JsonTokenType.Number) products.Add(reader.GetInt32());
            }
            else if (reader.TokenType == JsonTokenType.PropertyName && reader.ValueTextEquals("cve"))
            {
                reader.Read();
                cve = reader.GetString();
            }
            else if (reader.TokenType == JsonTokenType.EndObject && reader.CurrentDepth == 4 && cve is not null)
            {
                // End of one association: record its CVE against each of its products.
                records++;
                all += products.Count; // every mapping counts, also one that repeats an earlier pair
                foreach (int product in products)
                {
                    if (!cvesByProduct.TryGetValue(product, out HashSet<string>? set)) cvesByProduct[product] = set = [];
                    set.Add(cve);
                }
                cve = null;
            }
        }

        mappings = (all,
                    cvesByProduct.Values.Sum(set => set.Count),
                    cvesByProduct.Values.SelectMany(set => set).Distinct().Count(),
                    records);
        return cvesByProduct.ToDictionary(p => p.Key, p => p.Value.Count);
    }

    private static string Text(JsonElement parent, string name) =>
        parent.TryGetProperty(name, out JsonElement value) ? value.ToString() : "";

    private static int Number(JsonElement parent, string name) =>
        parent.TryGetProperty(name, out JsonElement value) && value.TryGetInt32(out int number) ? number : 0;

    private static bool Flag(JsonElement parent, string name) =>
        parent.TryGetProperty(name, out JsonElement value) && value.ValueKind == JsonValueKind.True;

    private static string[] Strings(JsonElement parent, string name) =>
        parent.TryGetProperty(name, out JsonElement list) && list.ValueKind == JsonValueKind.Array
            ? list.EnumerateArray().Select(item => item.ToString()).ToArray()
            : [];
}
