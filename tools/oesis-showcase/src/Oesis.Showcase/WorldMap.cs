using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;
using Avalonia.Platform;

namespace Oesis.Showcase;

/// <summary>
/// Draws the region around a location from country outlines bundled with the app
/// (Assets/world-map.txt), so showing where a device is never tells a map service where it is.
/// </summary>
public sealed class WorldMap : Control
{
    public static readonly StyledProperty<double> LatitudeProperty = AvaloniaProperty.Register<WorldMap, double>(nameof(Latitude));
    public static readonly StyledProperty<double> LongitudeProperty = AvaloniaProperty.Register<WorldMap, double>(nameof(Longitude));
    public static readonly StyledProperty<string> CountryProperty = AvaloniaProperty.Register<WorldMap, string>(nameof(Country), "");

    static WorldMap() => AffectsRender<WorldMap>(LatitudeProperty, LongitudeProperty, CountryProperty);

    public double Latitude { get => GetValue(LatitudeProperty); set => SetValue(LatitudeProperty, value); }
    public double Longitude { get => GetValue(LongitudeProperty); set => SetValue(LongitudeProperty, value); }
    public string Country { get => GetValue(CountryProperty); set => SetValue(CountryProperty, value); }

    /// <summary>How many degrees of longitude the map shows from left to right.</summary>
    private const double DegreesShown = 70;

    private static readonly Lazy<(string Name, Geometry Outline)[]> Countries = new(LoadCountries);

    public override void Render(DrawingContext context)
    {
        var bounds = new Rect(Bounds.Size);
        if (bounds.Width <= 0 || bounds.Height <= 0) return;

        // The map data is 360 x 180 units: x = longitude + 180, y = 90 - latitude.
        double scale = bounds.Width / DegreesShown;
        double degreesHigh = bounds.Height / scale;
        double left = Math.Clamp(Longitude + 180 - DegreesShown / 2, 0, 360 - DegreesShown);
        double top = Math.Clamp(90 - Latitude - degreesHigh / 2, 0, Math.Max(0, 180 - degreesHigh));

        using (context.PushClip(new RoundedRect(bounds, 10)))
        {
            context.FillRectangle(Palette.Background, bounds);

            using (context.PushTransform(Matrix.CreateTranslation(-left, -top) * Matrix.CreateScale(scale, scale)))
            {
                var border = new Pen(Palette.Border, 1 / scale);
                var homeBorder = new Pen(Palette.Accent, 1.2 / scale);
                foreach (var (name, outline) in Countries.Value)
                {
                    bool home = IsHome(name);
                    context.DrawGeometry(home ? Palette.AccentSoft : Palette.SurfaceRaised, home ? homeBorder : border, outline);
                }
            }

            // The device itself.
            var pin = new Point((Longitude + 180 - left) * scale, (90 - Latitude - top) * scale);
            context.DrawEllipse(Palette.AccentSoft, null, pin, 18, 18);
            context.DrawEllipse(Palette.Accent, new Pen(Brushes.White, 2), pin, 6, 6);
        }
    }

    // The SDK says "United States"; the map data says "United States of America".
    private bool IsHome(string name) =>
        Country.Length > 0 &&
        (name.StartsWith(Country, StringComparison.OrdinalIgnoreCase) || Country.StartsWith(name, StringComparison.OrdinalIgnoreCase));

    private static (string, Geometry)[] LoadCountries()
    {
        using var reader = new StreamReader(AssetLoader.Open(new Uri("avares://OesisShowcase/Assets/world-map.txt")));
        var countries = new List<(string, Geometry)>();
        while (reader.ReadLine() is { } line)
        {
            string[] parts = line.Split('\t');
            if (line.StartsWith('#') || parts.Length != 2) continue;
            countries.Add((parts[0], Geometry.Parse(parts[1])));
        }
        return [.. countries];
    }
}
