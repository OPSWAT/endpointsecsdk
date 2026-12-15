using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Markup.Xaml;
using Avalonia.Media;
using Avalonia.Media.TextFormatting;
using Oesis.Core;
using Oesis.Showcase.ViewModels;

namespace Oesis.Showcase;

public partial class App : Application
{
    public override void Initialize() => AvaloniaXamlLoader.Load(this);

    public override void OnFrameworkInitializationCompleted()
    {
        if (ApplicationLifetime is IClassicDesktopStyleApplicationLifetime desktop)
        {
            // Developer aid: "--make-icon folder" draws the app icon files and exits.
            string[] arguments = desktop.Args ?? [];
            int makeIcon = Array.IndexOf(arguments, "--make-icon");
            if (makeIcon >= 0 && makeIcon + 1 < arguments.Length)
            {
                IconMaker.Write(arguments[makeIcon + 1]);
                Avalonia.Threading.Dispatcher.UIThread.Post(() => desktop.Shutdown());
                base.OnFrameworkInitializationCompleted();
                return;
            }

            Control.LoadedEvent.AddClassHandler<DataGrid>((table, _) => KeepHeadingsWhole(table));

            var viewModel = new MainViewModel();
            desktop.MainWindow = new MainWindow { DataContext = viewModel };

            // Developer aid: "--window 1366x768" opens the window at that size, to check a small screen.
            int window = Array.IndexOf(arguments, "--window");
            string[] size = window >= 0 && window + 1 < arguments.Length ? arguments[window + 1].Split('x') : [];
            if (size.Length == 2 && double.TryParse(size[0], out double width) && double.TryParse(size[1], out double height))
            {
                desktop.MainWindow.Width = width;
                desktop.MainWindow.Height = height;
            }
            desktop.ShutdownRequested += (_, _) => viewModel.Dispose();
            // macOS and Linux: end the process directly, because the SDK engine crashes during
            // a normal exit there. Everything is saved by now. See Oesis.Core/ProcessExit.cs.
            desktop.Exit += (_, e) => ProcessExit.Now(e.ApplicationExitCode);

            // Developer aid: "--screenshots folder" scans, saves a picture of every page and exits.
            Screenshot.RunIfRequested(desktop, viewModel);

            // The end-to-end test: "--self-test folder" scans, visits every page, compares what it
            // sees with the expected results for this platform and exits. See SelfTest/SelfTest.cs.
            SelfTest.RunIfRequested(desktop, viewModel);

            // "--stress folder" uses the app hard and reports where the window stopped responding.
            StressTest.RunIfRequested(desktop, viewModel);

            // Show the last scan at once, then update the SDK and scan again in the background.
            // "--no-update" skips the SDK update check.
            string[] args = desktop.Args ?? [];
            bool updateSdk = !args.Contains("--no-update") && !args.Contains("--screenshots") && !SelfTest.Requested(args) && !StressTest.Requested(args);
            _ = viewModel.StartAsync(updateSdk);
        }
        base.OnFrameworkInitializationCompleted();
    }

    // A table that is narrower than its columns makes them narrower, the right-hand ones first,
    // which cuts their headings off ("UPDATED" becomes "UPI"). So no column may get narrower than
    // its heading: the table then scrolls sideways instead.
    private static void KeepHeadingsWhole(DataGrid table)
    {
        const double headingFontSize = 11;      // DataGridColumnHeader in App.axaml
        const double paddingAndSortArrow = 46;  // 12 of padding and the 32-wide sort arrow, rounded up
        var typeface = new Typeface(table.FontFamily, FontStyle.Normal, FontWeight.SemiBold);

        foreach (DataGridColumn column in table.Columns)
        {
            if (column.Header is not string heading || heading.Length == 0) continue;

            using var layout = new TextLayout(heading, typeface, headingFontSize, null);
            double needed = Math.Ceiling(layout.WidthIncludingTrailingWhitespace) + paddingAndSortArrow;
            // Never wider than the width the page gave the column, or the column would grow.
            if (column.Width.IsAbsolute) needed = Math.Min(needed, column.Width.Value);
            if (needed > column.MinWidth) column.MinWidth = needed;
        }
    }
}
