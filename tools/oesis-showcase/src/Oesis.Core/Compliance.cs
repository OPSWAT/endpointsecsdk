using System.Text.Json.Nodes;

namespace Oesis.Core;

/// <summary>One line of the security score, e.g. "firewall: 10 of 10, good".</summary>
public sealed record ScoreCategory(string Name, int Score, int MaxScore, string Status, JsonNode? Details);

/// <summary>
/// The device's overall security score and how it was reached. When the SDK could not
/// produce one, Problem says why and the other fields are empty.
/// </summary>
public sealed record SecurityScore(int Total, string Status, IReadOnlyList<ScoreCategory> Categories, string Problem = "")
{
    public int Maximum => Categories.Sum(c => c.MaxScore);
    public bool IsAvailable => Problem == "";
}

/// <summary>
/// OESIS Compliance: is this device protected?
/// </summary>
public static class Compliance
{
    /// <summary>
    /// Method 111 - GetSecurityScore. One call that checks antimalware, antiphishing,
    /// firewall, disk encryption, patching, vulnerabilities, backup and unwanted apps.
    /// Load the vulnerability and patch databases first so those categories are scored.
    /// </summary>
    public static SecurityScore GetSecurityScore(this OesisClient oesis)
    {
        OesisCall call = oesis.Invoke(111, "GetSecurityScore", new JsonObject { ["force_refresh"] = true });
        if (!call.Succeeded || call.Result is not JsonNode result)
        {
            // Say why, in the SDK's own words: a licence without the Compliance module, a
            // method this platform does not support, and so on.
            string reason = call.Error?["description"]?.ToString() is { Length: > 0 } text ? text : "The SDK returned no score";
            return new SecurityScore(0, "", [], $"{reason} (method 111, code {call.ReturnCode}).");
        }

        var categories = (result["categories"] as JsonArray ?? [])
            .Select(c => new ScoreCategory(
                Name: c!["name"]?.ToString() ?? "",
                Score: Number(c["score"]),
                MaxScore: Number(c["max_score"]),
                Status: c["status"]?.ToString() ?? "",
                Details: c["details"]))
            .ToArray();

        return new SecurityScore(
            Total: Number(result["total_score"]),
            Status: result["score_status"]?.ToString() ?? "",
            Categories: categories);
    }

    // Numbers arrive as JSON numbers on Windows; read them as text so a string such as "10" also works.
    private static int Number(JsonNode? node) => int.TryParse(node?.ToString(), out int value) ? value : 0;
}
