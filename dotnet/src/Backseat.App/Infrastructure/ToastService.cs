using System.Collections.ObjectModel;

namespace Backseat.App.Infrastructure;

public sealed class ToastService : IDisposable
{
    public static readonly TimeSpan DefaultAutoDismissDelay = TimeSpan.FromMilliseconds(3200);

    private readonly IUiDispatcher _dispatcher;
    private readonly TimeSpan _autoDismissDelay;
    private readonly Func<TimeSpan, Action, IDisposable> _timerFactory;
    private readonly Dictionary<long, IDisposable> _timers = [];
    private long _nextId;

    public ToastService(
        IUiDispatcher? dispatcher = null,
        TimeSpan? autoDismissDelay = null,
        Func<TimeSpan, Action, IDisposable>? timerFactory = null)
    {
        _dispatcher = dispatcher ?? new ImmediateUiDispatcher();
        _autoDismissDelay = autoDismissDelay ?? DefaultAutoDismissDelay;
        _timerFactory = timerFactory ?? CreateTimer;
    }

    public ObservableCollection<ToastItem> Toasts { get; } = [];

    public TimeSpan AutoDismissDelay => _autoDismissDelay;

    public ToastItem ShowInfo(string message, string? id = null) => Show(message, ToastKind.Info, id);

    public ToastItem ShowSuccess(string message, string? id = null) => Show(message, ToastKind.Success, id);

    public ToastItem ShowError(string message, string? id = null) => Show(message, ToastKind.Error, id);

    public ToastItem Show(string message, ToastKind kind, string? id = null)
    {
        ArgumentNullException.ThrowIfNull(message);
        long sequence = Interlocked.Increment(ref _nextId);
        var item = new ToastItem(sequence, message, kind, id, Dismiss);
        _dispatcher.BeginInvoke(() => AddToast(item));
        return item;
    }

    public void Dismiss(ToastItem item)
    {
        ArgumentNullException.ThrowIfNull(item);
        if (!_dispatcher.CheckAccess())
        {
            _dispatcher.BeginInvoke(() => Dismiss(item));
            return;
        }

        RemoveToast(item);
    }

    public void Clear()
    {
        if (!_dispatcher.CheckAccess())
        {
            _dispatcher.BeginInvoke(Clear);
            return;
        }

        foreach (ToastItem item in Toasts.ToArray())
        {
            RemoveToast(item);
        }
    }

    public void Dispose()
    {
        foreach (IDisposable timer in _timers.Values)
        {
            timer.Dispose();
        }

        _timers.Clear();
        GC.SuppressFinalize(this);
    }

    private void AddToast(ToastItem item)
    {
        if (!_dispatcher.CheckAccess())
        {
            _dispatcher.BeginInvoke(() => AddToast(item));
            return;
        }

        foreach (ToastItem existing in Toasts.ToArray())
        {
            RemoveToast(existing);
        }

        Toasts.Add(item);
        IDisposable timer = _timerFactory(_autoDismissDelay, () => _dispatcher.BeginInvoke(() => Dismiss(item)));
        _timers[item.Id] = timer;
    }

    private void RemoveToast(ToastItem item)
    {
        if (_timers.Remove(item.Id, out IDisposable? timer))
        {
            timer.Dispose();
        }

        Toasts.Remove(item);
    }

    private static IDisposable CreateTimer(TimeSpan delay, Action callback)
    {
        var timer = new Timer(_ => callback(), null, Timeout.InfiniteTimeSpan, Timeout.InfiniteTimeSpan);
        timer.Change(delay, Timeout.InfiniteTimeSpan);
        return timer;
    }
}
