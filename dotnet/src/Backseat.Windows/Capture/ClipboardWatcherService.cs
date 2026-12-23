using System.Runtime.InteropServices;
using Backseat.Core.Contracts;
using Backseat.Windows.Interop;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;

namespace Backseat.Windows.Capture;

/// <summary>Native window procedure delegate for the clipboard watcher window.</summary>
public delegate IntPtr WndProcDelegate(IntPtr hwnd, uint msg, IntPtr wParam, IntPtr lParam);

/// <summary>
/// Low-level Win32 seam for the clipboard watcher so tests can drive window
/// lifecycle, message dispatch, and failure paths without touching real user32.
/// </summary>
public interface IClipboardWatcherApi
{
    IntPtr CreateMessageWindow(string className, WndProcDelegate wndProc);

    bool AddClipboardFormatListener(IntPtr hwnd);

    bool RemoveClipboardFormatListener(IntPtr hwnd);

    void DestroyWindow(IntPtr hwnd);

    void UnregisterWindowClass(string className);

    uint GetClipboardSequenceNumber();

    bool PostMessage(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam);

    void RunMessageLoop();

    IntPtr DefWindowProc(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam);

    void PostQuitMessage(int exitCode);
}

/// <summary>
/// Dedicated STA message-only window that receives WM_CLIPBOARDUPDATE
/// notifications without touching the WPF UI thread. Notifications are
/// debounced and dispatched on a background task; never opens the clipboard
/// from inside the window procedure.
/// </summary>
public sealed class ClipboardWatcherService : IClipboardWatcher
{
    private const int StartTimeoutMs = 2000;
    private const int StopJoinTimeoutMs = 1500;
    private const int DefaultDebounceMs = 80;

    private readonly IClipboardWatcherApi _api;
    private readonly ILogger _logger;
    private readonly int _debounceMs;
    private readonly string _className;
    private readonly WndProcDelegate _wndProc;
    private readonly object _gate = new();
    private readonly object _debounceGate = new();
    private readonly object _hwndGate = new();
    private Thread? _thread;
    private IntPtr _hwnd;
    private CancellationTokenSource? _debounceCts;
    private int _disposed;
    private int _listenerRemoved;
    private int _destroyReceived;
    private volatile bool _running;
    private volatile bool _stopping;

    public ClipboardWatcherService(ILogger? logger = null)
        : this(new Win32ClipboardWatcherApi(), logger, null)
    {
    }

    public ClipboardWatcherService(
        IClipboardWatcherApi api,
        ILogger? logger = null,
        TimeSpan? debounceInterval = null)
    {
        ArgumentNullException.ThrowIfNull(api);
        _api = api;
        _logger = logger ?? NullLogger.Instance;
        _debounceMs = debounceInterval.HasValue
            ? Math.Max(0, (int)debounceInterval.Value.TotalMilliseconds)
            : DefaultDebounceMs;
        _className = $"BackseatClipboardWatcher_{Guid.NewGuid():N}";
        _wndProc = WndProc;
    }

    public event Action<uint>? ClipboardUpdated;

    public bool IsRunning => _running;

    public void Start()
    {
        if (Volatile.Read(ref _disposed) != 0)
        {
            return;
        }

        var ready = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        lock (_gate)
        {
            if (Volatile.Read(ref _disposed) != 0)
            {
                return;
            }

            if (_thread is { IsAlive: true } || _running)
            {
                return;
            }

            _stopping = false;
            Interlocked.Exchange(ref _listenerRemoved, 0);
            Interlocked.Exchange(ref _destroyReceived, 0);
            var thread = new Thread(() => WorkerMain(ready))
            {
                IsBackground = true,
                Name = "Backseat.ClipboardWatcher",
            };
            thread.SetApartmentState(ApartmentState.STA);
            _thread = thread;
            thread.Start();
        }

        if (!ready.Task.Wait(StartTimeoutMs))
        {
            _logger.LogWarning(
                "Clipboard watcher did not register within {TimeoutMs} ms",
                StartTimeoutMs);
        }
    }

    public void Stop()
    {
        Thread? thread;
        lock (_gate)
        {
            thread = _thread;
            _stopping = true;
        }

        CancelDebounce();

        IntPtr hwnd;
        lock (_hwndGate)
        {
            hwnd = _hwnd;
        }

        if (hwnd != IntPtr.Zero)
        {
            TryPostStop(hwnd);
        }

        if (thread is not null && thread != Thread.CurrentThread && thread.IsAlive)
        {
            if (!thread.Join(StopJoinTimeoutMs))
            {
                _logger.LogWarning(
                    "Clipboard watcher thread did not stop within {TimeoutMs} ms",
                    StopJoinTimeoutMs);
            }
        }

        lock (_gate)
        {
            if (ReferenceEquals(_thread, thread) && thread is not null && !thread.IsAlive)
            {
                _thread = null;
            }
        }
    }

    public void Dispose()
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0)
        {
            return;
        }

        Stop();
        ClipboardUpdated = null;
    }

    private void WorkerMain(TaskCompletionSource<bool> ready)
    {
        IntPtr hwnd = IntPtr.Zero;
        bool listenerAdded = false;
        bool classAttempted = false;
        try
        {
            hwnd = _api.CreateMessageWindow(_className, _wndProc);
            classAttempted = true;
            if (hwnd == IntPtr.Zero)
            {
                _logger.LogWarning("Clipboard watcher could not create its message-only window");
                return;
            }

            lock (_hwndGate)
            {
                _hwnd = hwnd;
            }

            if (!_api.AddClipboardFormatListener(hwnd))
            {
                _logger.LogWarning("Clipboard watcher could not register a clipboard format listener");
                return;
            }

            listenerAdded = true;
            _running = true;
            ready.TrySetResult(true);

            if (_stopping)
            {
                TryPostStop(hwnd);
            }

            _api.RunMessageLoop();
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            _logger.LogWarning(ex, "Clipboard watcher message loop failed");
        }
        finally
        {
            _running = false;
            if (hwnd != IntPtr.Zero)
            {
                if (listenerAdded
                    && Interlocked.CompareExchange(ref _listenerRemoved, 1, 0) == 0)
                {
                    try
                    {
                        _api.RemoveClipboardFormatListener(hwnd);
                    }
                    catch (Exception ex) when (ex is not OutOfMemoryException)
                    {
                        _logger.LogDebug(ex, "Could not remove clipboard format listener");
                    }
                }

                if (Volatile.Read(ref _destroyReceived) == 0)
                {
                    try
                    {
                        _api.DestroyWindow(hwnd);
                    }
                    catch (Exception ex) when (ex is not OutOfMemoryException)
                    {
                        _logger.LogDebug(ex, "Could not destroy clipboard watcher window");
                    }
                }
            }

            if (classAttempted)
            {
                try
                {
                    _api.UnregisterWindowClass(_className);
                }
                catch (Exception ex) when (ex is not OutOfMemoryException)
                {
                    _logger.LogDebug(ex, "Could not unregister clipboard watcher window class");
                }
            }

            lock (_hwndGate)
            {
                _hwnd = IntPtr.Zero;
            }

            ready.TrySetResult(true);
            lock (_gate)
            {
                if (ReferenceEquals(_thread, Thread.CurrentThread))
                {
                    _thread = null;
                }
            }
        }
    }

    private IntPtr WndProc(IntPtr hwnd, uint msg, IntPtr wParam, IntPtr lParam)
    {
        try
        {
            switch ((int)msg)
            {
                case NativeMethods.WmClipboardUpdate:
                    HandleClipboardUpdate();
                    return IntPtr.Zero;
                case NativeMethods.WmAppClipboardWatcherStop:
                    HandleStopRequest(hwnd);
                    return IntPtr.Zero;
                case NativeMethods.WmDestroy:
                    HandleDestroy(hwnd);
                    return IntPtr.Zero;
                default:
                    return _api.DefWindowProc(hwnd, (int)msg, wParam, lParam);
            }
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            _logger.LogWarning(
                ex,
                "Clipboard watcher window procedure failed for message 0x{Message:X}",
                msg);
            return IntPtr.Zero;
        }
    }

    private void HandleClipboardUpdate()
    {
        uint sequenceNumber;
        try
        {
            sequenceNumber = _api.GetClipboardSequenceNumber();
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            _logger.LogDebug(ex, "Could not read clipboard sequence number");
            sequenceNumber = 0;
        }

        ScheduleDebounced(sequenceNumber);
    }

    private void HandleStopRequest(IntPtr hwnd)
    {
        try
        {
            _api.DestroyWindow(hwnd);
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            _logger.LogDebug(ex, "Could not destroy clipboard watcher window on stop request");
            if (Volatile.Read(ref _destroyReceived) == 0)
            {
                try
                {
                    _api.PostQuitMessage(0);
                }
                catch (Exception quitEx) when (quitEx is not OutOfMemoryException)
                {
                    _logger.LogDebug(quitEx, "Could not post quit message on stop request");
                }
            }
        }
    }

    private void HandleDestroy(IntPtr hwnd)
    {
        Interlocked.Exchange(ref _destroyReceived, 1);
        if (Interlocked.CompareExchange(ref _listenerRemoved, 1, 0) == 0)
        {
            try
            {
                _api.RemoveClipboardFormatListener(hwnd);
            }
            catch (Exception ex) when (ex is not OutOfMemoryException)
            {
                _logger.LogDebug(ex, "Could not remove clipboard format listener on destroy");
            }
        }

        try
        {
            _api.PostQuitMessage(0);
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            _logger.LogDebug(ex, "Could not post quit message on destroy");
        }
    }

    private void ScheduleDebounced(uint sequenceNumber)
    {
        CancellationTokenSource cts;
        lock (_debounceGate)
        {
            if (_stopping)
            {
                return;
            }

            _debounceCts?.Cancel();
            cts = new CancellationTokenSource();
            _debounceCts = cts;
        }

        _ = Task.Run(async () =>
        {
            bool fire = false;
            try
            {
                await Task.Delay(_debounceMs, cts.Token).ConfigureAwait(false);
                fire = !cts.IsCancellationRequested;
            }
            catch (OperationCanceledException)
            {
                fire = false;
            }
            catch (Exception ex) when (ex is not OutOfMemoryException)
            {
                _logger.LogDebug(ex, "Clipboard debounce delay failed");
                fire = false;
            }
            finally
            {
                lock (_debounceGate)
                {
                    if (ReferenceEquals(_debounceCts, cts))
                    {
                        _debounceCts = null;
                    }
                }

                cts.Dispose();
            }

            if (!fire || _stopping)
            {
                return;
            }

            try
            {
                ClipboardUpdated?.Invoke(sequenceNumber);
            }
            catch (Exception ex) when (ex is not OutOfMemoryException)
            {
                _logger.LogWarning(ex, "Clipboard watcher event handler failed");
            }
        });
    }

    private void CancelDebounce()
    {
        lock (_debounceGate)
        {
            _debounceCts?.Cancel();
            _debounceCts = null;
        }
    }

    private void TryPostStop(IntPtr hwnd)
    {
        try
        {
            if (!_api.PostMessage(
                    hwnd,
                    NativeMethods.WmAppClipboardWatcherStop,
                    IntPtr.Zero,
                    IntPtr.Zero))
            {
                _logger.LogDebug("Clipboard watcher stop message could not be posted");
            }
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            _logger.LogWarning(ex, "Failed to post clipboard watcher stop message");
        }
    }

    private sealed class Win32ClipboardWatcherApi : IClipboardWatcherApi
    {
        public IntPtr CreateMessageWindow(string className, WndProcDelegate wndProc)
        {
            IntPtr hInstance = NativeMethods.GetModuleHandleW(null);
            var wndClass = new NativeMethods.WndClassEx
            {
                CbSize = (uint)Marshal.SizeOf<NativeMethods.WndClassEx>(),
                Style = 0,
                LpfnWndProc = Marshal.GetFunctionPointerForDelegate(wndProc),
                CbClsExtra = 0,
                CbWndExtra = 0,
                HInstance = hInstance,
                LpszClassName = className,
            };

            if (NativeMethods.RegisterClassExW(ref wndClass) == 0)
            {
                return IntPtr.Zero;
            }

            IntPtr hwnd = NativeMethods.CreateWindowExW(
                0,
                className,
                "Backseat Clipboard Watcher",
                0,
                0,
                0,
                0,
                0,
                NativeMethods.HwndMessage,
                IntPtr.Zero,
                hInstance,
                IntPtr.Zero);
            if (hwnd == IntPtr.Zero)
            {
                NativeMethods.UnregisterClassW(className, hInstance);
            }

            return hwnd;
        }

        public bool AddClipboardFormatListener(IntPtr hwnd) =>
            NativeMethods.AddClipboardFormatListener(hwnd);

        public bool RemoveClipboardFormatListener(IntPtr hwnd) =>
            NativeMethods.RemoveClipboardFormatListener(hwnd);

        public void DestroyWindow(IntPtr hwnd) => NativeMethods.DestroyWindow(hwnd);

        public void UnregisterWindowClass(string className)
        {
            IntPtr hInstance = NativeMethods.GetModuleHandleW(null);
            NativeMethods.UnregisterClassW(className, hInstance);
        }

        public uint GetClipboardSequenceNumber() => NativeMethods.GetClipboardSequenceNumber();

        public bool PostMessage(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam) =>
            NativeMethods.PostMessageW(hwnd, (uint)msg, wParam, lParam);

        public void RunMessageLoop()
        {
            while (true)
            {
                int result = NativeMethods.GetMessageW(
                    out NativeMethods.NativeMsg message,
                    IntPtr.Zero,
                    0,
                    0);
                if (result <= 0)
                {
                    break;
                }

                NativeMethods.TranslateMessage(ref message);
                NativeMethods.DispatchMessageW(ref message);
            }
        }

        public IntPtr DefWindowProc(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam) =>
            NativeMethods.DefWindowProcW(hwnd, (uint)msg, wParam, lParam);

        public void PostQuitMessage(int exitCode) => NativeMethods.PostQuitMessage(exitCode);
    }
}
