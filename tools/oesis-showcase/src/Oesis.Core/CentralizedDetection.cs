using System.Runtime.InteropServices;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

namespace Oesis.Core;

/// <summary>One installed application as the endpoint reports it: identity and version, nothing else.</summary>
public sealed record InventoryProduct(int SignatureId, int ProductId, string Name, string Vendor, string Version);

/// <summary>
/// What the endpoint sends to the server in centralized detection: the installed products and
/// their versions. It holds no CVE data, so it is a few kilobytes.
/// </summary>
public sealed record EndpointInventory(int OsType, IReadOnlyList<InventoryProduct> Products)
{
    public string ToJson() => new JsonObject
    {
        ["methods"] = new JsonArray(0, 100),
        ["method_names"] = new JsonArray("DetectProducts", "GetVersion"),
        ["os_type"] = OsType,
        ["total"] = Products.Count,
        ["products"] = new JsonArray(Products.Select(p => (JsonNode)new JsonObject
        {
            ["signature_id"] = p.SignatureId,
            ["product_id"] = p.ProductId,
            ["name"] = p.Name,
            ["vendor"] = p.Vendor,
            ["version"] = p.Version,
        }).ToArray()),
    }.ToJsonString(new JsonSerializerOptions { WriteIndented = true });
}

/// <summary>One line of vuln_associations.json: a CVE, the products it affects and the affected versions.</summary>
public sealed record VulnAssociation(
    string Cve,
    string Cpe,
    IReadOnlyList<int> Signatures,                           // empty: every signature of the product
    IReadOnlyList<(string Start, string Limit)> Ranges,
    bool ChannelScoped);

/// <summary>The server's vulnerability data for one operating system, indexed by product id.</summary>
public sealed record VulnIndex(IReadOnlyDictionary<int, List<VulnAssociation>> ByProductId, int Associations, long FileBytes);

/// <summary>The server's patch data: the latest version of each product.</summary>
public sealed record LatestVersionIndex(
    IReadOnlyDictionary<int, List<(IReadOnlyList<int> Signatures, int PatchId, bool IsLatest)>> ByProductId,
    IReadOnlyDictionary<int, string> LatestByPatchId);

/// <summary>What the server worked out for one product.</summary>
public sealed record MappedProduct(
    InventoryProduct Product,
    IReadOnlyList<string> Cves,
    IReadOnlyList<string> Cpes,
    string LatestVersion,        // "" when the patch catalogue does not list the product
    bool? PatchMissing);         // null when it cannot be told

/// <summary>
/// Centralized detection: find an endpoint's CVEs on a server instead of on the endpoint.
///
/// There are two ways to find the CVEs of the applications on a device.
///
///   Endpoint detection (see Vulnerabilities.cs)
///     The SDK's vulnerability database (v2mod.dat, about 27 MB) is on the endpoint. The
///     endpoint calls GetProductVulnerability (50505) for each product and gets the CVEs.
///
///   Centralized detection (this file)
///     The endpoint only calls DetectProducts (0) and GetVersion (100) and sends that small
///     list to a server. The server holds the catalogue (OPSWAT-SDK/extract/analog/server)
///     and matches each product and version against it. No SDK runs on the server: it is
///     plain JSON reading, so it can be written in any language.
///
/// The server steps, in order:
///
///   1. LoadVulnerabilityIndex   read vuln_associations.json, keep this OS, index by product id
///   2. FindCves                 for each product: product id, then signature, then version range
///   3. LoadSeverities           read cves.json for the severity of the CVEs that matched
///   4. LoadLatestVersions       read patch_associations.json and patch_aggregation.json
///   5. LatestVersionFor         the latest version of a product, to tell whether a patch is missing
///
/// This is a C# version of tools/python-vapm-scanner/centralized-assessment
/// (scan-ca-third-party.py and map_ca_third_party.py), which follow the Ruby samples shipped
/// in the catalogue (get_vuln.rb and get_latest_installer.rb). Like them it covers installed
/// applications; operating-system patches are handled by map_ca_osdetails.py in that folder.
/// </summary>
public static partial class CentralizedDetection
{
    /// <summary>The catalogue's number for this operating system: 1 Windows, 2 Linux, 4 macOS.</summary>
    public static int OsType =>
        RuntimeInformation.IsOSPlatform(OSPlatform.Windows) ? 1 :
        RuntimeInformation.IsOSPlatform(OSPlatform.Linux) ? 2 : 4;

    // ---- Server step 1 ------------------------------------------------------------------

    /// <summary>
    /// Reads vuln_associations.json (about 95 MB) and keeps the associations for one operating
    /// system, indexed by product id. A server does this once and keeps it in memory.
    /// </summary>
    public static VulnIndex? LoadVulnerabilityIndex(SdkLocation sdk, int osType)
    {
        if (sdk.CatalogDirectory is not string folder) return null;
        string path = Path.Combine(folder, "vuln_associations.json");
        if (!File.Exists(path)) return null;

        var index = new Dictionary<int, List<VulnAssociation>>();
        int count = 0;

        // { "v4_pids": [101], "v4_signatures": [..], "ranges": [ { "start": "0", "limit": "9.2" } ],
        //   "cve": "CVE-2009-3959", "cpe": "cpe:/a:adobe:acrobat reader", "os_type": 1, "channel_pattern": ".." }
        foreach (JsonElement record in Records(path))
        {
            if (Number(record, "os_type") != osType) continue;

            var association = new VulnAssociation(
                Cve: Text(record, "cve"),
                Cpe: Text(record, "cpe"),
                Signatures: Numbers(record, "v4_signatures"),
                Ranges: record.TryGetProperty("ranges", out JsonElement ranges) && ranges.ValueKind == JsonValueKind.Array
                    ? ranges.EnumerateArray().Select(r => (Text(r, "start"), Text(r, "limit"))).ToArray()
                    : [],
                ChannelScoped: record.TryGetProperty("channel_pattern", out _));
            count++;

            foreach (int productId in Numbers(record, "v4_pids"))
            {
                if (!index.TryGetValue(productId, out List<VulnAssociation>? list)) index[productId] = list = [];
                list.Add(association);
            }
        }
        return new VulnIndex(index, count, new FileInfo(path).Length);
    }

    // ---- Server step 2 ------------------------------------------------------------------

    /// <summary>
    /// The CVEs one product is affected by. A CVE applies when the product id matches, the
    /// signature is in scope (when the association lists signatures) and the installed version
    /// is inside one of the affected ranges.
    /// </summary>
    public static (IReadOnlyList<string> Cves, IReadOnlyList<string> Cpes) FindCves(InventoryProduct product, VulnIndex index)
    {
        var cves = new SortedSet<string>(StringComparer.Ordinal);
        var cpes = new SortedSet<string>(StringComparer.Ordinal);
        if (!index.ByProductId.TryGetValue(product.ProductId, out List<VulnAssociation>? associations)) return ([], []);

        // A version of "" or "0.0" means the SDK could not read the version. It would fall inside
        // every range that starts at 0, so an unknown version is matched to nothing.
        if (ParseVersion(product.Version) is not { } known || known.All(part => part == 0)) return ([], []);

        foreach (VulnAssociation association in associations)
        {
            // The endpoint does not report a release channel (stable, beta, ...), and an association
            // limited to one channel cannot be matched without it. The Ruby sample skips these too.
            if (association.ChannelScoped) continue;
            if (association.Signatures.Count > 0 && !association.Signatures.Contains(product.SignatureId)) continue;
            if (!association.Ranges.Any(range => VersionInRange(product.Version, range.Start, range.Limit))) continue;

            if (association.Cve != "") cves.Add(association.Cve);
            if (association.Cpe != "") cpes.Add(association.Cpe);
        }
        return ([.. cves], [.. cpes]);
    }

    // ---- Server step 3 ------------------------------------------------------------------

    /// <summary>
    /// The severity (CRITICAL, IMPORTANT, MODERATE, LOW) of each of the given CVEs, from cves.json.
    /// The file is about 250 MB, so it is read as a stream and only the wanted CVEs are kept.
    /// </summary>
    public static Dictionary<string, string> LoadSeverities(SdkLocation sdk, IReadOnlySet<string> wanted)
    {
        var severities = new Dictionary<string, string>();
        if (sdk.CatalogDirectory is not string folder || wanted.Count == 0) return severities;
        string path = Path.Combine(folder, "cves.json");
        if (!File.Exists(path)) return severities;

        // { "oesis": [ { "header": {...} }, { "cves": { "CVE-2017-5638": { "severity": "CRITICAL", ... }, ... } } ] }
        var reader = new Utf8JsonReader(File.ReadAllBytes(path));
        while (reader.Read() && !(reader.TokenType == JsonTokenType.PropertyName && reader.ValueTextEquals("cves"))) { }
        reader.Read(); // the opening { of the CVE map

        while (reader.Read() && reader.TokenType == JsonTokenType.PropertyName)
        {
            string id = reader.GetString() ?? "";
            reader.Read();
            if (!wanted.Contains(id)) { reader.Skip(); continue; }

            using JsonDocument record = JsonDocument.ParseValue(ref reader);
            severities[id] = Text(record.RootElement, "severity") is { Length: > 0 } severity ? severity : "UNKNOWN";
        }
        return severities;
    }

    // ---- Server steps 4 and 5 -----------------------------------------------------------

    /// <summary>Reads the two small patch files that say what the latest version of each product is.</summary>
    public static LatestVersionIndex? LoadLatestVersions(SdkLocation sdk)
    {
        if (sdk.CatalogDirectory is not string folder) return null;
        string associations = Path.Combine(folder, "patch_associations.json");
        string aggregation = Path.Combine(folder, "patch_aggregation.json");
        if (!File.Exists(associations) || !File.Exists(aggregation)) return null;

        // patch_associations.json: { "v4_pid": 176, "v4_signatures": [180], "patch_id": 16, "is_latest": true }
        var byProduct = new Dictionary<int, List<(IReadOnlyList<int>, int, bool)>>();
        foreach (JsonElement record in Records(associations))
        {
            int productId = Number(record, "v4_pid");
            if (!byProduct.TryGetValue(productId, out var list)) byProduct[productId] = list = [];
            list.Add((Numbers(record, "v4_signatures"), Number(record, "patch_id"),
                      record.TryGetProperty("is_latest", out JsonElement latest) && latest.ValueKind == JsonValueKind.True));
        }

        // patch_aggregation.json: { "_id": 16, "latest_version": "22.0.5.305", ... }
        var latestByPatch = new Dictionary<int, string>();
        foreach (JsonElement record in Records(aggregation))
            latestByPatch[Number(record, "_id")] = Text(record, "latest_version");

        return new LatestVersionIndex(byProduct, latestByPatch);
    }

    /// <summary>The latest version the patch catalogue has for a product, or "" when it has none.</summary>
    public static string LatestVersionFor(InventoryProduct product, LatestVersionIndex index)
    {
        if (!index.ByProductId.TryGetValue(product.ProductId, out var associations)) return "";

        var candidates = associations
            .Where(a => a.Signatures.Count == 0 || a.Signatures.Contains(product.SignatureId))
            .ToArray();
        if (candidates.Length == 0) return "";

        // Prefer the associations marked as the latest. A product can have several (Firefox has
        // a release line and an ESR line under one product id), so take the highest version.
        var latest = candidates.Where(a => a.IsLatest).ToArray();
        return (latest.Length > 0 ? latest : candidates)
            .Select(a => index.LatestByPatchId.GetValueOrDefault(a.PatchId, ""))
            .Where(version => ParseVersion(version) is not null)
            .OrderByDescending(version => ParseVersion(version)!, Comparer<long[]>.Create(Compare))
            .FirstOrDefault("");
    }

    /// <summary>All the server steps for one product, given the loaded indexes.</summary>
    public static MappedProduct Map(InventoryProduct product, VulnIndex vulnerabilities, LatestVersionIndex? patches)
    {
        var (cves, cpes) = FindCves(product, vulnerabilities);
        string latest = patches is null ? "" : LatestVersionFor(product, patches);

        bool? patchMissing = null; // not known when either version cannot be read
        if (ParseVersion(product.Version) is { } installed && ParseVersion(latest) is { } newest)
            patchMissing = Compare(installed, newest) < 0;

        return new MappedProduct(product, cves, cpes, latest, patchMissing);
    }

    // ---- Version comparison -------------------------------------------------------------
    // Versions are compared by their numbers: "109.0.5414.168" is 109, 0, 5414, 168. This is
    // the same simplification the Python script makes; the Ruby sample (utils/version.rb)
    // also handles letters in versions.

    public static bool VersionInRange(string version, string start, string limit) =>
        ParseVersion(version) is { } v && ParseVersion(start) is { } from && ParseVersion(limit) is { } to &&
        Compare(from, v) <= 0 && Compare(v, to) <= 0;

    private static long[]? ParseVersion(string text)
    {
        long[] parts = Digits().Matches(text)
            .Select(match => long.TryParse(match.Value, out long number) ? number : long.MaxValue)
            .ToArray();
        return parts.Length == 0 ? null : parts;
    }

    private static int Compare(long[] a, long[] b)
    {
        for (int i = 0; i < Math.Max(a.Length, b.Length); i++)
        {
            long left = i < a.Length ? a[i] : 0, right = i < b.Length ? b[i] : 0; // "1.2" equals "1.2.0"
            if (left != right) return left < right ? -1 : 1;
        }
        return 0;
    }

    [GeneratedRegex(@"\d+")]
    private static partial Regex Digits();

    // ---- Reading the catalogue files ----------------------------------------------------

    /// <summary>
    /// Every record of a catalogue file. They all have the same shape:
    /// { "oesis": [ { "header": {...} }, { "&lt;name&gt;": { "&lt;id&gt;": { record }, ... } }, ... ] }
    /// </summary>
    private static IEnumerable<JsonElement> Records(string path)
    {
        using JsonDocument document = JsonDocument.Parse(File.ReadAllBytes(path));
        foreach (JsonElement section in document.RootElement.GetProperty("oesis").EnumerateArray())
        {
            foreach (JsonProperty part in section.EnumerateObject())
            {
                if (part.Name == "header" || part.Value.ValueKind != JsonValueKind.Object) continue;
                foreach (JsonProperty record in part.Value.EnumerateObject()) yield return record.Value;
            }
        }
    }

    private static string Text(JsonElement parent, string name) =>
        parent.TryGetProperty(name, out JsonElement value) ? value.ToString() : "";

    private static int Number(JsonElement parent, string name) =>
        parent.TryGetProperty(name, out JsonElement value) && value.TryGetInt32(out int number) ? number : -1;

    private static int[] Numbers(JsonElement parent, string name) =>
        parent.TryGetProperty(name, out JsonElement list) && list.ValueKind == JsonValueKind.Array
            ? list.EnumerateArray().Where(item => item.ValueKind == JsonValueKind.Number).Select(item => item.GetInt32()).ToArray()
            : [];
}
