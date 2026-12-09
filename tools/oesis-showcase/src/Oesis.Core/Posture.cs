using System.Text.Json.Nodes;

namespace Oesis.Core;

/// <summary>One line of a posture policy: what was checked, on which product, and the outcome.</summary>
public sealed record PostureCheck(string Area, string Product, string Check, bool Passed, string Detail, int? AgeDays = null);

/// <summary>
/// OESIS Compliance, product by product: ask each security product about its own state,
/// then compare the answers with a policy. The policy here is an example; a real product
/// would let an administrator choose the rules.
/// </summary>
public static class Posture
{
    // The example policy.
    public const int MaxDefinitionAgeDays = 3;
    public const int MaxScanAgeDays = 30;

    /// <summary>Runs the example policy against the security products found on the device.</summary>
    public static IReadOnlyList<PostureCheck> CheckPosture(this OesisClient oesis, IEnumerable<Product> products)
    {
        var checks = new List<PostureCheck>();
        foreach (Product product in products)
        {
            int signature = product.Signature;

            if (product.Categories.Contains(5)) // Antimalware
            {
                bool? protection = oesis.IsRealTimeProtectionOn(signature);
                if (protection is null) continue; // the product does not answer compliance questions

                checks.Add(new("Antimalware", product.Name, "Real-time protection is on",
                    protection.Value, protection.Value ? "Enabled" : "Disabled"));

                DateTime? definitions = oesis.GetDefinitionTime(signature);
                checks.Add(new("Antimalware", product.Name, $"Definitions updated in the last {MaxDefinitionAgeDays} days",
                    IsWithin(definitions, MaxDefinitionAgeDays), Describe(definitions), AgeInDays(definitions)));

                DateTime? scan = oesis.GetLastScanTime(signature);
                checks.Add(new("Antimalware", product.Name, $"Scanned in the last {MaxScanAgeDays} days",
                    IsWithin(scan, MaxScanAgeDays), Describe(scan), AgeInDays(scan)));

                int? threats = oesis.CountActiveThreats(signature);
                if (threats is not null)
                    checks.Add(new("Antimalware", product.Name, "No active threats",
                        threats == 0, threats == 0 ? "None" : $"{threats} not yet remediated"));
            }

            if (product.Categories.Contains(7)) // Firewall
            {
                bool? enabled = oesis.IsFirewallOn(signature);
                if (enabled is not null)
                    checks.Add(new("Firewall", product.Name, "Firewall is on", enabled.Value, enabled.Value ? "Enabled" : "Disabled"));
            }

            if (product.Categories.Contains(3)) // Disk encryption
            {
                bool? encrypted = oesis.IsDiskFullyEncrypted(signature);
                if (encrypted is not null)
                    checks.Add(new("Disk encryption", product.Name, "All disks are encrypted",
                        encrypted.Value, encrypted.Value ? "Fully encrypted" : "Not fully encrypted"));
            }
        }
        return checks;
    }

    /// <summary>Method 1000 - GetRealTimeProtectionState. Null when the product cannot be asked.</summary>
    public static bool? IsRealTimeProtectionOn(this OesisClient oesis, int signature) =>
        oesis.Invoke(1000, "GetRealTimeProtectionState", Signature(signature)).Result?["enabled"]?.GetValue<bool>();

    /// <summary>Method 1001 - GetDefinitionState. When the newest malware definitions were installed.</summary>
    public static DateTime? GetDefinitionTime(this OesisClient oesis, int signature)
    {
        OesisCall call = oesis.Invoke(1001, "GetDefinitionState", Signature(signature));
        if (call.Result?["definitions"] is not JsonArray definitions) return null;
        return definitions.Select(d => FromEpoch(d?["last_update"])).Max();
    }

    /// <summary>Method 1004 - GetLastScanTime.</summary>
    public static DateTime? GetLastScanTime(this OesisClient oesis, int signature) =>
        FromEpoch(oesis.Invoke(1004, "GetLastScanTime", Signature(signature)).Result?["scan_time"]);

    /// <summary>Method 1002 - GetThreats. Threats the product found and has not quarantined or removed.</summary>
    public static int? CountActiveThreats(this OesisClient oesis, int signature)
    {
        OesisCall call = oesis.Invoke(1002, "GetThreats", Signature(signature));
        if (call.Result?["threats"] is not JsonArray threats) return call.Succeeded ? 0 : null;

        string[] handled = ["quarantined", "removed", "cleaned", "deleted"];
        return threats.Count(t => !handled.Contains(t?["remediation"]?.ToString() ?? ""));
    }

    /// <summary>Method 1007 - GetFirewallState.</summary>
    public static bool? IsFirewallOn(this OesisClient oesis, int signature) =>
        oesis.Invoke(1007, "GetFirewallState", Signature(signature)).Result?["enabled"]?.GetValue<bool>();

    /// <summary>Method 1009 - GetEncryptionState.</summary>
    public static bool? IsDiskFullyEncrypted(this OesisClient oesis, int signature)
    {
        JsonNode? result = oesis.Invoke(1009, "GetEncryptionState", Signature(signature)).Result;
        if (result?["fully_encrypted"] is null) return null;
        return result["fully_encrypted"]!.GetValue<bool>() && (result["encryption_active"]?.GetValue<bool>() ?? false);
    }

    private static JsonObject Signature(int signature) => new() { ["signature"] = signature };

    // The SDK reports times as Unix seconds in a string, e.g. "1795635908".
    private static DateTime? FromEpoch(JsonNode? node) =>
        long.TryParse(node?.ToString(), out long seconds) && seconds > 0
            ? DateTimeOffset.FromUnixTimeSeconds(seconds).LocalDateTime
            : null;

    private static bool IsWithin(DateTime? time, int days) => time is not null && time > DateTime.Now.AddDays(-days);

    private static int? AgeInDays(DateTime? time) => time is null ? null : Math.Max(0, (int)(DateTime.Now - time.Value).TotalDays);

    private static string Describe(DateTime? time)
    {
        if (time is null) return "Unknown";
        int days = (int)(DateTime.Now - time.Value).TotalDays;
        return days <= 0 ? "Today" : days == 1 ? "Yesterday" : $"{days} days ago";
    }
}
