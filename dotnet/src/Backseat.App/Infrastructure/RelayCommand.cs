using System.Diagnostics;
using System.Windows.Input;

namespace Backseat.App.Infrastructure;

public sealed class RelayCommand : ICommand
{
    private readonly Action _execute;
    private readonly Func<bool>? _canExecute;
    private readonly Action<Exception>? _onError;

    public RelayCommand(Action execute, Func<bool>? canExecute = null, Action<Exception>? onError = null)
    {
        ArgumentNullException.ThrowIfNull(execute);
        _execute = execute;
        _canExecute = canExecute;
        _onError = onError;
    }

    public event EventHandler? CanExecuteChanged;

    public bool CanExecute(object? parameter) => _canExecute?.Invoke() ?? true;

    public void Execute(object? parameter)
    {
        try
        {
            _execute();
        }
        catch (Exception ex)
        {
            HandleError(ex);
        }
    }

    public void NotifyCanExecuteChanged()
    {
        CanExecuteChanged?.Invoke(this, EventArgs.Empty);
    }

    private void HandleError(Exception exception)
    {
        if (_onError is not null)
        {
            try
            {
                _onError(exception);
                return;
            }
            catch (Exception handlerException)
            {
                Trace.TraceError($"RelayCommand error handler failed: {handlerException}");
            }
        }

        Trace.TraceError($"RelayCommand execution failed: {exception}");
    }
}

public sealed class RelayCommand<T> : ICommand
{
    private readonly Action<T> _execute;
    private readonly Func<T, bool>? _canExecute;
    private readonly Action<Exception>? _onError;

    public RelayCommand(Action<T> execute, Func<T, bool>? canExecute = null, Action<Exception>? onError = null)
    {
        ArgumentNullException.ThrowIfNull(execute);
        _execute = execute;
        _canExecute = canExecute;
        _onError = onError;
    }

    public event EventHandler? CanExecuteChanged;

    public bool CanExecute(object? parameter)
    {
        return TryGetParameter(parameter, out T value) && (_canExecute?.Invoke(value) ?? true);
    }

    public void Execute(object? parameter)
    {
        if (!TryGetParameter(parameter, out T value))
        {
            return;
        }

        try
        {
            _execute(value);
        }
        catch (Exception ex)
        {
            HandleError(ex);
        }
    }

    public void NotifyCanExecuteChanged()
    {
        CanExecuteChanged?.Invoke(this, EventArgs.Empty);
    }

    private void HandleError(Exception exception)
    {
        if (_onError is not null)
        {
            try
            {
                _onError(exception);
                return;
            }
            catch (Exception handlerException)
            {
                Trace.TraceError($"RelayCommand<T> error handler failed: {handlerException}");
            }
        }

        Trace.TraceError($"RelayCommand<T> execution failed: {exception}");
    }

    private static bool TryGetParameter(object? parameter, out T value)
    {
        if (parameter is T typed)
        {
            value = typed;
            return true;
        }

        if (parameter is null && (!typeof(T).IsValueType || Nullable.GetUnderlyingType(typeof(T)) is not null))
        {
            value = default!;
            return true;
        }

        value = default!;
        return false;
    }
}
