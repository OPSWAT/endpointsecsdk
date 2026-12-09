using Avalonia;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Media.Imaging;
using Avalonia.Threading;
using Oesis.Showcase.ViewModels;

namespace Oesis.Showcase;

/// <summary>
/// Saves a picture of every page once the scan has finished, then exits.
/// Used to check the UI on each platform: OesisShowcase --screenshots docs
/// </summary>
internal static class Screenshot
{
    private static void Save(Avalonia.Controls.Window window, string file)
    {
        using var bitmap = new RenderTargetBitmap(new PixelSize((int)window.Bounds.Width, (int)window.Bounds.Height), new Vector(96, 96));
        bitmap.Render(window);
        bitmap.Save(file);
    }

    /// <summary>
    /// Changes the Finance file share's requirements as a presenter would and records the verdict
    /// and reason shown beside them after each change (policy-check.txt and three pictures).
    /// Nothing is saved, and the ticks are put back.
    /// </summary>
    private static async Task CheckFinancePolicy(MainViewModel viewModel, Avalonia.Controls.Window window, string folder)
    {
        PolicyResourceRow? finance = viewModel.PolicyResources.FirstOrDefault(r => r.Name == "Finance file share");
        if (finance is null) return;
        var log = new System.Text.StringBuilder();
        Dictionary<string, bool> original = finance.Requirements.ToDictionary(r => r.Id, r => r.IsRequired);

        async Task Record(string step, string picture)
        {
            await Task.Delay(500);
            log.AppendLine(step);
            log.AppendLine($"  required: {string.Join(", ", finance.Requirements.Where(r => r.IsRequired).Select(r => $"{r.Name} {r.Mark}"))}");
            log.AppendLine($"  shown:    {finance.VerdictLine}");
            log.AppendLine($"  reason:   {finance.Reason}");
            log.AppendLine($"  status:   \"{viewModel.PolicyStatus}\" (empty means not saved)");
            log.AppendLine();
            using var bitmap = new RenderTargetBitmap(new PixelSize((int)window.Bounds.Width, (int)window.Bounds.Height), new Vector(96, 96));
            bitmap.Render(window);
            bitmap.Save(Path.Combine(folder, picture));
        }
        void Tick(string id, bool on) => finance.Requirements.First(r => r.Id == id).IsRequired = on;

        await Record("1. As the policy file has it", "policy-1-start.png");

        // A second requirement this device does not pass, if there is one, so two things block.
        RequirementToggle? second = finance.Requirements.FirstOrDefault(r =>
            !r.IsRequired && r.Id != "no_serious_vulnerabilities" && r.Check is { Status: not Oesis.Core.CheckStatus.Pass });
        if (second is not null)
        {
            second.IsRequired = true;
            await Record($"2. Also require \"{second.Name}\", which this device does not pass", "policy-2-two-blocking.png");
        }
        Tick("no_serious_vulnerabilities", false);
        await Record("3. Stop requiring \"No serious vulnerabilities\"" + (second is null ? "" : $": \"{second.Name}\" still blocks"), "policy-3-one-removed.png");
        if (second is not null)
        {
            second.IsRequired = false;
            await Record($"4. Stop requiring \"{second.Name}\" as well", "policy-4-both-removed.png");
        }

        foreach (RequirementToggle toggle in finance.Requirements) toggle.IsRequired = original[toggle.Id];
        await Record("5. Ticks put back", "policy-5-restored.png");
        File.WriteAllText(Path.Combine(folder, "policy-check.txt"), log.ToString());
    }

    public static void RunIfRequested(IClassicDesktopStyleApplicationLifetime desktop, MainViewModel viewModel)
    {
        string[] args = desktop.Args ?? [];
        int at = Array.IndexOf(args, "--screenshots");
        if (at < 0 || at + 1 >= args.Length) return;

        string folder = args[at + 1];
        Directory.CreateDirectory(folder);

        // "--size 1280x720" makes the window that size, to check the layout at a given resolution.
        int sizeAt = Array.IndexOf(args, "--size");
        if (sizeAt >= 0 && sizeAt + 1 < args.Length && args[sizeAt + 1].Split('x') is [var wide, var high] &&
            double.TryParse(wide, out double width) && double.TryParse(high, out double height))
        {
            desktop.MainWindow!.Width = width;
            desktop.MainWindow!.Height = height;
        }

        // A picture a few seconds after opening, to show what the saved scan gives before the new one is done.
        DispatcherTimer.RunOnce(() =>
        {
            var early = desktop.MainWindow!;
            using var picture = new RenderTargetBitmap(
                new PixelSize((int)early.Bounds.Width, (int)early.Bounds.Height), new Vector(96, 96));
            picture.Render(early);
            picture.Save(Path.Combine(folder, "at-launch.png"));
            // What the OS Patches page holds a few seconds after opening: the saved results, before any new scan.
            File.WriteAllText(Path.Combine(folder, "os-at-launch.txt"), viewModel.SystemName + " | missing " + viewModel.SystemMissingCount + ", installed " + viewModel.SystemInstalledCount + ", CVEs " + viewModel.SystemCveCount + " | " + viewModel.OsScanStatus);
        }, TimeSpan.FromSeconds(6));

        viewModel.ScanFinished += async () =>
        {
            var window = desktop.MainWindow!;
            foreach (string page in viewModel.Pages)
            {
                viewModel.SelectedPage = page;
                if (page == "Applications")
                    viewModel.SelectedProduct = viewModel.VisibleProducts.FirstOrDefault(p => p.CanInstall)
                        ?? viewModel.VisibleProducts.FirstOrDefault(p => p.HasCves);
                if (page == "Posture Catalog") viewModel.CatalogCategory = "Antimalware";
                if (page == "Patch Catalog") viewModel.CatalogCategory = "Browser";
                if (page == "Posture Catalog")
                    viewModel.SelectedPostureEntry = viewModel.PostureCatalog.FirstOrDefault(r => r.Name == "Windows Defender")
                        ?? viewModel.PostureCatalog.FirstOrDefault();
                if (page == "Patch Catalog")
                    viewModel.SelectedVapmEntry = viewModel.VapmCatalog.FirstOrDefault(r => r.Name == "Google Chrome")
                        ?? viewModel.VapmCatalog.FirstOrDefault();
                if (page == "Access policy")
                {
                    await CheckFinancePolicy(viewModel, window, folder);

                    // Watch: wait for the first live re-check of the security products.
                    viewModel.WatchPosture = true;
                    for (int waited = 0; waited < 90 && !viewModel.WatchStatus.Contains("last checked"); waited++) await Task.Delay(1000);
                    viewModel.WatchPosture = false;
                }
                if (page == "OS Patches")
                {
                    await viewModel.ScanOperatingSystemAsync();
                    File.WriteAllText(Path.Combine(folder, "os-patches.txt"),
                        $"{viewModel.SystemName} {viewModel.SystemVersion}\nupdater: {viewModel.SystemAgent} ({viewModel.SystemAgentDetail})\n" +
                        $"missing {viewModel.SystemMissingCount}, installed {viewModel.SystemInstalledCount}, CVEs {viewModel.SystemCveCount}\n" +
                        $"status: {viewModel.OsScanStatus}\n" +
                        string.Join("\n", viewModel.SystemPatches.Select(p => $"patch {p.Id}: {p.CveCount} CVEs [{string.Join(", ", p.Cves.Select(c => c.Id))}] {p.Title}")) + "\n" +
                        string.Join("\n", viewModel.SystemInstalled.Take(5).Select(p => $"installed {p.Id} | {p.Category} | {p.Title}")));
                }
                if (page is "Endpoint Detection" or "Centralized Detection")
                {
                    // The picture before a run, part-way through one, and (below, with the others) after it.
                    string name = page.ToLowerInvariant().Replace(' ', '-');
                    await Task.Delay(700);
                    Save(window, Path.Combine(folder, name + "-before.png"));

                    Task run = page == "Endpoint Detection" ? viewModel.RunEndpointDetectionAsync() : viewModel.RunCentralDetectionAsync();
                    await Task.Delay(4000);
                    Save(window, Path.Combine(folder, name + "-running.png"));
                    await run;
                }
                if (page == "Vulnerabilities")
                    viewModel.SelectedCve = viewModel.AllCves.FirstOrDefault();
                if (page == "AppRemover")
                    viewModel.SelectedRemoval = viewModel.RemovalRows.FirstOrDefault(r => r.CanRemove);
                if (page == "Vulnerability Catalog")
                {
                    await viewModel.LoadCveCatalogAsync();
                    viewModel.CveCatalogSearch = "CVE-2017-5638";
                    await viewModel.SearchesSettled;
                    viewModel.SelectedCatalogCve = viewModel.CveCatalog.FirstOrDefault();
                }
                if (page == "Console")
                {
                    viewModel.ConsoleProduct = viewModel.VisibleProducts.FirstOrDefault(p => p.HasCves) ?? viewModel.ConsoleProduct;
                    viewModel.SendCommand.Execute(null);
                    await Task.Delay(1500);
                }
                await Task.Delay(700); // let the page lay out and draw

                var size = new PixelSize((int)window.Bounds.Width, (int)window.Bounds.Height);
                using var bitmap = new RenderTargetBitmap(size, new Vector(96, 96));
                bitmap.Render(window);
                bitmap.Save(Path.Combine(folder, page.ToLowerInvariant().Replace(' ', '-') + ".png"));
            }

            // A finding with the SDK inspector open on the call that reported it.
            viewModel.SelectedPage = "Vulnerabilities";
            viewModel.SelectedCve = viewModel.AllCves.FirstOrDefault(c => c.State != "") ?? viewModel.AllCves.FirstOrDefault();
            if (viewModel.SelectedCve is { } finding) viewModel.InspectCveCommand.Execute(finding);
            await Task.Delay(1000);
            using (var inspected = new RenderTargetBitmap(
                       new PixelSize((int)window.Bounds.Width, (int)window.Bounds.Height), new Vector(96, 96)))
            {
                inspected.Render(window);
                inspected.Save(Path.Combine(folder, "finding-inspector.png"));
            }
            viewModel.ShowCalls = false;

            // The guided tour, at the stop that opens the SDK inspector, and the selected call as code.
            viewModel.StartTourCommand.Execute(null);
            for (int stop = 0; stop < 3; stop++) viewModel.TourNextCommand.Execute(null);
            await Task.Delay(1000);
            using (var tour = new RenderTargetBitmap(
                       new PixelSize((int)window.Bounds.Width, (int)window.Bounds.Height), new Vector(96, 96)))
            {
                tour.Render(window);
                tour.Save(Path.Combine(folder, "tour.png"));
            }
            File.WriteAllText(Path.Combine(folder, "call-as-code.txt"), string.Join(Environment.NewLine + Environment.NewLine,
                new[] { "C#", "Python", "C++" }.Select(language => viewModel.SelectedCallAsCode(language))));
            File.WriteAllText(Path.Combine(folder, "sizing-sheet.txt"), viewModel.SizingSheet);
            viewModel.EndTourCommand.Execute(null);
            viewModel.ShowCalls = false;

            // The Help window, one picture per tab.
            var help = new Views.HelpWindow();
            help.Show(window);
            foreach (var (tab, name) in new[] { "about", "pages", "ideas", "prompts" }.Index())
            {
                help.ShowTab(tab);
                await Task.Delay(700);
                using var picture = new RenderTargetBitmap(new PixelSize((int)help.Bounds.Width, (int)help.Bounds.Height), new Vector(96, 96));
                picture.Render(help);
                picture.Save(Path.Combine(folder, $"help-{name}.png"));
            }
            help.Close();

            // The pop-out with one CVE's raw JSON and the summary of what it includes.
            if (viewModel.AllCves.FirstOrDefault() is { } popped)
            {
                var popup = new Views.CveJsonWindow { DataContext = await viewModel.ReadCveJsonAsync(popped) };
                popup.Show(window);
                await Task.Delay(1500);
                using (var picture = new RenderTargetBitmap(
                           new PixelSize((int)popup.Bounds.Width, (int)popup.Bounds.Height), new Vector(96, 96)))
                {
                    picture.Render(popup);
                    picture.Save(Path.Combine(folder, "cve-json.png"));
                }
                popup.Close();
            }

            // The pop-up with an application's whole GetProductVulnerability result.
            if (viewModel.Products.OrderByDescending(p => p.CveCount).FirstOrDefault() is { } most)
            {
                var dialog = new Views.CveJsonWindow { DataContext = await viewModel.ReadProductJsonAsync(most) };
                dialog.Show(window);
                await Task.Delay(1500);
                using (var picture = new RenderTargetBitmap(
                           new PixelSize((int)dialog.Bounds.Width, (int)dialog.Bounds.Height), new Vector(96, 96)))
                {
                    picture.Render(dialog);
                    picture.Save(Path.Combine(folder, "product-json.png"));
                }
                dialog.Close();
            }

            // The SDK calls panel minimized.
            viewModel.SelectedPage = "Applications";
            viewModel.ShowCalls = false;
            await Task.Delay(900);
            using (var wide = new RenderTargetBitmap(
                       new PixelSize((int)window.Bounds.Width, (int)window.Bounds.Height), new Vector(96, 96)))
            {
                wide.Render(window);
                wide.Save(Path.Combine(folder, "panel-minimized.png"));
            }
            viewModel.ShowCalls = true;

            // The SDK debug log, searched.
            viewModel.SelectedPage = "Logs";
            viewModel.LogSearch = "GetFirewallState";
            await viewModel.SearchesSettled;
            await Task.Delay(900);
            using (var logs = new RenderTargetBitmap(
                       new PixelSize((int)window.Bounds.Width, (int)window.Bounds.Height), new Vector(96, 96)))
            {
                logs.Render(window);
                logs.Save(Path.Combine(folder, "logs-search.png"));
            }
            viewModel.SelectedPage = "Console";

            // One more of the console, showing another category. Nothing is run.
            viewModel.ConsoleCategory = Oesis.Core.Methods.Posture;
            viewModel.ConsoleMethod = viewModel.ConsoleMethods.First(m => m.Id == 1000);
            await Task.Delay(700);
            using (var extra = new RenderTargetBitmap(
                       new PixelSize((int)window.Bounds.Width, (int)window.Bounds.Height), new Vector(96, 96)))
            {
                extra.Render(window);
                extra.Save(Path.Combine(folder, "console-posture.png"));
            }
            File.WriteAllText(Path.Combine(folder, "applications.csv"), viewModel.BuildCsv());
            Dispatcher.UIThread.Post(() => desktop.Shutdown());
        };
    }
}
