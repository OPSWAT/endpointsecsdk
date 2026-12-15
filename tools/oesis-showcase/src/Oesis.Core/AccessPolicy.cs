using System.Text.Json;
using System.Text.Json.Serialization;

namespace Oesis.Core;

/// <summary>Something a device may be allowed to reach: an application, a file share, a network.</summary>
public sealed record ProtectedResource(
    [property: JsonPropertyName("name")] string Name,
    [property: JsonPropertyName("type")] string Type,
    [property: JsonPropertyName("description")] string Description,
    [property: JsonPropertyName("requires")] IReadOnlyList<string> Requires);

/// <summary>A device posture policy: which posture checks each resource requires.</summary>
public sealed record PosturePolicy(
    [property: JsonPropertyName("name")] string Name,
    [property: JsonPropertyName("definition_max_age_days")] int DefinitionMaxAgeDays,
    [property: JsonPropertyName("scan_max_age_days")] int ScanMaxAgeDays,
    [property: JsonPropertyName("resources")] IReadOnlyList<ProtectedResource> Resources)
{
    /// <summary>Writes the policy back to a JSON file.</summary>
    public void Save(string path) =>
        File.WriteAllText(path, JsonSerializer.Serialize(this, StoredJson.Indented.PosturePolicy));

    /// <summary>Reads a policy from a JSON file such as sample-policy.json.</summary>
    public static PosturePolicy Load(string path) =>
        JsonSerializer.Deserialize(File.ReadAllText(path), StoredJson.Default.PosturePolicy)
        ?? throw new OesisException($"{path} is empty.");
}

public enum CheckStatus { Pass, Fail, Unknown }

/// <summary>The result of one named posture check on this device.</summary>
public sealed record CheckResult(string Id, string Name, CheckStatus Status, string Detail);

/// <summary>Whether this device may reach one resource, and why.</summary>
public sealed record AccessDecision(ProtectedResource Resource, bool Granted, string Reason, IReadOnlyList<CheckResult> Checks);

/// <summary>
/// Device-posture-based access (zero trust): a resource is reachable only from a device
/// that passes every posture check the resource requires.
///
/// This is how a VPN client, a secure browser or an access gateway uses the SDK:
///   1. scan the device with the SDK                 (the facts)
///   2. turn the facts into named checks             (EvaluateChecks)
///   3. compare with what the resource requires      (Decide)
///
/// It fails closed: a check that could not be verified does not pass, so "we could not
/// tell" never opens the door.
/// </summary>
public static class AccessPolicy
{
    /// <summary>The posture checks a policy can require, evaluated for this device.</summary>
    public static IReadOnlyList<CheckResult> EvaluateChecks(ComplianceFacts facts, PosturePolicy policy)
    {
        PostureCheck[] In(string area, string rule) =>
            facts.Posture.Where(c => c.Area == area && c.Check.StartsWith(rule)).ToArray();

        return
        [
            FromProducts("antivirus_running", "Antivirus running", In("Antimalware", "Real-time"),
                missing: "No antimalware product answered."),

            WithinDays("definitions_current", "Antivirus definitions current", In("Antimalware", "Definitions"),
                policy.DefinitionMaxAgeDays),

            WithinDays("recently_scanned", "Recently scanned", In("Antimalware", "Scanned"),
                policy.ScanMaxAgeDays),

            FromProducts("no_active_threats", "No active threats", In("Antimalware", "No active threats"),
                missing: "No antimalware product reported its threats.", all: true),

            FromProducts("firewall_on", "Firewall on", In("Firewall", "Firewall is on"),
                missing: "No firewall product answered."),

            FromProducts("disk_encrypted", "Disk encrypted", In("Disk encryption", "All disks"),
                missing: "No disk encryption product answered."),

            facts.CriticalCves is null
                ? new("no_serious_vulnerabilities", "No serious vulnerabilities", CheckStatus.Unknown, "The vulnerability scan has not finished.")
                : new("no_serious_vulnerabilities", "No serious vulnerabilities",
                    facts.CriticalCves + facts.ImportantCves == 0 ? CheckStatus.Pass : CheckStatus.Fail,
                    $"{facts.CriticalCves} critical and {facts.ImportantCves} important CVEs in installed software."),

            facts.UpdatesAvailable is null
                ? new("patches_current", "Patches current", CheckStatus.Unknown, "The patch scan has not finished.")
                : new("patches_current", "Patches current",
                    facts.UpdatesAvailable == 0 ? CheckStatus.Pass : CheckStatus.Fail,
                    $"{facts.UpdatesAvailable} applications have an update available."),

            PciDssCompliant(facts),
        ];
    }

    /// <summary>The access decision for one resource: granted only when every required check passes.</summary>
    public static AccessDecision Decide(ProtectedResource resource, IReadOnlyList<CheckResult> checks)
    {
        CheckResult[] required = resource.Requires
            .Select(id => checks.FirstOrDefault(c => c.Id == id)
                ?? new CheckResult(id, id, CheckStatus.Unknown, "The policy names a check this app does not know."))
            .ToArray();

        CheckResult[] notPassing = required.Where(c => c.Status != CheckStatus.Pass).ToArray();
        if (notPassing.Length == 0)
            return new AccessDecision(resource, true, $"This device passes every check {resource.Name} requires.", required);

        string names = string.Join(" and ", notPassing.Select(c => $"\"{c.Name}\""));
        string verb = notPassing.Any(c => c.Status == CheckStatus.Fail) ? "does not pass" : "could not be verified for";
        return new AccessDecision(resource, false, $"{resource.Name} requires {names}, which this device {verb}.", required);
    }

    // Passes only when every PCI DSS control on the Compliance page passes.
    private static CheckResult PciDssCompliant(ComplianceFacts facts)
    {
        IReadOnlyList<ComplianceControl> controls = PciDss.Evaluate(facts);
        string[] failed = controls.Where(c => c.Status == ControlStatus.Fail).Select(c => c.Id).ToArray();
        int undecided = controls.Count(c => c.Status == ControlStatus.NoData);

        return failed.Length > 0
            ? new("pci_dss_compliant", "PCI DSS compliant", CheckStatus.Fail, $"Controls {string.Join(", ", failed)} fail.")
            : undecided > 0
                ? new("pci_dss_compliant", "PCI DSS compliant", CheckStatus.Unknown, $"{undecided} controls have no data yet.")
                : new("pci_dss_compliant", "PCI DSS compliant", CheckStatus.Pass, $"All {controls.Count} endpoint controls pass.");
    }

    /// <summary>The ids and names of every check a policy can require, in display order.</summary>
    public static readonly IReadOnlyList<(string Id, string Name)> KnownChecks =
    [
        ("antivirus_running", "Antivirus running"),
        ("definitions_current", "Antivirus definitions current"),
        ("recently_scanned", "Recently scanned"),
        ("no_active_threats", "No active threats"),
        ("firewall_on", "Firewall on"),
        ("disk_encrypted", "Disk encrypted"),
        ("no_serious_vulnerabilities", "No serious vulnerabilities"),
        ("patches_current", "Patches current"),
        ("pci_dss_compliant", "PCI DSS compliant"),
    ];

    // Passes when any product in the group passes, for example either of two antivirus products.
    // With all: true every product must pass, for example no product may report an active threat.
    private static CheckResult FromProducts(string id, string name, PostureCheck[] checks, string missing, bool all = false) =>
        checks.Length == 0
            ? new(id, name, CheckStatus.Unknown, missing)
            : new(id, name,
                (all ? checks.All(c => c.Passed) : checks.Any(c => c.Passed)) ? CheckStatus.Pass : CheckStatus.Fail,
                string.Join("  ·  ", checks.Select(c => $"{c.Product}: {c.Detail}")));

    // Passes when any product did the thing within the policy's limit, e.g. updated its definitions in 3 days.
    private static CheckResult WithinDays(string id, string name, PostureCheck[] checks, int limitDays)
    {
        PostureCheck[] known = checks.Where(c => c.AgeDays is not null).ToArray();
        if (known.Length == 0) return new(id, name, CheckStatus.Unknown, "No antimalware product reported a date.");

        return new(id, name,
            known.Any(c => c.AgeDays <= limitDays) ? CheckStatus.Pass : CheckStatus.Fail,
            $"Limit {limitDays} days  ·  " + string.Join("  ·  ", known.Select(c => $"{c.Product}: {c.Detail}")));
    }
}
