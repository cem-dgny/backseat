using System.Runtime.ExceptionServices;
using System.Windows;
using System.Windows.Threading;

namespace Backseat.App.Tests.Infrastructure;

/// <summary>
/// Owns one WPF Application and Dispatcher on a dedicated STA thread for the
/// lifetime of the test process. RunOnSta marshals work onto that thread and
/// propagates exceptions back to the calling xUnit test.
/// </summary>
public static class StaTestApplication
{
    private static readonly Lazy<StaState> State = new(Start, LazyThreadSafetyMode.ExecutionAndPublication);

    public static Dispatcher Dispatcher => State.Value.Dispatcher;

    public static void RunOnSta(Action action)
    {
        ArgumentNullException.ThrowIfNull(action);
        Dispatcher dispatcher = Dispatcher;
        if (dispatcher.CheckAccess())
        {
            action();
            return;
        }

        ExceptionDispatchInfo? captured = null;
        dispatcher.Invoke(() =>
        {
            try
            {
                action();
            }
            catch (Exception ex)
            {
                captured = ExceptionDispatchInfo.Capture(ex);
            }
        });
        captured?.Throw();
    }

    public static T RunOnSta<T>(Func<T> func)
    {
        ArgumentNullException.ThrowIfNull(func);
        Dispatcher dispatcher = Dispatcher;
        if (dispatcher.CheckAccess())
        {
            return func();
        }

        T result = default!;
        ExceptionDispatchInfo? captured = null;
        dispatcher.Invoke(() =>
        {
            try
            {
                result = func();
            }
            catch (Exception ex)
            {
                captured = ExceptionDispatchInfo.Capture(ex);
            }
        });
        captured?.Throw();
        return result;
    }

    private static StaState Start()
    {
        var ready = new TaskCompletionSource<StaState>(TaskCreationOptions.RunContinuationsAsynchronously);
        var thread = new Thread(() =>
        {
            try
            {
                var app = new global::Backseat.App.App
                {
                    ShutdownMode = ShutdownMode.OnExplicitShutdown,
                };
                Dispatcher dispatcher = Dispatcher.CurrentDispatcher;
                ready.TrySetResult(new StaState(dispatcher, app));
                Dispatcher.Run();
            }
            catch (Exception ex)
            {
                ready.TrySetException(ex);
            }
        })
        {
            IsBackground = true,
            Name = "Backseat WPF STA Tests",
        };
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        return ready.Task.GetAwaiter().GetResult();
    }

    private sealed record StaState(Dispatcher Dispatcher, Application Application);
}
