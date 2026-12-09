using System.Text.Json.Nodes;

namespace Oesis.Core;

/// <summary>An extension installed in a browser.</summary>
public sealed record BrowserExtension(string Browser, string Name, string Version, string Id, string Description);

/// <summary>
/// OESIS Browser: which extensions are installed in each browser.
/// </summary>
public static class Browsers
{
    /// <summary>Method 2000 - GetBrowserPlugins. Pass a product in the Browser category (6).</summary>
    public static IReadOnlyList<BrowserExtension> GetBrowserExtensions(this OesisClient oesis, Product browser)
    {
        OesisCall call = oesis.Invoke(2000, "GetBrowserPlugins", new JsonObject { ["signature"] = browser.Signature });
        if (call.Result?["plugins"] is not JsonArray plugins) return [];

        return plugins
            .Select(p => new BrowserExtension(
                Browser: browser.Name,
                Name: p!["name"]?.ToString() ?? "",
                Version: p["version"]?.ToString() ?? "",
                Id: p["id"]?.ToString() ?? "",
                Description: p["details"]?["description"]?.ToString() ?? ""))
            .OrderBy(e => e.Name, StringComparer.OrdinalIgnoreCase)
            .ToArray();
    }
}
