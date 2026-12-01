using System.Diagnostics;
using System.Text;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Threading;
using Oesis.Showcase.ViewModels;

namespace Oesis.Showcase;

/// <summary>
/// Looks for places where the window stops responding: OesisShowcase --stress folder
///
/// A window "hangs" when its UI thread is busy and cannot handle input. This test measures that
/// directly. A watchdog thread keeps asking the UI thread to run a tiny job at the priority of
/// user input and times how long the answer takes; a wait of more than a quarter of a second is
/// recorded with what the script was doing at that moment.
///
/// Meanwhile a script uses the app hard: it moves through the pages during the first scan, types
/// in every search box a character at a time, changes every filter, selects rows, runs both
/// detection modes, scans again and takes the tour. The report (stress-report.txt in the folder)
/// lists the longest waits first.
/// </summary>
internal static class StressTest
{
    private sealed record Stall(string Doing, long Milliseconds, TimeSpan At);

    private static volatile string _doing = "starting";
    private static readonly List<Stall> Stalls = [];
    private static readonly Stopwatch Clock = Stopwatch.StartNew();

    public static bool Requested(string[] args) => args.Contains("--stress");

    public static void RunIfRequested(IClassicDesktopStyleApplicationLifetime desktop, MainViewModel viewModel)
    {
        string[] args = desktop.Args ?? [];
        int at = Array.IndexOf(args, "--stress");
        if (at < 0 || at + 1 >= args.Length) return;
        string folder = args[at + 1];
        Directory.CreateDirectory(folder);

        StartWatchdog();

        bool scanned = false;
        viewModel.ScanFinished += () => scanned = true;

        // Start once the window is up, while the first scan is still running.
        DispatcherTimer.RunOnce(async () =>
        {
            string failure = "";
            try
            {
                await DuringTheScan(viewModel, () => scanned);
                await AfterTheScan(viewModel);
            }
            catch (Exception problem)
            {
                failure = problem.ToString();
            }
            File.WriteAllText(Path.Combine(folder, "stress-report.txt"), Report(failure));
            desktop.Shutdown(failure == "" ? 0 : 1);
        }, TimeSpan.FromSeconds(2));
    }

    // ---- The watchdog -------------------------------------------------------------------

    private static void StartWatchdog()
    {
        var thread = new Thread(() =>
        {
            while (true)
            {
                var timer = Stopwatch.StartNew();
                using var answered = new ManualResetEventSlim();
                string doing = _doing;
                Dispatcher.UIThread.Post(answered.Set, DispatcherPriority.Input); // as a key press or click would queue
                answered.Wait(TimeSpan.FromMinutes(2));

                if (timer.ElapsedMilliseconds > 250)
                    lock (Stalls) Stalls.Add(new Stall(doing, timer.ElapsedMilliseconds, Clock.Elapsed));
                Thread.Sleep(40);
            }
        })
        { IsBackground = true, Name = "UI watchdog" };
        thread.Start();
    }

    // ---- The script ---------------------------------------------------------------------

    /// <summary>Does one thing, labelled, then gives the window a moment to draw.</summary>
    private static async Task Do(string doing, Action action, int thenWait = 250)
    {
        _doing = doing;
        action();
        await Task.Delay(thenWait);
    }

    /// <summary>Types into a search box one character at a time, as a person does, then clears it.</summary>
    private static async Task Type(string doing, Action<string> box, string text)
    {
        for (int length = 1; length <= text.Length; length++)
        {
            _doing = $"{doing}: typing \"{text[..length]}\"";
            box(text[..length]);
            await Task.Delay(70);
        }
        await Task.Delay(300);
        _doing = $"{doing}: clearing the search";
        box("");
        await Task.Delay(250);
    }

    /// <summary>Moving between pages while the saved scan is shown and the first live scan runs.</summary>
    private static async Task DuringTheScan(MainViewModel app, Func<bool> scanFinished)
    {
        _doing = "opening: showing the saved scan";
        await Task.Delay(1500);

        var limit = Stopwatch.StartNew();
        while (!scanFinished() && limit.Elapsed < TimeSpan.FromMinutes(8))
        {
            foreach (string page in app.Pages)
            {
                if (scanFinished()) break;
                await Do($"during the first scan: opening {page}", () => app.SelectedPage = page, 350);
            }
        }
        _doing = "the first scan has just finished";
        await Task.Delay(1500);
    }

    private static async Task AfterTheScan(MainViewModel app)
    {
        // Every page, quickly, twice.
        for (int round = 1; round <= 2; round++)
            foreach (string page in app.Pages)
                await Do($"round {round}: opening {page}", () => app.SelectedPage = page, 200);

        // Applications: every application selected in turn.
        await Do("Applications: opening", () => app.SelectedPage = "Applications");
        foreach (ProductRow product in app.VisibleProducts.ToArray())
            await Do($"Applications: selecting {product.Name}", () => app.SelectedProduct = product, 90);

        // Vulnerabilities: a run of findings, then the inspector on a few of them.
        await Do("Vulnerabilities: opening", () => app.SelectedPage = "Vulnerabilities");
        foreach (CveRow cve in app.AllCves.Take(60).ToArray())
            await Do($"Vulnerabilities: selecting {cve.Id}", () => app.SelectedCve = cve, 60);
        foreach (CveRow cve in app.AllCves.Take(5).ToArray())
            await Do($"Vulnerabilities: inspecting the SDK call for {cve.Id}", () => app.InspectCveCommand.Execute(cve), 300);

        // The SDK inspector: open, select calls, close.
        await Do("SDK inspector: opening", () => app.ShowCalls = true);
        foreach (CallRow call in app.Calls.Take(40).ToArray())
            await Do($"SDK inspector: selecting {call.Name}", () => app.SelectedCall = call, 60);
        await Do("SDK inspector: closing", () => app.ShowCalls = false);

        // The catalogs: every platform and a few categories, typing in the search, selecting rows.
        foreach (string page in new[] { "Patch Catalog", "Posture Catalog" })
        {
            await Do($"{page}: opening", () => app.SelectedPage = page, 600);
            foreach (string platform in app.CatalogPlatforms)
                await Do($"{page}: platform {platform}", () => app.CatalogPlatform = platform, 350);
            foreach (string category in app.CatalogCategories.Take(8).ToArray())
                await Do($"{page}: category {category}", () => app.CatalogCategory = category, 250);
            await Do($"{page}: all categories", () => app.CatalogCategory = app.CatalogCategories.First());
            await Type(page, text => app.CatalogSearch = text, "chrome");
            await Type(page, text => app.CatalogSearch = text, "microsoft");
        }
        await Do("Patch Catalog: opening", () => app.SelectedPage = "Patch Catalog");
        foreach (CatalogRow row in app.VapmCatalog.Take(40).ToArray())
            await Do($"Patch Catalog: selecting {row.Name}", () => app.SelectedVapmEntry = row, 60);
        await Do("Posture Catalog: opening", () => app.SelectedPage = "Posture Catalog");
        foreach (CatalogRow row in app.PostureCatalog.Take(40).ToArray())
            await Do($"Posture Catalog: selecting {row.Name}", () => app.SelectedPostureEntry = row, 60);

        // The Vulnerability Catalog: 120,000 CVEs loaded from a 250 MB file, then searched.
        await Do("Vulnerability Catalog: opening and loading", () => app.SelectedPage = "Vulnerability Catalog", 500);
        _doing = "Vulnerability Catalog: loading cves.json";
        await app.LoadCveCatalogAsync();
        await Task.Delay(800);
        await Type("Vulnerability Catalog", text => app.CveCatalogSearch = text, "CVE-2024-4");
        await Type("Vulnerability Catalog", text => app.CveCatalogSearch = text, "chrome");
        await app.SearchesSettled;
        foreach (CveRow cve in app.CveCatalog.Take(25).ToArray())
            await Do($"Vulnerability Catalog: selecting {cve.Id}", () => app.SelectedCatalogCve = cve, 60);

        // Logs: both sources, and a search of a 10 MB log.
        await Do("Logs: opening", () => app.SelectedPage = "Logs", 600);
        foreach (string source in app.LogSources.Reverse().Concat(app.LogSources))
            await Do($"Logs: showing {source}", () => app.LogSource = source, 400);
        await Type("Logs", text => app.LogSearch = text, "GetFirewall");

        // Console: every category, and one request.
        await Do("Console: opening", () => app.SelectedPage = "Console");
        foreach (string category in app.ConsoleCategories.ToArray())
            await Do($"Console: category {category}", () => app.ConsoleCategory = category, 250);
        await Do("Console: sending a request", () => app.SendCommand.Execute(null), 2500);

        // Build: the options that recalculate the page.
        await Do("Build: opening", () => app.SelectedPage = "Build");
        for (int i = 0; i < 4; i++)
        {
            await Do("Build: local time or GMT", () => app.BuildUseLocalTime = !app.BuildUseLocalTime);
            await Do("Build: sizing a deployment", () => { app.SizePosture = !app.SizePosture; app.SizeAppRemover = !app.SizeAppRemover; });
        }

        // Fleet: add the samples, match again, search.
        await Do("Fleet: opening", () => app.SelectedPage = "Fleet", 500);
        _doing = "Fleet: adding sample endpoints and matching";
        await app.MatchFleetAsync(addSamples: true);
        foreach (FleetCveRow cve in app.FleetCves.Take(15).ToArray())
            await Do($"Fleet: who has {cve.Cve}", () => app.SelectedFleetCve = cve, 120);
        await Type("Fleet", text => app.FleetSearch = text, "firefox");
        _doing = "Fleet: matching again";
        await app.MatchFleetAsync(addSamples: false);

        // Both detection runs, moving around while each one works.
        foreach (var (name, run) in new (string, Func<Task>)[]
                 {
                     ("Centralized Detection", app.RunCentralDetectionAsync),
                     ("Endpoint Detection", app.RunEndpointDetectionAsync),
                 })
        {
            await Do($"{name}: opening", () => app.SelectedPage = name, 500);
            _doing = $"{name}: running";
            Task running = run();
            while (!running.IsCompleted)
            {
                foreach (string page in new[] { "Applications", "Vulnerabilities", name, "Fleet", "Overview", name })
                {
                    if (running.IsCompleted) break;
                    await Do($"{name} is running: opening {page}", () => app.SelectedPage = page, 700);
                }
            }
            await running;
            await Do($"{name}: finished, showing the result", () => app.SelectedPage = name, 800);
        }

        // The tour, end to end.
        await Do("Tour: starting", () => app.StartTourCommand.Execute(null), 500);
        for (int stop = 0; stop < 12 && app.IsTouring; stop++)
            await Do($"Tour: next after \"{app.TourTitle}\"", () => app.TourNextCommand.Execute(null), 500);
        await Do("Tour: closing the SDK inspector", () => app.ShowCalls = false);

        // The access policy re-checked live.
        await Do("Access policy: opening", () => app.SelectedPage = "Access policy");
        await Do("Access policy: Watch on", () => app.WatchPosture = true, 500);
        for (int waited = 0; waited < 90 && !app.WatchStatus.Contains("last checked"); waited++)
        {
            _doing = "Access policy: the live re-check is running";
            await Task.Delay(1000);
        }
        await Do("Access policy: Watch off", () => app.WatchPosture = false);

        // Scan again, moving through every page while it runs and as its results arrive.
        bool finished = false;
        void Done() => finished = true;
        app.ScanFinished += Done;
        await Do("Scan again: starting", () => app.ScanCommand.Execute(null), 500);
        var limit = Stopwatch.StartNew();
        while (!finished && limit.Elapsed < TimeSpan.FromMinutes(8))
        {
            foreach (string page in app.Pages)
            {
                if (finished) break;
                await Do($"during Scan again: opening {page}", () => app.SelectedPage = page, 300);
            }
        }
        app.ScanFinished -= Done;
        _doing = "Scan again has just finished";
        await Task.Delay(2000);

        // And every page once more with the new results.
        foreach (string page in app.Pages)
            await Do($"after Scan again: opening {page}", () => app.SelectedPage = page, 250);
    }

    // ---- The report ---------------------------------------------------------------------

    private static string Report(string failure)
    {
        Stall[] stalls;
        lock (Stalls) stalls = [.. Stalls];

        using Process process = Process.GetCurrentProcess();
        var text = new StringBuilder();
        text.AppendLine($"OESIS Explorer stress test on {Environment.MachineName}, {DateTime.Now:yyyy-MM-dd HH:mm}");
        text.AppendLine($"Ran for {Clock.Elapsed.TotalMinutes:F1} minutes. Peak memory {process.PeakWorkingSet64 / 1048576:N0} MB.");
        text.AppendLine($"The window stopped answering for more than 0.25 s {stalls.Length} times; " +
                        $"{stalls.Count(s => s.Milliseconds > 1000)} of them for more than 1 s. " +
                        $"Longest: {(stalls.Length == 0 ? 0 : stalls.Max(s => s.Milliseconds)) / 1000.0:F1} s. " +
                        $"Total time not answering: {stalls.Sum(s => s.Milliseconds) / 1000.0:F1} s.");
        if (failure != "") text.AppendLine().AppendLine("THE SCRIPT STOPPED WITH AN ERROR:").AppendLine(failure);

        text.AppendLine().AppendLine("By what the app was doing (worst wait, how many times, total):");
        foreach (var group in stalls
                     .GroupBy(s => Activity(s.Doing))
                     .OrderByDescending(g => g.Max(s => s.Milliseconds)))
            text.AppendLine($"  {group.Max(s => s.Milliseconds) / 1000.0,6:F1} s  x{group.Count(),-4} {group.Sum(s => s.Milliseconds) / 1000.0,6:F1} s   {group.Key}");

        text.AppendLine().AppendLine("Every wait, longest first:");
        foreach (Stall stall in stalls.OrderByDescending(s => s.Milliseconds))
            text.AppendLine($"  {stall.Milliseconds / 1000.0,6:F2} s  at {stall.At:mm\\:ss}   {stall.Doing}");
        return text.ToString();
    }

    /// <summary>"Applications: selecting Firefox" becomes "Applications: selecting", so similar steps are counted together.</summary>
    private static string Activity(string doing)
    {
        foreach (string marker in new[] { ": selecting ", ": typing ", ": who has ", ": inspecting ", ": platform ", ": category ", ": showing ", ": opening ", ": next after " })
        {
            int at = doing.IndexOf(marker, StringComparison.Ordinal);
            if (at >= 0 && marker != ": opening ") return doing[..(at + marker.Length - 1)];
        }
        return doing;
    }
}
