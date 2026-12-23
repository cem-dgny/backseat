using Backseat.Core.Contracts;
using Backseat.Windows.Input;
using Xunit;

namespace Backseat.Windows.Tests.Input;

public sealed class XInputGamepadProviderTests
{
    [Fact]
    public void First_poll_probes_all_four_slots_and_reports_xinput_identity()
    {
        var api = new FakeXInputApi();
        api.SetConnected(2, XInputNative.A, packetNumber: 7);
        using var provider = new XInputGamepadProvider(api);

        IReadOnlyList<GamepadSlotSnapshot> snapshots = provider.Poll(0.0);

        Assert.Equal(4, snapshots.Count);
        for (int slot = 0; slot < 4; slot++)
        {
            Assert.Equal(1, api.CallCount(slot));
        }

        GamepadSlotSnapshot slot2 = snapshots[2];
        Assert.True(slot2.Connected);
        Assert.Equal("xinput:2", slot2.DeviceId);
        Assert.Equal(2, slot2.SlotIndex);
        Assert.Equal("Xbox Controller (Slot 3)", slot2.DisplayName);
        Assert.Equal("xbox", slot2.DetectedFamily);
        Assert.Equal(7u, slot2.PacketNumber);
        Assert.Equal(ControllerButtons.A, slot2.Buttons);

        GamepadSlotSnapshot slot0 = snapshots[0];
        Assert.False(slot0.Connected);
        Assert.Equal("xinput:0", slot0.DeviceId);
        Assert.Equal(0, slot0.SlotIndex);
        Assert.Equal("Xbox Controller (Slot 1)", slot0.DisplayName);
        Assert.Equal("xbox", slot0.DetectedFamily);
        Assert.Equal(0u, slot0.PacketNumber);
        Assert.Equal(ControllerButtons.None, slot0.Buttons);
    }

    [Fact]
    public void Disconnected_slot_backs_off_to_one_hz_while_connected_slot_polls_every_tick()
    {
        var api = new FakeXInputApi();
        api.SetConnected(0, XInputNative.A, packetNumber: 1);
        using var provider = new XInputGamepadProvider(api);

        for (int tick = 0; tick < 10; tick++)
        {
            provider.Poll(tick * 0.05);
        }

        Assert.Equal(10, api.CallCount(0));
        Assert.Equal(1, api.CallCount(1));
        Assert.Equal(1, api.CallCount(2));
        Assert.Equal(1, api.CallCount(3));

        provider.Poll(0.9);
        Assert.Equal(11, api.CallCount(0));
        Assert.Equal(1, api.CallCount(1));
        Assert.Equal(1, api.CallCount(2));
        Assert.Equal(1, api.CallCount(3));

        IReadOnlyList<GamepadSlotSnapshot> snapshots = provider.Poll(1.0);
        Assert.Equal(12, api.CallCount(0));
        Assert.Equal(2, api.CallCount(1));
        Assert.Equal(2, api.CallCount(2));
        Assert.Equal(2, api.CallCount(3));
        Assert.True(snapshots[0].Connected);
        Assert.False(snapshots[1].Connected);
    }

    [Fact]
    public void Packet_number_fast_path_reuses_cached_buttons_when_packet_is_unchanged()
    {
        var api = new FakeXInputApi();
        api.SetConnected(0, XInputNative.A, packetNumber: 5);
        using var provider = new XInputGamepadProvider(api);

        GamepadSlotSnapshot initial = provider.Poll(0.0)[0];
        Assert.Equal(5u, initial.PacketNumber);
        Assert.Equal(ControllerButtons.A, initial.Buttons);

        // Same packet number with different raw bits must reuse the cached
        // decode instead of re-reading the button mask.
        api.SetConnected(0, XInputNative.B, packetNumber: 5);
        GamepadSlotSnapshot cached = provider.Poll(0.01)[0];
        Assert.Equal(5u, cached.PacketNumber);
        Assert.Equal(ControllerButtons.A, cached.Buttons);

        // A new packet number decodes the new state.
        api.SetConnected(0, XInputNative.B | XInputNative.LeftShoulder, packetNumber: 6);
        GamepadSlotSnapshot changed = provider.Poll(0.02)[0];
        Assert.Equal(6u, changed.PacketNumber);
        Assert.Equal(ControllerButtons.B | ControllerButtons.Lb, changed.Buttons);
    }

    [Fact]
    public void Trigger_hysteresis_presses_at_140_holds_at_81_and_releases_at_80()
    {
        var api = new FakeXInputApi();
        using var provider = new XInputGamepadProvider(api);
        uint packet = 1;

        ControllerButtons PollWithTriggers(byte left, byte right)
        {
            api.SetConnected(0, packetNumber: packet++, leftTrigger: left, rightTrigger: right);
            return provider.Poll(packet * 0.01)[0].Buttons;
        }

        Assert.Equal(ControllerButtons.None, PollWithTriggers(139, 139));
        Assert.Equal(ControllerButtons.Lt | ControllerButtons.Rt, PollWithTriggers(140, 140));
        Assert.Equal(ControllerButtons.Lt | ControllerButtons.Rt, PollWithTriggers(81, 81));
        Assert.Equal(ControllerButtons.None, PollWithTriggers(80, 80));
        Assert.Equal(ControllerButtons.None, PollWithTriggers(139, 139));
    }

    [Fact]
    public void All_fourteen_digital_bits_map_to_exact_controller_buttons()
    {
        (ushort Raw, ControllerButtons Expected)[] cases =
        [
            (XInputNative.DpadUp, ControllerButtons.DpadUp),
            (XInputNative.DpadDown, ControllerButtons.DpadDown),
            (XInputNative.DpadLeft, ControllerButtons.DpadLeft),
            (XInputNative.DpadRight, ControllerButtons.DpadRight),
            (XInputNative.Start, ControllerButtons.Menu),
            (XInputNative.Back, ControllerButtons.View),
            (XInputNative.LeftThumb, ControllerButtons.L3),
            (XInputNative.RightThumb, ControllerButtons.R3),
            (XInputNative.LeftShoulder, ControllerButtons.Lb),
            (XInputNative.RightShoulder, ControllerButtons.Rb),
            (XInputNative.A, ControllerButtons.A),
            (XInputNative.B, ControllerButtons.B),
            (XInputNative.X, ControllerButtons.X),
            (XInputNative.Y, ControllerButtons.Y),
        ];

        var api = new FakeXInputApi();
        using var provider = new XInputGamepadProvider(api);
        uint packet = 1;

        foreach ((ushort raw, ControllerButtons expected) in cases)
        {
            api.SetConnected(0, raw, packetNumber: packet++);
            GamepadSlotSnapshot snapshot = provider.Poll(packet * 0.01)[0];
            Assert.Equal(expected, snapshot.Buttons);
        }
    }

    [Fact]
    public void Thumbstick_values_are_ignored_and_never_trigger_buttons()
    {
        var api = new FakeXInputApi();
        using var provider = new XInputGamepadProvider(api);
        api.SetConnected(
            0,
            buttons: 0,
            packetNumber: 1,
            thumbLX: short.MinValue,
            thumbLY: short.MaxValue,
            thumbRX: short.MaxValue,
            thumbRY: short.MinValue);

        GamepadSlotSnapshot snapshot = provider.Poll(0.0)[0];
        Assert.True(snapshot.Connected);
        Assert.Equal(ControllerButtons.None, snapshot.Buttons);

        api.SetConnected(
            0,
            buttons: XInputNative.A,
            packetNumber: 2,
            thumbLX: short.MaxValue,
            thumbLY: short.MinValue,
            thumbRX: short.MinValue,
            thumbRY: short.MaxValue);
        Assert.Equal(ControllerButtons.A, provider.Poll(0.01)[0].Buttons);
    }

    [Fact]
    public void GetState_exception_treats_slot_as_disconnected_and_recovers_after_backoff()
    {
        var api = new FakeXInputApi();
        api.Fail(0, new InvalidOperationException("native failure"));
        using var provider = new XInputGamepadProvider(api);

        IReadOnlyList<GamepadSlotSnapshot> first = provider.Poll(0.0);
        Assert.False(first[0].Connected);
        Assert.Equal(ControllerButtons.None, first[0].Buttons);
        Assert.Equal(1, api.CallCount(0));

        // Backoff still applies to a slot whose native read failed.
        provider.Poll(0.5);
        Assert.Equal(1, api.CallCount(0));

        api.ClearFailure(0);
        api.SetConnected(0, XInputNative.A, packetNumber: 3);
        IReadOnlyList<GamepadSlotSnapshot> recovered = provider.Poll(1.0);
        Assert.True(recovered[0].Connected);
        Assert.Equal(ControllerButtons.A, recovered[0].Buttons);
        Assert.Equal(2, api.CallCount(0));
    }

    [Fact]
    public void Non_success_result_code_is_reported_as_disconnected()
    {
        var api = new FakeXInputApi();
        api.SetConnected(0, XInputNative.A, packetNumber: 1);
        using var provider = new XInputGamepadProvider(api);

        Assert.True(provider.Poll(0.0)[0].Connected);

        api.SetResult(0, 5u);
        GamepadSlotSnapshot disconnected = provider.Poll(0.01)[0];
        Assert.False(disconnected.Connected);
        Assert.Equal(ControllerButtons.None, disconnected.Buttons);
        Assert.Equal(0u, disconnected.PacketNumber);
    }

    [Fact]
    public void Dispose_is_idempotent_and_stops_polling()
    {
        var api = new FakeXInputApi();
        var provider = new XInputGamepadProvider(api);

        provider.Dispose();
        provider.Dispose();

        Assert.Empty(provider.Poll(0.0));
        Assert.Equal(0, api.CallCount(0));
    }

    private sealed class FakeXInputApi : IXInputApi
    {
        private readonly object _gate = new();
        private readonly bool[] _connected = new bool[4];
        private readonly XInputState[] _states = new XInputState[4];
        private readonly int[] _calls = new int[4];
        private readonly Exception?[] _failures = new Exception?[4];
        private readonly uint?[] _results = new uint?[4];

        public int CallCount(int slot)
        {
            lock (_gate)
            {
                return _calls[slot];
            }
        }

        public void SetConnected(
            int slot,
            ushort buttons = 0,
            uint packetNumber = 1,
            byte leftTrigger = 0,
            byte rightTrigger = 0,
            short thumbLX = 0,
            short thumbLY = 0,
            short thumbRX = 0,
            short thumbRY = 0)
        {
            lock (_gate)
            {
                _connected[slot] = true;
                _failures[slot] = null;
                _results[slot] = null;
                _states[slot].PacketNumber = packetNumber;
                _states[slot].Gamepad.Buttons = buttons;
                _states[slot].Gamepad.LeftTrigger = leftTrigger;
                _states[slot].Gamepad.RightTrigger = rightTrigger;
                _states[slot].Gamepad.ThumbLX = thumbLX;
                _states[slot].Gamepad.ThumbLY = thumbLY;
                _states[slot].Gamepad.ThumbRX = thumbRX;
                _states[slot].Gamepad.ThumbRY = thumbRY;
            }
        }

        public void Fail(int slot, Exception exception)
        {
            lock (_gate)
            {
                _failures[slot] = exception;
            }
        }

        public void ClearFailure(int slot)
        {
            lock (_gate)
            {
                _failures[slot] = null;
            }
        }

        public void SetResult(int slot, uint result)
        {
            lock (_gate)
            {
                _results[slot] = result;
            }
        }

        public uint GetState(uint userIndex, out XInputState state)
        {
            int slot = (int)userIndex;
            lock (_gate)
            {
                _calls[slot]++;
                if (_failures[slot] is Exception failure)
                {
                    state = default;
                    throw failure;
                }

                if (_results[slot] is uint result)
                {
                    state = default;
                    return result;
                }

                if (!_connected[slot])
                {
                    state = default;
                    return XInputNative.ErrorDeviceNotConnected;
                }

                state = _states[slot];
                return XInputNative.ErrorSuccess;
            }
        }
    }
}
