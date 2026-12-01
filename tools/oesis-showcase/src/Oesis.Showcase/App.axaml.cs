using Avalonia;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Markup.Xaml;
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

            var viewModel = new MainViewModel();
            desktop.MainWindow = new MainWindow { DataContext = viewModel };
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
}
