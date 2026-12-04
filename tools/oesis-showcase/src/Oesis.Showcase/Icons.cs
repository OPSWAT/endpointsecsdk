using Avalonia.Data.Converters;
using Avalonia.Media.Imaging;
using Avalonia.Platform;

namespace Oesis.Showcase;

/// <summary>
/// The line icons in Assets/icons (Lucide, ISC licence: see Assets/icons/LICENSE.txt).
/// Icons are decoration: every one sits next to the words that say the same thing.
/// </summary>
public static class Icons
{
    private static readonly Dictionary<string, Bitmap> Loaded = [];

    /// <summary>The icon with this file name, without ".png".</summary>
    public static Bitmap Get(string name)
    {
        if (!Loaded.TryGetValue(name, out Bitmap? icon))
        {
            using Stream file = AssetLoader.Open(new Uri($"avares://OesisShowcase/Assets/icons/{name}.png"));
            Loaded[name] = icon = new Bitmap(file);
        }
        return icon;
    }

    /// <summary>The icon for a page of the side bar.</summary>
    public static Bitmap ForPage(string page) => Get(page switch
    {
        "Overview" => "layout-dashboard",
        "Compliance" => "shield-check",
        "Access policy" => "key-round",
        "Browsers" => "globe",
        "Location" => "map-pin",
        "Device" => "laptop",
        "Posture Catalog" => "book-open",
        "Applications" => "blocks",
        "Vulnerabilities" => "scan-line",
        "OS Patches" => "package-check",
        "Endpoint Detection" => "laptop",
        "Centralized Detection" => "layers-3",
        "BIOS and drivers" => "cpu",
        "Patch Catalog" => "library",
        "Vulnerability Catalog" => "database",
        "AppRemover" => "package-minus",
        "Console" => "square-terminal",
        "Build" => "wrench",
        "Logs" => "scroll-text",
        _ => "circle-help",
    });

    /// <summary>The icon for a category of the security score.</summary>
    public static Bitmap ForScoreCategory(string category) => Get(category switch
    {
        "anti_malware" => "shield-alert",
        "antiphishing" => "globe",
        "encryption" => "lock-keyhole",
        "backup" => "archive",
        "vulnerabilities" => "scan-line",
        "patch_management" => "package-check",
        "firewall" => "brick-wall",
        "unwanted_apps" => "list-checks",
        _ => "shield-check",
    });

    /// <summary>For XAML: turns a page name into its icon.</summary>
    public static readonly IValueConverter PageIcon =
        new FuncValueConverter<string?, Bitmap?>(page => page is null ? null : ForPage(page));
}
