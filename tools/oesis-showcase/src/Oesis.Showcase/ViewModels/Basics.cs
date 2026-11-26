using System.ComponentModel;
using System.Runtime.CompilerServices;
using System.Windows.Input;

namespace Oesis.Showcase.ViewModels;

/// <summary>Tells the UI when a property changes. The whole of "MVVM plumbing" in this app.</summary>
public abstract class ObservableObject : INotifyPropertyChanged
{
    public event PropertyChangedEventHandler? PropertyChanged;

    protected void Changed([CallerMemberName] string? property = null) =>
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(property));

    protected void Set<T>(ref T field, T value, [CallerMemberName] string? property = null)
    {
        if (EqualityComparer<T>.Default.Equals(field, value)) return;
        field = value;
        Changed(property);
    }
}

/// <summary>A button action that is told which item it was clicked for.</summary>
public sealed class RelayCommand<T>(Action<T> action) : ICommand where T : class
{
    public event EventHandler? CanExecuteChanged { add { } remove { } }
    public bool CanExecute(object? parameter) => true;
    public void Execute(object? parameter) { if (parameter is T item) action(item); }
}

/// <summary>A button action.</summary>
public sealed class RelayCommand(Action action) : ICommand
{
    public event EventHandler? CanExecuteChanged { add { } remove { } }
    public bool CanExecute(object? parameter) => true;
    public void Execute(object? parameter) => action();
}
