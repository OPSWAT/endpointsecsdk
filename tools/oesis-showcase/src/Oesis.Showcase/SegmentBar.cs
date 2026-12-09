using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;

namespace Oesis.Showcase;

/// <summary>One coloured part of a SegmentBar: how wide, and which colour.</summary>
public sealed record Segment(double Value, IBrush Brush);

/// <summary>
/// A horizontal bar split into coloured parts, each as wide as its share of the total.
/// The Overview uses it for the score: the points earned, then one part per deduction.
/// </summary>
public sealed class SegmentBar : Control
{
    public static readonly StyledProperty<IReadOnlyList<Segment>?> SegmentsProperty =
        AvaloniaProperty.Register<SegmentBar, IReadOnlyList<Segment>?>(nameof(Segments));

    static SegmentBar() => AffectsRender<SegmentBar>(SegmentsProperty);

    public IReadOnlyList<Segment>? Segments { get => GetValue(SegmentsProperty); set => SetValue(SegmentsProperty, value); }

    public override void Render(DrawingContext context)
    {
        double total = Segments?.Sum(s => s.Value) ?? 0;
        if (total <= 0 || Bounds.Width <= 0)
        {
            context.FillRectangle(Palette.SurfaceRaised, new Rect(Bounds.Size), 3);
            return;
        }

        const double gap = 3;
        double x = 0;
        foreach (Segment segment in Segments!.Where(s => s.Value > 0))
        {
            double width = Bounds.Width * segment.Value / total;
            context.FillRectangle(segment.Brush, new Rect(x, 0, Math.Max(1, width - gap), Bounds.Height), 3);
            x += width;
        }
    }
}
