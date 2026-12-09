using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Platform.Storage;
using Oesis.Showcase.ViewModels;

namespace Oesis.Showcase.Views;

// The pages have almost no code of their own: the layout is in each .axaml file and the
// data comes from MainViewModel. These classes only load that layout.

public partial class OverviewPage : UserControl
{
    public OverviewPage()
    {
        InitializeComponent();
        // The laptop artwork is decoration: hide it when the page is narrow so the text keeps its room.
        SizeChanged += (_, size) => Artwork.IsVisible = size.NewSize.Width >= 900;
    }
}

public partial class CompliancePage : UserControl { public CompliancePage() => InitializeComponent(); }

public partial class AccessPolicyPage : UserControl
{
    public AccessPolicyPage()
    {
        InitializeComponent();
        // On a narrow page each resource's verdict moves from beside its requirements to just
        // below them (the "narrow" styles in the .axaml), so it is never pushed off screen.
        SizeChanged += (_, size) => Classes.Set("narrow", size.NewSize.Width < 1120);
    }
}

public partial class VapmCatalogPage : UserControl { public VapmCatalogPage() => InitializeComponent(); }

public partial class PostureCatalogPage : UserControl { public PostureCatalogPage() => InitializeComponent(); }

public partial class VulnerabilitiesPage : UserControl { public VulnerabilitiesPage() => InitializeComponent(); }

public partial class EndpointDetectionPage : UserControl { public EndpointDetectionPage() => InitializeComponent(); }

public partial class CentralizedDetectionPage : UserControl { public CentralizedDetectionPage() => InitializeComponent(); }

/// <summary>The list of steps on the detection pages. Steps is the list to show.</summary>
public partial class StepList : UserControl
{
    public static readonly Avalonia.StyledProperty<System.Collections.IEnumerable?> StepsProperty =
        Avalonia.AvaloniaProperty.Register<StepList, System.Collections.IEnumerable?>(nameof(Steps));

    public System.Collections.IEnumerable? Steps { get => GetValue(StepsProperty); set => SetValue(StepsProperty, value); }

    public StepList() => InitializeComponent();

    protected override void OnPropertyChanged(Avalonia.AvaloniaPropertyChangedEventArgs change)
    {
        base.OnPropertyChanged(change);
        if (change.Property == StepsProperty) List.ItemsSource = Steps;
    }
}

public partial class BrowsersPage : UserControl { public BrowsersPage() => InitializeComponent(); }

public partial class DriversPage : UserControl { public DriversPage() => InitializeComponent(); }

public partial class LocationPage : UserControl { public LocationPage() => InitializeComponent(); }

public partial class DevicePage : UserControl { public DevicePage() => InitializeComponent(); }

public partial class BuildPage : UserControl
{
    public BuildPage() => InitializeComponent();

    /// <summary>"Copy sizing sheet": the files, sizes and update schedule for the ticked modules, as text.</summary>
    private async void CopySizingSheet(object? sender, RoutedEventArgs e)
    {
        if (DataContext is not MainViewModel viewModel || TopLevel.GetTopLevel(this)?.Clipboard is not { } clipboard) return;
        await clipboard.SetTextAsync(viewModel.SizingSheet);
        if (sender is Button button) button.Content = "Copied";
    }
}

public partial class AppRemoverPage : UserControl { public AppRemoverPage() => InitializeComponent(); }

public partial class VulnerabilityCatalogPage : UserControl { public VulnerabilityCatalogPage() => InitializeComponent(); }

public partial class LogsPage : UserControl { public LogsPage() => InitializeComponent(); }

public partial class ConsolePage : UserControl { public ConsolePage() => InitializeComponent(); }

public partial class CallsPanel : UserControl
{
    public CallsPanel() => InitializeComponent();

    /// <summary>"Copy as C#", "Python" or "C++": puts the selected call on the clipboard as code.</summary>
    private async void CopyAsCode(object? sender, RoutedEventArgs e)
    {
        if (DataContext is not MainViewModel viewModel || sender is not Button { Tag: string language }) return;
        if (TopLevel.GetTopLevel(this)?.Clipboard is not { } clipboard) return;

        await clipboard.SetTextAsync(viewModel.SelectedCallAsCode(language));
        Copied.Text = $"Copied as {language}. Copy as";
    }
}

public partial class OsPatchesPage : UserControl
{
    public OsPatchesPage() => InitializeComponent();

    /// <summary>One of the SDK's replies from the OS scan, as raw JSON in a dialog. The button's Tag says which.</summary>
    private async void ShowReply(object? sender, RoutedEventArgs e)
    {
        if (sender is not Button { Tag: string which }) return;
        if (DataContext is not MainViewModel viewModel || TopLevel.GetTopLevel(this) is not Window owner) return;
        await new CveJsonWindow { DataContext = viewModel.OsReply(which) }.ShowDialog(owner);
    }
}

/// <summary>The pop-out with one CVE as the SDK returned it, and a summary of what the reply includes.</summary>
public partial class CveJsonWindow : Window
{
    public CveJsonWindow() => InitializeComponent();

    private void CloseWindow(object? sender, RoutedEventArgs e) => Close();

    private async void CopyJson(object? sender, RoutedEventArgs e)
    {
        if (DataContext is not CveJsonView view || Clipboard is not { } clipboard) return;
        await clipboard.SetTextAsync(view.FullJson ?? view.Json);
        CopyButton.Content = "Copied";
    }
}

/// <summary>Help: what the app is, its pages, ways to use it in a product, and prompts for Claude.</summary>
public partial class HelpWindow : Window
{
    public HelpWindow()
    {
        InitializeComponent();
        DataContext = new HelpView();
    }

    /// <summary>Opens on one of the four tabs, counted from 0.</summary>
    public void ShowTab(int index) => Tabs.SelectedIndex = index;

    private void CloseWindow(object? sender, RoutedEventArgs e) => Close();

    private async void CopyPrompt(object? sender, RoutedEventArgs e)
    {
        if (sender is not Button { DataContext: HelpPrompt prompt } button || Clipboard is not { } clipboard) return;
        await clipboard.SetTextAsync(prompt.Text);
        button.Content = "Copied";
    }
}

public partial class ApplicationsPage : UserControl
{
    public ApplicationsPage() => InitializeComponent();

    /// <summary>An application's CVE count was clicked: show its whole GetProductVulnerability result in a dialog.</summary>
    private async void ShowProductJson(object? sender, RoutedEventArgs e)
    {
        if (sender is not Button { DataContext: ProductRow product }) return;
        if (DataContext is not MainViewModel viewModel || TopLevel.GetTopLevel(this) is not Window owner) return;

        CveJsonView view = await viewModel.ReadProductJsonAsync(product);
        await new CveJsonWindow { DataContext = view }.ShowDialog(owner);
    }

    /// <summary>A CVE in the list was clicked: show its raw JSON in a window of its own.</summary>
    private async void ShowCveJson(object? sender, SelectionChangedEventArgs e)
    {
        if (sender is not ListBox list || list.SelectedItem is not CveRow cve) return;
        if (DataContext is not MainViewModel viewModel || TopLevel.GetTopLevel(this) is not Window owner) return;

        list.SelectedItem = null; // so the same CVE can be clicked again
        CveJsonView view = await viewModel.ReadCveJsonAsync(cve);
        new CveJsonWindow { DataContext = view }.Show(owner);
    }

    /// <summary>"Export CSV": ask where to save, then write the applications list.</summary>
    private async void ExportCsv(object? sender, RoutedEventArgs e)
    {
        if (DataContext is not MainViewModel viewModel || TopLevel.GetTopLevel(this) is not { } window) return;

        IStorageFile? file = await window.StorageProvider.SaveFilePickerAsync(new FilePickerSaveOptions
        {
            Title = "Export applications",
            SuggestedFileName = "oesis-applications.csv",
            DefaultExtension = "csv",
        });
        if (file is null) return;

        await using Stream stream = await file.OpenWriteAsync();
        await using var writer = new StreamWriter(stream);
        await writer.WriteAsync(viewModel.BuildCsv());
    }
}
