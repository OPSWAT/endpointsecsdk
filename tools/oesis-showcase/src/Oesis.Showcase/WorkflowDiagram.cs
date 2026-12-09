using System.Globalization;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;
using Avalonia.Threading;

namespace Oesis.Showcase;

/// <summary>The numbers written into the workflow picture. All are from this device and its SDK folder.</summary>
public sealed record WorkflowFacts(
    string EndpointThirdParty = "",             // e.g. "57 MB": SDK files to find application CVEs on the endpoint
    string EndpointOsOffline = "",              // e.g. "66 MB": what Windows offline OS detection adds
    string EndpointFilesForCentralMode = "",    // e.g. "21 MB": SDK files the endpoint needs when a server matches
    string ServerCatalogue = "",                // e.g. "1.3 GB": catalogue files on the server
    string Inventory = "",                      // the size of what the endpoint sends in centralized detection
    string EndpointResult = "",                 // the size of what the endpoint sends in endpoint detection
    string EndpointDatabase = "",               // what is in the database after an endpoint run
    string CentralDatabase = "");

/// <summary>
/// The picture on the two detection pages: the endpoint, your server and your database, always
/// in that order and in the same places, so the two pages can be compared at a glance.
/// <see cref="Mode"/> picks which workflow is drawn, "Endpoint" or "Centralized".
///
/// What differs between them is where the CVEs are matched, so that box is the one that stands
/// out: a thick outline and a "CVE MATCHING HAPPENS HERE" label, in the same colour on both
/// pages. The arrow leaving the endpoint says what travels: findings, or an inventory.
///
/// While a run is in progress, <see cref="Stage"/> says where the work is, and that part is animated:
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

    /// <summary>"Endpoint" or "Centralized": the workflow to draw.</summary>
    public string Mode { get => GetValue(ModeProperty); set => SetValue(ModeProperty, value); }
    public int Stage { get => GetValue(StageProperty); set => SetValue(StageProperty, value); }
    public WorkflowFacts? Facts { get => GetValue(FactsProperty); set => SetValue(FactsProperty, value); }

    // The same two colours on both pages: one for the flow of a run, one for where matching happens.
    private static readonly IBrush Flow = Palette.Accent;
    private static readonly IBrush Matching = Palette.Good;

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
        if (Bounds.Width < 400 || Bounds.Height < 110) return;
        WorkflowFacts facts = Facts ?? new WorkflowFacts();
        bool endpointMode = Mode == "Endpoint";
        int stage = Stage;

        // Three boxes with an arrow between each pair. The top margin leaves room for the matching label.
        const double top = 16, arrow = 150;
        double boxWidth = (Bounds.Width - 2 * arrow) / 3;
        var endpoint = new Rect(0, top, boxWidth, Bounds.Height - top - 4);
        var server = new Rect(endpoint.Right + arrow, top, boxWidth, endpoint.Height);
        var database = new Rect(server.Right + arrow, top, boxWidth, endpoint.Height);
        double middle = top + endpoint.Height / 2;

        Box(context, endpoint, "laptop", "Endpoint", stage == 1, stage == 5,
            matchesHere: endpointMode,
            lines: endpointMode
                ? ["SDK with its vulnerability databases", $"Applications {facts.EndpointThirdParty}, Windows OS +{facts.EndpointOsOffline}"]
                : ["The SDK scan is optional", $"SDK only, {facts.EndpointFilesForCentralMode}, no databases", "Or an inventory you already have"],
            feed: endpointMode ? "OPSWAT data, every 4 hours" : "");

        // What leaves the endpoint is the other thing that differs.
        Arrow(context, endpoint.Right, server.X, middle, stage == 2,
            endpointMode ? "Findings" : "Inventory",
            endpointMode ? "CVEs, already matched" : "apps and versions, no CVEs",
            endpointMode ? facts.EndpointResult : facts.Inventory);

        Box(context, server, "square-terminal", "Your server", stage == 3, stage == 5,
            matchesHere: !endpointMode,
            lines: endpointMode
                ? ["Emulated in this app", "Receives and consolidates the findings", "No OPSWAT data needed here"]
                : ["Emulated in this app", $"Scripts match each inventory against {facts.ServerCatalogue} of catalogue files"],
            feed: endpointMode ? "" : "OPSWAT catalogue, daily");

        Arrow(context, server.Right, database.X, middle, stage == 4, "Rows", "one per application", "");

        string stored = endpointMode ? facts.EndpointDatabase : facts.CentralDatabase;
        Box(context, database, "database", "Your database", stage == 4, stage == 5,
            matchesHere: false,
            lines: ["CVEs and missing patches for every endpoint", stored == "" ? "Run it to fill this in" : stored],
            feed: "");
    }

    private void Box(DrawingContext context, Rect box, string icon, string title, bool active, bool done,
                     bool matchesHere, string[] lines, string feed)
    {
        IBrush colour = matchesHere ? Matching : Flow;

        // A soft glow that breathes while this box is where the work is.
        if (active)
        {
            double breath = 0.35 + 0.35 * Math.Sin(_phase * 2 * Math.PI);
            using (context.PushOpacity(breath))
                context.DrawRectangle(colour, null, box.Inflate(5), 13, 13);
        }

        // The box where CVEs are matched has a thick outline and a tint, before and during a run.
        IBrush border = matchesHere ? Matching : active || done ? Flow : Palette.Border;
        context.DrawRectangle(Palette.SurfaceRaised, new Pen(border, matchesHere ? 3 : active ? 2 : 1), box, 9, 9);
        if (matchesHere)
            using (context.PushOpacity(0.07))
                context.DrawRectangle(Matching, null, box, 9, 9);

        const double pad = 14;
        double y = box.Y + (matchesHere ? 24 : 14);
        context.DrawImage(Icons.Get(icon), new Rect(box.X + pad, y + 1, 18, 18));
        double titleHeight = Text(context, title, box.X + pad + 26, y, box.Width - pad * 2 - 48, 14, Palette.Text, bold: true);
        if (done) Text(context, "✓", box.Right - 26, y, 20, 15, colour, bold: true);

        y += titleHeight + 7;
        for (int i = 0; i < lines.Length; i++)
        {
            bool result = i == lines.Length - 1 && !matchesHere && (active || done) && feed == "";
            y += Text(context, lines[i], box.X + pad, y, box.Width - pad * 2, 12, result ? colour : Palette.Muted) + 2;
        }

        // Where the OPSWAT data arrives.
        if (feed != "")
        {
            double height = Format("▼ " + feed, box.Width - pad * 2, 11.5, Palette.Warning, bold: true).Height;
            Text(context, "▼ " + feed, box.X + pad, box.Bottom - height - 9, box.Width - pad * 2, 11.5, Palette.Warning, bold: true);
        }

        if (matchesHere)
        {
            const string label = "CVE MATCHING HAPPENS HERE";
            Size size = Measure(label, 11.5, bold: true);
            var back = new Rect(box.X + pad - 2, box.Y - 13, size.Width + 22, 25);
            context.DrawRectangle(Matching, null, back, 12, 12);
            Text(context, label, back.X + 11, back.Y + 5, size.Width + 6, 11.5, Palette.OnPrimary, bold: true);
        }
    }

    /// <summary>An arrow with what travels along it: a name, what it is, and how large.</summary>
    private void Arrow(DrawingContext context, double from, double to, double y, bool active, string what, string detail, string size)
    {
        from += 10; to -= 10;
        IBrush brush = active ? Flow : Palette.Muted;
        var pen = new Pen(brush, 2);
        context.DrawLine(pen, new Point(from, y), new Point(to, y));
        context.DrawLine(pen, new Point(to - 8, y - 6), new Point(to, y));
        context.DrawLine(pen, new Point(to - 8, y + 6), new Point(to, y));

        // Dots that travel along the arrow while data is moving.
        if (active)
        {
            for (int i = 0; i < 3; i++)
            {
                double at = (_phase * 2 + i / 3.0) % 1;
                context.DrawEllipse(Flow, null, new Point(from + (to - from - 10) * at, y), 4, 4);
            }
        }

        double width = to - from;
        Centered(context, what, from, y - 28, width, 14, active ? Flow : Palette.Text, bold: true);
        Centered(context, size == "" ? detail : $"{detail}\n{size}", from, y + 9, width, 11.5, Palette.Muted);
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
