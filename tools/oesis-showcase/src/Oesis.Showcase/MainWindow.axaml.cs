using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;

namespace Oesis.Showcase;

public partial class MainWindow : Window
{
    public MainWindow()
    {
        InitializeComponent();

        // Ctrl+K puts the cursor in the page search box.
        KeyDown += (_, key) =>
        {
            if (key.Key == Key.K && key.KeyModifiers.HasFlag(KeyModifiers.Control))
            {
                PageSearch.Focus();
                key.Handled = true;
            }
        };
    }

    /// <summary>The Help button beside Scan.</summary>
    private void ShowHelp(object? sender, RoutedEventArgs e) => new Views.HelpWindow().Show(this);
}
