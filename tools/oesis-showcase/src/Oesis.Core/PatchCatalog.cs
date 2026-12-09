using System.Globalization;
using System.Text.Json;

namespace Oesis.Core;

/// <summary>One installer file of a patch: where to download it and the hash it must have.</summary>
public sealed record PatchPackage(
    string Url,
    string Sha256,
    IReadOnlyList<string> Architectures,
    IReadOnlyList<string> Languages);

/// <summary>The newest patch the catalogue has for one product signature.</summary>
public sealed record CatalogPatch(
    string Version,
    DateOnly? Released,
    string ReleaseNotes,
    IReadOnlyList<PatchPackage> Packages)
{
    /// <summary>
    /// The package to show first: English (or the patch's default language) for 64-bit when there
    /// is a choice. A patch often has one package per language and architecture.
    /// </summary>
    public PatchPackage? Main { get; init; }

    // The rest of what the catalogue says about the patch. The words are the catalogue's own:
    // "yes", "no", "unspecified", "runtime determined" and so on.
    public string PatchId { get; init; } = "";                 // patch_uuid
    public string RequiresRestart { get; init; } = "";         // does installing it need a reboot
    public string RestartType { get; init; } = "";
    public string RequiresCloseFirst { get; init; } = "";      // must the application be closed first
    public string RequiresUninstallFirst { get; init; } = "";  // must the old version be removed first
    public string BackgroundPatching { get; init; } = "";      // can it install without the user seeing it
    public string FreshInstallable { get; init; } = "";        // can it install when the product is absent
    public IReadOnlyList<string> Architectures { get; init; } = [];
    public string DefaultLanguage { get; init; } = "";
    public string Eula { get; init; } = "";
    public string DataSource { get; init; } = "";
    public string LastModified { get; init; } = "";            // when OPSWAT last changed the record
    public int CvesResolved { get; init; }
}

/// <summary>
/// The patch details in the OESIS catalogue: version, release date, download URL and SHA-256.
///
/// This does not call the SDK. It reads analog/server/patch_aggregation_v2.json, the same file a
/// server product reads to know what the latest patch is without an endpoint:
///
///   { "oesis": [ {header}, { "patch_aggregation_v2": { "&lt;uuid&gt;": {
///       "product": { "v4_signatures": [41] }, "version": "131.0", "release_date": "05/18/2026",
///       "is_latest": true, "release_notes_link": "...", "default_language": "en-US",
///       "requires_restart": "runtime determined", "requires_close_first": "unspecified",
///       "compatible_architectures": ["x86", "x86_64"], "background_patching": "yes",
///       "resolvable_vulnerabilities": [..],
///       "packages": [ { "download_links": ["https://..."], "sha256": "...",
///                       "architectures": ["x64"], "languages": ["en-US"] } ] } } } ] }
///
/// The catalogue does not record the size of a download. <see cref="GetSizeAsync"/> asks the
/// vendor's server for it instead.
/// </summary>
public static class PatchCatalog
{
    /// <summary>The newest patch for each signature id. Reads a 30 MB file: call it off the UI thread.</summary>
    public static Dictionary<int, CatalogPatch> ReadLatest(SdkLocation sdk)
    {
        var latest = new Dictionary<int, CatalogPatch>();
        if (sdk.CatalogDirectory is not string folder) return latest;
        string file = Path.Combine(folder, "patch_aggregation_v2.json");
        if (!File.Exists(file)) return latest;

        using JsonDocument document = JsonDocument.Parse(File.ReadAllBytes(file));
        foreach (JsonElement section in document.RootElement.GetProperty("oesis").EnumerateArray())
        {
            if (!section.TryGetProperty("patch_aggregation_v2", out JsonElement records) || records.ValueKind != JsonValueKind.Object) continue;

            foreach (JsonProperty entry in records.EnumerateObject())
            {
                JsonElement record = entry.Value;
                bool isLatest = record.TryGetProperty("is_latest", out JsonElement flag) && flag.ValueKind == JsonValueKind.True;
                if (!isLatest) continue;
                if (!record.TryGetProperty("product", out JsonElement product) ||
                    !product.TryGetProperty("v4_signatures", out JsonElement signatures)) continue;

                PatchPackage[] packages = record.TryGetProperty("packages", out JsonElement list) && list.ValueKind == JsonValueKind.Array
                    ? list.EnumerateArray()
                        .Select(p => new PatchPackage(Strings(p, "download_links").FirstOrDefault() ?? "", Text(p, "sha256"),
                                                      Strings(p, "architectures"), Strings(p, "languages")))
                        .ToArray()
                    : [];

                var patch = new CatalogPatch(Text(record, "version"), Date(Text(record, "release_date")),
                                             Text(record, "release_notes_link"), packages)
                {
                    Main = ChooseMain(packages, Text(record, "default_language")),
                    PatchId = Text(record, "patch_uuid"),
                    RequiresRestart = Text(record, "requires_restart"),
                    RestartType = Text(record, "restart_type"),
                    RequiresCloseFirst = Text(record, "requires_close_first"),
                    RequiresUninstallFirst = Text(record, "requires_uninstall_first"),
                    BackgroundPatching = Text(record, "background_patching"),
                    FreshInstallable = Text(record, "fresh_installable"),
                    Architectures = Strings(record, "compatible_architectures"),
                    DefaultLanguage = Text(record, "default_language"),
                    Eula = Text(record, "eula_link"),
                    DataSource = Text(record, "data_source"),
                    LastModified = Text(record, "sdk_last_modified_date"),
                    CvesResolved = record.TryGetProperty("resolvable_vulnerabilities", out JsonElement fixes) && fixes.ValueKind == JsonValueKind.Array
                        ? fixes.GetArrayLength() : 0,
                };

                // A signature can have more than one "latest" record (for example per architecture): keep the newest.
                foreach (JsonElement signature in signatures.EnumerateArray())
                {
                    int id = signature.GetInt32();
                    if (!latest.TryGetValue(id, out CatalogPatch? known) || (patch.Released ?? DateOnly.MinValue) > (known.Released ?? DateOnly.MinValue))
                        latest[id] = patch;
                }
            }
        }
        return latest;
    }

    /// <summary>
    /// How many (patch, CVE) pairs the catalogue has: each patch record lists the CVEs it
    /// resolves in "resolvable_vulnerabilities". Reads a 30 MB file: call it off the UI thread.
    /// </summary>
    public static (int Pairs, int Cves, int PatchesWithCves, int Patches) CountCveMappings(SdkLocation sdk)
    {
        if (sdk.CatalogDirectory is not string folder) return default;
        string file = Path.Combine(folder, "patch_aggregation_v2.json");
        if (!File.Exists(file)) return default;

        int pairs = 0, withCves = 0, patches = 0;
        var cves = new HashSet<string>();
        using JsonDocument document = JsonDocument.Parse(File.ReadAllBytes(file));
        foreach (JsonElement section in document.RootElement.GetProperty("oesis").EnumerateArray())
        {
            if (!section.TryGetProperty("patch_aggregation_v2", out JsonElement records) || records.ValueKind != JsonValueKind.Object) continue;
            foreach (JsonProperty entry in records.EnumerateObject())
            {
                patches++;
                string[] resolved = Strings(entry.Value, "resolvable_vulnerabilities");
                if (resolved.Length == 0) continue;
                withCves++;
                pairs += resolved.Length;
                cves.UnionWith(resolved);
            }
        }
        return (pairs, cves.Count, withCves, patches);
    }

    /// <summary>
    /// Asks the download server how large the file is, without downloading it (an HTTP HEAD
    /// request). Returns null when the server does not say.
    /// </summary>
    public static async Task<long?> GetSizeAsync(string url, CancellationToken cancel = default)
    {
        using var http = new HttpClient { Timeout = TimeSpan.FromSeconds(15) };
        http.DefaultRequestHeaders.UserAgent.ParseAdd("Mozilla/5.0 (OESIS Explorer)");
        using var request = new HttpRequestMessage(HttpMethod.Head, url);
        using HttpResponseMessage reply = await http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, cancel);
        reply.EnsureSuccessStatusCode();
        return reply.Content.Headers.ContentLength;
    }

    private static PatchPackage? ChooseMain(PatchPackage[] packages, string defaultLanguage)
    {
        if (packages.Length == 0) return null;

        bool English(PatchPackage p) =>
            p.Languages.Count == 0 ||
            p.Languages.Any(l => l.Equals(defaultLanguage, StringComparison.OrdinalIgnoreCase) || l.StartsWith("en", StringComparison.OrdinalIgnoreCase));
        bool SixtyFourBit(PatchPackage p) =>
            p.Architectures.Count == 0 || p.Architectures.Any(a => a.Contains("64"));

        return packages.FirstOrDefault(p => English(p) && SixtyFourBit(p))
            ?? packages.FirstOrDefault(English)
            ?? packages[0];
    }

    // The catalogue writes dates as month/day/year, for example "05/18/2026".
    private static DateOnly? Date(string text) =>
        DateOnly.TryParseExact(text, "MM/dd/yyyy", CultureInfo.InvariantCulture, DateTimeStyles.None, out DateOnly date) ? date : null;

    private static string Text(JsonElement parent, string name) =>
        parent.TryGetProperty(name, out JsonElement value) ? value.ToString() : "";

    private static string[] Strings(JsonElement parent, string name) =>
        parent.TryGetProperty(name, out JsonElement list) && list.ValueKind == JsonValueKind.Array
            ? list.EnumerateArray().Select(item => item.ToString()).ToArray()
            : [];
}
