using Backseat.Core.Contracts;
using Backseat.Core.Hotkeys;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;

namespace Backseat.Windows.Input;

/// <summary>
/// Passive controller hotkey service. When disabled it starts zero threads and
/// performs zero gamepad polls. When enabled it runs one background polling
/// thread that feeds provider snapshots into <see cref="ControllerHotkeyEngine"/>
/// and raises PTT, action, status, and raw input events.
/// </summary>
public sealed class ControllerHotkeyService : IControllerHotkeyService
{
    private const string ThreadName = "backseat-controller-hotkeys";
    private static readonly TimeSpan StopJoinTimeout = TimeSpan.FromSeconds(1);
    private static readonly TimeSpan ErrorBackoff = TimeSpan.FromMilliseconds(100);

    private readonly object _gate = new();
    private readonly ControllerHotkeyEngine _engine;
    private readonly IGamepadStateProvider _provider;
    private readonly bool _ownsProvider;
    private readonly IClock _clock;
    private readonly ILogger _logger;

    private ControllerHotkeysConfig _config;
    private ControllerStatusSnapshot _status;
    private ControllerStatusSnapshot _lastNotifiedStatus;
    private Run? _run;
    private bool _suppressDispatch;
    private bool _disposed;

    public ControllerHotkeyService(
        ControllerHotkeysConfig config,
        IGamepadStateProvider? provider = null,
        IClock? clock = null,
        ILogger? logger = null)
    {
        ArgumentNullException.ThrowIfNull(config);
        ControllerHotkeyValidation.ThrowIfInvalid(config);

        _ownsProvider = provider is null;
        _provider = provider ?? new XInputGamepadProvider();
        _clock = clock ?? MonotonicClock.Instance;
        _logger = logger ?? NullLogger.Instance;
        _engine = new ControllerHotkeyEngine(config);
        _config = config.Clone();
        _status = _engine.CurrentStatus;
        _lastNotifiedStatus = _status;
    }

    public event Action<PttEvent>? PttReceived;

    public event Action<ActionEvent>? ActionReceived;

    public event Action<ControllerStatusSnapshot>? StatusChanged;

    public event Action<GamepadSlotSnapshot>? RawInputSampled;

    public bool IsRunning
    {
        get
        {
            lock (_gate)
            {
                return _run?.Thread is { IsAlive: true };
            }
        }
    }

    public ControllerStatusSnapshot CurrentStatus
    {
        get
        {
            lock (_gate)
            {
                return _status;
            }
        }
    }

    public bool SuppressDispatch
    {
        get
        {
            lock (_gate)
            {
                return _suppressDispatch;
            }
        }
        set
        {
            lock (_gate)
            {
                _suppressDispatch = value;
            }
        }
    }

    public void Start()
    {
        lock (_gate)
        {
            if (_disposed)
            {
                throw new ObjectDisposedException(nameof(ControllerHotkeyService));
            }

            if (_run?.Thread is { IsAlive: true })
            {
                return;
            }

            if (_run is not null)
            {
                _run.Dispose();
                _run = null;
            }

            if (!_config.Enabled)
            {
                return;
            }

            StartThreadLocked();
        }
    }

    public void Stop()
    {
        Run? run;
        lock (_gate)
        {
            if (_disposed)
            {
                return;
            }

            run = _run;
        }

        if (run is null)
        {
            return;
        }

        run.RequestStop();
        JoinThread(run.Thread);

        bool cleared = false;
        lock (_gate)
        {
            // Keep tracking a thread that outlived the join timeout so a later
            // Start or Reload cannot run a second poller alongside it.
            if (ReferenceEquals(_run, run) && !run.Thread.IsAlive)
            {
                _run = null;
                cleared = true;
            }
        }

        if (cleared)
        {
            run.Dispose();
        }
    }

    public void Reload(ControllerHotkeysConfig cfg)
    {
        ArgumentNullException.ThrowIfNull(cfg);

        // Validate before touching live state so a bad config never disturbs the
        // running thread or strands an active hold-mode PTT.
        ControllerHotkeyValidation.ThrowIfInvalid(cfg);

        Run? stopRun = null;
        List<ControllerEngineOutput>? outputs = null;
        ControllerStatusSnapshot? statusToRaise = null;

        lock (_gate)
        {
            if (_disposed)
            {
                throw new ObjectDisposedException(nameof(ControllerHotkeyService));
            }

            IReadOnlyList<ControllerEngineOutput> reloadOutputs = _engine.Reload(cfg);
            if (reloadOutputs.Count > 0)
            {
                outputs = new List<ControllerEngineOutput>(reloadOutputs);
            }

            _config = cfg.Clone();

            if (_config.Enabled)
            {
                if (_run?.Thread is not { IsAlive: true })
                {
                    if (_run is not null)
                    {
                        _run.Dispose();
                        _run = null;
                    }

                    StartThreadLocked();
                }
            }
            else if (_run is not null)
            {
                stopRun = _run;
                stopRun.RequestStop();
            }

            ControllerStatusSnapshot status = _engine.CurrentStatus;
            _status = status;

            // When enabled, the polling thread publishes the next live status on
            // its first tick. When disabled no thread will run, so publish the
            // disabled status here if it changed meaningfully.
            if (!_config.Enabled && !AreStatusesEquivalent(_lastNotifiedStatus, status))
            {
                _lastNotifiedStatus = status;
                statusToRaise = status;
            }
        }

        if (stopRun is not null)
        {
            JoinThread(stopRun.Thread);

            bool cleared = false;
            lock (_gate)
            {
                if (ReferenceEquals(_run, stopRun) && !stopRun.Thread.IsAlive)
                {
                    _run = null;
                    cleared = true;

                    // A concurrent Reload may have re-enabled the service while
                    // this thread was stopping; restart if so.
                    if (_config.Enabled && !_disposed)
                    {
                        StartThreadLocked();
                    }
                }
            }

            if (cleared)
            {
                stopRun.Dispose();
            }
        }

        if (outputs is not null)
        {
            DispatchOutputs(outputs);
        }

        if (statusToRaise is not null)
        {
            RaiseStatus(statusToRaise);
        }
    }

    public void Dispose()
    {
        Run? run;
        lock (_gate)
        {
            if (_disposed)
            {
                return;
            }

            _disposed = true;
            run = _run;
            _run = null;
        }

        if (run is not null)
        {
            run.RequestStop();
            JoinThread(run.Thread);
            run.Dispose();
        }

        if (_ownsProvider)
        {
            try
            {
                _provider.Dispose();
            }
            catch (Exception ex) when (ex is not OutOfMemoryException)
            {
                _logger.LogDebug(ex, "Disposing controller gamepad provider failed");
            }
        }
    }

    private void StartThreadLocked()
    {
        _logger.LogInformation(
            "Controller hotkey service starting: poll_hz={PollHz}",
            _config.PollHz);

        var run = new Run();
        var thread = new Thread(() => RunLoop(run))
        {
            IsBackground = true,
            Name = ThreadName,
        };
        run.Thread = thread;
        _run = run;
        thread.Start();
    }

    private void RunLoop(Run run)
    {
        while (!run.IsStopRequested)
        {
            bool failed = false;
            try
            {
                PollOnce(run);
            }
            catch (Exception ex) when (ex is not OutOfMemoryException)
            {
                // A failing provider or callback must not kill controller hotkeys
                // for the rest of the session; log and back off briefly.
                failed = true;
                _logger.LogWarning(ex, "Controller hotkey poll failed");
            }

            TimeSpan wait = failed ? ErrorBackoff : PollInterval();
            if (run.Wait(wait))
            {
                break;
            }
        }
    }

    private void PollOnce(Run run)
    {
        if (run.IsStopRequested)
        {
            return;
        }

        double now = _clock.MonotonicSeconds;
        IReadOnlyList<GamepadSlotSnapshot> snapshots =
            _provider.Poll(now) ?? Array.Empty<GamepadSlotSnapshot>();

        IReadOnlyList<ControllerEngineOutput> outputs;
        ControllerStatusSnapshot status;
        bool raiseStatus = false;

        lock (_gate)
        {
            if (_disposed || run.IsStopRequested || !_config.Enabled)
            {
                return;
            }

            outputs = _engine.Step(snapshots, now, _suppressDispatch);
            status = _engine.CurrentStatus;
            _status = status;
            if (!AreStatusesEquivalent(_lastNotifiedStatus, status))
            {
                _lastNotifiedStatus = status;
                raiseStatus = true;
            }
        }

        RaiseRawInputSampled(snapshots);
        DispatchOutputs(outputs);

        if (raiseStatus)
        {
            RaiseStatus(status);
        }
    }

    private TimeSpan PollInterval()
    {
        int pollHz;
        lock (_gate)
        {
            pollHz = _config.PollHz;
        }

        return TimeSpan.FromSeconds(1.0 / Math.Max(1, pollHz));
    }

    private static void JoinThread(Thread? thread)
    {
        if (thread is null || ReferenceEquals(thread, Thread.CurrentThread))
        {
            return;
        }

        thread.Join(StopJoinTimeout);
    }

    private void DispatchOutputs(IReadOnlyList<ControllerEngineOutput> outputs)
    {
        foreach (ControllerEngineOutput output in outputs)
        {
            if (output.Ptt is PttEvent ptt)
            {
                _logger.LogInformation(
                    "Controller hotkey PTT {Mode}: {Action}",
                    ptt.Mode.ToWire(),
                    ptt.Action.ToWire());
                RaisePtt(ptt);
            }
            else if (output.Action is ActionEvent action)
            {
                _logger.LogInformation("Controller hotkey action: {Action}", ActionName(action.Action));
                RaiseAction(action);
            }
        }
    }

    private void RaisePtt(PttEvent evt)
    {
        Action<PttEvent>? handlers = PttReceived;
        if (handlers is null)
        {
            return;
        }

        foreach (Delegate subscriber in handlers.GetInvocationList())
        {
            try
            {
                ((Action<PttEvent>)subscriber)(evt);
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Controller hotkey PTT callback failed");
            }
        }
    }

    private void RaiseAction(ActionEvent evt)
    {
        Action<ActionEvent>? handlers = ActionReceived;
        if (handlers is null)
        {
            return;
        }

        foreach (Delegate subscriber in handlers.GetInvocationList())
        {
            try
            {
                ((Action<ActionEvent>)subscriber)(evt);
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Controller hotkey action callback failed");
            }
        }
    }

    private void RaiseStatus(ControllerStatusSnapshot status)
    {
        Action<ControllerStatusSnapshot>? handlers = StatusChanged;
        if (handlers is null)
        {
            return;
        }

        foreach (Delegate subscriber in handlers.GetInvocationList())
        {
            try
            {
                ((Action<ControllerStatusSnapshot>)subscriber)(status);
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Controller hotkey status callback failed");
            }
        }
    }

    private void RaiseRawInputSampled(IReadOnlyList<GamepadSlotSnapshot> snapshots)
    {
        Action<GamepadSlotSnapshot>? handlers = RawInputSampled;
        if (handlers is null)
        {
            return;
        }

        Delegate[] subscribers = handlers.GetInvocationList();
        for (int i = 0; i < snapshots.Count; i++)
        {
            GamepadSlotSnapshot snapshot = snapshots[i];
            if (snapshot is null)
            {
                continue;
            }

            foreach (Delegate subscriber in subscribers)
            {
                try
                {
                    ((Action<GamepadSlotSnapshot>)subscriber)(snapshot);
                }
                catch (Exception ex)
                {
                    _logger.LogError(ex, "Controller hotkey raw input callback failed");
                }
            }
        }
    }

    private static bool AreStatusesEquivalent(ControllerStatusSnapshot left, ControllerStatusSnapshot right)
    {
        if (left.Enabled != right.Enabled
            || left.HasConnectedController != right.HasConnectedController
            || !string.Equals(left.ActiveDeviceId, right.ActiveDeviceId, StringComparison.Ordinal)
            || !string.Equals(left.ActiveDeviceLabel, right.ActiveDeviceLabel, StringComparison.Ordinal)
            || !string.Equals(left.ActiveFamily, right.ActiveFamily, StringComparison.Ordinal))
        {
            return false;
        }

        IReadOnlyList<GamepadSlotSnapshot> leftDevices = left.Devices;
        IReadOnlyList<GamepadSlotSnapshot> rightDevices = right.Devices;
        if (leftDevices.Count != rightDevices.Count)
        {
            return false;
        }

        for (int i = 0; i < leftDevices.Count; i++)
        {
            GamepadSlotSnapshot a = leftDevices[i];
            GamepadSlotSnapshot b = rightDevices[i];
            if (a.Connected != b.Connected
                || a.SlotIndex != b.SlotIndex
                || !string.Equals(a.DeviceId, b.DeviceId, StringComparison.Ordinal)
                || !string.Equals(a.DisplayName, b.DisplayName, StringComparison.Ordinal)
                || !string.Equals(a.DetectedFamily, b.DetectedFamily, StringComparison.Ordinal))
            {
                return false;
            }
        }

        return true;
    }

    private static string ActionName(HotkeyActionKind action) => action switch
    {
        HotkeyActionKind.StopSpeaking => "stop_speaking",
        HotkeyActionKind.SnapVision => "snap_vision",
        HotkeyActionKind.SnapClipboard => "snap_clipboard",
        HotkeyActionKind.SwitchProfile => "switch_profile",
        HotkeyActionKind.ResetMemory => "reset_memory",
        HotkeyActionKind.SaveGear => "save_gear",
        HotkeyActionKind.CompactSession => "compact_session",
        HotkeyActionKind.ToggleConversation => "conversation",
        HotkeyActionKind.ToggleMute => "toggle_mute",
        _ => throw new ArgumentOutOfRangeException(nameof(action), action, "Unknown HotkeyActionKind."),
    };

    private sealed class Run : IDisposable
    {
        private readonly ManualResetEventSlim _stop = new(false);
        private int _stopped;
        private int _disposed;

        public Thread Thread { get; set; } = null!;

        public bool IsStopRequested => Volatile.Read(ref _stopped) != 0;

        public void RequestStop()
        {
            Volatile.Write(ref _stopped, 1);
            try
            {
                _stop.Set();
            }
            catch (ObjectDisposedException)
            {
            }
        }

        public bool Wait(TimeSpan interval)
        {
            if (IsStopRequested)
            {
                return true;
            }

            try
            {
                return _stop.Wait(interval);
            }
            catch (ObjectDisposedException)
            {
                return true;
            }
        }

        public void Dispose()
        {
            if (Interlocked.Exchange(ref _disposed, 1) != 0)
            {
                return;
            }

            try
            {
                _stop.Dispose();
            }
            catch (ObjectDisposedException)
            {
            }
        }
    }
}
