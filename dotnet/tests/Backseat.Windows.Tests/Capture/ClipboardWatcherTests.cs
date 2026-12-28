using Backseat.Core.Contracts;
using Backseat.Windows.Capture;
using Xunit;

namespace Backseat.Windows.Tests.Capture;

public sealed class ClipboardWatcherTests
{
    private static readonly TimeSpan SlowCiTimeout = TimeSpan.FromSeconds(15);

    private const int WmDestroy = 0x0002;
    private const int WmClipboardUpdate = 0x031D;
    private const int WmAppClipboardWatcherStop = 0x8000 + 0x201;

    [Fact]
    public void Start_registers_message_only_window_and_Stop_cleans_up_on_worker_thread()
    {
        var api = new FakeWatcherApi();
        using var watcher = new ClipboardWatcherService(api);
        int testThread = Environment.CurrentManagedThreadId;

        watcher.Start();

        Assert.True(watcher.IsRunning);
        Assert.Equal(1, api.CreateCalls);
        Assert.Equal(1, api.AddCalls);
        Assert.StartsWith("BackseatClipboardWatcher_", api.ClassName, StringComparison.Ordinal);
        Assert.NotNull(api.CapturedWndProc);
        Assert.True(api.LoopStarted.Wait(SlowCiTimeout), "clipboard watcher message loop did not start");
        Assert.NotEqual(testThread, api.CreateThreadId);
        Assert.Equal(api.CreateThreadId, api.AddThreadId);

        watcher.Start();
        Assert.Equal(1, api.CreateCalls);
        Assert.Equal(1, api.AddCalls);
        Assert.Equal(api.CreateThreadId, api.LoopThreadId);
        Assert.Equal(1, api.RunMessageLoopCalls);

        watcher.Stop();

        Assert.False(watcher.IsRunning);
        Assert.Contains(WmAppClipboardWatcherStop, api.PostedMessages);
        Assert.Equal(1, api.DestroyCalls);
        Assert.Equal(1, api.RemoveCalls);
        Assert.Equal(1, api.PostQuitCalls);
        Assert.Equal(1, api.UnregisterCalls);
        Assert.Equal(api.CreateThreadId, api.DestroyThreadId);
        Assert.Equal(api.CreateThreadId, api.RemoveThreadId);
        Assert.Equal(api.CreateThreadId, api.PostQuitThreadId);
        Assert.Equal(api.CreateThreadId, api.UnregisterThreadId);

        watcher.Stop();
        Assert.Equal(1, api.DestroyCalls);
        Assert.Equal(1, api.UnregisterCalls);

        watcher.Dispose();
        watcher.Dispose();
        Assert.Equal(1, api.DestroyCalls);
    }

    [Fact]
    public void Start_can_restart_after_Stop()
    {
        var api = new FakeWatcherApi();
        using var watcher = new ClipboardWatcherService(api);

        watcher.Start();
        Assert.True(watcher.IsRunning);
        watcher.Stop();
        Assert.False(watcher.IsRunning);

        api.LoopStarted.Reset();
        watcher.Start();

        Assert.True(watcher.IsRunning);
        Assert.Equal(2, api.CreateCalls);
        Assert.Equal(2, api.AddCalls);
        watcher.Stop();
        Assert.False(watcher.IsRunning);
        Assert.Equal(2, api.UnregisterCalls);
    }

    [Fact]
    public void Start_reports_failure_cleanly_when_listener_registration_fails()
    {
        var api = new FakeWatcherApi { AddSucceeds = false };
        using var watcher = new ClipboardWatcherService(api);

        watcher.Start();

        Assert.False(watcher.IsRunning);
        Assert.Equal(1, api.CreateCalls);
        Assert.Equal(1, api.AddCalls);
        Assert.Equal(1, api.DestroyCalls);
        Assert.Equal(1, api.UnregisterCalls);
        Assert.Equal(api.CreateThreadId, api.UnregisterThreadId);
    }

    [Fact]
    public void Start_reports_failure_cleanly_when_window_creation_fails()
    {
        var api = new FakeWatcherApi { CreateSucceeds = false };
        using var watcher = new ClipboardWatcherService(api);

        watcher.Start();

        Assert.False(watcher.IsRunning);
        Assert.Equal(1, api.CreateCalls);
        Assert.Equal(0, api.AddCalls);
        Assert.Equal(0, api.DestroyCalls);
        Assert.Equal(1, api.UnregisterCalls);
        Assert.Equal(api.CreateThreadId, api.UnregisterThreadId);
    }

    [Fact]
    public void WmClipboardUpdate_debounces_and_dispatches_off_the_window_thread()
    {
        var api = new FakeWatcherApi { SequenceNumber = 42 };
        using var watcher = new ClipboardWatcherService(
            api,
            debounceInterval: TimeSpan.FromMilliseconds(250));
        var gate = new ManualResetEventSlim(false);
        var received = new List<(uint Sequence, int ThreadId)>();
        int testThread = Environment.CurrentManagedThreadId;
        watcher.ClipboardUpdated += sequence =>
        {
            lock (received)
            {
                received.Add((sequence, Environment.CurrentManagedThreadId));
            }

            gate.Set();
        };

        watcher.Start();
        Assert.True(api.LoopStarted.Wait(SlowCiTimeout), "clipboard watcher message loop did not start");

        api.DispatchToWindow(WmClipboardUpdate);
        api.DispatchToWindow(WmClipboardUpdate);

        lock (received)
        {
            Assert.Empty(received);
        }

        Assert.True(gate.Wait(SlowCiTimeout), "debounced clipboard update was not dispatched");
        lock (received)
        {
            (uint sequence, int threadId) = Assert.Single(received);
            Assert.Equal(42u, sequence);
            Assert.NotEqual(api.LoopThreadId, threadId);
            Assert.NotEqual(testThread, threadId);
        }

        using var second = new ManualResetEventSlim(false);
        Assert.False(second.Wait(TimeSpan.FromMilliseconds(500)));
        lock (received)
        {
            Assert.Single(received);
        }

        watcher.Stop();
    }

    [Fact]
    public void WndProc_swallows_callback_and_def_window_proc_exceptions()
    {
        var api = new FakeWatcherApi
        {
            SequenceError = new InvalidOperationException("sequence unavailable"),
            DefWindowProcError = new InvalidOperationException("default proc failed"),
        };
        using var watcher = new ClipboardWatcherService(api);
        var gate = new ManualResetEventSlim(false);
        uint? receivedSequence = null;
        watcher.ClipboardUpdated += sequence =>
        {
            receivedSequence = sequence;
            gate.Set();
        };

        watcher.Start();
        Assert.True(watcher.IsRunning);

        api.DispatchToWindow(WmClipboardUpdate);
        Assert.True(gate.Wait(SlowCiTimeout), "clipboard update callback did not run");
        Assert.Equal(0u, receivedSequence);

        IntPtr result = api.DispatchToWindow(0x1234);
        Assert.Equal(IntPtr.Zero, result);
        Assert.Equal(1, api.DefWindowProcCalls);
        Assert.True(watcher.IsRunning);

        watcher.Stop();
        Assert.False(watcher.IsRunning);
    }

    [Fact]
    public void Throwing_subscriber_does_not_crash_or_stop_watcher()
    {
        var api = new FakeWatcherApi { SequenceNumber = 7 };
        using var watcher = new ClipboardWatcherService(api);
        var fired = new ManualResetEventSlim(false);
        watcher.ClipboardUpdated += _ =>
        {
            fired.Set();
            throw new InvalidOperationException("subscriber failed");
        };

        watcher.Start();
        api.DispatchToWindow(WmClipboardUpdate);
        Assert.True(fired.Wait(SlowCiTimeout), "throwing clipboard subscriber was not called");

        Assert.True(watcher.IsRunning);
        api.DispatchToWindow(WmClipboardUpdate);
        Assert.True(watcher.IsRunning);
        watcher.Stop();
        Assert.False(watcher.IsRunning);
    }

    [Fact]
    public void Dispose_cancels_pending_debounced_update_and_is_idempotent()
    {
        var api = new FakeWatcherApi { SequenceNumber = 99 };
        var watcher = new ClipboardWatcherService(
            api,
            debounceInterval: TimeSpan.FromMilliseconds(250));
        int calls = 0;
        watcher.ClipboardUpdated += _ => Interlocked.Increment(ref calls);
        watcher.Start();

        api.DispatchToWindow(WmClipboardUpdate);
        watcher.Dispose();
        watcher.Dispose();

        using var wait = new ManualResetEventSlim(false);
        Assert.False(wait.Wait(TimeSpan.FromMilliseconds(500)));
        Assert.Equal(0, Volatile.Read(ref calls));
        Assert.False(watcher.IsRunning);
        Assert.Equal(1, api.UnregisterCalls);
    }

    [Fact]
    public void WriteText_emits_self_copy_record_after_successful_close()
    {
        var api = new FakeClipboardApi { SequenceNumber = 77 };
        var clock = new FixedClock { MonotonicSeconds = 12.5 };
        var clipboard = new ClipboardWin32(
            api,
            retries: 1,
            retryDelayMs: 0,
            sleep: _ => { },
            clock: clock);
        var records = new List<ClipboardWriteRecord>();
        clipboard.TextWritten += records.Add;

        clipboard.WriteText("Item Class: Bows\r\nRarity: Rare\r\nStorm Song");

        ClipboardWriteRecord record = Assert.Single(records);
        Assert.Equal(77u, record.SequenceNumber);
        Assert.Equal("Item Class: Bows\nRarity: Rare\nStorm Song", record.NormalizedText);
        Assert.Equal(12.5, record.MonotonicSeconds);
        Assert.Equal(["close", "sequence"], api.WriteEvents);
    }

    [Fact]
    public void WriteText_does_not_emit_when_clipboard_write_fails()
    {
        var records = new List<ClipboardWriteRecord>();

        var setFail = new FakeClipboardApi { SetDataSucceeds = false };
        var setClipboard = new ClipboardWin32(setFail, retries: 1, retryDelayMs: 0, sleep: _ => { });
        setClipboard.TextWritten += records.Add;
        Assert.Throws<ClipboardUnavailableException>(() => setClipboard.WriteText("text"));
        Assert.Empty(records);
        Assert.Equal(0, setFail.SequenceCalls);

        var emptyFail = new FakeClipboardApi { EmptySucceeds = false };
        var emptyClipboard = new ClipboardWin32(emptyFail, retries: 1, retryDelayMs: 0, sleep: _ => { });
        emptyClipboard.TextWritten += records.Add;
        Assert.Throws<ClipboardUnavailableException>(() => emptyClipboard.WriteText("text"));
        Assert.Empty(records);

        var busy = new FakeClipboardApi { OpenFails = true };
        var busyClipboard = new ClipboardWin32(busy, retries: 1, retryDelayMs: 0, sleep: _ => { });
        busyClipboard.TextWritten += records.Add;
        Assert.Throws<ClipboardUnavailableException>(() => busyClipboard.WriteText("text"));
        Assert.Empty(records);
    }

    [Fact]
    public void WriteText_isolates_throwing_subscribers()
    {
        var api = new FakeClipboardApi { SequenceNumber = 5 };
        var clipboard = new ClipboardWin32(api, retries: 1, retryDelayMs: 0, sleep: _ => { });
        var received = new List<ClipboardWriteRecord>();
        clipboard.TextWritten += _ => throw new InvalidOperationException("subscriber error");
        clipboard.TextWritten += received.Add;

        clipboard.WriteText("hello");

        ClipboardWriteRecord record = Assert.Single(received);
        Assert.Equal(5u, record.SequenceNumber);
        Assert.Equal("hello", record.NormalizedText);
    }

    private sealed class FixedClock : IClock
    {
        public double MonotonicSeconds { get; set; }

        public double UnixSeconds => MonotonicSeconds;

        public DateTimeOffset UtcNow => DateTimeOffset.UnixEpoch;
    }

    private sealed class FakeWatcherApi : IClipboardWatcherApi
    {
        private readonly object _gate = new();
        private readonly Queue<(int Msg, IntPtr WParam, IntPtr LParam)> _queue = new();
        private WndProcDelegate? _wndProc;
        private bool _quit;

        public ManualResetEventSlim LoopStarted { get; } = new(false);

        public List<int> PostedMessages { get; } = [];

        public WndProcDelegate? CapturedWndProc => _wndProc;

        public string? ClassName { get; private set; }

        public IntPtr Handle { get; set; } = new(0x4321);

        public bool CreateSucceeds { get; set; } = true;

        public bool AddSucceeds { get; set; } = true;

        public uint SequenceNumber { get; set; }

        public Exception? SequenceError { get; set; }

        public Exception? DefWindowProcError { get; set; }

        public int CreateCalls { get; private set; }

        public int AddCalls { get; private set; }

        public int RemoveCalls { get; private set; }

        public int DestroyCalls { get; private set; }

        public int UnregisterCalls { get; private set; }

        public int PostQuitCalls { get; private set; }

        public int DefWindowProcCalls { get; private set; }

        public int CreateThreadId { get; private set; }

        public int AddThreadId { get; private set; }

        public int RemoveThreadId { get; private set; }

        public int DestroyThreadId { get; private set; }

        public int PostQuitThreadId { get; private set; }

        public int UnregisterThreadId { get; private set; }

        public int LoopThreadId { get; private set; }

        public int RunMessageLoopCalls { get; private set; }

        public IntPtr CreateMessageWindow(string className, WndProcDelegate wndProc)
        {
            CreateCalls++;
            CreateThreadId = Environment.CurrentManagedThreadId;
            ClassName = className;
            _wndProc = wndProc;
            lock (_gate)
            {
                _queue.Clear();
                _quit = false;
            }

            return CreateSucceeds ? Handle : IntPtr.Zero;
        }

        public bool AddClipboardFormatListener(IntPtr hwnd)
        {
            AddCalls++;
            AddThreadId = Environment.CurrentManagedThreadId;
            return AddSucceeds && hwnd == Handle;
        }

        public bool RemoveClipboardFormatListener(IntPtr hwnd)
        {
            RemoveCalls++;
            RemoveThreadId = Environment.CurrentManagedThreadId;
            return true;
        }

        public void DestroyWindow(IntPtr hwnd)
        {
            DestroyCalls++;
            DestroyThreadId = Environment.CurrentManagedThreadId;
            _wndProc?.Invoke(hwnd, WmDestroy, IntPtr.Zero, IntPtr.Zero);
        }

        public void UnregisterWindowClass(string className)
        {
            UnregisterCalls++;
            UnregisterThreadId = Environment.CurrentManagedThreadId;
        }

        public uint GetClipboardSequenceNumber()
        {
            if (SequenceError is not null)
            {
                throw SequenceError;
            }

            return SequenceNumber;
        }

        public bool PostMessage(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam)
        {
            lock (_gate)
            {
                PostedMessages.Add(msg);
                if (hwnd != Handle)
                {
                    return false;
                }

                _queue.Enqueue((msg, wParam, lParam));
                Monitor.PulseAll(_gate);
                return true;
            }
        }

        public void RunMessageLoop()
        {
            RunMessageLoopCalls++;
            LoopThreadId = Environment.CurrentManagedThreadId;
            LoopStarted.Set();
            while (true)
            {
                (int Msg, IntPtr WParam, IntPtr LParam) item;
                lock (_gate)
                {
                    while (_queue.Count == 0 && !_quit)
                    {
                        Monitor.Wait(_gate);
                    }

                    if (_quit && _queue.Count == 0)
                    {
                        break;
                    }

                    item = _queue.Dequeue();
                }

                _wndProc?.Invoke(Handle, (uint)item.Msg, item.WParam, item.LParam);
            }
        }

        public IntPtr DefWindowProc(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam)
        {
            DefWindowProcCalls++;
            if (DefWindowProcError is not null)
            {
                throw DefWindowProcError;
            }

            return IntPtr.Zero;
        }

        public void PostQuitMessage(int exitCode)
        {
            PostQuitCalls++;
            PostQuitThreadId = Environment.CurrentManagedThreadId;
            lock (_gate)
            {
                _quit = true;
                Monitor.PulseAll(_gate);
            }
        }

        public IntPtr DispatchToWindow(int msg, IntPtr wParam = default, IntPtr lParam = default)
        {
            WndProcDelegate? proc = _wndProc;
            Assert.NotNull(proc);
            return proc!(Handle, (uint)msg, wParam, lParam);
        }
    }

    private sealed class FakeClipboardApi : IClipboardWin32Api
    {
        public bool OpenFails { get; set; }

        public bool EmptySucceeds { get; set; } = true;

        public bool SetDataSucceeds { get; set; } = true;

        public uint SequenceNumber { get; set; }

        public int SequenceCalls { get; private set; }

        public List<string> WriteEvents { get; } = [];

        public bool OpenClipboard(IntPtr hwndNewOwner) => !OpenFails;

        public bool CloseClipboard()
        {
            WriteEvents.Add("close");
            return true;
        }

        public bool EmptyClipboard() => EmptySucceeds;

        public bool IsClipboardFormatAvailable(uint format) => false;

        public IntPtr GetClipboardData(uint format) => IntPtr.Zero;

        public IntPtr SetClipboardData(uint format, IntPtr hMem) =>
            SetDataSucceeds ? hMem : IntPtr.Zero;

        public IntPtr GlobalAlloc(uint flags, UIntPtr bytes) => new(0x9999);

        public IntPtr GlobalLock(IntPtr hMem) => new(0x8888);

        public bool GlobalUnlock(IntPtr hMem) => true;

        public UIntPtr GlobalSize(IntPtr hMem) => UIntPtr.Zero;

        public IntPtr GlobalFree(IntPtr hMem) => IntPtr.Zero;

        public string? ReadUnicode(IntPtr pointer, int maxChars) => null;

        public void WriteUnicode(IntPtr destination, string text)
        {
        }

        public uint RegisterClipboardFormat(string formatName) => 0;

        public byte[]? ReadBytes(IntPtr hMem, int maxBytes) => null;

        public uint GetClipboardSequenceNumber()
        {
            SequenceCalls++;
            WriteEvents.Add("sequence");
            return SequenceNumber;
        }
    }
}
