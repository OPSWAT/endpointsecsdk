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
    public static void RunIfRequested(IClassicDesktopStyleApplicationLifetime desktop, MainViewModel viewModel)
    {
        string[] args = desktop.Args ?? [];
        int at = Array.IndexOf(args, "--screenshots");
        if (at < 0 || at + 1 >= args.Length) return;

        string folder = args[at + 1];
        Directory.CreateDirectory(folder);

        // A picture a few seconds after opening, to show what the saved scan gives before the new one is done.
        DispatcherTimer.RunOnce(() =>
        {
            var early = desktop.MainWindow!;
            using var picture = new RenderTargetBitmap(
                new PixelSize((int)early.Bounds.Width, (int)early.Bounds.Height), new Vector(96, 96));
            picture.Render(early);
            picture.Save(Path.Combine(folder, "at-launch.png"));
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
                    // Watch: wait for the first live re-check of the security products.
                    viewModel.WatchPosture = true;
                    for (int waited = 0; waited < 90 && !viewModel.WatchStatus.Contains("last checked"); waited++) await Task.Delay(1000);
                    viewModel.WatchPosture = false;
                }
                if (page == "Endpoint Detection") await viewModel.RunEndpointDetectionAsync();
                if (page == "Centralized Detection") await viewModel.RunCentralDetectionAsync();
                if (page == "Fleet")
                {
                    await viewModel.MatchFleetAsync(addSamples: true);
                    viewModel.SelectedFleetCve = viewModel.FleetCves.FirstOrDefault();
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
