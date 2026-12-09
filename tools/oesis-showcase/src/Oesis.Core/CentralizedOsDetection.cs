using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

namespace Oesis.Core;

/// <summary>
/// What the catalogue says about Windows updates for one Windows release (kb_info.json):
/// which update replaces which, which updates each build already contains, and which CVEs
/// each update fixes.
/// </summary>
public sealed record KbInfo(
    IReadOnlyDictionary<string, HashSet<string>> Supersedes,      // KB -> the older KBs it replaces
    IReadOnlyDictionary<string, List<string>> KbsByBuild,         // build "26100.9911" -> the KBs that produce it
    IReadOnlyDictionary<string, List<string>> CvesByKb,           // KB -> CVEs it fixes
    IReadOnlySet<string> Cumulative);                             // KBs that are cumulative updates

/// <summary>
/// What one pass over vuln_system_associations.json found for this endpoint.
/// Windows: which CVEs each KB fixes. macOS and Linux: the CVEs that apply, already matched.
/// </summary>
public sealed record OsAssociations(
    long FileBytes,
    int Records,
    Dictionary<string, HashSet<string>> CvesByKb,
    Dictionary<string, SortedSet<string>> MatchedCves);   // CVE -> why: version ranges (macOS) or packages (Linux)

/// <summary>A missing OS patch and the CVEs installing it would remove.</summary>
public sealed record OsMissingPatch(string Kb, string Title, string Severity, IReadOnlyList<string> Cves);

/// <summary>The server's answer for the operating system of one endpoint.</summary>
public sealed record OsDetectionResult(
    string Platform,
    IReadOnlyList<string> Cves,
    IReadOnlyList<OsMissingPatch> MissingPatches,
    IReadOnlyList<string> Working);    // how the answer was reached, line by line

/// <summary>
/// Centralized detection for the operating system: the server works out which OS CVEs an
/// endpoint has from what the endpoint reported (OsPatches.ReadOsDetails) and the catalogue.
/// No SDK runs here.
///
/// Each platform works differently:
///
///   Windows   Updates replace one another, so the server follows the chain. CVEs fixed by the
///             missing updates, minus CVEs fixed by updates those replace, minus CVEs fixed by
///             what is installed. Files: kb_info.json and vuln_system_associations.json.
///   macOS     A CVE applies when the OS version is inside one of its affected ranges.
///   Linux     A CVE applies when an installed package's version is inside an affected range
///             for this distribution.
///
/// vuln_system_associations.json is about 1 GB, so it is read once as a stream and only what
/// this endpoint needs is kept.
///
/// A C# version of tools/python-vapm-scanner/centralized-assessment/map_ca_osdetails.py, which
/// follows the Ruby samples in the catalogue (get_system_vuln.rb, get_windows_vuln.rb).
/// </summary>
public static partial class CentralizedOsDetection
{
    private const int Windows = 1, Linux = 2, MacOs = 4;

    // ---- Server step 1 (Windows): the update history -----------------------------------

    /// <summary>Reads kb_info.json for the Windows release with this os_id. Null when it is not covered.</summary>
    public static KbInfo? LoadKbInfo(SdkLocation sdk, int osId)
    {
        if (sdk.CatalogDirectory is not string folder) return null;
        string path = Path.Combine(folder, "kb_info.json");
        if (!File.Exists(path)) return null;

        // { "oesis": [ {header}, { "id_os_map": { "81": "win11" } },
        //   { "win11": { "kb_tree":  { "5132061": { "supersede_kbs": [5130000], "cumulative": true } },
        //                "kb_base":  { "26100.9974": { "kb_articles": [ { "kb_id": 5132061 } ] } },
        //                "kb_cves":  { "5132061": { "cves": [202612345] } } } } ] }
        using JsonDocument document = JsonDocument.Parse(File.ReadAllBytes(path));
        string? release = null;
        var sections = new Dictionary<string, JsonElement>();
        foreach (JsonElement element in document.RootElement.GetProperty("oesis").EnumerateArray())
        {
            foreach (JsonProperty part in element.EnumerateObject())
            {
                if (part.Name == "id_os_map")
                    release = part.Value.TryGetProperty(osId.ToString(), out JsonElement name) ? name.ToString() : null;
                else if (part.Name != "header" && part.Value.ValueKind == JsonValueKind.Object)
                    sections[part.Name] = part.Value;
            }
        }
        if (release is null || !sections.TryGetValue(release, out JsonElement section)) return null;

        var supersedes = new Dictionary<string, HashSet<string>>();
        var cumulative = new HashSet<string>();
        foreach (JsonProperty kb in Children(section, "kb_tree"))
        {
            supersedes[kb.Name] = [.. Items(kb.Value, "supersede_kbs").Select(k => k.ToString())];
            if (kb.Value.TryGetProperty("cumulative", out JsonElement flag) && flag.ValueKind == JsonValueKind.True) cumulative.Add(kb.Name);
        }

        var byBuild = new Dictionary<string, List<string>>();
        foreach (JsonProperty build in Children(section, "kb_base"))
        {
            byBuild[build.Name] = Items(build.Value, "kb_articles")
                .Select(article => article.TryGetProperty("kb_id", out JsonElement id) ? id.ToString() : "")
                .Where(id => id is not ("" or "0"))
                .ToList();
        }

        // kb_cves writes a CVE as one number: 202438203 is CVE-2024-38203.
        var cves = new Dictionary<string, List<string>>();
        foreach (JsonProperty kb in Children(section, "kb_cves"))
        {
            cves[kb.Name] = Items(kb.Value, "cves")
                .Select(number => number.ToString())
                .Where(number => number.Length >= 5)
                .Select(number => $"CVE-{number[..4]}-{number[4..]}")
                .ToList();
        }
        return new KbInfo(supersedes, byBuild, cves, cumulative);
    }

    // ---- Server step 2: the system vulnerability associations --------------------------

    /// <summary>
    /// One pass over vuln_system_associations.json (about 1 GB), keeping what this endpoint needs.
    /// The file is read as a stream, a few megabytes at a time.
    /// </summary>
    public static OsAssociations? LoadAssociations(SdkLocation sdk, OsDetails endpoint)
    {
        if (sdk.CatalogDirectory is not string folder) return null;
        string path = Path.Combine(folder, "vuln_system_associations.json");
        if (!File.Exists(path)) return null;

        var cvesByKb = new Dictionary<string, HashSet<string>>();
        var matched = new Dictionary<string, SortedSet<string>>();
        int records = 0;

        string section = endpoint.OsType switch { Windows => "windows", MacOs => "mac", _ => "linux" } + "_vuln_system_associations";
        string? distribution = endpoint.OsType == Linux ? NormalizeDistribution(endpoint.Name, endpoint.Version) : null;
        Dictionary<string, string> packages = endpoint.OsType == Linux ? InstalledPackages(endpoint) : [];

        ReadSection(path, section, record =>
        {
            records++;
            string cve = Text(record, "cve");
            if (cve == "") return;

            switch (endpoint.OsType)
            {
                // { "cve": "...", "kb_articles": [ { "article_name": "4015217", "os_id": [59, 60] } ] }
                case Windows:
                    foreach (JsonElement article in Items(record, "kb_articles"))
                    {
                        if (!Items(article, "os_id").Any(id => id.TryGetInt32(out int number) && number == endpoint.OsId)) continue;
                        string kb = Text(article, "article_name").Trim();
                        if (kb == "") continue;
                        if (!cvesByKb.TryGetValue(kb, out HashSet<string>? set)) cvesByKb[kb] = set = [];
                        set.Add(cve);
                    }
                    break;

                // { "cve": "...", "affected_os": [ { "os_id": 100, "ranges": [ { "start": "14.0", "limit_except": "14.5" } ] } ] }
                case MacOs:
                    foreach (JsonElement os in Items(record, "affected_os"))
                    {
                        if (!os.TryGetProperty("os_id", out JsonElement id) || !id.TryGetInt32(out int number) || number != endpoint.OsId) continue;
                        foreach (JsonElement range in Items(os, "ranges"))
                        {
                            string start = Text(range, "start"), limit = Text(range, "limit_except");
                            if (!MacVersionInRange(endpoint.Version, start, limit)) continue;
                            if (!matched.TryGetValue(cve, out SortedSet<string>? why)) matched[cve] = why = [];
                            why.Add($"{start}..{limit}");
                        }
                    }
                    break;

                // { "cve": "...", "affected_os": [ { "os_name": "Ubuntu 24.04", "affected_packages": [
                //     { "package_name": "openssl", "ranges": [ { "start": "3.0", "limit_except": "3.0.13-0ubuntu3.4" } ] } ] } ] }
                default:
                    foreach (JsonElement os in Items(record, "affected_os"))
                    {
                        if (distribution is null || Text(os, "os_name") != distribution) continue;
                        foreach (JsonElement package in Items(os, "affected_packages"))
                        {
                            string name = Text(package, "package_name");
                            if (!packages.TryGetValue(name, out string? installed)) continue;
                            if (!Items(package, "ranges").Any(range => LinuxVersionInRange(installed, range))) continue;
                            if (!matched.TryGetValue(cve, out SortedSet<string>? why)) matched[cve] = why = [];
                            why.Add($"{name} {installed}");
                        }
                    }
                    break;
            }
        });

        return new OsAssociations(new FileInfo(path).Length, records, cvesByKb, matched);
    }

    // ---- Server step 3: the answer -----------------------------------------------------

    public static OsDetectionResult Detect(OsDetails endpoint, KbInfo? kbInfo, OsAssociations associations) => endpoint.OsType switch
    {
        Windows => DetectWindows(endpoint, kbInfo, associations),
        MacOs => new OsDetectionResult("macOS", [.. associations.MatchedCves.Keys.Order()], [],
            [$"OS id {endpoint.OsId}, version {endpoint.Version}", $"{associations.MatchedCves.Count} CVEs have a version range that contains it"]),
        _ => new OsDetectionResult("Linux", [.. associations.MatchedCves.Keys.Order()], [],
            [$"Distribution: {NormalizeDistribution(endpoint.Name, endpoint.Version) ?? "not recognised"}",
             $"{InstalledPackages(endpoint).Count} installed packages reported",
             $"{associations.MatchedCves.Count} CVEs apply to an installed package version"]),
    };

    /// <summary>
    /// Windows. The endpoint reports the updates it is missing and has installed, but Windows
    /// offers only the newest cumulative update, and an update replaces older ones. So:
    ///
    ///   installed = reported installed + updates of earlier builds + updates this build contains,
    ///               each with everything it replaces
    ///   missing   = reported missing + updates of later builds + newer cumulative updates
    ///               that replace a missing one
    ///   CVEs      = CVEs fixed by the missing updates
    ///               - CVEs fixed by the older updates those replace
    ///               - CVEs fixed by what is installed
    ///
    /// This mirrors what the SDK does on the endpoint (calcAffectedCvesList).
    /// </summary>
    private static OsDetectionResult DetectWindows(OsDetails endpoint, KbInfo? kbInfo, OsAssociations associations)
    {
        var working = new List<string>();
        KbInfo info = kbInfo ?? new KbInfo(new Dictionary<string, HashSet<string>>(), new Dictionary<string, List<string>>(),
                                           new Dictionary<string, List<string>>(), new HashSet<string>());
        string build = endpoint.Build != "" ? endpoint.Build : endpoint.Version;
        if (kbInfo is null) working.Add($"No update history for OS id {endpoint.OsId} in kb_info.json, so installed updates cannot be worked out from the build.");

        HashSet<string> CvesOf(string kb)
        {
            var cves = new HashSet<string>(associations.CvesByKb.GetValueOrDefault(kb) ?? []);
            if (info.CvesByKb.TryGetValue(kb, out List<string>? more)) cves.UnionWith(more);
            return cves;
        }

        // Installed: what the endpoint reported, what earlier builds contain, what this build contains.
        HashSet<string> installed = [.. endpoint.Agents.SelectMany(agent => agent.InstalledPatches).SelectMany(KbsOf)];
        int reportedInstalled = installed.Count;
        string major = build.Split('.')[0];
        bool SameLine(string other) => other.Split('.')[0] == major;

        installed.UnionWith(info.KbsByBuild.Where(b => SameLine(b.Key) && CompareBuilds(b.Key, build) < 0).SelectMany(b => b.Value));
        installed.UnionWith(BaseKbs(info, build));
        HashSet<string> installedWithHistory = [.. installed.SelectMany(kb => Closure(kb, info.Supersedes))];
        working.Add($"Installed updates: {reportedInstalled} reported, {installedWithHistory.Count} once earlier builds and replaced updates are counted");

        // Missing: what the endpoint reported, what later builds contain, and newer cumulative updates.
        HashSet<string> reportedMissing = [.. endpoint.Agents.SelectMany(agent => agent.MissingPatches).SelectMany(KbsOf)];
        HashSet<string> laterBuilds = [.. info.KbsByBuild.Where(b => SameLine(b.Key) && CompareBuilds(b.Key, build) > 0).SelectMany(b => b.Value)];
        HashSet<string> known = [.. reportedMissing, .. laterBuilds];

        // Which newer cumulative updates replace a missing one (one step up the chain).
        HashSet<string> newerCumulative = [];
        foreach (var (kb, older) in info.Supersedes)
        {
            if (info.Cumulative.Count > 0 && !info.Cumulative.Contains(kb)) continue;
            if (older.Overlaps(known)) newerCumulative.Add(kb);
        }
        newerCumulative.ExceptWith(known);

        HashSet<string> missing = [.. known, .. newerCumulative];
        working.Add($"Missing updates: {reportedMissing.Count} reported, {laterBuilds.Count} from builds newer than {build}, " +
                    $"{newerCumulative.Count} newer cumulative, {missing.Count} in all");

        // The CVE arithmetic.
        HashSet<string> fromMissing = [.. missing.SelectMany(CvesOf)];
        HashSet<string> replaced = [.. known.SelectMany(kb => Closure(kb, info.Supersedes))];
        replaced.ExceptWith(missing);
        HashSet<string> fromReplaced = [.. replaced.SelectMany(CvesOf)];
        HashSet<string> fromInstalled = [.. installedWithHistory.SelectMany(CvesOf)];

        HashSet<string> net = [.. fromMissing];
        net.ExceptWith(fromReplaced);
        net.ExceptWith(fromInstalled);
        working.Add($"{fromMissing.Count:N0} CVEs fixed by the missing updates, less {fromReplaced.Count:N0} fixed by updates they replace " +
                    $"and {fromInstalled.Count:N0} fixed by what is installed: {net.Count:N0} remain");

        // Which missing update removes which of the remaining CVEs.
        var titles = new Dictionary<string, (string Title, string Severity)>();
        foreach (JsonNode? patch in endpoint.Agents.SelectMany(agent => agent.MissingPatches))
            foreach (string kb in KbsOf(patch))
                titles.TryAdd(kb, (patch?["title"]?.ToString() ?? "", patch?["severity"]?.ToString() ?? ""));

        var patches = new List<OsMissingPatch>();
        foreach (string kb in missing.Order())
        {
            string[] fixes = [.. CvesOf(kb).Where(net.Contains).Order()];
            if (fixes.Length == 0) continue;
            var (title, severity) = titles.GetValueOrDefault(kb, ($"Cumulative update KB{kb} (found from the build history)", ""));
            patches.Add(new OsMissingPatch(kb, title, severity, fixes));
        }
        return new OsDetectionResult("Windows", [.. net.Order()], patches, working);
    }

    /// <summary>The KB numbers a patch entry names, in its id fields or its title.</summary>
    private static IEnumerable<string> KbsOf(JsonNode? patch)
    {
        if (patch is null) return [];
        var kbs = new HashSet<string>();
        foreach (string field in new[] { "kb_id", "security_update_id", "id" })
        {
            string value = patch[field]?.ToString().ToUpperInvariant().Replace("KB", "").Trim() ?? "";
            if (value != "" && value.All(char.IsDigit)) kbs.Add(value);
        }
        foreach (Match match in OsPatches.KbNumber().Matches(patch["title"]?.ToString() ?? "")) kbs.Add(match.Groups[1].Value);
        return kbs;
    }

    /// <summary>
    /// The updates a build already contains. When the build is not listed, they are taken from
    /// the newer builds: what all of them replace, or failing that what the nearest one replaces.
    /// </summary>
    private static HashSet<string> BaseKbs(KbInfo info, string build)
    {
        if (build == "") return [];
        if (info.KbsByBuild.TryGetValue(build, out List<string>? direct) && direct.Count > 0) return [.. direct];

        string[] newer = [.. info.KbsByBuild.Keys.Where(b => CompareBuilds(b, build) > 0).Order(Comparer<string>.Create(CompareBuilds))];

        HashSet<string>? common = null;
        foreach (string other in newer)
        {
            List<string> kbs = info.KbsByBuild[other];
            if (kbs.Count == 0) continue;
            HashSet<string> history = [.. kbs.SelectMany(kb => Closure(kb, info.Supersedes))];
            if (common is null) common = history; else common.IntersectWith(history);
        }
        if (common is { Count: > 0 }) return common;

        foreach (string other in newer)
        {
            List<string> kbs = info.KbsByBuild[other];
            if (kbs.Count == 0) continue;
            HashSet<string> history = [.. kbs.SelectMany(kb => Closure(kb, info.Supersedes))];
            history.ExceptWith(kbs);
            if (history.Count > 0) return history;
        }
        return [];
    }

    /// <summary>An update and everything it replaces, directly or through other updates.</summary>
    private static HashSet<string> Closure(string start, IReadOnlyDictionary<string, HashSet<string>> supersedes)
    {
        var seen = new HashSet<string>();
        var queue = new Queue<string>([start]);
        while (queue.TryDequeue(out string? kb))
        {
            if (!seen.Add(kb)) continue;
            if (supersedes.TryGetValue(kb, out HashSet<string>? older))
                foreach (string next in older) if (!seen.Contains(next)) queue.Enqueue(next);
        }
        return seen;
    }

    /// <summary>Compares builds such as "26100.9911" number by number. Unreadable builds compare equal.</summary>
    private static int CompareBuilds(string a, string b)
    {
        if (a == b) return 0;
        string[] left = a.Split('.'), right = b.Split('.');
        if (!left.All(part => long.TryParse(part, out _)) || !right.All(part => long.TryParse(part, out _))) return 0;
        for (int i = 0; i < Math.Max(left.Length, right.Length); i++)
        {
            long x = i < left.Length ? long.Parse(left[i]) : 0, y = i < right.Length ? long.Parse(right[i]) : 0;
            if (x != y) return x < y ? -1 : 1;
        }
        return 0;
    }

    // ---- macOS: version ranges ----------------------------------------------------------

    /// <summary>From start (included) up to, but not including, the version that fixes it.</summary>
    private static bool MacVersionInRange(string version, string start, string limitExcept)
    {
        long[]? v = Numbers(version), from = Numbers(start), to = Numbers(limitExcept);
        return v is not null && from is not null && to is not null && CompareNumbers(v, from) >= 0 && CompareNumbers(v, to) < 0;
    }

    private static long[]? Numbers(string text)
    {
        long[] parts = Digits().Matches(text).Select(m => long.TryParse(m.Value, out long n) ? n : long.MaxValue).ToArray();
        return parts.Length == 0 ? null : parts;
    }

    private static int CompareNumbers(long[] a, long[] b)
    {
        for (int i = 0; i < Math.Max(a.Length, b.Length); i++)
        {
            long x = i < a.Length ? a[i] : 0, y = i < b.Length ? b[i] : 0;
            if (x != y) return x < y ? -1 : 1;
        }
        return 0;
    }

    // ---- Linux: distribution names, packages and package versions ------------------------

    // How the catalogue names each distribution, and whether it keeps only the major version.
    private static readonly (string StartsWith, string Name, bool MajorOnly)[] Distributions =
    [
        ("Red Hat", "RedHat", true), ("AlmaLinux", "Alma", true), ("Linux Mint", "Mint", false), ("Ubuntu", "Ubuntu", false),
        ("CentOS", "CentOS", false), ("Debian", "Debian", false), ("Amazon Linux", "Amazon", false), ("Rocky Linux", "Rocky", true),
        ("Oracle Linux", "Oracle", true), ("SLED", "SLED", false), ("SUSE Linux Enterprise Desktop", "SLED", false),
        ("SLES", "SLES", false), ("SUSE Linux Enterprise Server", "SLES", false), ("SLETC", "SLETC", false),
        ("SUSE Linux Enterprise Thin Client", "SLETC", false),
    ];

    /// <summary>"Ubuntu 24.04.1 LTS" becomes "Ubuntu 24.04", the name the catalogue uses. Null when not recognised.</summary>
    public static string? NormalizeDistribution(string name, string version)
    {
        foreach (var (startsWith, shortName, majorOnly) in Distributions)
        {
            if (!name.StartsWith(startsWith, StringComparison.Ordinal)) continue;
            string number = LeadingVersion(version != "" ? version : name[startsWith.Length..], majorOnly);
            return number == "" ? null : $"{shortName} {number}";
        }
        return null;
    }

    // The first "24" or "24.04" in the text.
    private static string LeadingVersion(string text, bool majorOnly)
    {
        Match match = (majorOnly ? MajorVersion() : MajorMinorVersion()).Match(text);
        return match.Success ? match.Value : "";
    }

    /// <summary>Package name to installed version. On Linux each "installed patch" the SDK reports is a package.</summary>
    private static Dictionary<string, string> InstalledPackages(OsDetails endpoint)
    {
        var packages = new Dictionary<string, string>();
        foreach (JsonNode? patch in endpoint.Agents.SelectMany(agent => agent.InstalledPatches))
        {
            string name = (patch?["package_name"] ?? patch?["name"] ?? patch?["title"])?.ToString() ?? "";
            string version = (patch?["package_version"] ?? patch?["version"])?.ToString() ?? "";
            if (name != "" && version != "") packages[name] = version;
        }
        return packages;
    }

    // A range has a start ("start" included, or "start_except" excluded) and an end
    // ("limit" included, or "limit_except" excluded, which is the version with the fix).
    private static bool LinuxVersionInRange(string version, JsonElement range)
    {
        bool hasStart = range.TryGetProperty("start", out JsonElement start), hasStartExcept = range.TryGetProperty("start_except", out JsonElement startExcept);
        bool hasLimit = range.TryGetProperty("limit", out JsonElement limit), hasLimitExcept = range.TryGetProperty("limit_except", out JsonElement limitExcept);
        if (!(hasStart || hasStartExcept) || !(hasLimit || hasLimitExcept)) return false;

        if (hasStart ? ComparePackageVersions(version, start.ToString()) < 0
                     : ComparePackageVersions(version, startExcept.ToString()) <= 0) return false;

        if (hasLimitExcept)
            return limitExcept.ToString() == "N/A" || ComparePackageVersions(version, limitExcept.ToString()) < 0;
        return limit.ToString() == "N/A" || ComparePackageVersions(version, limit.ToString()) <= 0;
    }

    /// <summary>
    /// Compares package versions the way dpkg does: epoch, then upstream version, then revision,
    /// as in "1:2.3.4-5ubuntu1". Returns -1, 0 or 1.
    /// </summary>
    public static int ComparePackageVersions(string a, string b)
    {
        if (a == b) return 0;
        int byEpoch = Epoch(a).CompareTo(Epoch(b));
        if (byEpoch != 0) return Math.Sign(byEpoch);
        int byUpstream = CompareVersionParts(Upstream(a), Upstream(b));
        return byUpstream != 0 ? byUpstream : CompareVersionParts(Revision(a), Revision(b));
    }

    private static int Epoch(string version) =>
        version.Contains(':') && int.TryParse(version[..version.IndexOf(':')], out int epoch) ? epoch : 0;

    private static string Upstream(string version)
    {
        int from = version.IndexOf(':') + 1, to = version.LastIndexOf('-');
        return to >= from ? version[from..to] : version[from..];
    }

    private static string Revision(string version) =>
        version.LastIndexOf('-') is var dash and >= 0 ? version[(dash + 1)..] : "";

    // Alternating runs of non-digits and digits. In the non-digit runs "~" sorts before
    // everything, even the end of the text, and letters sort before other characters.
    private static int CompareVersionParts(string a, string b)
    {
        int i = 0, j = 0;
        while (i < a.Length || j < b.Length)
        {
            int startA = i, startB = j;
            while (i < a.Length && !char.IsDigit(a[i])) i++;
            while (j < b.Length && !char.IsDigit(b[j])) j++;
            string textA = a[startA..i], textB = b[startB..j];

            for (int k = 0; k < Math.Max(textA.Length, textB.Length); k++)
            {
                int x = Order(k < textA.Length ? textA[k] : null), y = Order(k < textB.Length ? textB[k] : null);
                if (x != y) return x < y ? -1 : 1;
            }

            startA = i; startB = j;
            while (i < a.Length && char.IsDigit(a[i])) i++;
            while (j < b.Length && char.IsDigit(b[j])) j++;
            System.Numerics.BigInteger numberA = startA == i ? 0 : System.Numerics.BigInteger.Parse(a[startA..i]);
            System.Numerics.BigInteger numberB = startB == j ? 0 : System.Numerics.BigInteger.Parse(b[startB..j]);
            if (numberA != numberB) return numberA < numberB ? -1 : 1;
        }
        return 0;

        static int Order(char? c) => c switch
        {
            '~' => -1,
            null => 0,
            _ when char.IsLetter(c.Value) => c.Value,
            _ => c.Value + 256,
        };
    }

    [GeneratedRegex(@"\d+")]
    private static partial Regex Digits();
    [GeneratedRegex(@"\d+")]
    private static partial Regex MajorVersion();
    [GeneratedRegex(@"\d+(\.\d+)?")]
    private static partial Regex MajorMinorVersion();

    // ---- Reading the catalogue ----------------------------------------------------------

    /// <summary>
    /// Calls each(record) for every record of one section of a large catalogue file:
    /// { "oesis": [ {header}, { "&lt;section&gt;": { "&lt;id&gt;": { record }, ... } }, ... ] }.
    ///
    /// The file is read a few megabytes at a time, so a 1 GB file needs only a small buffer.
    /// Utf8JsonReader can stop in the middle of the data and carry on with the next piece:
    /// when it runs out, the unread tail is moved to the front of the buffer and more is read.
    /// </summary>
    /// <summary>
    /// Counts the system-level CVE mappings in the catalogue: the associations of a CVE with an
    /// operating system, and the links from an operating-system patch to the CVEs it resolves.
    /// Both files are read as a stream, a few megabytes at a time; the first count takes some
    /// seconds, so call it off the UI thread. Later calls return the saved count.
    /// </summary>
    public static SystemCveMappings? CountSystemMappings(SdkLocation sdk)
    {
        if (sdk.CatalogDirectory is not string folder) return null;
        string associations = Path.Combine(folder, "vuln_system_associations.json");
        string patchFile = Path.Combine(folder, "patch_system_aggregation_v2.json");
        if (!File.Exists(associations) && !File.Exists(patchFile)) return null;

        static string Stamp(string path) => File.Exists(path) ? $"{new FileInfo(path).Length}@{File.GetLastWriteTimeUtc(path).Ticks}" : "missing";
        string key = $"{Stamp(associations)}|{Stamp(patchFile)}";
        if (SystemCveMappings.Load(key) is { } saved) return saved;

        // { "windows_vuln_system_associations": { "<id>": { "cve": "...", "kb_articles": [ ... ] } },
        //   "linux_vuln_system_associations": { ... }, "mac_vuln_system_associations": { ... } }
        int windows = 0, linux = 0, mac = 0, kbLinks = 0;
        var cves = new HashSet<string>();
        if (File.Exists(associations))
        {
            ReadSections(associations, name => name.EndsWith("_vuln_system_associations", StringComparison.Ordinal), (section, record) =>
            {
                if (section.StartsWith("windows", StringComparison.Ordinal)) { windows++; kbLinks += Items(record, "kb_articles").Count(); }
                else if (section.StartsWith("mac", StringComparison.Ordinal)) mac++;
                else linux++;
                if (Text(record, "cve") is { Length: > 0 } cve) cves.Add(cve);
            }, stopAfterFirst: false);
        }

        // { "patch_system_aggregation_v2": { "<patch uuid>": { "kb_id": "972455", "vulnerabilities": [ "CVE-2016-0184" ] } } }
        int links = 0, withCves = 0, patches = 0;
        var patched = new HashSet<string>();
        if (File.Exists(patchFile))
        {
            ReadSections(patchFile, name => name == "patch_system_aggregation_v2", (_, record) =>
            {
                patches++;
                int listed = 0;
                foreach (JsonElement cve in Items(record, "vulnerabilities"))
                {
                    listed++;
                    patched.Add(cve.ToString());
                }
                links += listed;
                if (listed > 0) withCves++;
            }, stopAfterFirst: false);
        }

        var counted = new SystemCveMappings(windows, linux, mac, cves.Count, kbLinks, links, patched.Count, withCves, patches, key);
        counted.Save();
        return counted;
    }

    private static void ReadSection(string path, string section, Action<JsonElement> each) =>
        ReadSections(path, name => name == section, (_, record) => each(record), stopAfterFirst: true);

    /// <summary>
    /// Reads the records of the wanted sections of a large catalogue file without loading it:
    /// { "oesis": [ { "header": {...} }, { "<section>": { "<id>": {record}, ... }, "<section>": { ... } } ] }
    /// </summary>
    private static void ReadSections(string path, Func<string, bool> wanted, Action<string, JsonElement> each, bool stopAfterFirst)
    {
        using FileStream file = File.OpenRead(path);
        byte[] buffer = new byte[4 * 1024 * 1024];
        int filled = 0;
        var state = new JsonReaderState();
        string? current = null; // the section being read
        bool finished = false;

        while (!finished)
        {
            int read = file.Read(buffer, filled, buffer.Length - filled);
            bool lastPiece = read == 0;
            filled += read;

            var reader = new Utf8JsonReader(buffer.AsSpan(0, filled), lastPiece, state);
            while (true)
            {
                Utf8JsonReader before = reader; // to go back to if the next item is cut off by the end of the buffer
                if (!reader.Read()) break;

                if (current is not null)
                {
                    if (reader.TokenType != JsonTokenType.PropertyName) // the section's closing }
                    {
                        current = null;
                        if (stopAfterFirst) { finished = true; break; }
                        continue;
                    }
                    if (!JsonDocument.TryParseValue(ref reader, out JsonDocument? record)) { reader = before; break; }
                    using (record) each(current, record.RootElement);
                }
                else if (reader.TokenType == JsonTokenType.PropertyName && reader.CurrentDepth == 3 && reader.GetString() is { } name && wanted(name))
                {
                    if (!reader.Read()) { reader = before; break; } // the opening { of the section
                    current = name;
                }
                // Anything else belongs to another section: read past it.
            }
            if (lastPiece) break;

            // Keep what was not consumed and make room for more.
            int consumed = (int)reader.BytesConsumed;
            state = reader.CurrentState;
            filled -= consumed;
            Buffer.BlockCopy(buffer, consumed, buffer, 0, filled);
            if (filled == buffer.Length) Array.Resize(ref buffer, buffer.Length * 2); // one item larger than the buffer
        }
    }

    private static IEnumerable<JsonProperty> Children(JsonElement parent, string name) =>
        parent.TryGetProperty(name, out JsonElement value) && value.ValueKind == JsonValueKind.Object ? value.EnumerateObject() : [];

    private static IEnumerable<JsonElement> Items(JsonElement parent, string name) =>
        parent.ValueKind == JsonValueKind.Object && parent.TryGetProperty(name, out JsonElement list) && list.ValueKind == JsonValueKind.Array
            ? list.EnumerateArray() : [];

    private static string Text(JsonElement parent, string name) =>
        parent.TryGetProperty(name, out JsonElement value) ? value.ToString() : "";
}
