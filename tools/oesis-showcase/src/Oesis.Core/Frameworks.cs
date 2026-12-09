namespace Oesis.Core;

public enum ControlStatus { Pass, Fail, NoData }

/// <summary>One control of a compliance framework, with the evidence behind its status.</summary>
public sealed record ComplianceControl(string Id, string Title, string Description, ControlStatus Status, string Evidence);

/// <summary>
/// What a scan found, as input to a framework. A null number means "not scanned yet":
/// the controls that need it report NoData, never a pass.
/// </summary>
public sealed record ComplianceFacts(
    IReadOnlyList<PostureCheck> Posture,
    int? ApplicationsScanned,
    int? CriticalCves,
    int? ImportantCves,
    int? UpdatesAvailable);

/// <summary>
/// Maps SDK findings to the controls of a compliance framework.
///
/// The SDK supplies the evidence; deciding pass or fail is your product's job. This is a
/// starter mapping of the PCI DSS controls that can be observed on an endpoint. It is
/// evidence toward an assessment, not a substitute for one. Copy it to add CIS, ISO 27001
/// or your own policy.
/// </summary>
public static class PciDss
{
    public const string Title = "PCI DSS v4.0.1 endpoint controls";

    public static IReadOnlyList<ComplianceControl> Evaluate(ComplianceFacts facts)
    {
        PostureCheck[] In(string area) => facts.Posture.Where(c => c.Area == area).ToArray();
        PostureCheck[] antimalware = In("Antimalware"), firewall = In("Firewall"), encryption = In("Disk encryption");

        PostureCheck[] protection = antimalware.Where(c => c.Check.StartsWith("Real-time")).ToArray();
        PostureCheck[] scans = antimalware.Where(c => c.Check.StartsWith("Scanned")).ToArray();
        PostureCheck[] threats = antimalware.Where(c => c.Check.StartsWith("No active threats")).ToArray();

        return
        [
            Control("1.2.1", "Host firewall enabled",
                "A host-based firewall is installed and enabled on the device.",
                firewall.Length == 0 ? null : firewall.Any(c => c.Passed),
                Describe(firewall)),

            Control("3.5.1", "Stored data rendered unreadable",
                "Full-disk encryption is active and every disk is fully encrypted.",
                encryption.Length == 0 ? null : encryption.Any(c => c.Passed),
                Describe(encryption)),

            Control("5.2.1", "Anti-malware deployed and active",
                "An anti-malware product is installed and its real-time protection is running.",
                protection.Length == 0 ? null : protection.Any(c => c.Passed),
                Describe(protection)),

            Control("5.3.2", "Anti-malware performs periodic scans",
                $"A scan completed in the last {Posture.MaxScanAgeDays} days and no threats are outstanding.",
                scans.Length == 0 ? null : scans.Any(c => c.Passed) && threats.All(c => c.Passed),
                Describe([.. scans, .. threats])),

            Control("6.3.1", "Vulnerabilities identified and managed",
                "No critical or important CVEs are present in installed software.",
                facts.CriticalCves is null ? null : facts.CriticalCves == 0 && facts.ImportantCves == 0,
                $"{facts.CriticalCves} critical and {facts.ImportantCves} important CVEs found"),

            Control("6.3.3", "Security patches installed",
                "No updates are outstanding for the products the SDK can patch.",
                facts.UpdatesAvailable is null ? null : facts.UpdatesAvailable == 0,
                $"{facts.UpdatesAvailable} applications have an update available"),

            Control("11.3.1", "Vulnerability scanning performed",
                "A vulnerability scan of installed software has completed.",
                facts.ApplicationsScanned is null ? null : facts.ApplicationsScanned > 0,
                $"{facts.ApplicationsScanned} applications checked against the vulnerability database"),
        ];
    }

    private static ComplianceControl Control(string id, string title, string description, bool? passed, string evidence) =>
        passed is null
            ? new(id, title, description, ControlStatus.NoData, "Not enough data yet to decide.")
            : new(id, title, description, passed.Value ? ControlStatus.Pass : ControlStatus.Fail, evidence);

    private static string Describe(PostureCheck[] checks) =>
        string.Join("  ·  ", checks.Select(c => $"{c.Product}: {c.Detail}"));
}
