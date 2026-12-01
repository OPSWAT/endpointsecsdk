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

/// <summary>
/// A list the UI watches that can take many items at once. Adding 1,300 CVEs one at a time makes
/// a table redraw 1,300 times and the window stop responding; AddRange tells it once.
/// </summary>
public sealed class BulkCollection<T> : System.Collections.ObjectModel.ObservableCollection<T>
{
    public void AddRange(IEnumerable<T> items)
    {
        int before = Count;
        foreach (T item in items) Items.Add(item); // Items is the plain list underneath: no notification
        if (Count == before) return;

        OnPropertyChanged(new PropertyChangedEventArgs(nameof(Count)));
        OnPropertyChanged(new PropertyChangedEventArgs("Item[]"));
        OnCollectionChanged(new System.Collections.Specialized.NotifyCollectionChangedEventArgs(
            System.Collections.Specialized.NotifyCollectionChangedAction.Reset));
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
