using System.Reflection;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Logging;
using Avalonia.Media.Imaging;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Oesis.Showcase.ViewModels;
using Oesis.Showcase.Views;

namespace Oesis.Showcase;

/// <summary>
/// The end-to-end test of the app, the same on Windows, macOS and Linux:
///
///   OesisShowcase --self-test results-folder
///
/// It opens the real window, waits for the scan, visits every page the way a person would,
/// and writes down what it sees ("observations"): how many rows each page has, which SDK calls
/// failed, whether the page drew anything, any text that looks broken, any binding error.
/// The observations are then compared with the expected results for this platform
/// (SelfTest/Expected/windows.json, macos.json, linux.json), because the SDK does not support
/// the same things everywhere: for example there is no security score on Linux.
///
/// The results folder gets report.txt (read this), report.json, a picture of every page and the
/// text of every page. The exit code is 0 when every check passed, 1 when one failed and 2 when
/// the test could not run.
///
/// Nothing is installed, removed, rolled back or changed: the test only reads. The one console
/// request it sends is GetOSInfo (method 1).
/// </summary>
internal static class SelfTest
{
    private const string Flag = "--self-test";

    public static bool Requested(string[] args) => Array.IndexOf(args, Flag) >= 0;

    public static void RunIfRequested(IClassicDesktopStyleApplicationLifetime desktop, MainViewModel viewModel)
    {
        string[] args = desktop.Args ?? [];
        if (!Requested(args)) return;

        string folder = ValueAfter(args, Flag) ?? "self-test-results";
        string? expectedFile = ValueAfter(args, "--expected");
        Directory.CreateDirectory(folder);

        var run = new Run(desktop, viewModel, folder, expectedFile);
        run.Start();
    }

    private static string? ValueAfter(string[] args, string flag)
    {
        int at = Array.IndexOf(args, flag);
        return at >= 0 && at + 1 < args.Length && !args[at + 1].StartsWith("--", StringComparison.Ordinal) ? args[at + 1] : null;
    }

    public static string PlatformName =>
        OperatingSystem.IsWindows() ? "windows" : OperatingSystem.IsMacOS() ? "macos" : "linux";

    private sealed class Run(IClassicDesktopStyleApplicationLifetime desktop, MainViewModel vm, string folder, string? expectedFile)
    {
        private static readonly TimeSpan ScanTimeout = TimeSpan.FromMinutes(30);

        private readonly JsonObject _observed = [];
        private readonly JsonObject _pageText = [];
        private readonly List<string> _uiProblems = [];
        private readonly List<string> _cutOffHeadings = [];
        private readonly List<string> _exceptions = [];
        private readonly CapturingLogSink _log = new(Logger.Sink);
        private bool _started;

        public void Start()
        {
            Logger.Sink = _log;
            Dispatcher.UIThread.UnhandledException += (_, e) => { _exceptions.Add("UI thread: " + e.Exception); e.Handled = true; };
            TaskScheduler.UnobservedTaskException += (_, e) => { _exceptions.Add("Background task: " + e.Exception); e.SetObserved(); };

            vm.ScanFinished += () =>
            {
                if (_started) return;
                _started = true;

                // A scan that could not start (no SDK, no licence) leaves every page empty. Report
                // what the app says is wrong: nothing was scanned, so nothing was assessed.
                if (vm.HasProblem && vm.ProductCount == 0)
                {
                    Finish(2, "NOT ASSESSED: the scan could not start, so no page was checked.\n" + vm.Problem);
                    return;
                }
                _ = RunAndExitAsync();
            };

            DispatcherTimer.RunOnce(() =>
            {
                if (_started) return;
                _started = true;
                Finish(2, $"The scan did not finish within {ScanTimeout.TotalMinutes:F0} minutes. Status: {vm.Status}");
            }, ScanTimeout);
        }

        private async Task RunAndExitAsync()
        {
            try
            {
                await VisitEveryPageAsync();
                Observe("ui.problems", _uiProblems);
                Observe("ui.cutOffColumnHeadings", _cutOffHeadings.Distinct().ToList());
                Observe("ui.bindingErrors", _log.Messages.Distinct().ToList());
                Observe("app.unhandledExceptions", _exceptions.Select(FirstLine).ToList());

                (int failed, string report) = Evaluate();
                Finish(failed == 0 ? 0 : 1, report);
            }
            catch (Exception problem)
            {
                Finish(2, "The self-test itself failed:\n" + problem);
            }
        }

        // ---- Visiting the pages ---------------------------------------------------------

        private async Task VisitEveryPageAsync()
        {
            Window window = desktop.MainWindow!;

            // The catalogue files load on their own thread; the catalog pages need them.
            await WaitUntilAsync(() => vm.PostureCatalog.Count > 0 || (vm.HasCatalogMessage && !vm.CatalogMessage.StartsWith("Reading", StringComparison.Ordinal)), 180);

            // "Scan finished" is announced a moment before the last results reach the screen, so wait
            // until the numbers stop changing.
            Observe("scan.resultsReadyWhenAnnounced", vm.ProductCount > 0 && Signature() == await SettledSignatureAsync());
            ObserveScan();

            foreach (string page in vm.Pages)
            {
                int logBefore = _log.Messages.Count;
                vm.SelectedPage = page;
                await PreparePageAsync(page);
                await Task.Delay(800); // let the page lay out and draw

                CheckPage(window, page);
                SavePicture(window, FileName(page) + ".png");
                foreach (string message in _log.Messages.Skip(logBefore).Distinct())
                    _uiProblems.Add($"{page}: Avalonia logged: {message}");
            }

            // The SDK inspector, opened from a finding.
            if (vm.AllCves.FirstOrDefault() is { } finding)
            {
                vm.SelectedPage = "Vulnerabilities";
                vm.SelectedCve = finding;
                vm.InspectCveCommand.Execute(finding);
                await Task.Delay(900);
                Observe("inspector.opensFromFinding", vm.ShowCalls && vm.HasSelectedCall);
                Observe("inspector.hasText", vm.InspectorText.Length > 0);
                SavePicture(window, "finding-inspector.png");
                vm.ShowCalls = false;
            }

            File.WriteAllText(Path.Combine(folder, "page-text.json"), _pageText.ToJsonString(Indented));
        }

        /// <summary>What a person would do on the page before looking at it: pick a row, type a search.</summary>
        private async Task PreparePageAsync(string page)
        {
            switch (page)
            {
                case "Applications":
                    vm.SelectedProduct = vm.VisibleProducts.FirstOrDefault(p => p.HasCves) ?? vm.VisibleProducts.FirstOrDefault();
                    Observe("applications.visible", vm.VisibleProducts.Count);
                    Observe("applications.cvesNotAssessed", vm.Products.Where(p => p.CveProblem is not null).Select(p => p.Name).ToList());
                    Observe("applications.detailsShown", vm.HasSelectedProduct);
                    Observe("applications.selectedReplyShown", vm.HasSelectedProduct && vm.SelectedProductJson.Length > 0);
                    break;

                case "Vulnerabilities":
                    vm.SelectedCve = vm.AllCves.FirstOrDefault();
                    Observe("vulnerabilities.detailsShown", vm.HasSelectedCve);
                    break;

                case "Posture Catalog":
                    Observe("postureCatalog.platformFilter", vm.CatalogPlatform);
                    Observe("postureCatalog.rows", vm.PostureCatalog.Count);
                    Observe("postureCatalog.products", vm.PostureProductCount);
                    vm.SelectedPostureEntry = vm.PostureCatalog.FirstOrDefault();
                    Observe("postureCatalog.detailsShown", vm.HasSelectedPostureEntry);
                    Observe("catalog.message", vm.CatalogMessage);
                    break;

                case "Patch Catalog":
                    Observe("patchCatalog.rows", vm.VapmCatalog.Count);
                    Observe("patchCatalog.cveDetection", vm.VapmCveCount);
                    Observe("patchCatalog.automaticPatch", vm.VapmAutoPatchCount);
                    Observe("patchCatalog.appRemover", vm.VapmAppRemoverCount);
                    vm.SelectedVapmEntry = vm.VapmCatalog.FirstOrDefault();
                    Observe("patchCatalog.detailsShown", vm.HasSelectedVapmEntry);
                    break;

                case "Vulnerability Catalog":
                    await vm.LoadCveCatalogAsync();
                    Observe("vulnerabilityCatalog.message", vm.CveCatalogMessage);
                    Observe("vulnerabilityCatalog.total", vm.CveCatalogTotal);
                    vm.CveCatalogSearch = "CVE-2017-5638"; // Apache Struts, in every catalogue build
                    await vm.SearchesSettled;
                    await Task.Delay(300);
                    Observe("vulnerabilityCatalog.searchFinds", vm.CveCatalogShown);
                    vm.SelectedCatalogCve = vm.CveCatalog.FirstOrDefault();
                    Observe("vulnerabilityCatalog.detailsShown", vm.HasSelectedCatalogCve);
                    break;

                case "AppRemover":
                    Observe("appRemover.rows", vm.RemovalRows.Count);
                    Observe("appRemover.removable", vm.RemovableCount);
                    vm.SelectedRemoval = vm.RemovalRows.FirstOrDefault();
                    break;

                case "Console":
                    await SendReadOnlyConsoleRequestAsync();
                    break;

                case "Logs":
                    await vm.SearchesSettled;
                    await Task.Delay(300);
                    Observe("logs.hasText", vm.LogText.Length > 0);
                    break;
            }
        }

        /// <summary>Sends GetOSInfo (method 1) from the console, the way the Send button does.</summary>
        private async Task SendReadOnlyConsoleRequestAsync()
        {
            Observe("console.categories", vm.ConsoleCategories.Count);
            Observe("console.methodsListed", vm.ConsoleMethods.Count);

            string before = vm.ConsoleResponse;
            vm.ConsoleRequest = """{ "input": { "method": 1 } }""";
            vm.SendCommand.Execute(null);
            // The operating-system scan runs after the main scan and the SDK answers one call at
            // a time, so this request can wait a few minutes behind it.
            await WaitUntilAsync(() => vm.ConsoleResponse != before || vm.ConsoleConfirming, 300);

            if (vm.ConsoleConfirming)
            {
                // Must not happen for a read-only method. Do not run it; say so.
                vm.CancelConsoleCommand.Execute(null);
                Observe("console.getOsInfo", "asked for confirmation");
                return;
            }
            Match code = Regex.Match(vm.ConsoleResponse, @"Return code (-?\d+)");
            Observe("console.getOsInfo", code.Success ? "return code " + code.Groups[1].Value : FirstLine(vm.ConsoleResponse));
        }

        private string Signature() =>
            $"{vm.ProductCount}/{vm.VulnerableCount}/{vm.CveCount}/{vm.UpdateCount}/{vm.Calls.Count}/{vm.ComplianceControls.Count}/{vm.RemovalRows.Count}";

        /// <summary>Waits until the scan's numbers have been the same for a second and a half.</summary>
        private async Task<string> SettledSignatureAsync()
        {
            string last = "";
            int same = 0;
            for (int i = 0; i < 300 && same < 6; i++)
            {
                await Dispatcher.UIThread.InvokeAsync(() => { }, DispatcherPriority.ContextIdle);
                await Task.Delay(250);
                string now = Signature();
                same = now == last ? same + 1 : 0;
                last = now;
            }
            return last;
        }

        // ---- What the scan found --------------------------------------------------------

        private void ObserveScan()
        {
            Observe("app.problem", vm.Problem);
            Observe("app.status", vm.Status);
            Observe("app.pages", vm.Pages.Length);

            Observe("overview.endpointLabel", vm.EndpointLabel);
            Observe("overview.deviceTitleShown", vm.DeviceTitle.Length > 0);
            Observe("overview.hasScore", vm.HasScore);
            Observe("overview.scoreProblem", vm.ScoreProblem);
            Observe("overview.scoreMaximum", vm.ScoreMaximum);
            Observe("overview.scoreCategories", vm.ScoreCategories.Count);

            Observe("inventory.applications", vm.ProductCount);
            Observe("inventory.applicationsWithCves", vm.VulnerableCount);
            Observe("inventory.cves", vm.CveCount);
            Observe("inventory.updatesAvailable", vm.UpdateCount);

            Observe("compliance.controls", vm.ComplianceControls.Count);
            Observe("compliance.postureChecks", vm.PostureChecks.Count);
            Observe("accessPolicy.checks", vm.AccessChecks.Count);
            Observe("accessPolicy.decisions", vm.AccessDecisions.Count);
            Observe("accessPolicy.resources", vm.PolicyResources.Count);
            Observe("browsers.extensions", vm.Extensions.Count);
            Observe("location.found", vm.HasLocation);
            Observe("device.facts", vm.DeviceFacts.Count);
            Observe("device.hardwareGroups", vm.Hardware.Count);

            Observe("drivers.updates", vm.DriverPatches.Count);
            Observe("drivers.installed", vm.InstalledDrivers.Count);
            Observe("drivers.biosFacts", vm.BiosFacts.Count);
            Observe("drivers.message", vm.DriverMessage);

            Observe("build.components", vm.BuildComponents.Count);
            Observe("build.lastCheckedShown", vm.BuildLastChecked.Length > 0);
            Observe("build.licenceNoteShown", vm.LicenseNote.Length > 0);

            // Every SDK call of the scan that returned an error, as "method:code". The SDK does not
            // support every method on every platform, so each platform has its own expected list.
            Observe("sdk.calls", vm.Calls.Count);
            Observe("sdk.failedCalls", vm.Calls
                .Where(c => !c.Call.Succeeded)
                .Select(c => $"{c.Call.Method}:{c.Call.ReturnCode}")
                .Distinct().OrderBy(s => s, StringComparer.Ordinal).ToList());
        }

        // ---- Looking at a page ----------------------------------------------------------

        private static readonly Regex BrokenText = new(
            @"Oesis\.(Core|Showcase)\.|System\.[A-Z][A-Za-z]+(\.|`)|\{Binding|\bNaN\b|^\s*null\s*$|Avalonia\.[A-Z]",
            RegexOptions.Compiled);

        private void CheckPage(Window window, string page)
        {
            // The pages are the views in Oesis.Showcase.Views; a page may contain smaller views of its own.
            static bool IsView(Visual v) => v is UserControl and not CallsPanel && v.GetType().Namespace == typeof(OverviewPage).Namespace;
            List<UserControl> shown = window.GetVisualDescendants().OfType<UserControl>()
                .Where(c => IsView(c) && c.IsEffectivelyVisible && !c.GetVisualAncestors().Any(IsView))
                .ToList();

            if (shown.Count != 1)
            {
                _uiProblems.Add($"{page}: {shown.Count} pages are showing instead of 1 ({string.Join(", ", shown.Select(c => c.GetType().Name))})");
                if (shown.Count == 0) { _pageText[page] = new JsonArray(); return; }
            }

            UserControl view = shown[0];
            if (view.Bounds.Width < 200 || view.Bounds.Height < 200)
                _uiProblems.Add($"{page}: the page is only {view.Bounds.Width:F0} x {view.Bounds.Height:F0} pixels");

            List<string> texts = view.GetVisualDescendants().OfType<TextBlock>()
                .Where(t => t.IsEffectivelyVisible && !string.IsNullOrWhiteSpace(t.Text))
                .Select(t => t.Text!.Trim())
                .ToList();

            if (texts.Count < 3) _uiProblems.Add($"{page}: the page shows almost nothing ({texts.Count} pieces of text)");
            foreach (string text in texts.Where(t => BrokenText.IsMatch(t)).Distinct().Take(5))
                _uiProblems.Add($"{page}: text that looks like a programming error: \"{Shorten(text, 120)}\"");

            // A column heading that does not fit its column is cut off ("PRODI", "METHO").
            foreach (Control header in view.GetVisualDescendants().OfType<Control>()
                         .Where(c => c.GetType().Name == "DataGridColumnHeader" && c.IsEffectivelyVisible))
            {
                foreach (TextBlock heading in header.GetVisualDescendants().OfType<TextBlock>()
                             .Where(t => !string.IsNullOrWhiteSpace(t.Text)))
                {
                    double needed = heading.TextLayout.WidthIncludingTrailingWhitespace;
                    double given = Math.Min(heading.Bounds.Width, header.Bounds.Width);
                    if (needed > given + 1.5) _cutOffHeadings.Add($"{page}: {heading.Text!.Trim()}");
                }
            }

            if (page == "Overview")
            {
                // The numbers drawn on the page must be the numbers of the scan.
                CheckShown(page, texts, "Recognized apps", vm.ProductCount);
                CheckShown(page, texts, "Apps with CVEs", vm.VulnerableCount);
                CheckShown(page, texts, "Known CVEs", vm.CveCount);
                CheckShown(page, texts, "Available updates", vm.UpdateCount);
            }

            var saved = new JsonArray();
            foreach (string text in texts.Distinct().Take(400)) saved.Add((JsonNode)Shorten(text, 300));
            _pageText[page] = saved;
            Observe("text." + page, string.Join("\n", texts.Distinct()));
        }

        /// <summary>A number is drawn just above its label: check it is the one the scan has.</summary>
        private void CheckShown(string page, List<string> texts, string label, int value)
        {
            int at = texts.IndexOf(label);
            if (at < 1) { _uiProblems.Add($"{page}: the label \"{label}\" is not on the page"); return; }
            if (texts[at - 1] != value.ToString())
                _uiProblems.Add($"{page}: shows {texts[at - 1]} above \"{label}\" but the scan has {value}");
        }

        private void SavePicture(Window window, string name)
        {
            try
            {
                var size = new PixelSize(Math.Max(1, (int)window.Bounds.Width), Math.Max(1, (int)window.Bounds.Height));
                using var bitmap = new RenderTargetBitmap(size, new Vector(96, 96));
                bitmap.Render(window);
                bitmap.Save(Path.Combine(folder, name));
            }
            catch (Exception problem)
            {
                _uiProblems.Add($"{name}: the picture could not be saved: {problem.Message}");
            }
        }

        // ---- Comparing with the expected results ----------------------------------------

        private (int Failed, string Report) Evaluate()
        {
            (JsonObject expected, string source) = LoadExpected();
            var lines = new StringBuilder();
            var results = new JsonArray();
            int passed = 0, failed = 0;

            lines.AppendLine($"OESIS Explorer self-test  ·  {PlatformName}  ·  {DateTime.Now:yyyy-MM-dd HH:mm}");
            lines.AppendLine($"Expected results: {source}");
            if (expected["verified"]?.ToString() is { Length: > 0 } verified) lines.AppendLine($"Verified: {verified}");
            lines.AppendLine();

            var checkedIds = new HashSet<string>();
            foreach (JsonNode? node in expected["checks"]?.AsArray() ?? [])
            {
                if (node is not JsonObject check || check["id"]?.ToString() is not { } id) continue;
                checkedIds.Add(id);
                string? why = Expectation.Failure(check, _observed.TryGetPropertyValue(id, out JsonNode? value) ? value : null, _observed.ContainsKey(id));
                string note = check["note"]?.ToString() is { Length: > 0 } n ? $"   ({n})" : "";

                if (why is null) { passed++; lines.AppendLine($"  pass  {id}{note}"); }
                else { failed++; lines.AppendLine($"  FAIL  {id}: {why}{note}"); }

                results.Add((JsonNode)new JsonObject { ["id"] = id, ["passed"] = why is null, ["problem"] = why, ["note"] = check["note"]?.DeepClone() });
            }

            lines.AppendLine();
            lines.AppendLine(failed == 0 ? $"PASSED: {passed} checks." : $"FAILED: {failed} of {passed + failed} checks.");

            List<string> uncovered = _observed.Select(o => o.Key).Where(k => !checkedIds.Contains(k) && !k.StartsWith("text.", StringComparison.Ordinal)).ToList();
            if (uncovered.Count > 0)
            {
                lines.AppendLine();
                lines.AppendLine("Observed but not checked on this platform:");
                foreach (string id in uncovered) lines.AppendLine($"  {id} = {Shorten(_observed[id]?.ToJsonString() ?? "null", 160)}");
            }

            var report = new JsonObject
            {
                ["platform"] = PlatformName,
                ["os"] = System.Runtime.InteropServices.RuntimeInformation.OSDescription,
                ["when"] = DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss"),
                ["expected"] = source,
                ["passed"] = passed,
                ["failed"] = failed,
                ["checks"] = results,
                ["observed"] = _observed.DeepClone(),
            };
            File.WriteAllText(Path.Combine(folder, "report.json"), report.ToJsonString(Indented));
            return (failed, lines.ToString());
        }

        private (JsonObject Expected, string Source) LoadExpected()
        {
            if (expectedFile is not null)
                return (JsonNode.Parse(File.ReadAllText(expectedFile), documentOptions: Lenient)!.AsObject(), expectedFile);

            string resource = $"Oesis.Showcase.SelfTest.Expected.{PlatformName}.json";
            using Stream stream = Assembly.GetExecutingAssembly().GetManifestResourceStream(resource)
                ?? throw new InvalidOperationException($"The expected results for this platform are not built into the app ({resource}).");
            using var reader = new StreamReader(stream);
            return (JsonNode.Parse(reader.ReadToEnd(), documentOptions: Lenient)!.AsObject(), $"SelfTest/Expected/{PlatformName}.json (built in)");
        }

        // ---- Helpers --------------------------------------------------------------------

        private static readonly JsonSerializerOptions Indented = new()
        {
            WriteIndented = true,
            Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
        };
        private static readonly JsonDocumentOptions Lenient = new() { CommentHandling = JsonCommentHandling.Skip, AllowTrailingCommas = true };

        private void Observe(string id, bool value) => _observed[id] = value;
        private void Observe(string id, int value) => _observed[id] = value;
        private void Observe(string id, string value) => _observed[id] = value;
        private void Observe(string id, IReadOnlyList<string> values)
        {
            var array = new JsonArray();
            foreach (string value in values) array.Add((JsonNode)value);
            _observed[id] = array;
        }

        private static async Task WaitUntilAsync(Func<bool> done, int seconds)
        {
            DateTime until = DateTime.UtcNow.AddSeconds(seconds);
            while (!done() && DateTime.UtcNow < until) await Task.Delay(200);
        }

        private void Finish(int exitCode, string report)
        {
            try
            {
                File.WriteAllText(Path.Combine(folder, "report.txt"), report);
                Console.WriteLine(report);
                Console.WriteLine($"Results folder: {Path.GetFullPath(folder)}");
            }
            catch (IOException) { /* the exit code still says what happened */ }

            Dispatcher.UIThread.Post(() => desktop.Shutdown(exitCode));
        }

        private static string FileName(string page) => page.ToLowerInvariant().Replace(' ', '-');
        private static string FirstLine(string text) => Shorten(text.Split('\n')[0].Trim(), 300);
        private static string Shorten(string text, int length) => text.Length <= length ? text : text[..length] + "…";
    }

    /// <summary>
    /// One line of an expected-results file, for example { "id": "inventory.applications", "min": 1 }.
    /// A check may combine several conditions; all must hold.
    ///
    ///   equals       the value is exactly this (a number, true/false, text, or a list)
    ///   min, max     the number is at least / at most this
    ///   contains     the text contains this text, or the list contains this item
    ///   notContains  the opposite
    ///   matches      the text matches this regular expression
    ///   includes     the list contains every one of these items
    ///   subsetOf     the list contains nothing outside these items
    ///   note         free text, printed next to the result
    /// </summary>
    internal static class Expectation
    {
        public static string? Failure(JsonObject check, JsonNode? value, bool wasObserved)
        {
            if (!wasObserved) return "the test did not observe this value";
            string shown = Show(value);

            foreach (KeyValuePair<string, JsonNode?> rule in check)
            {
                JsonNode? want = rule.Value;
                switch (rule.Key)
                {
                    case "id" or "note":
                        break;

                    case "equals":
                        if (!JsonNode.DeepEquals(value, want)) return $"expected {Show(want)}, found {shown}";
                        break;

                    case "min":
                        if (Number(value) is not { } low || low < Number(want)) return $"expected at least {Show(want)}, found {shown}";
                        break;

                    case "max":
                        if (Number(value) is not { } high || high > Number(want)) return $"expected at most {Show(want)}, found {shown}";
                        break;

                    case "contains":
                        if (!Contains(value, want)) return $"expected it to contain {Show(want)}, found {shown}";
                        break;

                    case "notContains":
                        if (Contains(value, want)) return $"expected it not to contain {Show(want)}, found {shown}";
                        break;

                    case "matches":
                        if (value is not JsonValue || !Regex.IsMatch(value.ToString(), want?.ToString() ?? "")) return $"expected it to match {Show(want)}, found {shown}";
                        break;

                    case "includes":
                        List<string> missing = Items(want).Except(Items(value)).ToList();
                        if (missing.Count > 0) return $"missing {string.Join(", ", missing)}; found {shown}";
                        break;

                    case "subsetOf":
                        List<string> extra = Items(value).Except(Items(want)).ToList();
                        if (extra.Count > 0) return $"not expected: {string.Join(", ", extra)}";
                        break;

                    default:
                        return $"the expected-results file uses an unknown rule \"{rule.Key}\"";
                }
            }
            return null;
        }

        private static double? Number(JsonNode? node) =>
            node is JsonValue && double.TryParse(node.ToString(), System.Globalization.NumberStyles.Float,
                System.Globalization.CultureInfo.InvariantCulture, out double number) ? number : null;

        private static bool Contains(JsonNode? value, JsonNode? want) => value switch
        {
            JsonArray array => Items(array).Contains(want?.ToString() ?? ""),
            JsonValue text => text.ToString().Contains(want?.ToString() ?? "", StringComparison.Ordinal),
            _ => false,
        };

        private static List<string> Items(JsonNode? node) =>
            node is JsonArray array ? array.Select(i => i?.ToString() ?? "").ToList() : [];

        private static string Show(JsonNode? node)
        {
            string text = node?.ToJsonString(new JsonSerializerOptions { Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping }) ?? "nothing";
            return text.Length <= 200 ? text : text[..200] + "…";
        }
    }

    /// <summary>Keeps the warnings and errors Avalonia logs (a broken binding is one), and passes everything on.</summary>
    private sealed class CapturingLogSink(ILogSink? next) : ILogSink
    {
        public List<string> Messages { get; } = [];

        public bool IsEnabled(LogEventLevel level, string area) =>
            level >= LogEventLevel.Warning || next?.IsEnabled(level, area) == true;

        public void Log(LogEventLevel level, string area, object? source, string messageTemplate)
        {
            Keep(level, area, source, messageTemplate, []);
            if (next?.IsEnabled(level, area) == true) next.Log(level, area, source, messageTemplate);
        }

        public void Log(LogEventLevel level, string area, object? source, string messageTemplate, params object?[] propertyValues)
        {
            Keep(level, area, source, messageTemplate, propertyValues);
            if (next?.IsEnabled(level, area) == true) next.Log(level, area, source, messageTemplate, propertyValues);
        }

        private void Keep(LogEventLevel level, string area, object? source, string template, object?[] values)
        {
            if (level < LogEventLevel.Warning) return;
            int used = 0;
            string message = Regex.Replace(template, @"\{[^}]+\}", _ => used < values.Length ? values[used++]?.ToString() ?? "null" : "?");
            lock (Messages) Messages.Add($"[{area}] {message}" + (source is null ? "" : $" ({source.GetType().Name})"));
        }
    }
}
