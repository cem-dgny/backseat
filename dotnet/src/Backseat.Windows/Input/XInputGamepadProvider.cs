using Backseat.Core.Contracts;

namespace Backseat.Windows.Input;

/// <summary>
/// Passive XInput gamepad provider for slots 0..3. Reads state only
/// (XInputGetState), never blocks or suppresses input, backs disconnected slots
/// off to 1 Hz probes, reuses decoded buttons when dwPacketNumber is unchanged,
/// and discretizes analog triggers with hysteresis.
/// </summary>
public sealed class XInputGamepadProvider : IGamepadStateProvider
{
    public const int SlotCount = 4;
    public const double DisconnectedProbeIntervalSeconds = 1.0;
    public const byte TriggerPressThreshold = 140;
    public const byte TriggerReleaseThreshold = 80;

    private readonly IXInputApi _api;
    private readonly bool[] _slotConnected = new bool[SlotCount];
    private readonly bool[] _slotProbed = new bool[SlotCount];
    private readonly bool[] _hasPacket = new bool[SlotCount];
    private readonly double[] _lastProbeMono = new double[SlotCount];
    private readonly uint[] _lastPacketNumber = new uint[SlotCount];
    private readonly ControllerButtons[] _lastButtons = new ControllerButtons[SlotCount];
    private int _disposed;

    public XInputGamepadProvider(IXInputApi? api = null)
    {
        _api = api ?? new Win32XInputApi();
    }

    public IReadOnlyList<GamepadSlotSnapshot> Poll(double monotonicSeconds)
    {
        if (Volatile.Read(ref _disposed) != 0)
        {
            return Array.Empty<GamepadSlotSnapshot>();
        }

        var snapshots = new GamepadSlotSnapshot[SlotCount];
        for (int slot = 0; slot < SlotCount; slot++)
        {
            snapshots[slot] = PollSlot(slot, monotonicSeconds);
        }

        return snapshots;
    }

    public void Dispose()
    {
        Interlocked.Exchange(ref _disposed, 1);
    }

    private GamepadSlotSnapshot PollSlot(int slot, double now)
    {
        if (!_slotConnected[slot]
            && _slotProbed[slot]
            && now - _lastProbeMono[slot] < DisconnectedProbeIntervalSeconds)
        {
            return CreateSnapshot(slot, connected: false, packetNumber: 0, ControllerButtons.None);
        }

        _slotProbed[slot] = true;
        _lastProbeMono[slot] = now;

        uint result;
        XInputState state;
        try
        {
            result = _api.GetState((uint)slot, out state);
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            // A failing native read must never take down the polling thread.
            result = XInputNative.ErrorDeviceNotConnected;
            state = default;
        }

        if (result != XInputNative.ErrorSuccess)
        {
            _slotConnected[slot] = false;
            _hasPacket[slot] = false;
            _lastPacketNumber[slot] = 0;
            _lastButtons[slot] = ControllerButtons.None;
            return CreateSnapshot(slot, connected: false, packetNumber: 0, ControllerButtons.None);
        }

        _slotConnected[slot] = true;

        // dwPacketNumber fast path: when nothing changed on the pad, reuse the
        // previously decoded button mask instead of decoding all bits again.
        if (_hasPacket[slot] && state.PacketNumber == _lastPacketNumber[slot])
        {
            return CreateSnapshot(slot, connected: true, state.PacketNumber, _lastButtons[slot]);
        }

        ControllerButtons buttons = DecodeButtons(state.Gamepad, _lastButtons[slot]);
        _hasPacket[slot] = true;
        _lastPacketNumber[slot] = state.PacketNumber;
        _lastButtons[slot] = buttons;
        return CreateSnapshot(slot, connected: true, state.PacketNumber, buttons);
    }

    private static ControllerButtons DecodeButtons(in XInputGamepad gamepad, ControllerButtons previousButtons)
    {
        ControllerButtons buttons = ControllerButtons.None;
        ushort raw = gamepad.Buttons;

        if ((raw & XInputNative.DpadUp) != 0)
        {
            buttons |= ControllerButtons.DpadUp;
        }

        if ((raw & XInputNative.DpadDown) != 0)
        {
            buttons |= ControllerButtons.DpadDown;
        }

        if ((raw & XInputNative.DpadLeft) != 0)
        {
            buttons |= ControllerButtons.DpadLeft;
        }

        if ((raw & XInputNative.DpadRight) != 0)
        {
            buttons |= ControllerButtons.DpadRight;
        }

        if ((raw & XInputNative.Start) != 0)
        {
            buttons |= ControllerButtons.Menu;
        }

        if ((raw & XInputNative.Back) != 0)
        {
            buttons |= ControllerButtons.View;
        }

        if ((raw & XInputNative.LeftThumb) != 0)
        {
            buttons |= ControllerButtons.L3;
        }

        if ((raw & XInputNative.RightThumb) != 0)
        {
            buttons |= ControllerButtons.R3;
        }

        if ((raw & XInputNative.LeftShoulder) != 0)
        {
            buttons |= ControllerButtons.Lb;
        }

        if ((raw & XInputNative.RightShoulder) != 0)
        {
            buttons |= ControllerButtons.Rb;
        }

        if ((raw & XInputNative.A) != 0)
        {
            buttons |= ControllerButtons.A;
        }

        if ((raw & XInputNative.B) != 0)
        {
            buttons |= ControllerButtons.B;
        }

        if ((raw & XInputNative.X) != 0)
        {
            buttons |= ControllerButtons.X;
        }

        if ((raw & XInputNative.Y) != 0)
        {
            buttons |= ControllerButtons.Y;
        }

        // Analog triggers use press/release hysteresis so worn triggers or a
        // resting finger cannot chatter LT/RT chords. Values in the deadband
        // (81..139) keep the previous state.
        bool leftPressed = (previousButtons & ControllerButtons.Lt) != 0;
        if (gamepad.LeftTrigger >= TriggerPressThreshold)
        {
            leftPressed = true;
        }
        else if (gamepad.LeftTrigger <= TriggerReleaseThreshold)
        {
            leftPressed = false;
        }

        if (leftPressed)
        {
            buttons |= ControllerButtons.Lt;
        }

        bool rightPressed = (previousButtons & ControllerButtons.Rt) != 0;
        if (gamepad.RightTrigger >= TriggerPressThreshold)
        {
            rightPressed = true;
        }
        else if (gamepad.RightTrigger <= TriggerReleaseThreshold)
        {
            rightPressed = false;
        }

        if (rightPressed)
        {
            buttons |= ControllerButtons.Rt;
        }

        // Analog thumbsticks are intentionally ignored: only L3/R3 stick clicks
        // are bindable so stick drift can never trigger a hotkey.
        return buttons;
    }

    private static GamepadSlotSnapshot CreateSnapshot(
        int slot,
        bool connected,
        uint packetNumber,
        ControllerButtons buttons)
    {
        return new GamepadSlotSnapshot(
            DeviceId: $"xinput:{slot}",
            SlotIndex: slot,
            DisplayName: $"Xbox Controller (Slot {slot + 1})",
            DetectedFamily: "xbox",
            Connected: connected,
            PacketNumber: packetNumber,
            Buttons: buttons);
    }
}
