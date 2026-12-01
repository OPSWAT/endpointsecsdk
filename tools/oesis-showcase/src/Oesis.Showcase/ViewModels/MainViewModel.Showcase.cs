using System.Collections.ObjectModel;
using System.Diagnostics;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Windows.Input;
using Avalonia.Threading;
using Oesis.Core;

namespace Oesis.Showcase.ViewModels;

/// <summary>One stop of the guided tour: a page, what to say about it, and what to select there.</summary>
public sealed record TourStop(string Page, string Title, string Says, Action? Arrive = null);

/// <summary>What the CVE pop-out shows: the raw JSON of one CVE and a summary of what it includes.</summary>
public sealed record CveJsonView(string Title, string Subtitle, string Json, string Summary, Uri? TriUrl)
{
    public bool HasTri => TriUrl is not null;
    /// <summary>The whole reply, when what is shown had to be cut. "Copy JSON" copies this.</summary>
    public string? FullJson { get; init; }
}

/// <summary>One endpoint on the Fleet page.</summary>
public sealed record FleetRow(FleetResult Result)
{
    public string Name => Result.Endpoint.Name;
    public string Os => Result.Endpoint.Os;
    public string Kind => Result.Endpoint.IsSample ? "Sample" : "Reported";
    public int Applications => Result.Products.Count;
    public int Vulnerable => Result.VulnerableProducts;
    public int Cves => Result.Cves;
    public int PatchesMissing => Result.PatchesMissing;
    public string Reported => Result.Endpoint.Reported.ToString("yyyy-MM-dd HH:mm");
}

/// <summary>One CVE across the fleet: how many endpoints have it, and in which products.</summary>
public sealed record FleetCveRow(string Cve, int Endpoints, string Products);

/// <summary>One answer to "who has this CVE": an endpoint, the product and the version it runs.</summary>
public sealed record FleetAffectedRow(string Endpoint, string Product, string Version, string Latest, string Cve);

// What makes the app a demo and not only a tool:
//
//   The tour            walks through the pages in order, with a line to say at each stop
//   The Fleet page      many endpoints on the emulated server: "who has CVE-X?"
//   Copy as code        any recorded SDK call as C#, Python or C++
//   The sizing sheet    the files, sizes and update schedule for the modules you pick
//   Watch               the access policy checked again every 20 seconds, so it reacts
public sealed partial class MainViewModel
{
    // ---- Closing a details panel ----------------------------------------------------------

    /// <summary>The X on a details panel: clears the selection, which hides the panel.</summary>
    public ICommand CloseDetailsCommand => new RelayCommand(() =>
    {
        SelectedProduct = null;
        SelectedCve = null;
        SelectedVapmEntry = null;
        SelectedPostureEntry = null;
        SelectedCatalogCve = null;
        SelectedRemoval = null;
    });

    // ---- One CVE's raw JSON, for the pop-out on the Applications page ---------------------

    /// <summary>
    /// The entry for one CVE, cut out of the GetProductVulnerability (50505) reply that reported
    /// it, with a list of what that entry includes.
    /// </summary>
    public async Task<CveJsonView> ReadCveJsonAsync(CveRow cve)
    {
        string application = cve.Owner?.Name ?? "";
        int signature = cve.Owner?.Product.Signature ?? 0;
        string subtitle = $"{application}  ·  GetProductVulnerability (method 50505) for signature {signature}  ·  one entry of \"cves\"";

        // The whole reply is in the recorded calls; the text on the page may have been cut.
        string marker = $"\"signature\": {signature}";
        OesisCall? call = Calls.Select(row => row.Call).FirstOrDefault(c => c.Method == 50505 && Mentions(c.RequestJson, marker));
        if (call is null)
            return new CveJsonView(cve.Id, subtitle, "The SDK call for this application is no longer in the recorded calls. Use Scan again.", "", cve.TriUrl);

        return await Task.Run(() =>
        {
            JsonNode? entry = null;
            try
            {
                entry = (JsonNode.Parse(call.ResponseJson)?["result"]?["cves"] as JsonArray)?
                    .FirstOrDefault(c => string.Equals(c?["cve"]?.ToString(), cve.Id, StringComparison.OrdinalIgnoreCase));
            }
            catch (JsonException) { }

            return entry is JsonObject found
                ? new CveJsonView(cve.Id, subtitle, found.ToJsonString(new JsonSerializerOptions { WriteIndented = true }), Summarise(found), cve.TriUrl)
                : new CveJsonView(cve.Id, subtitle, "This CVE was not found in the recorded reply.", "", cve.TriUrl);
        });

        static bool Mentions(string request, string marker)
        {
            int at = request.IndexOf(marker, StringComparison.Ordinal);
            return at >= 0 && (at + marker.Length >= request.Length || !char.IsDigit(request[at + marker.Length]));
        }
    }

    /// <summary>
    /// The whole GetProductVulnerability (50505) reply for one application, for the pop-up that
    /// opens when its CVE count is clicked, with a summary of what the reply holds.
    /// </summary>
    public async Task<CveJsonView> ReadProductJsonAsync(ProductRow product)
    {
        int signature = product.Product.Signature;
        string title = $"{product.Name}: {product.CveCount:N0} CVE{(product.CveCount == 1 ? "" : "s")}";
        string subtitle = $"Installed version {product.Version}  ·  the result of GetProductVulnerability (method 50505) for signature {signature}";

        string marker = $"\"signature\": {signature}";
        OesisCall? call = Calls.Select(row => row.Call).FirstOrDefault(c => c.Method == 50505 && Mentions(c.RequestJson, marker));
        if (call is null)
            return new CveJsonView(title, subtitle, "The SDK call for this application is no longer in the recorded calls. Use Scan again.", "", null);

        return await Task.Run(() =>
        {
            const int shown = 60_000; // a text box with megabytes of text makes the window stop responding
            string all = call.ResponseJson;
            string json = all.Length <= shown ? all
                : all[..shown] + $"\n\n… {all.Length - shown:N0} more characters not shown here. Copy JSON copies the whole reply.";

            string summary;
            try { summary = SummariseReply(JsonNode.Parse(all)?["result"] as JsonObject, all.Length); }
            catch (JsonException) { summary = "The reply could not be read as JSON."; }
            return new CveJsonView(title, subtitle, json, summary, null) { FullJson = all };
        });

        static bool Mentions(string request, string marker)
        {
            int at = request.IndexOf(marker, StringComparison.Ordinal);
            return at >= 0 && (at + marker.Length >= request.Length || !char.IsDigit(request[at + marker.Length]));
        }
    }

    /// <summary>What a whole GetProductVulnerability reply holds: the counts, then the fields of each CVE entry.</summary>
    private static string SummariseReply(JsonObject? result, int characters)
    {
        if (result is null) return "The reply has no \"result\": the call failed. See the return code in the SDK inspector.";
        JsonObject[] cves = [.. (result["cves"] as JsonArray ?? []).OfType<JsonObject>()];
        var lines = new List<string>
        {
            $"{cves.Length:N0} CVE{(cves.Length == 1 ? "" : "s")} for the installed version, in {characters / 1024.0:N0} KB of JSON",
        };

        // The fields beside the list: has_vulnerability, severity and so on.
        string[] other = [.. result.Where(p => p.Key != "cves" && p.Value is JsonValue).Select(p => $"{p.Key} {p.Value}")];
        if (other.Length > 0) lines.Add("Beside the list: " + string.Join(", ", other));

        if (cves.Length > 0)
        {
            lines.Add("By OPSWAT severity: " + string.Join(", ", cves
                .GroupBy(c => c["severity"]?.ToString() is { Length: > 0 } s ? s : "UNKNOWN")
                .OrderByDescending(g => g.Count())
                .Select(g => $"{g.Count():N0} {g.Key.ToLowerInvariant()}")));

            int Having(Func<JsonObject, bool> test) => cves.Count(c => c["details"] is JsonObject d && test(d));
            lines.Add($"With a CVSS 3 score: {Having(d => d["cvss_3_0"]?["base_score"]?.ToString() is { Length: > 0 }):N0}");
            lines.Add($"With an EPSS score: {Having(d => d["epss"] is JsonObject e && e.Any(p => p.Value?.ToString() is { Length: > 0 } v && v != "0")):N0}");
            lines.Add($"With a fix (resolution): {Having(d => d["resolution"] is JsonArray { Count: > 0 }):N0}");
            lines.Add($"With links to advisories: {Having(d => d["references"] is JsonArray { Count: > 0 }):N0}, " +
                      $"{cves.Sum(c => (c["details"]?["references"] as JsonArray)?.Count ?? 0):N0} links in all");

            long[] published = [.. cves.Select(c => long.TryParse(c["details"]?["published_epoch"]?.ToString(), out long s) ? s : 0).Where(s => s > 0)];
            if (published.Length > 0)
                lines.Add($"Published between {DateTimeOffset.FromUnixTimeSeconds(published.Min()):yyyy-MM-dd} and {DateTimeOffset.FromUnixTimeSeconds(published.Max()):yyyy-MM-dd}");

            JsonObject first = cves[0];
            lines.Add("Each entry has: " + string.Join(", ", first.Select(p => p.Key).Where(k => k != "details")
                .Concat((first["details"] as JsonObject ?? []).Select(p => "details." + p.Key))));
        }
        return string.Join("\n", lines.Select(line => "•  " + line));
    }

    /// <summary>What a CVE entry includes, one line per field, in plain words where the field is a known one.</summary>
    private static string Summarise(JsonObject entry)
    {
        var lines = new List<string>();
        void Add(string name, JsonNode? value, string prefix = "")
        {
            string label = prefix + name + (Meaning.TryGetValue(name, out string? meaning) ? $" ({meaning})" : "");
            switch (value)
            {
                case null:
                    break;
                case JsonArray list:
                    lines.Add(list.Count == 0 ? $"{label}: none listed" : $"{label}: {list.Count} {(list.Count == 1 ? "entry" : "entries")}");
                    break;
                case JsonObject group:
                    string[] filled = [.. group.Where(p => p.Value is JsonValue && p.Value.ToString() is not ("" or "0")).Select(p => $"{p.Key} {Short(p.Value!.ToString())}")];
                    lines.Add(filled.Length == 0 ? $"{label}: present, but every field is empty" : $"{label}: {string.Join(", ", filled.Take(6))}{(filled.Length > 6 ? ", …" : "")}");
                    break;
                default:
                    string text = value.ToString();
                    if (text == "") lines.Add($"{label}: empty");
                    else if (name.EndsWith("_epoch") && long.TryParse(text, out long seconds) && seconds > 0)
                        lines.Add($"{label}: {DateTimeOffset.FromUnixTimeSeconds(seconds):yyyy-MM-dd}");
                    else lines.Add($"{label}: {Short(text)}");
                    break;
            }
        }

        foreach (var (name, value) in entry.Where(p => p.Key != "details")) Add(name, value);
        if (entry["details"] is JsonObject details)
            foreach (var (name, value) in details) Add(name, value, "details.");

        int filledIn = lines.Count(line => !line.EndsWith(": empty") && !line.EndsWith("is empty") && !line.EndsWith("none listed"));
        return $"{lines.Count} fields, {filledIn} of them filled in:\n" + string.Join("\n", lines.Select(line => "•  " + line));

        static string Short(string text) => text.Length <= 90 ? text : text[..90] + "…";
    }

    // What the fields of a CVE entry mean, for the summary.
    private static readonly Dictionary<string, string> Meaning = new()
    {
        ["cve"] = "the CVE id",
        ["description"] = "what the vulnerability is",
        ["severity"] = "OPSWAT's rating",
        ["severity_index"] = "OPSWAT's score, 0 to 100",
        ["static_id"] = "the SDK's own id for the CVE",
        ["cvss_3_0"] = "CVSS version 3 score and vector",
        ["cvss_2_0"] = "CVSS version 2 score",
        ["epss"] = "probability of exploitation",
        ["cwe"] = "the kind of weakness",
        ["cpe"] = "the affected product, as CPE names",
        ["references"] = "links to advisories",
        ["resolution"] = "how to fix it",
        ["published_epoch"] = "when it was published",
        ["last_modified_epoch"] = "when it was last changed",
        ["opswat_products_info"] = "OPSWAT products that address it",
        ["cisa"] = "CISA's Known Exploited Vulnerabilities list",
    };

    // ---- The guided tour ----------------------------------------------------------------

    private TourStop[] _tour = [];
    private int _tourAt = -1;

    public bool IsTouring => _tourAt >= 0;
    public string TourPosition => IsTouring ? $"TOUR  ·  {_tourAt + 1} OF {_tour.Length}" : "";
    public string TourTitle => IsTouring ? _tour[_tourAt].Title : "";
    public string TourSays => IsTouring ? _tour[_tourAt].Says : "";
    public bool TourHasBack => _tourAt > 0;
    public string TourNextLabel => _tourAt == _tour.Length - 1 ? "Finish" : "Next";

    public ICommand StartTourCommand => new RelayCommand(() => GoToStop(0));
    public ICommand TourNextCommand => new RelayCommand(() => GoToStop(_tourAt + 1));
    public ICommand TourBackCommand => new RelayCommand(() => GoToStop(Math.Max(0, _tourAt - 1)));
    public ICommand EndTourCommand => new RelayCommand(() => GoToStop(-1));

    /// <summary>The stops, in the order a demo tells the story: what is wrong, why, the fix, then how you would build it.</summary>
    private TourStop[] BuildTour() =>
    [
        new("Overview", "One call, one score",
            "The SDK scores this device from 0 to 100 with a single call, GetSecurityScore, and says which areas cost points. Everything on this page came from the SDK on this machine."),
        new("Compliance", "From findings to a framework",
            "The same findings mapped to the controls of a compliance framework. Each control shows the evidence the SDK returned, so an auditor can see why it passed or failed."),
        new("Applications", "What is installed, and what is wrong with it",
            "Every supported application with its version, its known CVEs and the latest installer. The selected one is out of date.",
            () => SelectedProduct = VisibleProducts.FirstOrDefault(p => p.CanInstall && p.HasCves) ?? VisibleProducts.FirstOrDefault(p => p.HasCves) ?? SelectedProduct),
        new("Vulnerabilities", "Every finding has an SDK call behind it",
            "Select a CVE and the SDK inspector on the right shows the exact request and reply that reported it, and the source file that made the call. Nothing in this app is hidden from a developer.",
            () =>
            {
                SelectedCve = AllCves.FirstOrDefault() ?? SelectedCve;
                if (SelectedCve is { } finding) InspectCve(finding);
            }),
        new("Patch Catalog", "What the SDK can fix",
            "The catalogue of products the SDK can patch, with the latest version, download URL, hash, reboot need and whether a rollback is approved. This is read from the catalogue files: no endpoint is involved.",
            () => ShowCalls = false),
        new("Endpoint Detection", "Two ways to find CVEs: on the endpoint",
            "Here the endpoint carries the vulnerability databases and works out its own CVEs. The picture shows where the OPSWAT data sits and where the matching happens. Press Run to watch the steps."),
        new("Centralized Detection", "Two ways to find CVEs: on your server",
            "Here the endpoint sends a few kilobytes and your server does the matching from the catalogue. Same answer, a much lighter agent. Press Run to watch it happen."),
        new("Fleet", "Why a server: questions about every endpoint at once",
            "With the inventories on your server, 'who has this CVE?' is a lookup, and a newly published CVE is matched against every endpoint without one of them scanning. Pick a CVE from the list on the right."),
        new("Access policy", "Posture deciding access",
            "A VPN client, secure browser or gateway uses the same findings to allow or block. Tick Watch, then turn off the firewall on this device: the decision changes within seconds."),
        new("Console", "Try any method",
            "Every SDK method, grouped by module, with the applications that support it. Run one and read the JSON. In the SDK inspector, any call can be copied as C#, Python or C++."),
        new("Build", "What you would ship",
            "The SDK files by module with their sizes, which are engine and which are data, and how often each is published. Tick the modules you need and copy the sizing sheet."),
    ];

    private void GoToStop(int index)
    {
        if (_tour.Length == 0) _tour = BuildTour();
        _tourAt = index >= _tour.Length ? -1 : index;
        if (IsTouring)
        {
            TourStop stop = _tour[_tourAt];
            SelectedPage = stop.Page;
            stop.Arrive?.Invoke();
        }
        foreach (string name in new[] { nameof(IsTouring), nameof(TourPosition), nameof(TourTitle), nameof(TourSays), nameof(TourHasBack), nameof(TourNextLabel) })
            Changed(name);
    }

    // ---- The Fleet page -----------------------------------------------------------------

    public ObservableCollection<FleetRow> FleetEndpoints { get; } = [];
    public ObservableCollection<FleetCveRow> FleetCves { get; } = [];
    public ObservableCollection<FleetAffectedRow> FleetAffected { get; } = [];

    public ICommand MatchFleetCommand => new RelayCommand(() => _ = MatchFleetAsync(addSamples: false));
    public ICommand AddSampleEndpointsCommand => new RelayCommand(() => _ = MatchFleetAsync(addSamples: true));
    public ICommand RemoveSampleEndpointsCommand => new RelayCommand(() =>
    {
        Fleet.RemoveSamples(FleetFolder);
        _ = MatchFleetAsync(addSamples: false);
    });

    /// <summary>Where the emulated server keeps one inventory file per endpoint.</summary>
    public static string FleetFolder => Path.Combine(PartnerServerFolder, "inventories");

    private List<FleetAffectedRow> _fleetFindings = [];
    private bool _fleetLoaded, _fleetBusy;
    public bool FleetIdle => !_fleetBusy;

    private string _fleetSummary = "The server has not matched its inventories yet.";
    public string FleetSummary { get => _fleetSummary; private set => Set(ref _fleetSummary, value); }

    private string _fleetSearch = "";
    /// <summary>A CVE id or a product name. The list below shows the endpoints that match.</summary>
    public string FleetSearch
    {
        get => _fleetSearch;
        set { Set(ref _fleetSearch, value ?? ""); ShowFleetAffected(); }
    }

    private FleetCveRow? _selectedFleetCve;
    public FleetCveRow? SelectedFleetCve
    {
        get => _selectedFleetCve;
        set { Set(ref _selectedFleetCve, value); if (value is not null) FleetSearch = value.Cve; }
    }

    private string _fleetAnswer = "";
    public string FleetAnswer { get => _fleetAnswer; private set => Set(ref _fleetAnswer, value); }

    /// <summary>
    /// What the server does when the catalogue changes: match every stored inventory again.
    /// This device's inventory is refreshed from the last scan first; no endpoint is contacted.
    /// </summary>
    public Task MatchFleetAsync(bool addSamples) => _fleetTask = MatchFleetAfterAsync(_fleetTask, addSamples);

    private Task _fleetTask = Task.CompletedTask;

    // One match at a time: a request made while another is running waits for it, then runs.
    private async Task MatchFleetAfterAsync(Task previous, bool addSamples)
    {
        await previous;
        _fleetBusy = true;
        Changed(nameof(FleetIdle));
        FleetSummary = "Matching every inventory against the catalogue…";
        try
        {
            SdkLocation sdk = SdkLocation.Find();
            ProductRow[] scanned = [.. Products];
            string osName = DeviceName;

            var timer = Stopwatch.StartNew();
            (IReadOnlyList<FleetResult> results, int associations) = await Task.Run(() =>
            {
                // This device, as it would have reported itself.
                if (scanned.Length > 0)
                {
                    Fleet.Save(FleetFolder, new FleetEndpoint(Environment.MachineName, osName, IsSample: false, DateTime.Now,
                        new EndpointInventory(CentralizedDetection.OsType, scanned
                            .Select(p => new InventoryProduct(p.Product.Signature, p.Product.ProductId, p.Name, p.Vendor, p.Version))
                            .ToArray())));
                }
                if (addSamples)
                    foreach (FleetEndpoint sample in Fleet.SampleEndpoints()) Fleet.Save(FleetFolder, sample);

                IReadOnlyList<FleetEndpoint> endpoints = Fleet.Load(FleetFolder);

                // The catalogue is indexed per operating system; these inventories are all from one.
                VulnIndex index = CentralizedDetection.LoadVulnerabilityIndex(sdk, CentralizedDetection.OsType)
                    ?? throw new OesisException("vuln_associations.json was not found. Run the SDK downloader to get OPSWAT-SDK/extract/analog.");
                LatestVersionIndex? patches = CentralizedDetection.LoadLatestVersions(sdk);
                return (Fleet.Match(endpoints.Where(e => e.Inventory.OsType == CentralizedDetection.OsType), index, patches), index.Associations);
            });
            timer.Stop();

            FleetEndpoints.Clear();
            foreach (FleetResult result in results) FleetEndpoints.Add(new FleetRow(result));

            _fleetFindings = [.. results.SelectMany(result => result.Products.SelectMany(product => product.Cves.Select(cve =>
                new FleetAffectedRow(result.Endpoint.Name, product.Product.Name, product.Product.Version, product.LatestVersion, cve))))];

            FleetCves.Clear();
            foreach (var cve in _fleetFindings.GroupBy(f => f.Cve)
                         .Select(g => new FleetCveRow(g.Key, g.Select(f => f.Endpoint).Distinct().Count(),
                                                      string.Join(", ", g.Select(f => f.Product).Distinct().Take(3))))
                         .OrderByDescending(c => c.Endpoints).ThenByDescending(c => c.Cve).Take(400))
                FleetCves.Add(cve);

            int distinct = _fleetFindings.Select(f => f.Cve).Distinct().Count();
            FleetSummary = $"{results.Count} endpoints and {results.Sum(r => r.Products.Count):N0} applications matched against {associations:N0} catalogue " +
                           $"entries in {timer.Elapsed.TotalSeconds:F1} s: {distinct:N0} distinct CVEs. Endpoints contacted: 0.";
            _fleetLoaded = true;
            ShowFleetAffected();
            Changed(nameof(HasSampleEndpoints));
        }
        catch (Exception problem) when (problem is OesisException or IOException or JsonException or OutOfMemoryException)
        {
            FleetSummary = $"The fleet could not be matched: {problem.Message}";
        }
        finally
        {
            _ = Task.Run(ReleaseMemory);
            _fleetBusy = false;
            Changed(nameof(FleetIdle));
        }
    }

    public bool HasSampleEndpoints => FleetEndpoints.Any(e => e.Result.Endpoint.IsSample);

    private void ShowFleetAffected()
    {
        string wanted = FleetSearch.Trim();
        FleetAffected.Clear();
        if (wanted == "")
        {
            FleetAnswer = "Type a CVE id or a product name, or pick a CVE from the list.";
            return;
        }

        FleetAffectedRow[] matches = _fleetFindings
            .Where(f => f.Cve.Contains(wanted, StringComparison.OrdinalIgnoreCase) || f.Product.Contains(wanted, StringComparison.OrdinalIgnoreCase))
            .OrderBy(f => f.Endpoint).ThenBy(f => f.Product).ThenByDescending(f => f.Cve)
            .ToArray();
        foreach (FleetAffectedRow row in matches.Take(1000)) FleetAffected.Add(row);

        int endpoints = matches.Select(m => m.Endpoint).Distinct().Count();
        FleetAnswer = matches.Length == 0
            ? $"No endpoint is affected by \"{wanted}\"."
            : $"{endpoints} of {FleetEndpoints.Count} endpoints affected: {string.Join(", ", matches.Select(m => m.Endpoint).Distinct())}" +
              (matches.Length > 1000 ? $". Showing the first 1,000 of {matches.Length:N0} lines." : ".");
    }

    private string DeviceName => DeviceFacts.FirstOrDefault(f => f.Label.Contains("Operating system", StringComparison.OrdinalIgnoreCase))?.Value ?? "This device";

    // ---- Copy a recorded SDK call as code -----------------------------------------------

    /// <summary>The selected call of the SDK inspector as code a developer can paste: "C#", "Python" or "C++".</summary>
    public string SelectedCallAsCode(string language)
    {
        if (SelectedCall is not { } row) return "";
        OesisCall call = row.Call;
        string title = call.Method < 0 ? "wa_api_setup" : $"{call.Name} (method {call.Method})";

        if (call.Method < 0)
        {
            return language switch
            {
                "Python" => $"# {title}\n# With sdk_wrapper.py from tools/python-vapm-scanner in this repository:\nsdk = OESISWrapper(\"libwaapi.dll\")\nsdk.load()\nsdk.setup(\"license.cfg\", \"pass_key.txt\")\n",
                "C++" => $"// {title}\n// json_config holds your pass key and licence: see \"Getting Started\" in the SDK documentation.\nwa_wchar* json_out = nullptr;\nint rc = wa_api_setup(json_config, &json_out);\nwa_api_free(json_out);\n",
                _ => $"// {title}\n// With the OesisClient class from this repository (Oesis.Core/OesisClient.cs):\nusing var oesis = new OesisClient(SdkLocation.Find());\nOesisCall setup = oesis.Setup();\nConsole.WriteLine(setup.ReturnCode);\n",
            };
        }

        JsonObject input = (JsonNode.Parse(call.RequestJson)?["input"] as JsonObject) ?? [];
        string compact = JsonNode.Parse(call.RequestJson)!.ToJsonString();

        switch (language)
        {
            case "Python":
            {
                // sdk.invoke(50505, signature=41) builds the same JSON request.
                string arguments = string.Concat(input.Where(p => p.Key != "method").Select(p => $", {p.Key}={PythonLiteral(p.Value)}"));
                return $"# {title}\n# With sdk_wrapper.py from tools/python-vapm-scanner in this repository:\n" +
                       $"rc, result = sdk.invoke({call.Method}{arguments})\nprint(rc)\nprint(result.get(\"result\", {{}}))\n";
            }
            case "C++":
            {
                string literal = compact.Replace("\\", "\\\\").Replace("\"", "\\\"");
                return $"// {title}\nwa_wchar* json_out = nullptr;\nint rc = wa_api_invoke(L\"{literal}\", &json_out);\n" +
                       "if (rc >= 0) { /* json_out is the reply, as JSON */ }\nwa_api_free(json_out);\n";
            }
            default:
            {
                string indented = string.Join("\n", call.RequestJson.Replace("\r", "").Split('\n').Select(line => "    " + line));
                return $"// {title}\n// With the OesisClient class from this repository (Oesis.Core/OesisClient.cs), after oesis.Setup():\n" +
                       $"OesisCall call = oesis.InvokeRaw(\"\"\"\n{indented}\n    \"\"\");\nConsole.WriteLine(call.ReturnCode);\nConsole.WriteLine(call.ResponseJson);\n";
            }
        }

        static string PythonLiteral(JsonNode? value) => value switch
        {
            null => "None",
            JsonValue v when v.TryGetValue(out bool flag) => flag ? "True" : "False",
            _ => value.ToJsonString(),
        };
    }

    // ---- The deployment sizing sheet (Build page) ---------------------------------------

    private bool _sizePosture = true, _sizePatch = true, _sizeAppRemover;

    /// <summary>Vulnerability comes in three sizes, by which database is shipped.</summary>
    public IReadOnlyList<string> VulnerabilitySizes { get; } =
    [
        "No vulnerability",
        "Vulnerability, compact (v2mod-vuln-oft.dat)",
        "Vulnerability, full (v2mod.dat)",
        "Vulnerability, full with Windows OS (v2mod.dat, wuov2.dat)",
    ];

    private string _sizeVulnerability = "Vulnerability, full (v2mod.dat)";
    public string SizeVulnerability
    {
        get => _sizeVulnerability;
        set { if (value is null) return; Set(ref _sizeVulnerability, value); Changed(nameof(SizingSheet)); Changed(nameof(SizingTotal)); }
    }
    public bool SizePosture { get => _sizePosture; set { Set(ref _sizePosture, value); Changed(nameof(SizingSheet)); Changed(nameof(SizingTotal)); } }
    public bool SizePatch { get => _sizePatch; set { Set(ref _sizePatch, value); Changed(nameof(SizingSheet)); Changed(nameof(SizingTotal)); } }
    public bool SizeAppRemover { get => _sizeAppRemover; set { Set(ref _sizeAppRemover, value); Changed(nameof(SizingSheet)); Changed(nameof(SizingTotal)); } }

    private IEnumerable<SdkFile> SizedFiles() => DeploymentFiles.Select(row => row.File)
        .Where(f => f.Core || (SizePosture && f.Posture) || (SizePatch && f.Patch) || (SizeAppRemover && f.AppRemover) ||
                    VulnerabilityNeeds(f));

    private bool VulnerabilityNeeds(SdkFile file)
    {
        int size = VulnerabilitySizes.ToList().IndexOf(SizeVulnerability); // 0 none, 1 compact, 2 full, 3 full with OS
        return size switch
        {
            1 => file.Vulnerability || file.VulnerabilityCompact,
            2 => file.Vulnerability || file.VulnerabilityFull,
            3 => file.Vulnerability || file.VulnerabilityFull || file.OsData,
            _ => false,
        };
    }

    private static string Megabytes(long bytes) => $"{bytes / 1048576.0:F1} MB";

    /// <summary>One line with the total for the ticked modules.</summary>
    public string SizingTotal
    {
        get
        {
            SdkFile[] files = [.. SizedFiles()];
            return $"{files.Length} files, {Megabytes(files.Sum(f => f.Bytes))}: {Megabytes(files.Where(f => !f.IsData).Sum(f => f.Bytes))} of engine files " +
                   $"and {Megabytes(files.Where(f => f.IsData).Sum(f => f.Bytes))} of data files";
        }
    }

    /// <summary>The sizing sheet as text, to paste into an email or a design document.</summary>
    public string SizingSheet
    {
        get
        {
            SdkFile[] files = [.. SizedFiles()];
            string modules = string.Join(", ", new[] { "Core", SizePosture ? "Posture" : "", SizeVulnerability == VulnerabilitySizes[0] ? "" : SizeVulnerability,
                                                       SizePatch ? "Patch" : "", SizeAppRemover ? "AppRemover" : "" }.Where(m => m != ""));
            var text = new StringBuilder();
            text.AppendLine($"OESIS SDK deployment sizing: {modules}");
            text.AppendLine($"Platform: {System.Runtime.InteropServices.RuntimeInformation.OSDescription.Trim()}, from the SDK files on this machine");
            text.AppendLine();
            text.AppendLine($"Total on disk: {Megabytes(files.Sum(f => f.Bytes))} in {files.Length} files");
            text.AppendLine();
            text.AppendLine($"Engine files ({Megabytes(files.Where(f => !f.IsData).Sum(f => f.Bytes))}). OPSWAT releases these about every 2 weeks.");
            foreach (SdkFile file in files.Where(f => !f.IsData)) text.AppendLine($"  {file.Name,-28} {Megabytes(file.Bytes),10}   {file.Version,-30} {Stamp(file.Released),-18} {file.Purpose}");
            text.AppendLine();
            text.AppendLine($"Data files ({Megabytes(files.Where(f => f.IsData).Sum(f => f.Bytes))}). OPSWAT publishes these about every 4 hours; fetch them at least daily.");
            foreach (SdkFile file in files.Where(f => f.IsData)) text.AppendLine($"  {file.Name,-28} {Megabytes(file.Bytes),10}   released {Stamp(file.Released),-18} {file.Purpose}");
            return text.ToString();
        }
    }

    private string Stamp(DateTimeOffset? time) => time is not { } t ? "" :
        BuildUseLocalTime ? t.ToLocalTime().ToString("yyyy-MM-dd HH:mm") : t.ToUniversalTime().ToString("yyyy-MM-dd HH:mm") + " GMT";

    private string _currentBuild = "";
    /// <summary>The engine version in use and when it was released, and how fresh the data files are.</summary>
    public string CurrentBuild { get => _currentBuild; private set => Set(ref _currentBuild, value); }

    private string _runSdkTotals = "";
    /// <summary>The size of the libraries, and of what is needed just to run the SDK.</summary>
    public string RunSdkTotals { get => _runSdkTotals; private set => Set(ref _runSdkTotals, value); }

    private string _runSdkParts = "";
    public string RunSdkParts { get => _runSdkParts; private set => Set(ref _runSdkParts, value); }

    private void ShowRunSdkTotals()
    {
        SdkFile[] files = [.. DeploymentFiles.Select(row => row.File)];
        static bool IsLibrary(SdkFile f) => Path.GetExtension(f.Name).ToLowerInvariant() is ".dll" or ".so" or ".dylib";

        SdkFile[] libraries = [.. files.Where(IsLibrary)];
        SdkFile[] core = [.. files.Where(f => f.Core)];
        RunSdkTotals = $"All libraries: {libraries.Length} files, {Megabytes(libraries.Sum(f => f.Bytes))}.   " +
                       $"Needed to run the SDK at all: {core.Length} files, {Megabytes(core.Sum(f => f.Bytes))}.";
        RunSdkParts = "To run the SDK: " + string.Join("  +  ", core.Select(f => $"{f.Name} {Megabytes(f.Bytes)}")) +
                      ". Each module then adds its own library and data files, listed below.";
        // The build in use: the entry-point library speaks for the engine; the data files have release times.
        SdkFile? engine = files.FirstOrDefault(f => Path.GetFileNameWithoutExtension(f.Name).Equals("libwaapi", StringComparison.OrdinalIgnoreCase));
        SdkFile[] data = [.. files.Where(f => f.IsData && f.Released is not null)];
        string engineLine = engine is null ? "The engine library was not found."
            : $"Engine build {(engine.Version == "" ? "not readable on this platform" : engine.Version)}" +
              (engine.Released is null ? "" : $", released {Stamp(engine.Released)}") + ".";
        string dataLine = data.Length == 0 ? ""
            : $"   Data files released between {Stamp(data.Min(f => f.Released))} and {Stamp(data.Max(f => f.Released))}; " +
              $"the newest is {data.MaxBy(f => f.Released)!.Name}.";
        CurrentBuild = engineLine + dataLine;

        Changed(nameof(SizingSheet));
        Changed(nameof(SizingTotal));
    }

    // ---- Watching the access policy -----------------------------------------------------

    private DispatcherTimer? _postureTimer;
    private bool _watchPosture;

    /// <summary>When ticked, the security products are asked again every 20 seconds and the policy is evaluated again.</summary>
    public bool WatchPosture
    {
        get => _watchPosture;
        set
        {
            Set(ref _watchPosture, value);
            _postureTimer ??= new DispatcherTimer(TimeSpan.FromSeconds(20), DispatcherPriority.Background, (_, _) => _ = RecheckPostureAsync());
            _postureTimer.IsEnabled = value;
            if (value) WatchStatus = "Watching: the first check is running…";
            else if (!WatchStatus.Contains("last checked")) WatchStatus = "";
            if (value) _ = RecheckPostureAsync();
        }
    }

    private string _watchStatus = "";
    public string WatchStatus { get => _watchStatus; private set => Set(ref _watchStatus, value); }

    private bool _rechecking;
    private string _lastPostureChange = "";

    private async Task RecheckPostureAsync()
    {
        if (_rechecking || IsBusy || _oesis is not { } oesis || _facts is not { } facts)
        {
            if (_oesis is null) WatchStatus = "The SDK is not running. Use Scan again first.";
            return;
        }
        _rechecking = true;
        try
        {
            Product[] products = [.. Products.Select(p => p.Product)];
            Dictionary<string, bool> granted = AccessDecisions.ToDictionary(d => d.Name, d => d.Decision.Granted);

            IReadOnlyList<PostureCheck> posture = await Task.Run(() => oesis.CheckPosture(products));

            PostureChecks.Clear();
            foreach (PostureCheck check in posture) PostureChecks.Add(new PostureRow(check));
            Changed(nameof(PostureSummary));
            ShowCompliance(facts with { Posture = posture });

            string[] changes = [.. AccessDecisions
                .Where(d => granted.TryGetValue(d.Name, out bool was) && was != d.Decision.Granted)
                .Select(d => $"{d.Name}: {(d.Decision.Granted ? "blocked → allowed" : "allowed → blocked")}")];
            if (changes.Length > 0) _lastPostureChange = $"Changed at {DateTime.Now:T}: {string.Join(";  ", changes)}.  ";
            WatchStatus = $"{_lastPostureChange}Watching: last checked {DateTime.Now:T}.";
        }
        catch (Exception problem) when (problem is OesisException or IOException)
        {
            WatchStatus = $"The check failed: {problem.Message}";
        }
        finally
        {
            _rechecking = false;
        }
    }
}
