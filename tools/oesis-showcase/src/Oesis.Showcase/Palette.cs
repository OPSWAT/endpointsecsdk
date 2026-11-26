using Avalonia.Media;
using Avalonia.Media.Immutable;

namespace Oesis.Showcase;

/// <summary>Every colour the app uses, in one place.</summary>
public static class Palette
{
    public static readonly IBrush Background = Brush("#0B1120");     // the deep navy canvas
    public static readonly IBrush Surface = Brush("#111C2C");        // raised panels
    public static readonly IBrush SurfaceRaised = Brush("#19273B");  // rows under the pointer, wells
    public static readonly IBrush Border = Brush("#29364A");
    public static readonly IBrush Text = Brush("#F2F6FC");
    public static readonly IBrush Muted = Brush("#9CB3D1");
    public static readonly IBrush Accent = Brush("#7FB5FF");         // links, selection accents
    public static readonly IBrush AccentSoft = Brush("#337FB5FF");
    public static readonly IBrush Selection = Brush("#172A44");      // the selected navigation item
    public static readonly IBrush SelectionBorder = Brush("#2F4C76");
    public static readonly IBrush Primary = Brush("#A9CCFF");        // the main button
    public static readonly IBrush OnPrimary = Brush("#0B1120");
    public static readonly IBrush Good = Brush("#4FD1A5");
    public static readonly IBrush Warning = Brush("#F2A65A");
    public static readonly IBrush Bad = Brush("#F0707F");
    public static readonly IBrush Hero = new ImmutableLinearGradientBrush(
        [new ImmutableGradientStop(0, Color.Parse("#16305A")), new ImmutableGradientStop(0.55, Color.Parse("#122036")), new ImmutableGradientStop(1, Color.Parse("#0E1727"))],
        startPoint: new Avalonia.RelativePoint(0, 0, Avalonia.RelativeUnit.Relative),
        endPoint: new Avalonia.RelativePoint(1, 1, Avalonia.RelativeUnit.Relative));

    /// <summary>Colour for an SDK status or CVE severity word. Always shown next to the word itself.</summary>
    public static IBrush ForStatus(string? status) => status?.ToLowerInvariant() switch
    {
        "good" or "excellent" => Good,
        "fair" or "average" or "moderate" or "medium" => Warning,
        "poor" or "bad" or "critical" or "important" or "high" => Bad,
        _ => Muted,
    };

    private static IBrush Brush(string hex) => new ImmutableSolidColorBrush(Color.Parse(hex));
}
