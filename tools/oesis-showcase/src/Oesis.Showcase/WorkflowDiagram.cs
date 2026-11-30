using System.Globalization;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;
using Avalonia.Threading;

namespace Oesis.Showcase;

/// <summary>The numbers written into the workflow picture. All are from this device and its SDK folder.</summary>
public sealed record WorkflowFacts(
    string EndpointFilesForEndpointMode = "",   // e.g. "58 MB": SDK files the endpoint needs to match CVEs itself
    string EndpointFilesForCentralMode = "",    // e.g. "21 MB": SDK files the endpoint needs when a server matches
    string ServerCatalogue = "",                // e.g. "351 MB": catalogue files on the server
    string Inventory = "a few KB",              // what the endpoint sends in centralized detection
    string EndpointResult = "the finished result",
    string EndpointDatabase = "",               // what is in the database after an endpoint run
    string CentralDatabase = "");

/// <summary>
/// The picture on the two detection pages. It has two lanes, one per detection mode, and each
/// lane has the same three places: the endpoint, your server and your database. What differs is
/// where the OPSWAT data sits and where the CVEs are matched, and the picture marks both.
///
/// The lane of the page it is on is drawn bright; the other is dimmed for comparison. While a
/// run is in progress, <see cref="Stage"/> says where the work is, and that part is animated:
///   1 the endpoint is working      2 the endpoint is sending to the server
///   3 the server is working        4 the server is writing to the database
///   5 finished                     0 nothing running
/// </summary>
public sealed class WorkflowDiagram : Control
{
    public static readonly StyledProperty<string> ModeProperty =
        AvaloniaProperty.Register<WorkflowDiagram, string>(nameof(Mode), "Endpoint");
    public static readonly StyledProperty<int> StageProperty =
        AvaloniaProperty.Register<WorkflowDiagram, int>(nameof(Stage));
    public static readonly StyledProperty<WorkflowFacts?> FactsProperty =
        AvaloniaProperty.Register<WorkflowDiagram, WorkflowFacts?>(nameof(Facts));

    static WorkflowDiagram() => AffectsRender<WorkflowDiagram>(ModeProperty, StageProperty, FactsProperty);

    /// <summary>"Endpoint" or "Centralized": the lane to draw bright and animate.</summary>
    public string Mode { get => GetValue(ModeProperty); set => SetValue(ModeProperty, value); }
    public int Stage { get => GetValue(StageProperty); set => SetValue(StageProperty, value); }
    public WorkflowFacts? Facts { get => GetValue(FactsProperty); set => SetValue(FactsProperty, value); }

    // The animation: a timer that runs only while a stage is active and redraws about 30 times a second.
    private readonly DispatcherTimer _timer = new() { Interval = TimeSpan.FromMilliseconds(33) };
    private double _phase; // 0 to 1, round and round

    public WorkflowDiagram()
    {
        _timer.Tick += (_, _) => { _phase = (_phase + 0.02) % 1; InvalidateVisual(); };
    }

    protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
    {
        base.OnPropertyChanged(change);
        if (change.Property == StageProperty) _timer.IsEnabled = Stage is >= 1 and <= 4;
    }

    protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
    {
        _timer.Stop();
        base.OnDetachedFromVisualTree(e);
    }

    public override void Render(DrawingContext context)
    {
        if (Bounds.Width < 400 || Bounds.Height < 120) return;
        WorkflowFacts facts = Facts ?? new WorkflowFacts();

        const double gap = 10;
        double laneHeight = (Bounds.Height - gap) / 2;
        DrawLane(context, new Rect(0, 0, Bounds.Width, laneHeight), endpointLane: true, facts);
        DrawLane(context, new Rect(0, laneHeight + gap, Bounds.Width, laneHeight), endpointLane: false, facts);
    }

    private void DrawLane(DrawingContext context, Rect lane, bool endpointLane, WorkflowFacts facts)
    {
        bool mine = endpointLane == (Mode == "Endpoint");
        int stage = mine ? Stage : 0;
        IBrush colour = endpointLane ? Palette.Good : Palette.Accent;

        using var dimmed = context.PushOpacity(mine ? 1 : 0.42);

        // The lane's name and a one-line summary, on the left.
        const double label = 168;
        Text(context, endpointLane ? "ENDPOINT DETECTION" : "CENTRALIZED DETECTION", lane.X, lane.Y + 4, label - 12, 11, colour, bold: true);
        Text(context, endpointLane
                ? "The endpoint has the vulnerability database and works out its own CVEs."
                : "The endpoint sends a list of its applications. Your server works out the CVEs.",
            lane.X, lane.Y + 22, label - 12, 12, Palette.Muted);

        // Three boxes with an arrow between each pair.
        const double arrow = 116;
        double boxWidth = (lane.Width - label - 2 * arrow) / 3;
        var endpoint = new Rect(lane.X + label, lane.Y, boxWidth, lane.Height);
        var server = new Rect(endpoint.Right + arrow, lane.Y, boxWidth, lane.Height);
        var database = new Rect(server.Right + arrow, lane.Y, boxWidth, lane.Height);

        Box(context, endpoint, "laptop", "Endpoint", stage == 1, stage == 5, colour,
            matchesHere: endpointLane,
            lines: endpointLane
                ? ["OESIS SDK with its vulnerability databases", $"{facts.EndpointFilesForEndpointMode} of SDK files on the device", "Detects applications and matches their CVEs"]
                : ["OESIS SDK only, no vulnerability database", $"{facts.EndpointFilesForCentralMode} of SDK files on the device", "Detects applications and their versions"],
            feed: endpointLane ? "OPSWAT data files, every 4 hours" : "");

        Arrow(context, endpoint.Right, server.X, lane.Y + lane.Height / 2, stage == 2, colour,
            endpointLane ? "Finished result" : "Inventory",
            endpointLane ? facts.EndpointResult : facts.Inventory);

        Box(context, server, "square-terminal", "Your server", stage == 3, stage == 5, colour,
            matchesHere: !endpointLane,
            lines: endpointLane
                ? ["Your scripts receive each endpoint's result", "and consolidate them", "No OPSWAT data needed here"]
                : ["Your scripts match each inventory", $"against {facts.ServerCatalogue} of OPSWAT catalogue files", "No SDK runs here: plain JSON"],
            feed: endpointLane ? "" : "OPSWAT catalogue, refreshed daily");

        Arrow(context, server.Right, database.X, lane.Y + lane.Height / 2, stage == 4, colour, "Rows", "one per application");

        string stored = endpointLane ? facts.EndpointDatabase : facts.CentralDatabase;
        Box(context, database, "database", "Your database", stage == 4, stage == 5, colour,
            matchesHere: false,
            lines: ["CVEs and missing patches", "for every endpoint", stored == "" ? "Run it to fill this in" : stored],
            feed: "");
    }

    private void Box(DrawingContext context, Rect box, string icon, string title, bool active, bool done, IBrush colour,
                     bool matchesHere, string[] lines, string feed)
    {
        // A soft glow that breathes while this box is where the work is.
        if (active)
        {
            double breath = 0.35 + 0.35 * Math.Sin(_phase * 2 * Math.PI);
            using (context.PushOpacity(breath))
                context.DrawRectangle(colour, null, box.Inflate(4), 12, 12);
        }

        IBrush border = active || done || matchesHere ? colour : Palette.Border;
        context.DrawRectangle(Palette.SurfaceRaised, new Pen(border, active ? 2 : 1), box, 9, 9);

        context.DrawImage(Icons.Get(icon), new Rect(box.X + 12, box.Y + 11, 18, 18));
        Text(context, title, box.X + 38, box.Y + 10, box.Width - 50, 13.5, Palette.Text, bold: true);
        if (done) Text(context, "✓", box.Right - 24, box.Y + 9, 20, 14, colour, bold: true);

        double y = box.Y + 34;
        for (int i = 0; i < lines.Length; i++)
        {
            bool last = i == lines.Length - 1;
            y += Text(context, lines[i], box.X + 12, y, box.Width - 24, 11.5, last && (active || done) ? colour : Palette.Muted) + 1;
        }

        // Where the OPSWAT data arrives, and where the CVEs are matched: the two things that differ.
        if (feed != "") Text(context, "▼ " + feed, box.X + 12, box.Bottom - 20, box.Width - 24, 11, Palette.Warning, bold: true);
        if (matchesHere)
        {
            const string pill = "CVES MATCHED HERE";
            var size = Measure(pill, 9.5, bold: true);
            var back = new Rect(box.Right - size.Width - 22, box.Y - 8, size.Width + 14, 17);
            context.DrawRectangle(colour, null, back, 8, 8);
            Text(context, pill, back.X + 7, back.Y + 2, size.Width + 4, 9.5, Palette.OnPrimary, bold: true);
        }
    }

    private void Arrow(DrawingContext context, double from, double to, double y, bool active, IBrush colour, string above, string below)
    {
        from += 8; to -= 8;
        IBrush brush = active ? colour : Palette.Border;
        var pen = new Pen(brush, active ? 2 : 1.5);
        context.DrawLine(pen, new Point(from, y), new Point(to, y));
        context.DrawLine(pen, new Point(to - 7, y - 5), new Point(to, y));
        context.DrawLine(pen, new Point(to - 7, y + 5), new Point(to, y));

        // Dots that travel along the arrow while data is moving.
        if (active)
        {
            for (int i = 0; i < 3; i++)
            {
                double at = (_phase * 2 + i / 3.0) % 1;
                context.DrawEllipse(colour, null, new Point(from + (to - from - 8) * at, y), 3.5, 3.5);
            }
        }

        double width = to - from;
        Centered(context, above, from, y - 22, width, 11.5, active ? colour : Palette.Text, bold: true);
        Centered(context, below, from, y + 8, width, 11, Palette.Muted);
    }

    // ---- Text helpers -------------------------------------------------------------------

    private static readonly Typeface Regular = new("Inter");
    private static readonly Typeface Bold = new("Inter", FontStyle.Normal, FontWeight.SemiBold);

    private static FormattedText Format(string text, double width, double size, IBrush brush, bool bold) =>
        new(text, CultureInfo.CurrentUICulture, FlowDirection.LeftToRight, bold ? Bold : Regular, size, brush)
        {
            MaxTextWidth = Math.Max(20, width),
            Trimming = TextTrimming.None,
        };

    private static Size Measure(string text, double size, bool bold)
    {
        FormattedText formatted = Format(text, 1000, size, Brushes.White, bold);
        return new Size(formatted.Width, formatted.Height);
    }

    /// <summary>Draws wrapped text and returns its height.</summary>
    private static double Text(DrawingContext context, string text, double x, double y, double width, double size, IBrush brush, bool bold = false)
    {
        FormattedText formatted = Format(text, width, size, brush, bold);
        context.DrawText(formatted, new Point(x, y));
        return formatted.Height;
    }

    private static void Centered(DrawingContext context, string text, double x, double y, double width, double size, IBrush brush, bool bold = false)
    {
        FormattedText formatted = Format(text, width, size, brush, bold);
        formatted.TextAlignment = TextAlignment.Center;
        context.DrawText(formatted, new Point(x, y));
    }
}
