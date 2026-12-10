using System.Windows.Input;
using Avalonia.Threading;

namespace Sts2Launcher.App;

/// <summary>
/// Same behaviour as the Windows app's command class. Avalonia has no CommandManager, so every command listens to one
/// shared "check again" signal, raised after input and when view models change.
/// </summary>
public sealed class RelayCommand : ICommand
{
    private static int _queued;
    private readonly Action<object?> _execute;
    private readonly Func<object?, bool>? _canExecute;

    public RelayCommand(Action execute, Func<bool>? canExecute = null)
        : this(_ => execute(), canExecute == null ? null : _ => canExecute())
    {
    }

    public RelayCommand(Action<object?> execute, Func<object?, bool>? canExecute = null)
    {
        _execute = execute;
        _canExecute = canExecute;
    }

    private static event EventHandler? RequerySuggested;

    /// <summary>Safe from any thread; many requests in a row become one check.</summary>
    public static void RequeryAll()
    {
        if (Interlocked.Exchange(ref _queued, 1) == 1) return;
        Dispatcher.UIThread.Post(() =>
        {
            Interlocked.Exchange(ref _queued, 0);
            RequerySuggested?.Invoke(null, EventArgs.Empty);
        }, DispatcherPriority.Background);
    }

    public event EventHandler? CanExecuteChanged
    {
        add => RequerySuggested += value;
        remove => RequerySuggested -= value;
    }

    public bool CanExecute(object? parameter) => _canExecute?.Invoke(parameter) ?? true;

    public void Execute(object? parameter)
    {
        _execute(parameter);
        RequeryAll();
    }
}
