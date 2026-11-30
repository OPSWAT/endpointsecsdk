using System.Text.Json;
using System.Text.Json.Nodes;

namespace Oesis.Core;

/// <summary>One endpoint the server knows about: who it is and the inventory it last sent.</summary>
public sealed record FleetEndpoint(string Name, string Os, bool IsSample, DateTime Reported, EndpointInventory Inventory);

/// <summary>What the server worked out for one endpoint.</summary>
public sealed record FleetResult(FleetEndpoint Endpoint, IReadOnlyList<MappedProduct> Products)
{
    public int Cves => Products.SelectMany(p => p.Cves).Distinct().Count();
    public int VulnerableProducts => Products.Count(p => p.Cves.Count > 0);
    public int PatchesMissing => Products.Count(p => p.PatchMissing == true);
}

/// <summary>
/// The fleet view of centralized detection: a server that keeps the inventory of every
/// endpoint can answer questions about all of them at once, without contacting any.
///
///   "Which endpoints have CVE-2024-4947?"   look it up in the results
///   "A new CVE was published today"        match the stored inventories again against the
///                                          new catalogue; no endpoint has to scan
///
/// The server keeps one small JSON file per endpoint (the inventory from
/// CentralizedDetection.cs) and matches them all with the same code. In a real product the
/// inventories and the results would be in your database.
/// </summary>
public static class Fleet
{
    /// <summary>Stores an endpoint's inventory on the server, replacing what it sent before.</summary>
    public static void Save(string folder, FleetEndpoint endpoint)
    {
        Directory.CreateDirectory(folder);
        var file = new JsonObject
        {
            ["endpoint"] = endpoint.Name,
            ["os"] = endpoint.Os,
            ["sample"] = endpoint.IsSample,
            ["reported"] = endpoint.Reported.ToString("s"),
            ["inventory"] = JsonNode.Parse(endpoint.Inventory.ToJson()),
        };
        File.WriteAllText(Path.Combine(folder, SafeName(endpoint.Name) + ".json"), file.ToJsonString(new JsonSerializerOptions { WriteIndented = true }));
    }

    /// <summary>Every inventory the server has.</summary>
    public static IReadOnlyList<FleetEndpoint> Load(string folder)
    {
        if (!Directory.Exists(folder)) return [];
        var endpoints = new List<FleetEndpoint>();
        foreach (string path in Directory.GetFiles(folder, "*.json"))
        {
            try
            {
                JsonNode file = JsonNode.Parse(File.ReadAllText(path))!;
                JsonNode inventory = file["inventory"]!;
                var products = inventory["products"]!.AsArray().Select(p => new InventoryProduct(
                    p!["signature_id"]!.GetValue<int>(), p["product_id"]!.GetValue<int>(),
                    p["name"]!.ToString(), p["vendor"]?.ToString() ?? "", p["version"]?.ToString() ?? "")).ToArray();

                endpoints.Add(new FleetEndpoint(
                    file["endpoint"]!.ToString(), file["os"]?.ToString() ?? "", file["sample"]?.GetValue<bool>() ?? false,
                    DateTime.TryParse(file["reported"]?.ToString(), out DateTime when) ? when : File.GetLastWriteTime(path),
                    new EndpointInventory(inventory["os_type"]!.GetValue<int>(), products)));
            }
            catch (Exception problem) when (problem is JsonException or NullReferenceException or InvalidOperationException or FormatException)
            {
                // A file that is not an inventory is left out.
            }
        }
        return [.. endpoints.OrderBy(e => e.IsSample).ThenBy(e => e.Name, StringComparer.OrdinalIgnoreCase)];
    }

    /// <summary>Removes the sample endpoints, leaving the real ones.</summary>
    public static void RemoveSamples(string folder)
    {
        foreach (FleetEndpoint endpoint in Load(folder).Where(e => e.IsSample))
            File.Delete(Path.Combine(folder, SafeName(endpoint.Name) + ".json"));
    }

    /// <summary>Matches every endpoint's inventory against the catalogue. No endpoint is contacted.</summary>
    public static IReadOnlyList<FleetResult> Match(IEnumerable<FleetEndpoint> endpoints, VulnIndex vulnerabilities, LatestVersionIndex? patches) =>
        endpoints
            .Select(endpoint => new FleetResult(endpoint,
                endpoint.Inventory.Products.Select(product => CentralizedDetection.Map(product, vulnerabilities, patches)).ToArray()))
            .ToArray();

    /// <summary>
    /// Made-up Windows endpoints with real products at older versions, so the fleet view has
    /// something to show on one machine. The signature and product ids are the catalogue's own,
    /// so the server matches them exactly as it would a real inventory.
    /// </summary>
    public static IReadOnlyList<FleetEndpoint> SampleEndpoints()
    {
        const int windows = 1;
        static InventoryProduct App(int signature, int product, string name, string vendor, string version) => new(signature, product, name, vendor, version);

        InventoryProduct Chrome(string v) => App(41, 39, "Google Chrome", "Google LLC", v);
        InventoryProduct Firefox(string v) => App(3039, 44, "Mozilla Firefox (x64)", "Mozilla", v);
        InventoryProduct SevenZip(string v) => App(3812, 196, "7-Zip exe (x64)", "Igor Pavlov", v);
        InventoryProduct Notepad(string v) => App(3241, 298, "Notepad++ exe (x64)", "Notepad++ Team", v);
        InventoryProduct Vlc(string v) => App(3040, 184, "VLC media player (x64)", "VideoLAN", v);
        InventoryProduct Zoom(string v) => App(1872, 1844, "Zoom exe", "Zoom Video Communications", v);
        InventoryProduct Putty(string v) => App(815, 2982, "PuTTY (x64)", "Simon Tatham", v);
        InventoryProduct WinScp(string v) => App(782, 774, "WinSCP", "Martin Prikryl", v);
        InventoryProduct WinRar(string v) => App(108, 105, "WinRAR (x64)", "win.rar GmbH", v);
        InventoryProduct Reader(string v) => App(2819, 2966, "Adobe Acrobat Reader DC Continuous", "Adobe", v);
        InventoryProduct TeamViewer(string v) => App(3346, 173, "TeamViewer 15", "TeamViewer", v);
        InventoryProduct Wireshark(string v) => App(211, 207, "Wireshark (x64)", "The Wireshark developer community", v);
        InventoryProduct KeePass(string v) => App(3215, 1792, "KeePass Password Safe 2", "Dominik Reichl", v);

        DateTime now = DateTime.Now;
        FleetEndpoint Endpoint(string name, string os, int hoursAgo, params InventoryProduct[] products) =>
            new(name, os, IsSample: true, now.AddHours(-hoursAgo), new EndpointInventory(windows, products));

        return
        [
            Endpoint("FIN-LT-0142", "Windows 11 Enterprise", 2, Chrome("109.0.5414.168"), SevenZip("19.00"), Reader("22.001.20085"), Zoom("5.10.0")),
            Endpoint("HR-DT-0031", "Windows 10 Enterprise", 5, Firefox("111.0"), Vlc("3.0.16"), Notepad("8.4.2"), WinRar("6.11")),
            Endpoint("ENG-WS-0207", "Windows 11 Pro", 1, Chrome("124.0.6367.60"), Putty("0.76"), WinScp("5.19.6"), Wireshark("3.6.2"), Notepad("8.6")),
            Endpoint("SALES-LT-0388", "Windows 11 Enterprise", 9, Chrome("158.0.8127.89"), Zoom("5.16.0"), TeamViewer("15.30.3"), Reader("23.006.20320")),
            Endpoint("KIOSK-0007", "Windows 10 IoT Enterprise", 26, Firefox("91.0"), SevenZip("16.04"), Vlc("3.0.8")),
            Endpoint("IT-ADMIN-0012", "Windows 11 Enterprise", 3, Chrome("109.0.5414.168"), KeePass("2.50"), Putty("0.78"), WinScp("6.1"), SevenZip("23.01")),
        ];
    }

    private static string SafeName(string name) =>
        string.Concat(name.Select(c => char.IsLetterOrDigit(c) || c is '-' or '_' ? c : '_'));
}
