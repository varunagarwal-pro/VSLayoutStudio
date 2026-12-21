using System.ComponentModel;
using System.Runtime.CompilerServices;
using System.Windows.Input;
using VSLayoutStudio.Core.Operations;

namespace VSLayoutStudio.UI.ViewModels;

public abstract class ObservableObject : INotifyPropertyChanged
{
    public event PropertyChangedEventHandler? PropertyChanged;

    protected bool SetProperty<T>(ref T field, T value, [CallerMemberName] string? propertyName = null)
    {
        if (EqualityComparer<T>.Default.Equals(field, value))
        {
            return false;
        }

        field = value;
        OnPropertyChanged(propertyName);
        return true;
    }

    protected void OnPropertyChanged([CallerMemberName] string? propertyName = null) =>
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(propertyName));
}

public sealed class RelayCommand(Action execute, Func<bool>? canExecute = null) : ICommand
{
    public event EventHandler? CanExecuteChanged
    {
        add => CommandManager.RequerySuggested += value;
        remove => CommandManager.RequerySuggested -= value;
    }

    public bool CanExecute(object? parameter) => canExecute?.Invoke() ?? true;

    public void Execute(object? parameter) => execute();

    public static void RaiseCanExecuteChanged() => CommandManager.InvalidateRequerySuggested();
}

/// <summary>
/// Re-entrancy-safe async command preventing accidental double-click races on buttons
/// and catching unhandled exceptions so async void execution never crashes the UI process.
/// </summary>
public sealed class AsyncRelayCommand(
    Func<Task> executeAsync,
    Func<bool>? canExecute = null,
    Action<Exception>? onError = null) : ICommand
{
    private int _isExecuting;

    public event EventHandler? CanExecuteChanged
    {
        add => CommandManager.RequerySuggested += value;
        remove => CommandManager.RequerySuggested -= value;
    }

    public bool CanExecute(object? parameter) =>
        Volatile.Read(ref _isExecuting) == 0 && (canExecute?.Invoke() ?? true);

    public async void Execute(object? parameter)
    {
        if (Interlocked.Exchange(ref _isExecuting, 1) != 0)
        {
            return;
        }

        CommandManager.InvalidateRequerySuggested();
        try
        {
            await executeAsync();
        }
        catch (Exception ex)
        {
            _ = CrashLogger.WriteCrashLog("AsyncRelayCommand.Execute", ex);
            onError?.Invoke(ex);
        }
        finally
        {
            Volatile.Write(ref _isExecuting, 0);
            CommandManager.InvalidateRequerySuggested();
        }
    }
}
