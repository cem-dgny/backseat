using System.Collections.Generic;
using Backseat.Core.Contracts;

namespace Backseat.Core.Hotkeys;

/// <summary>
/// One dispatched controller result: either a PTT edge or a one-shot action.
/// </summary>
public sealed record ControllerEngineOutput(PttEvent? Ptt = null, ActionEvent? Action = null)
{
    public static ControllerEngineOutput FromPtt(PttEvent ptt) => new(Ptt: ptt);

    public static ControllerEngineOutput FromAction(ActionEvent action) => new(Action: action);
}

/// <summary>
/// Pure deterministic controller chord state machine. Performs zero Win32 calls so
/// debounce, long-press, chord-yield, hold-release, disconnect, and reload behavior
/// can be unit-tested with synthetic frames and timestamps.
/// </summary>
public sealed class ControllerHotkeyEngine
{
    public const double BrushDebounceSeconds = 0.040;
    public const int MinHoldThresholdMs = 250;
    public const int MaxHoldThresholdMs = 800;
    public const string NoControllerLabel = "No controller detected";

    private readonly List<Binding> _bindings = new();
    private readonly Dictionary<string, DeviceState> _devices = new(StringComparer.Ordinal);
    private readonly List<string> _deviceOrder = new();

    private ControllerHotkeysConfig _config;
    private ControllerStatusSnapshot _status;
    private double _lastTimestamp;
    private string? _activeDeviceId;

    public ControllerHotkeyEngine(ControllerHotkeysConfig config)
    {
        ArgumentNullException.ThrowIfNull(config);
        ControllerHotkeyValidation.ThrowIfInvalid(config);

        _config = config.Clone();
        _bindings.AddRange(BuildBindings(_config));
        _status = new ControllerStatusSnapshot(
            _config.Enabled,
            false,
            null,
            NoControllerLabel,
            string.Empty,
            Array.Empty<GamepadSlotSnapshot>());
    }

    public ControllerHotkeysConfig Config => _config.Clone();

    public ControllerStatusSnapshot CurrentStatus => _status;

    /// <summary>
    /// Samples one frame of snapshots and returns any PTT or action edges. When
    /// <paramref name="suppressDispatch"/> is true, live events are dropped while
    /// device status and connection tracking still update.
    /// </summary>
    public IReadOnlyList<ControllerEngineOutput> Step(
        IReadOnlyList<GamepadSlotSnapshot> snapshots,
        double monotonicSeconds,
        bool suppressDispatch = false)
    {
        ArgumentNullException.ThrowIfNull(snapshots);

        _lastTimestamp = monotonicSeconds;
        var outputs = new List<ControllerEngineOutput>();
        bool slotMode = IsSlotMode();

        var relevant = new List<GamepadSlotSnapshot>(snapshots.Count);
        var seenDeviceIds = new HashSet<string>(StringComparer.Ordinal);
        foreach (GamepadSlotSnapshot snapshot in snapshots)
        {
            if (snapshot is null)
            {
                continue;
            }

            if (slotMode && snapshot.SlotIndex != _config.DeviceSlot)
            {
                continue;
            }

            relevant.Add(snapshot);
            seenDeviceIds.Add(snapshot.DeviceId ?? string.Empty);
        }

        string? activeCandidate = null;
        foreach (GamepadSlotSnapshot snapshot in relevant)
        {
            ProcessSnapshot(snapshot, monotonicSeconds, suppressDispatch, outputs, ref activeCandidate);
        }

        // A tracked controller that disappears from the frame is treated as a
        // disconnect so a held PTT can never be stranded.
        if (_deviceOrder.Count > 0)
        {
            foreach (string deviceId in _deviceOrder.ToArray())
            {
                if (seenDeviceIds.Contains(deviceId))
                {
                    continue;
                }

                if (_devices.TryGetValue(deviceId, out DeviceState? state) && state.WasConnected)
                {
                    HandleDisconnect(state, monotonicSeconds, suppressDispatch, outputs);
                }
            }
        }

        UpdateStatus(relevant, activeCandidate);
        return outputs;
    }

    /// <summary>
    /// Validates and swaps bindings. Invalid configurations throw
    /// <see cref="ArgumentException"/> without disturbing live state. Valid reloads
    /// release any active hold-mode PTT, clear latched press state, and reseed from
    /// the next sampled frame so buttons held across the reload cannot misfire.
    /// </summary>
    public IReadOnlyList<ControllerEngineOutput> Reload(ControllerHotkeysConfig cfg)
    {
        ArgumentNullException.ThrowIfNull(cfg);
        ControllerHotkeyValidation.ThrowIfInvalid(cfg);
        List<Binding> newBindings = BuildBindings(cfg);

        var outputs = new List<ControllerEngineOutput>();
        double now = _lastTimestamp;
        foreach (string deviceId in _deviceOrder)
        {
            if (_devices.TryGetValue(deviceId, out DeviceState? state)
                && state.ActiveHoldPtt is PttMode active)
            {
                outputs.Add(ControllerEngineOutput.FromPtt(
                    new PttEvent(active, PttAction.Release, now, ForceTapMode: false)));
            }
        }

        _config = cfg.Clone();
        _bindings.Clear();
        _bindings.AddRange(newBindings);
        _devices.Clear();
        _deviceOrder.Clear();
        _activeDeviceId = null;
        _status = new ControllerStatusSnapshot(
            _config.Enabled,
            false,
            null,
            NoControllerLabel,
            string.Empty,
            Array.Empty<GamepadSlotSnapshot>());
        return outputs;
    }

    private void ProcessSnapshot(
        GamepadSlotSnapshot snapshot,
        double now,
        bool suppress,
        List<ControllerEngineOutput> outputs,
        ref string? activeCandidate)
    {
        string deviceId = snapshot.DeviceId ?? string.Empty;
        if (!_devices.TryGetValue(deviceId, out DeviceState? state))
        {
            state = new DeviceState();
            AddDeviceState(deviceId, state);
        }

        EnsureArrays(state);

        if (!snapshot.Connected)
        {
            if (state.WasConnected)
            {
                HandleDisconnect(state, now, suppress, outputs);
            }

            state.WasConnected = false;
            return;
        }

        if (!state.WasConnected)
        {
            SeedConnected(state, snapshot.Buttons);
            state.WasConnected = true;
            return;
        }

        ControllerButtons current = snapshot.Buttons;
        ControllerButtons previous = state.PrevButtons;
        state.PrevButtons = current;
        if (current != previous)
        {
            activeCandidate = deviceId;
        }

        if (suppress)
        {
            HandleSuppressed(state, current);
            return;
        }

        ProcessHeldButtons(state, current, now, outputs);
    }

    private void ProcessHeldButtons(
        DeviceState state,
        ControllerButtons current,
        double now,
        List<ControllerEngineOutput> outputs)
    {
        int count = _bindings.Count;

        // Advance hold timers for fully held bindings and re-arm released ones.
        for (int i = 0; i < count; i++)
        {
            ControllerButtons mask = _bindings[i].Mask;
            bool down = mask != ControllerButtons.None && (current & mask) == mask;
            if (down)
            {
                if (!state.Fired[i])
                {
                    state.DownSince[i] ??= now;
                }
            }
            else
            {
                state.Fired[i] = false;
                state.DownSince[i] = null;
            }
        }

        // Release an active hold-mode PTT as soon as its binding is no longer held.
        if (state.ActiveHoldPtt is PttMode active
            && state.ActiveHoldBinding >= 0
            && state.ActiveHoldBinding < count)
        {
            ControllerButtons activeMask = _bindings[state.ActiveHoldBinding].Mask;
            if (activeMask == ControllerButtons.None || (current & activeMask) != activeMask)
            {
                outputs.Add(ControllerEngineOutput.FromPtt(
                    new PttEvent(active, PttAction.Release, now, ForceTapMode: false)));
                state.ActiveHoldPtt = null;
                state.ActiveHoldBinding = -1;
            }
        }

        if (current == ControllerButtons.None)
        {
            state.ChordFiredSinceRelease = false;
            return;
        }

        // Any fully held chord blocks single-button bindings (chord-yield rule).
        bool anyChordHeld = false;
        for (int i = 0; i < count; i++)
        {
            Binding binding = _bindings[i];
            if (binding.ButtonCount < 2)
            {
                continue;
            }

            if (binding.Mask != ControllerButtons.None && (current & binding.Mask) == binding.Mask)
            {
                anyChordHeld = true;
                break;
            }
        }

        // Pick the highest-priority eligible binding: more buttons first, then
        // declaration order (conversation, ptt_vision, ..., snap_vision).
        int candidate = -1;
        int bestCount = 0;
        for (int i = 0; i < count; i++)
        {
            Binding binding = _bindings[i];
            bool down = binding.Mask != ControllerButtons.None && (current & binding.Mask) == binding.Mask;
            if (!down || state.Fired[i])
            {
                continue;
            }

            if (binding.ButtonCount == 1 && (anyChordHeld || state.ChordFiredSinceRelease))
            {
                continue;
            }

            if (binding.ButtonCount > bestCount)
            {
                candidate = i;
                bestCount = binding.ButtonCount;
            }
        }

        if (candidate < 0)
        {
            return;
        }

        double threshold = IsLongPressMode()
            ? Math.Clamp(_config.HoldThresholdMs, MinHoldThresholdMs, MaxHoldThresholdMs) / 1000.0
            : BrushDebounceSeconds;

        double? since = state.DownSince[candidate];
        if (since is null)
        {
            state.DownSince[candidate] = now;
            return;
        }

        if (now - since.Value + 1e-9 < threshold)
        {
            return;
        }

        Binding fired = _bindings[candidate];
        state.Fired[candidate] = true;
        if (fired.ButtonCount >= 2)
        {
            state.ChordFiredSinceRelease = true;
        }

        EmitBinding(fired, candidate, state, now, outputs);
    }

    private void EmitBinding(
        Binding binding,
        int bindingIndex,
        DeviceState state,
        double now,
        List<ControllerEngineOutput> outputs)
    {
        if (!binding.IsVoice)
        {
            outputs.Add(ControllerEngineOutput.FromAction(
                new ActionEvent(binding.ActionKind!.Value, now)));
            return;
        }

        bool holdPtt = !IsLongPressMode() && IsHoldVoiceMode();
        if (holdPtt)
        {
            outputs.Add(ControllerEngineOutput.FromPtt(
                new PttEvent(binding.VoiceMode, PttAction.Press, now, ForceTapMode: false)));
            state.ActiveHoldPtt = binding.VoiceMode;
            state.ActiveHoldBinding = bindingIndex;
        }
        else
        {
            outputs.Add(ControllerEngineOutput.FromPtt(
                new PttEvent(binding.VoiceMode, PttAction.Press, now, ForceTapMode: true)));
        }
    }

    private void HandleDisconnect(
        DeviceState state,
        double now,
        bool suppress,
        List<ControllerEngineOutput> outputs)
    {
        if (!suppress && state.ActiveHoldPtt is PttMode active)
        {
            outputs.Add(ControllerEngineOutput.FromPtt(
                new PttEvent(active, PttAction.Release, now, ForceTapMode: false)));
        }

        ClearPressState(state);
        state.WasConnected = false;
        state.PrevButtons = ControllerButtons.None;
    }

    private void HandleSuppressed(DeviceState state, ControllerButtons current)
    {
        // Do not fire anything during capture, and latch currently-held bindings so
        // lifting suppression mid-hold cannot emit a surprise trigger.
        for (int i = 0; i < _bindings.Count; i++)
        {
            ControllerButtons mask = _bindings[i].Mask;
            state.DownSince[i] = null;
            bool down = mask != ControllerButtons.None && (current & mask) == mask;
            state.Fired[i] = down;
        }

        if (current == ControllerButtons.None)
        {
            state.ChordFiredSinceRelease = false;
            state.ActiveHoldPtt = null;
            state.ActiveHoldBinding = -1;
            return;
        }

        if (state.ActiveHoldPtt is not null
            && state.ActiveHoldBinding >= 0
            && state.ActiveHoldBinding < _bindings.Count)
        {
            ControllerButtons activeMask = _bindings[state.ActiveHoldBinding].Mask;
            if (activeMask == ControllerButtons.None || (current & activeMask) != activeMask)
            {
                state.ActiveHoldPtt = null;
                state.ActiveHoldBinding = -1;
            }
        }
    }

    private static void ClearPressState(DeviceState state)
    {
        for (int i = 0; i < state.DownSince.Length; i++)
        {
            state.DownSince[i] = null;
            state.Fired[i] = false;
        }

        state.ChordFiredSinceRelease = false;
        state.ActiveHoldPtt = null;
        state.ActiveHoldBinding = -1;
    }

    private void SeedConnected(DeviceState state, ControllerButtons buttons)
    {
        ClearPressState(state);
        state.PrevButtons = buttons;

        // Seed from the first sampled state: buttons already held while connecting
        // or waking must not emit a press edge until they are released.
        for (int i = 0; i < _bindings.Count; i++)
        {
            ControllerButtons mask = _bindings[i].Mask;
            if (mask != ControllerButtons.None && (buttons & mask) == mask)
            {
                state.Fired[i] = true;
            }
        }
    }

    private void AddDeviceState(string deviceId, DeviceState state)
    {
        EnsureArrays(state);
        _devices[deviceId] = state;
        _deviceOrder.Add(deviceId);
    }

    private void EnsureArrays(DeviceState state)
    {
        if (state.DownSince.Length == _bindings.Count)
        {
            return;
        }

        state.DownSince = new double?[_bindings.Count];
        state.Fired = new bool[_bindings.Count];
        state.ChordFiredSinceRelease = false;
        state.ActiveHoldPtt = null;
        state.ActiveHoldBinding = -1;
    }

    private void UpdateStatus(List<GamepadSlotSnapshot> relevant, string? activeCandidate)
    {
        GamepadSlotSnapshot? active = null;

        if (!string.IsNullOrEmpty(activeCandidate))
        {
            active = FindConnected(relevant, activeCandidate);
            if (active is not null)
            {
                _activeDeviceId = active.DeviceId;
            }
        }

        if (active is null && !string.IsNullOrEmpty(_activeDeviceId))
        {
            active = FindConnected(relevant, _activeDeviceId);
            if (active is null)
            {
                _activeDeviceId = null;
            }
        }

        if (active is null)
        {
            foreach (GamepadSlotSnapshot snapshot in relevant)
            {
                if (snapshot.Connected)
                {
                    active = snapshot;
                    break;
                }
            }

            _activeDeviceId = active?.DeviceId;
        }

        _status = new ControllerStatusSnapshot(
            _config.Enabled,
            active is not null,
            active?.DeviceId,
            active?.DisplayName ?? NoControllerLabel,
            active?.DetectedFamily ?? string.Empty,
            relevant.ToArray());
    }

    private static GamepadSlotSnapshot? FindConnected(List<GamepadSlotSnapshot> snapshots, string deviceId)
    {
        foreach (GamepadSlotSnapshot snapshot in snapshots)
        {
            if (snapshot.Connected && string.Equals(snapshot.DeviceId ?? string.Empty, deviceId, StringComparison.Ordinal))
            {
                return snapshot;
            }
        }

        return null;
    }

    private bool IsSlotMode() => string.Equals(Normalize(_config.DeviceMode), "slot", StringComparison.Ordinal);

    private bool IsLongPressMode() => string.Equals(Normalize(_config.ActivationMode), "long_press", StringComparison.Ordinal);

    private bool IsHoldVoiceMode() => string.Equals(Normalize(_config.VoiceTriggerMode), "hold", StringComparison.Ordinal);

    private static string Normalize(string? value) => (value ?? string.Empty).Trim().ToLowerInvariant();

    private static List<Binding> BuildBindings(ControllerHotkeysConfig cfg)
    {
        var bindings = new List<Binding>(7);
        AddBinding(bindings, "conversation", cfg.Conversation, isVoice: false, PttMode.Vision, HotkeyActionKind.ToggleConversation);
        AddBinding(bindings, "ptt_vision", cfg.PttVision, isVoice: true, PttMode.Vision, null);
        AddBinding(bindings, "ptt_clipboard", cfg.PttClipboard, isVoice: true, PttMode.Clipboard, null);
        AddBinding(bindings, "ptt_voice_only", cfg.PttVoiceOnly, isVoice: true, PttMode.Voice, null);
        AddBinding(bindings, "stop_speaking", cfg.StopSpeaking, isVoice: false, PttMode.Vision, HotkeyActionKind.StopSpeaking);
        AddBinding(bindings, "toggle_mute", cfg.ToggleMute, isVoice: false, PttMode.Vision, HotkeyActionKind.ToggleMute);
        AddBinding(bindings, "snap_vision", cfg.SnapVision, isVoice: false, PttMode.Vision, HotkeyActionKind.SnapVision);
        return bindings;
    }

    private static void AddBinding(
        List<Binding> bindings,
        string field,
        string? expression,
        bool isVoice,
        PttMode voiceMode,
        HotkeyActionKind? actionKind)
    {
        string text = (expression ?? string.Empty).Trim();
        if (text.Length == 0)
        {
            return;
        }

        if (!ControllerChordParser.TryParse(text, out ControllerButtons mask, out string? error)
            || mask == ControllerButtons.None)
        {
            throw new ArgumentException($"controller_hotkeys.{field}: {error ?? "Invalid controller chord."}", nameof(expression));
        }

        bindings.Add(new Binding(
            field,
            mask,
            isVoice,
            voiceMode,
            actionKind,
            ControllerChordParser.CountButtons(mask)));
    }

    private sealed record Binding(
        string Field,
        ControllerButtons Mask,
        bool IsVoice,
        PttMode VoiceMode,
        HotkeyActionKind? ActionKind,
        int ButtonCount);

    private sealed class DeviceState
    {
        public bool WasConnected;
        public ControllerButtons PrevButtons;
        public double?[] DownSince = [];
        public bool[] Fired = [];
        public bool ChordFiredSinceRelease;
        public PttMode? ActiveHoldPtt;
        public int ActiveHoldBinding = -1;
    }
}
