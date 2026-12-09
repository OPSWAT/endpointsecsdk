using System.Text.Json;

namespace Oesis.Core;

/// <summary>
/// The Vulnerability Catalog: every CVE the SDK's data knows about, whether or not it applies
/// to this device. Read from two of the analog catalogue files, with no SDK call:
///
///   analog/server/cves.json               one record per CVE: scores, weakness, dates, references
///   analog/server/vuln_associations.json  which products each CVE affects
///
/// cves.json is large (about 250 MB), so it is read once, on a background thread, the first
/// time it is needed, and only the fields the app shows are kept.
/// </summary>
public static class CveCatalogReader
{
    /// <summary>
    /// Reads every CVE. productNames maps a product id (as in the support chart) to its name,
    /// so each CVE can list the products it affects.
    /// </summary>
    public static IReadOnlyList<Cve> Load(SdkLocation sdk, IReadOnlyDictionary<int, string> productNames)
    {
        if (sdk.CatalogDirectory is not string folder) return [];
        string file = Path.Combine(folder, "cves.json");
        if (!File.Exists(file)) return [];

        Dictionary<string, HashSet<int>> affected = ReadAffectedProducts(Path.Combine(folder, "vuln_associations.json"));

        // { "oesis": [ { "header": {...} }, { "cves": { "CVE-2017-5638": { ... }, ... } } ] }
        var reader = new Utf8JsonReader(File.ReadAllBytes(file));
        while (reader.Read() && !(reader.TokenType == JsonTokenType.PropertyName && reader.ValueTextEquals("cves"))) { }
        reader.Read(); // the opening { of the CVE map

        var cves = new List<Cve>();
        while (reader.Read() && reader.TokenType == JsonTokenType.PropertyName)
        {
            reader.Read();
            using JsonDocument record = JsonDocument.ParseValue(ref reader); // just this one CVE
            cves.Add(Read(record.RootElement, affected, productNames));
        }
        return cves;
    }

    private static Cve Read(JsonElement cve, Dictionary<string, HashSet<int>> affected, IReadOnlyDictionary<int, string> productNames)
    {
        string id = Text(cve, "cve");
        JsonElement cvss = Child(cve, "cvss_3_0"), epss = Child(cve, "epss"), cisa = Child(cve, "cisa");

        string[] products = affected.TryGetValue(id, out HashSet<int>? ids)
            ? ids.Select(product => productNames.GetValueOrDefault(product)).Where(name => name is not null).Distinct().OrderBy(name => name).ToArray()!
            : [];

        return new Cve(
            Id: id,
            Severity: Text(cve, "severity") is { Length: > 0 } severity ? severity : "UNKNOWN",
            SeverityIndex: int.TryParse(Text(cve, "severity_index"), out int index) ? index : 0,
            Description: Text(cve, "description"),
            CvssScore: Text(cvss, "base_score"),
            CvssSeverity: Text(cvss, "base_severity"),
            CvssVector: Text(cvss, "vector_string"),
            Cwe: Text(cve, "cwe"),
            EpssScore: Text(epss, "score"),
            EpssPercentile: Text(epss, "percentile"),
            Published: FromEpoch(Text(cve, "published_epoch")),
            Modified: FromEpoch(Text(cve, "last_modified_epoch")),
            References: cve.TryGetProperty("references", out JsonElement references) && references.ValueKind == JsonValueKind.Array
                ? references.EnumerateArray().Select(r => Text(r, "url")).Where(url => url != "").Take(12).ToArray()
                : [])
        {
            // On CISA's Known Exploited Vulnerabilities list: it has been used in real attacks.
            KnownExploited = cisa.ValueKind == JsonValueKind.Object,
            Products = products,
        };
    }

    /// <summary>
    /// Which product ids each CVE affects. vuln_associations.json is read as a stream of tokens;
    /// each association looks like { "v4_pids": [101], "cve": "CVE-2009-3959", ... }.
    /// </summary>
    private static Dictionary<string, HashSet<int>> ReadAffectedProducts(string path)
    {
        var affected = new Dictionary<string, HashSet<int>>();
        if (!File.Exists(path)) return affected;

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
                if (!affected.TryGetValue(cve, out HashSet<int>? set)) affected[cve] = set = [];
                foreach (int product in products) set.Add(product);
                cve = null;
            }
        }
        return affected;
    }

    private static JsonElement Child(JsonElement parent, string name) =>
        parent.ValueKind == JsonValueKind.Object && parent.TryGetProperty(name, out JsonElement value) ? value : default;

    private static string Text(JsonElement parent, string name) =>
        parent.ValueKind == JsonValueKind.Object && parent.TryGetProperty(name, out JsonElement value) ? value.ToString() : "";

    private static DateTime? FromEpoch(string text) =>
        long.TryParse(text, out long seconds) && seconds > 0 ? DateTimeOffset.FromUnixTimeSeconds(seconds).LocalDateTime : null;
}
