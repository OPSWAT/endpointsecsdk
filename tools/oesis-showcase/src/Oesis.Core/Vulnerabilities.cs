using System.Text.Json.Nodes;

namespace Oesis.Core;

/// <summary>
/// A known vulnerability (CVE) in the installed version of a product, with the details the
/// SDK's vulnerability data holds for it.
/// </summary>
public sealed record Cve(
    string Id,
    string Severity,            // OPSWAT's rating: CRITICAL, IMPORTANT, MODERATE, LOW
    int SeverityIndex,          // OPSWAT's 0-100 score, used for sorting
    string Description,
    string CvssScore = "",      // CVSS 3 base score, e.g. "7.5"
    string CvssSeverity = "",   // CVSS 3 severity, e.g. "HIGH"
    string CvssVector = "",     // e.g. "CVSS:3.1/AV:N/AC:L/PR:N/UI:N/S:U/C:N/I:N/A:H"
    string Cwe = "",            // weakness type, e.g. "CWE-400"
    string EpssScore = "",      // probability of exploitation in the next 30 days, 0 to 1
    string EpssPercentile = "",
    DateTime? Published = null,
    DateTime? Modified = null,
    string FixedIn = "",        // the version that resolves it
    IReadOnlyList<string>? References = null)
{
    /// <summary>On CISA's Known Exploited Vulnerabilities list. Set only by the Vulnerability Catalog.</summary>
    public bool KnownExploited { get; init; }

    /// <summary>The products this CVE affects. Set only by the Vulnerability Catalog.</summary>
    public IReadOnlyList<string> Products { get; init; } = [];
}

/// <summary>The CVEs of one product, plus the SDK's reply exactly as it was returned.</summary>
public sealed record ProductVulnerabilities(IReadOnlyList<Cve> Cves, string Json)
{
    /// <summary>
    /// Why the SDK could not check this product, or null when it did. A product that could not
    /// be checked is not assessed: it must never be shown as having no CVEs.
    /// </summary>
    public string? Problem { get; init; }
}

/// <summary>
/// OESIS Vulnerability: which installed products have known CVEs.
/// Works offline from a data file, v2mod.dat, that ships with the SDK and is updated daily.
/// </summary>
public static class Vulnerabilities
{
    /// <summary>Method 50520 - ConsumeOfflineVmodDatabase. Load v2mod.dat once before asking for CVEs.</summary>
    public static bool LoadVulnerabilityDatabase(this OesisClient oesis)
    {
        OesisCall call = oesis.Invoke(50520, "ConsumeOfflineVmodDatabase", new JsonObject
        {
            ["dat_input_source_file"] = oesis.Sdk.DataFile("v2mod.dat"),
        });
        return call.Succeeded;
    }

    /// <summary>
    /// Method 50505 - GetProductVulnerability. The CVEs that apply to the installed
    /// version of one product. Empty when the product is up to date or not covered.
    /// </summary>
    public static ProductVulnerabilities GetVulnerabilities(this OesisClient oesis, int signature)
    {
        OesisCall call = oesis.Invoke(50505, "GetProductVulnerability", new JsonObject { ["signature"] = signature });
        if (!call.Succeeded)
        {
            string why = call.ReturnCode == -1020
                ? "the SDK could not read the installed version"
                : "the SDK could not check this application";
            return new ProductVulnerabilities([], call.ResponseJson) { Problem = $"{why} (SDK code {call.ReturnCode})" };
        }

        if (call.Result?["cves"] is not JsonArray cves) return new ProductVulnerabilities([], call.ResponseJson);

        var list = cves
            .Select(c => Read(c!))
            .OrderByDescending(c => c.SeverityIndex)
            .ToArray();

        return new ProductVulnerabilities(list, call.ResponseJson);
    }

    // One entry of "cves": the id, OPSWAT's severity, and "details" with CVSS, EPSS, CWE, dates,
    // references and the version that fixes it.
    internal static Cve Read(JsonNode cve)
    {
        JsonNode? details = cve["details"];
        JsonNode? cvss = details?["cvss_3_0"];
        JsonNode? epss = details?["epss"];

        string fixedIn = string.Join(",  ", (details?["resolution"] as JsonArray ?? [])
            .Select(r => $"{Text(r?["product_name"])} {Text(r?["higher_than_or_equal_to_version"])}".Trim())
            .Where(text => text != "")
            .Distinct());

        return new Cve(
            Id: Text(cve["cve"]),
            Severity: Text(cve["severity"]) is { Length: > 0 } severity ? severity : "UNKNOWN",
            SeverityIndex: int.TryParse(Text(cve["severity_index"]), out int index) ? index : 0,
            Description: Text(cve["description"]),
            CvssScore: Text(cvss?["base_score"]),
            CvssSeverity: Text(cvss?["base_severity"]),
            CvssVector: Text(cvss?["vector_string"]),
            Cwe: Text(details?["cwe"]),
            EpssScore: Text(epss?["score"]),
            EpssPercentile: Text(epss?["percentile"]),
            Published: FromEpoch(details?["published_epoch"]),
            Modified: FromEpoch(details?["last_modified_epoch"]),
            FixedIn: fixedIn,
            References: (details?["references"] as JsonArray ?? []).Select(r => Text(r?["url"])).Where(url => url != "").ToArray());
    }

    private static string Text(JsonNode? node) => node?.ToString() ?? "";

    // The SDK reports times as Unix seconds in a string.
    private static DateTime? FromEpoch(JsonNode? node) =>
        long.TryParse(node?.ToString(), out long seconds) && seconds > 0
            ? DateTimeOffset.FromUnixTimeSeconds(seconds).LocalDateTime
            : null;
}
