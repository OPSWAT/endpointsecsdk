using Avalonia.Controls;
using Avalonia.Input;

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
}
