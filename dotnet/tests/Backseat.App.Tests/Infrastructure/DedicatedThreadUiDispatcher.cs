using System.Collections.Concurrent;
using Backseat.App.Infrastructure;

namespace Backseat.App.Tests.Infrastructure;

/// <summary>
/// Dedicated single-thread dispatcher used to prove clipboard operations are
/// forwarded off the UI thread.
/// </summary>
internal sealed class DedicatedThreadUiDispatcher : IUiDispatcher, IDisposable
{
    private readonly BlockingCollection<Action> _queue = new();
    private readonly Thread _thread;

    public DedicatedThreadUiDispatcher()
    {
        _thread = new Thread(Pump)
        {
            IsBackground = true,
            Name = "Backseat Test UI Dispatcher",
        };
        _thread.Start();
    }

    public int ThreadId => _thread.ManagedThreadId;

    public bool CheckAccess() => Thread.CurrentThread.ManagedThreadId == ThreadId;

    public void BeginInvoke(Action action)
    {
        ArgumentNullException.ThrowIfNull(action);
        if (CheckAccess())
        {
            action();
            return;
        }

        _queue.Add(action);
    }

    public Task InvokeAsync(Action action)
    {
        ArgumentNullException.ThrowIfNull(action);
        var completion = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        BeginInvoke(() =>
        {
            try
            {
                action();
                completion.TrySetResult();
            }
            catch (Exception ex)
            {
                completion.TrySetException(ex);
            }
        });
        return completion.Task;
    }

    public Task InvokeAsync(Func<Task> action)
    {
        ArgumentNullException.ThrowIfNull(action);
        var completion = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        BeginInvoke(() => _ = CompleteAsync(action, completion));
        return completion.Task;
    }

    public Task<T> InvokeAsync<T>(Func<T> action)
    {
        ArgumentNullException.ThrowIfNull(action);
        var completion = new TaskCompletionSource<T>(TaskCreationOptions.RunContinuationsAsynchronously);
        BeginInvoke(() =>
        {
            try
            {
                completion.TrySetResult(action());
            }
            catch (Exception ex)
            {
                completion.TrySetException(ex);
            }
        });
        return completion.Task;
    }

    public Task<T> InvokeAsync<T>(Func<Task<T>> action)
    {
        ArgumentNullException.ThrowIfNull(action);
        var completion = new TaskCompletionSource<T>(TaskCreationOptions.RunContinuationsAsynchronously);
        BeginInvoke(() => _ = CompleteAsync(action, completion));
        return completion.Task;
    }

    public void Dispose()
    {
        _queue.CompleteAdding();
        _thread.Join(TimeSpan.FromSeconds(2));
        _queue.Dispose();
    }

    private void Pump()
    {
        foreach (Action action in _queue.GetConsumingEnumerable())
        {
            try
            {
                action();
            }
            catch (Exception)
            {
            }
        }
    }

    private static async Task CompleteAsync(Func<Task> action, TaskCompletionSource completion)
    {
        try
        {
            await action().ConfigureAwait(false);
            completion.TrySetResult();
        }
        catch (Exception ex)
        {
            completion.TrySetException(ex);
        }
    }

    private static async Task CompleteAsync<T>(Func<Task<T>> action, TaskCompletionSource<T> completion)
    {
        try
        {
            T result = await action().ConfigureAwait(false);
            completion.TrySetResult(result);
        }
        catch (Exception ex)
        {
            completion.TrySetException(ex);
        }
    }
}
