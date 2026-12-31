using Backseat.Core.Contracts;
using Backseat.Core.Hotkeys;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;

namespace Backseat.Windows.Input;

/// <summary>
/// Polls Win32 key state on a background thread and emits push-to-talk and
/// action hotkey events on edges. Semantics mirror the Python HotkeyListener:
/// single-key PTT yields to a configured chord, released modifiers never end
/// a hold, and a chord completed with the held PTT key is consumed.
/// </summary>
public sealed class HotkeyListenerService : IHotkeyService
{
    private readonly object _gate = new();
    private readonly object _dispatchGate = new();
    private readonly Queue<(PttEvent? Ptt, ActionEvent? Action)> _dispatchQueue = new();
    private readonly INativeKeyState _keyState;
    private readonly IClock _clock;
    private readonly ILogger _logger;
    private readonly List<(PttMode Mode, int[] Keys)> _pttBindings;
    private readonly List<(HotkeyActionKind Action, int[] Keys)> _actionBindings;
    private readonly Dictionary<PttMode, int[]> _pttKeys;
    private readonly Dictionary<PttMode, bool> _pttPrevDown;
    private readonly Dictionary<HotkeyActionKind, bool> _actionArmed;

    private HotkeysConfig _config;
    private PttMode? _activePtt;
    private Run? _run;
    private bool _disposed;
    private bool _draining;

    public HotkeyListenerService(
        HotkeysConfig cfg,
        INativeKeyState? keyState = null,
        IClock? clock = null,
        ILogger? logger = null)
    {
        ArgumentNullException.ThrowIfNull(cfg);

        _keyState = keyState ?? new Win32KeyState();
        _clock = clock ?? MonotonicClock.Instance;
        _logger = logger ?? NullLogger.Instance;

        HotkeyValidation.ValidateHotkeyConfig(cfg);
        (List<(PttMode Mode, int[] Keys)> pttBindings, List<(HotkeyActionKind Action, int[] Keys)> actionBindings) =
            CollectBindings(cfg);

        _config = cfg;
        _pttBindings = pttBindings;
        _actionBindings = actionBindings;
        _pttKeys = new Dictionary<PttMode, int[]>();
        _pttPrevDown = new Dictionary<PttMode, bool>();
        foreach ((PttMode mode, int[] keys) in _pttBindings)
        {
            _pttKeys[mode] = keys;
            _pttPrevDown[mode] = false;
        }

        _actionArmed = new Dictionary<HotkeyActionKind, bool>();
        foreach ((HotkeyActionKind action, _) in _actionBindings)
        {
            _actionArmed[action] = true;
        }
    }

    public event Action<PttEvent>? PttReceived;

    public event Action<ActionEvent>? ActionReceived;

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

    public void Start()
    {
        lock (_gate)
        {
            if (_disposed)
            {
                throw new ObjectDisposedException(nameof(HotkeyListenerService));
            }

            // A previous poller blocked in a callback is still tracked until it
            // exits; never start a second poller alongside it.
            if (_run?.Thread is { IsAlive: true })
            {
                return;
            }

            if (_run is not null)
            {
                _run.Dispose();
                _run = null;
            }

            (string pttSummary, string actionSummary) = BuildSummary(_config);
            _logger.LogInformation(
                "Hotkey listener starting: poll_hz={PollHz} ptt={Ptt} actions={Actions}",
                _config.PollHz,
                pttSummary,
                actionSummary);

            var run = new Run();
            var thread = new Thread(() => RunLoop(run))
            {
                IsBackground = true,
                Name = "BackseatHotkeyListener",
            };
            run.Thread = thread;
            _run = run;
            thread.Start();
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

            _activePtt = null;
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
            // Start cannot run a second poller concurrently with it.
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

    public void Reload(HotkeysConfig cfg)
    {
        ArgumentNullException.ThrowIfNull(cfg);

        // Validate and parse before touching live state so a bad config can
        // never disturb the current bindings or strand an active PTT hold.
        HotkeyValidation.ValidateHotkeyConfig(cfg);
        (List<(PttMode Mode, int[] Keys)> pttBindings, List<(HotkeyActionKind Action, int[] Keys)> actionBindings) =
            CollectBindings(cfg);

        bool hasRelease = false;
        string pttSummary;
        string actionSummary;
        int pollHz;

        lock (_gate)
        {
            if (_disposed)
            {
                throw new ObjectDisposedException(nameof(HotkeyListenerService));
            }

            if (_activePtt is PttMode active)
            {
                var releaseEvent = new PttEvent(active, PttAction.Release, _clock.MonotonicSeconds);
                _dispatchQueue.Enqueue((releaseEvent, null));
                hasRelease = true;
            }

            _config = cfg;
            _pttBindings.Clear();
            _pttBindings.AddRange(pttBindings);
            _actionBindings.Clear();
            _actionBindings.AddRange(actionBindings);

            _pttKeys.Clear();
            _pttPrevDown.Clear();
            foreach ((PttMode mode, int[] keys) in _pttBindings)
            {
                _pttKeys[mode] = keys;
                // Seed from current physical state so a key held across a
                // reload does not emit a duplicate Press until it is released.
                _pttPrevDown[mode] = AllDown(keys);
            }

            _activePtt = null;
            _actionArmed.Clear();
            foreach ((HotkeyActionKind action, _) in _actionBindings)
            {
                _actionArmed[action] = true;
            }

            (pttSummary, actionSummary) = BuildSummary(cfg);
            pollHz = cfg.PollHz;
        }

        _logger.LogInformation(
            "Hotkey bindings reloaded: poll_hz={PollHz} ptt={Ptt} actions={Actions}",
            pollHz,
            pttSummary,
            actionSummary);

        if (hasRelease)
        {
            DrainDispatchQueue();
        }
    }

    /// <summary>
    /// Samples key state once and dispatches any resulting events. Callbacks
    /// run outside the internal lock.
    /// </summary>
    public void PollOnce(double? now = null)
    {
        PttEvent? pttEvent = null;
        List<ActionEvent>? actionEvents = null;

        lock (_gate)
        {
            double timestamp = now ?? _clock.MonotonicSeconds;

            var downByMode = new Dictionary<PttMode, bool>(_pttBindings.Count);
            foreach ((PttMode mode, int[] keys) in _pttBindings)
            {
                downByMode[mode] = AllDown(keys);
            }

            if (_activePtt is PttMode active)
            {
                // Release depends only on the PTT binding's own keys.
                if (!downByMode.TryGetValue(active, out bool activeDown) || !activeDown)
                {
                    _activePtt = null;
                    pttEvent = new PttEvent(active, PttAction.Release, timestamp);
                }
            }
            else
            {
                foreach ((PttMode mode, int[] keys) in _pttBindings)
                {
                    if (!downByMode[mode] || _pttPrevDown.GetValueOrDefault(mode))
                    {
                        continue;
                    }

                    if (keys.Length == 1 && CompletesBoundChord(keys[0]))
                    {
                        continue;
                    }

                    _activePtt = mode;
                    pttEvent = new PttEvent(mode, PttAction.Press, timestamp);
                    break;
                }
            }

            _pttPrevDown.Clear();
            foreach (KeyValuePair<PttMode, bool> pair in downByMode)
            {
                _pttPrevDown[pair.Key] = pair.Value;
            }

            int[]? heldPttKeys = null;
            if (_activePtt is PttMode held)
            {
                heldPttKeys = _pttKeys[held];
            }

            foreach ((HotkeyActionKind action, int[] keys) in _actionBindings)
            {
                if (AllDown(keys))
                {
                    if (_actionArmed.GetValueOrDefault(action, true))
                    {
                        _actionArmed[action] = false;
                        if (heldPttKeys is not null && Intersects(heldPttKeys, keys))
                        {
                            // Chord completed with the held PTT key: not a command.
                            continue;
                        }

                        actionEvents ??= new List<ActionEvent>();
                        actionEvents.Add(new ActionEvent(action, timestamp));
                    }
                }
                else
                {
                    _actionArmed[action] = true;
                }
            }

            if (pttEvent is not null)
            {
                _dispatchQueue.Enqueue((pttEvent, null));
            }

            if (actionEvents is not null)
            {
                foreach (ActionEvent actionEvent in actionEvents)
                {
                    _dispatchQueue.Enqueue((null, actionEvent));
                }
            }
        }

        DrainDispatchQueue();
    }

    private void DrainDispatchQueue()
    {
        lock (_dispatchGate)
        {
            if (_draining)
            {
                return;
            }

            _draining = true;
        }

        try
        {
            while (true)
            {
                (PttEvent? Ptt, ActionEvent? Action) item;
                lock (_gate)
                {
                    if (_dispatchQueue.Count == 0)
                    {
                        _draining = false;
                        return;
                    }

                    item = _dispatchQueue.Dequeue();
                }

                if (item.Ptt is PttEvent pttEvent)
                {
                    _logger.LogInformation(
                        "Hotkey PTT {Mode}: {Action}",
                        pttEvent.Mode.ToWire(),
                        pttEvent.Action.ToWire());
                    RaisePtt(pttEvent);
                }
                else if (item.Action is ActionEvent actionEvent)
                {
                    _logger.LogInformation("Hotkey action: {Action}", ActionName(actionEvent.Action));
                    RaiseAction(actionEvent);
                }
            }
        }
        catch
        {
            lock (_gate)
            {
                _draining = false;
            }

            throw;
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
            _activePtt = null;
            run = _run;
            _run = null;
        }

        if (run is not null)
        {
            run.RequestStop();
            JoinThread(run.Thread);
            run.Dispose();
        }
    }

    private void RunLoop(Run run)
    {
        while (!run.IsStopRequested)
        {
            try
            {
                PollOnce();
            }
            catch (Exception ex)
            {
                // A failing poll or callback must not kill hotkeys for the rest
                // of the session.
                _logger.LogError(ex, "Hotkey poll failed");
            }

            if (WaitForNextPoll(run))
            {
                break;
            }
        }
    }

    private bool WaitForNextPoll(Run run)
    {
        int pollHz;
        lock (_gate)
        {
            pollHz = _config.PollHz;
        }

        TimeSpan interval = TimeSpan.FromSeconds(1.0 / Math.Max(1, pollHz));
        return run.Wait(interval);
    }

    private static void JoinThread(Thread? thread)
    {
        if (thread is null || ReferenceEquals(thread, Thread.CurrentThread))
        {
            return;
        }

        thread.Join(TimeSpan.FromSeconds(1));
    }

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

    private bool IsRawDown(int virtualKey)
    {
        return (_keyState.GetAsyncKeyState(virtualKey) & 0x8000) != 0;
    }

    private bool IsDown(int virtualKey)
    {
        if (VkMap.ModifierKeyAliases.TryGetValue(virtualKey, out IReadOnlyList<int>? aliases))
        {
            for (int i = 0; i < aliases.Count; i++)
            {
                if (IsRawDown(aliases[i]))
                {
                    return true;
                }
            }

            return false;
        }

        return IsRawDown(virtualKey);
    }

    private bool AllDown(int[] keys)
    {
        foreach (int key in keys)
        {
            if (!IsDown(key))
            {
                return false;
            }
        }

        return true;
    }

    private bool CompletesBoundChord(int virtualKey)
    {
        foreach ((_, int[] keys) in _actionBindings)
        {
            if (keys.Length <= 1 || Array.IndexOf(keys, virtualKey) < 0)
            {
                continue;
            }

            if (AllDown(keys))
            {
                return true;
            }
        }

        return false;
    }

    private static bool Intersects(int[] heldPttKeys, int[] chordKeys)
    {
        foreach (int key in chordKeys)
        {
            if (Array.IndexOf(heldPttKeys, key) >= 0)
            {
                return true;
            }
        }

        return false;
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
                _logger.LogError(ex, "Hotkey PTT callback failed");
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
                _logger.LogError(ex, "Hotkey action callback failed");
            }
        }
    }

    private static (List<(PttMode Mode, int[] Keys)> Ptt, List<(HotkeyActionKind Action, int[] Keys)> Actions) CollectBindings(
        HotkeysConfig cfg)
    {
        var ptt = new List<(PttMode Mode, int[] Keys)>();
        AddBinding(ptt, PttMode.Vision, cfg.PttVision);
        AddBinding(ptt, PttMode.Clipboard, cfg.PttClipboard);
        AddBinding(ptt, PttMode.Voice, cfg.PttVoiceOnly);

        var actions = new List<(HotkeyActionKind Action, int[] Keys)>();
        AddBinding(actions, HotkeyActionKind.StopSpeaking, cfg.StopSpeaking);
        AddBinding(actions, HotkeyActionKind.SnapVision, cfg.SnapVision);
        AddBinding(actions, HotkeyActionKind.SnapClipboard, cfg.SnapClipboard);
        AddBinding(actions, HotkeyActionKind.SwitchProfile, cfg.SwitchProfile);
        AddBinding(actions, HotkeyActionKind.ResetMemory, cfg.ResetMemory);
        AddBinding(actions, HotkeyActionKind.SaveGear, cfg.SaveGear);
        AddBinding(actions, HotkeyActionKind.CompactSession, cfg.CompactSession);
        AddBinding(actions, HotkeyActionKind.ToggleConversation, cfg.Conversation);
        AddBinding(actions, HotkeyActionKind.ToggleMicMute, cfg.ToggleMicMute);

        return (ptt, actions);
    }

    private static void AddBinding<T>(List<(T Kind, int[] Keys)> bindings, T kind, string? expression)
    {
        int[] keys = HotkeyBindingParser.Parse(expression);
        if (keys.Length > 0)
        {
            bindings.Add((kind, keys));
        }
    }

    private static (string Ptt, string Actions) BuildSummary(HotkeysConfig cfg)
    {
        var ptt = new List<string>();
        AddSummary(ptt, "vision", cfg.PttVision);
        AddSummary(ptt, "clipboard", cfg.PttClipboard);
        AddSummary(ptt, "voice", cfg.PttVoiceOnly);

        var actions = new List<string>();
        AddSummary(actions, "stop_speaking", cfg.StopSpeaking);
        AddSummary(actions, "snap_vision", cfg.SnapVision);
        AddSummary(actions, "snap_clipboard", cfg.SnapClipboard);
        AddSummary(actions, "switch_profile", cfg.SwitchProfile);
        AddSummary(actions, "reset_memory", cfg.ResetMemory);
        AddSummary(actions, "save_gear", cfg.SaveGear);
        AddSummary(actions, "compact_session", cfg.CompactSession);
        AddSummary(actions, "conversation", cfg.Conversation);
        AddSummary(actions, "toggle_mic_mute", cfg.ToggleMicMute);

        return (FormatSummary(ptt), FormatSummary(actions));
    }

    private static void AddSummary(List<string> entries, string name, string? expression)
    {
        string text = (expression ?? string.Empty).Trim();
        if (text.Length > 0)
        {
            entries.Add($"{name}={text}");
        }
    }

    private static string FormatSummary(List<string> entries)
    {
        return entries.Count == 0 ? "none" : string.Join(", ", entries);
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
        HotkeyActionKind.ToggleMicMute => "toggle_mic_mute",
        _ => throw new ArgumentOutOfRangeException(nameof(action), action, "Unknown HotkeyActionKind."),
    };
}
