using System.Diagnostics;
using System.Windows.Input;

namespace Backseat.App.Infrastructure;

public sealed class AsyncRelayCommand : ObservableObject, ICommand
{
    private readonly Func<Task> _execute;
    private readonly Func<bool>? _canExecute;
    private readonly Action<Exception>? _onError;
    private bool _isRunning;

    public AsyncRelayCommand(Func<Task> execute, Func<bool>? canExecute = null, Action<Exception>? onError = null)
    {
        ArgumentNullException.ThrowIfNull(execute);
        _execute = execute;
        _canExecute = canExecute;
        _onError = onError;
    }

    public event EventHandler? CanExecuteChanged;

    public bool IsRunning
    {
        get => _isRunning;
        private set => SetProperty(ref _isRunning, value);
    }

    public bool CanExecute(object? parameter) => !IsRunning && (_canExecute?.Invoke() ?? true);

    public void Execute(object? parameter)
    {
        _ = ExecuteAsync();
    }

    public async Task ExecuteAsync()
    {
        if (IsRunning || !(_canExecute?.Invoke() ?? true))
        {
            return;
        }

        IsRunning = true;
        NotifyCanExecuteChanged();
        try
        {
            await _execute().ConfigureAwait(true);
        }
        catch (Exception ex)
        {
            HandleError(ex);
        }
        finally
        {
            IsRunning = false;
            NotifyCanExecuteChanged();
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
                Trace.TraceError($"AsyncRelayCommand error handler failed: {handlerException}");
            }
        }

        Trace.TraceError($"AsyncRelayCommand execution failed: {exception}");
    }
}

public sealed class AsyncRelayCommand<T> : ObservableObject, ICommand
{
    private readonly Func<T, Task> _execute;
    private readonly Func<T, bool>? _canExecute;
    private readonly Action<Exception>? _onError;
    private bool _isRunning;

    public AsyncRelayCommand(Func<T, Task> execute, Func<T, bool>? canExecute = null, Action<Exception>? onError = null)
    {
        ArgumentNullException.ThrowIfNull(execute);
        _execute = execute;
        _canExecute = canExecute;
        _onError = onError;
    }

    public event EventHandler? CanExecuteChanged;

    public bool IsRunning
    {
        get => _isRunning;
        private set => SetProperty(ref _isRunning, value);
    }

    public bool CanExecute(object? parameter)
    {
        return !IsRunning
            && TryGetParameter(parameter, out T value)
            && (_canExecute?.Invoke(value) ?? true);
    }

    public void Execute(object? parameter)
    {
        _ = ExecuteAsync(parameter);
    }

    public Task ExecuteAsync(object? parameter)
    {
        if (!CanExecute(parameter))
        {
            return Task.CompletedTask;
        }

        TryGetParameter(parameter, out T value);
        return ExecuteAsync(value);
    }

    public async Task ExecuteAsync(T parameter)
    {
        if (IsRunning || !(_canExecute?.Invoke(parameter) ?? true))
        {
            return;
        }

        IsRunning = true;
        NotifyCanExecuteChanged();
        try
        {
            await _execute(parameter).ConfigureAwait(true);
        }
        catch (Exception ex)
        {
            HandleError(ex);
        }
        finally
        {
            IsRunning = false;
            NotifyCanExecuteChanged();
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
                Trace.TraceError($"AsyncRelayCommand<T> error handler failed: {handlerException}");
            }
        }

        Trace.TraceError($"AsyncRelayCommand<T> execution failed: {exception}");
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
