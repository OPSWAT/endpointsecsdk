using System.Text.Json.Nodes;

namespace Oesis.Core;

/// <summary>An application the SDK recognised on this device.</summary>
public sealed record Product(int Signature, string Name, string Vendor, IReadOnlyList<int> Categories)
{
    /// <summary>
    /// The catalogue's id for the product. Several signatures (editions, major versions) can share
    /// one product id; the catalogue files list CVEs and patches by this id.
    /// </summary>
    public int ProductId { get; init; }

    /// <summary>Category names, e.g. "Antimalware, Firewall".</summary>
    public string CategoryNames => string.Join(", ", Categories.Select(Products.CategoryName));
}

/// <summary>
/// OESIS Core: which products are installed, and what version.
/// A "signature" is the SDK's numeric id for one product; most other methods take it as input.
/// </summary>
public static class Products
{
    /// <summary>Method 0 - DetectProducts. Lists every supported product installed on the device.</summary>
    public static IReadOnlyList<Product> Detect(this OesisClient oesis)
    {
        OesisCall call = oesis.Invoke(0, "DetectProducts");
        if (call.Result?["detected_products"] is not JsonArray products) return [];

        return products
            .Select(p => new Product(
                Signature: p!["signature"]?.GetValue<int>() ?? 0,
                Name: p["sig_name"]?.GetValue<string>() ?? "",
                Vendor: p["vendor"]?["name"]?.GetValue<string>() ?? "",
                Categories: (p["categories"] as JsonArray)?.Select(c => c!.GetValue<int>()).ToArray() ?? [])
            {
                ProductId = p["product"]?["id"]?.GetValue<int>() ?? 0,
            })
            .OrderBy(p => p.Name, StringComparer.OrdinalIgnoreCase)
            .ToArray();
    }

    /// <summary>Method 100 - GetVersion. The installed version of one product, or "" if unknown.</summary>
    public static string GetVersion(this OesisClient oesis, int signature)
    {
        OesisCall call = oesis.Invoke(100, "GetVersion", new JsonObject { ["signature"] = signature });
        return call.Result?["version"]?.GetValue<string>() ?? "";
    }

    /// <summary>The SDK's product categories (WAAPI_CATEGORY_*).</summary>
    public static string CategoryName(int category) => category switch
    {
        1 => "File sharing",
        2 => "Backup",
        3 => "Disk encryption",
        4 => "Antiphishing",
        5 => "Antimalware",
        6 => "Browser",
        7 => "Firewall",
        8 => "Messenger",
        9 => "Cloud storage",
        10 => "Unclassified",
        11 => "Data loss prevention",
        12 => "Patch management",
        13 => "VPN client",
        14 => "Virtual machine",
        15 => "Health agent",
        16 => "Remote control",
        17 => "Peer to peer",
        18 => "Web conference",
        19 => "Gaming",
        20 => "Vulnerability management",
        21 => "AI software",
        22 => "System diagnostics",
        _ => $"Category {category}",
    };
}
