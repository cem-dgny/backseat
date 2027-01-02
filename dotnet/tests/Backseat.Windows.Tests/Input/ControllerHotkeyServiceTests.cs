using System.Collections.Concurrent;
using System.Diagnostics;
using Backseat.Core.Contracts;
using Backseat.Core.Hotkeys;
using Backseat.Windows.Input;
using Xunit;

namespace Backseat.Windows.Tests.Input;

public sealed class ControllerHotkeyServiceTests
{
    private static readonly TimeSpan WaitTimeout = TimeSpan.FromSeconds(3);

    [Fact]
    public void Start_when_disabled_spawns_no_thread_and_makes_zero_polls()
    {
        var provider = new FakeGamepadProvider();
        using var service = new ControllerHotkeyService(
            new ControllerHotkeysConfig { Enabled = false, PollHz = 60 },
            provider);
        var statuses = new ConcurrentQueue<ControllerStatusSnapshot>();
        service.StatusChanged += statuses.Enqueue;

        service.Start();
        Assert.False(service.IsRunning);

        Assert.Equal(0, provider.PollCount);
        Assert.Null(provider.PollerThread);
        Assert.Empty(statuses);
        Assert.False(service.CurrentStatus.Enabled);
        Assert.Equal(ControllerHotkeyEngine.NoControllerLabel, service.CurrentStatus.ActiveDeviceLabel);
        Assert.Empty(service.CurrentStatus.Devices);
    }

    [Fact]
    public void Enabled_service_fires_action_and_tap_ptt_events_from_polled_snapshots()
    {
        var provider = new FakeGamepadProvider();
        var actions = new ConcurrentQueue<ActionEvent>();
        var ptts = new ConcurrentQueue<PttEvent>();
        using var actionFired = new ManualResetEventSlim(false);
        using var pttFired = new ManualResetEventSlim(false);

        using var service = new ControllerHotkeyService(
            EnabledConfig(cfg =>
            {
                cfg.Conversation = "VIEW+DPAD_UP";
                cfg.PttVision = "VIEW+DPAD_RIGHT";
            }),
            provider);
        service.ActionReceived += evt =>
        {
            actions.Enqueue(evt);
            actionFired.Set();
        };
        service.PttReceived += evt =>
        {
            ptts.Enqueue(evt);
            if (evt.Action == PttAction.Press)
            {
                pttFired.Set();
            }
        };

        service.Start();
        Assert.True(service.IsRunning);
        Assert.True(WaitUntil(() => provider.SuccessPollCount >= 1), "service never polled");

        provider.Buttons = ControllerButtons.View | ControllerButtons.DpadUp;
        Assert.True(actionFired.Wait(WaitTimeout), "conversation chord did not fire");
        ActionEvent action = Assert.Single(actions);
        Assert.Equal(HotkeyActionKind.ToggleConversation, action.Action);
        Assert.True(action.Timestamp > 0.0);

        provider.Buttons = ControllerButtons.View | ControllerButtons.DpadRight;
        Assert.True(pttFired.Wait(WaitTimeout), "ptt chord did not fire");
        PttEvent press = Assert.Single(ptts);
        Assert.Equal(PttMode.Vision, press.Mode);
        Assert.Equal(PttAction.Press, press.Action);
        Assert.True(press.ForceTapMode);
        Assert.True(press.Timestamp > 0.0);
    }

    [Fact]
    public void SuppressDispatch_suppresses_ptt_and_action_but_still_emits_raw_input_sampled()
    {
        var provider = new FakeGamepadProvider();
        var ptts = new ConcurrentQueue<PttEvent>();
        var actions = new ConcurrentQueue<ActionEvent>();
        var raw = new ConcurrentQueue<GamepadSlotSnapshot>();
        using var rawSawChord = new ManualResetEventSlim(false);
        using var rawSawRelease = new ManualResetEventSlim(false);
        ControllerButtons chord = ControllerButtons.View | ControllerButtons.DpadUp;
        bool sawChord = false;

        using var service = new ControllerHotkeyService(
            EnabledConfig(cfg =>
            {
                cfg.Conversation = "VIEW+DPAD_UP";
                cfg.PttVision = "VIEW+DPAD_RIGHT";
            }),
            provider);
        service.SuppressDispatch = true;
        service.PttReceived += ptts.Enqueue;
        service.ActionReceived += actions.Enqueue;
        service.RawInputSampled += snapshot =>
        {
            raw.Enqueue(snapshot);
            if ((snapshot.Buttons & chord) == chord)
            {
                sawChord = true;
                rawSawChord.Set();
            }
            else if (sawChord && snapshot.Buttons == ControllerButtons.None)
            {
                rawSawRelease.Set();
            }
        };

        service.Start();
        Assert.True(WaitUntil(() => provider.SuccessPollCount >= 1), "service never polled");

        provider.Buttons = chord;
        Assert.True(rawSawChord.Wait(WaitTimeout), "raw input sample did not surface held chord");
        int pollAtChord = provider.PollCount;
        Assert.True(
            WaitUntil(() => provider.PollCount > pollAtChord),
            "polling did not continue after the suppressed chord");

        Assert.Empty(ptts);
        Assert.Empty(actions);
        Assert.Contains(raw, s => s.DeviceId == "xinput:0" && s.Connected);

        service.SuppressDispatch = false;
        provider.Buttons = ControllerButtons.None;
        Assert.True(rawSawRelease.Wait(WaitTimeout), "release was not sampled");

        provider.Buttons = chord;
        Assert.True(WaitUntil(() => !actions.IsEmpty, 1000), "action did not fire after suppression ended");
        Assert.Equal(HotkeyActionKind.ToggleConversation, Assert.Single(actions).Action);
        Assert.Empty(ptts);
    }

    [Fact]
    public void Reload_toggling_enabled_starts_and_stops_the_polling_thread()
    {
        var provider = new FakeGamepadProvider();
        using var service = new ControllerHotkeyService(
            new ControllerHotkeysConfig { Enabled = false, PollHz = 60 },
            provider);

        service.Start();
        Assert.False(service.IsRunning);
        Assert.Equal(0, provider.PollCount);

        service.Reload(EnabledConfig());
        Assert.True(service.IsRunning);
        Assert.True(WaitUntil(() => provider.SuccessPollCount >= 2), "enabled reload did not start polling");
        Assert.True(service.CurrentStatus.Enabled);

        service.Reload(new ControllerHotkeysConfig { Enabled = false, PollHz = 60 });
        Assert.False(service.IsRunning);
        Assert.NotNull(provider.PollerThread);
        Assert.False(provider.PollerThread!.IsAlive);
        int afterStop = provider.PollCount;
        Assert.Equal(afterStop, provider.PollCount);
        Assert.False(service.CurrentStatus.Enabled);

        service.Reload(EnabledConfig());
        Assert.True(service.IsRunning);
        Assert.True(WaitUntil(() => provider.PollCount > afterStop), "second enable did not restart polling");
    }

    [Fact]
    public void Reload_with_invalid_config_throws_without_disturbing_running_service()
    {
        var provider = new FakeGamepadProvider();
        using var service = new ControllerHotkeyService(EnabledConfig(), provider);
        service.Start();
        Assert.True(WaitUntil(() => provider.SuccessPollCount >= 1), "service never polled");

        var invalid = new ControllerHotkeysConfig { Enabled = false, PollHz = 10 };
        Assert.Throws<ArgumentException>(() => service.Reload(invalid));
        Assert.True(service.IsRunning);

        int before = provider.PollCount;
        Assert.True(WaitUntil(() => provider.PollCount > before + 2), "polling stopped after invalid reload");

        var invalidChord = new ControllerHotkeysConfig
        {
            Enabled = true,
            PollHz = 60,
            Conversation = "VIEW+NOPE",
        };
        ArgumentException ex = Assert.Throws<ArgumentException>(() => service.Reload(invalidChord));
        Assert.Contains("NOPE", ex.Message, StringComparison.Ordinal);
        Assert.True(service.IsRunning);
    }

    [Fact]
    public void Reload_while_hold_ptt_is_active_emits_synthetic_release()
    {
        var provider = new FakeGamepadProvider();
        var ptts = new ConcurrentQueue<PttEvent>();
        using var pressed = new ManualResetEventSlim(false);
        using var service = new ControllerHotkeyService(
            EnabledConfig(cfg =>
            {
                cfg.PttVision = "VIEW+DPAD_RIGHT";
                cfg.VoiceTriggerMode = "hold";
            }),
            provider);
        service.PttReceived += evt =>
        {
            ptts.Enqueue(evt);
            if (evt.Action == PttAction.Press)
            {
                pressed.Set();
            }
        };

        service.Start();
        Assert.True(WaitUntil(() => provider.SuccessPollCount >= 1), "service never polled");
        provider.Buttons = ControllerButtons.View | ControllerButtons.DpadRight;
        Assert.True(pressed.Wait(WaitTimeout), "hold PTT did not press");

        service.Reload(EnabledConfig(cfg =>
        {
            cfg.PttVision = "VIEW+DPAD_RIGHT";
            cfg.VoiceTriggerMode = "hold";
            cfg.HoldThresholdMs = 500;
        }));

        PttEvent[] events = ptts.ToArray();
        Assert.Equal(2, events.Length);
        Assert.Equal(PttMode.Vision, events[0].Mode);
        Assert.Equal(PttAction.Press, events[0].Action);
        Assert.False(events[0].ForceTapMode);
        Assert.Equal(PttMode.Vision, events[1].Mode);
        Assert.Equal(PttAction.Release, events[1].Action);
        Assert.False(events[1].ForceTapMode);

        // The still-held chord is reseeded after reload, so holding it must not
        // re-fire and releasing it must not emit a second synthetic release.
        int beforeRelease = provider.PollCount;
        Assert.True(
            WaitUntil(() => provider.PollCount >= beforeRelease + 3),
            "service stopped polling while the reseeded chord stayed held");
        Assert.Equal(2, ptts.Count);
        provider.Buttons = ControllerButtons.None;
        int atRelease = provider.PollCount;
        Assert.True(
            WaitUntil(() => provider.PollCount > atRelease + 1),
            "service stopped polling after the release poll");
        Assert.Equal(2, ptts.Count);
    }

    [Fact]
    public void Poll_exception_does_not_kill_the_polling_thread()
    {
        var provider = new FakeGamepadProvider { FailuresRemaining = 2 };
        using var rawSeen = new ManualResetEventSlim(false);
        using var service = new ControllerHotkeyService(EnabledConfig(), provider);
        service.RawInputSampled += _ => rawSeen.Set();

        service.Start();
        Assert.True(service.IsRunning);

        Assert.True(rawSeen.Wait(WaitTimeout), "polling thread did not recover after exceptions");
        Assert.True(service.IsRunning);
        Assert.True(provider.FailureCount >= 2);
        Assert.True(provider.SuccessPollCount >= 1);
    }

    [Fact]
    public void Dispose_stops_promptly_and_is_idempotent()
    {
        var provider = new FakeGamepadProvider();
        var service = new ControllerHotkeyService(EnabledConfig(), provider);
        service.Start();
        Assert.True(WaitUntil(() => provider.SuccessPollCount >= 1), "service never polled");
        Assert.True(service.IsRunning);

        service.Dispose();

        Assert.False(service.IsRunning);
        Assert.NotNull(provider.PollerThread);
        Assert.False(provider.PollerThread!.IsAlive);
        int afterDispose = provider.PollCount;

        service.Dispose();
        Assert.Equal(afterDispose, provider.PollCount);
        Assert.False(provider.PollerThread.IsAlive);
        service.Stop();
        Assert.Throws<ObjectDisposedException>(() => service.Start());
    }

    [Fact]
    public void Stop_joins_and_restarts_cleanly()
    {
        var provider = new FakeGamepadProvider();
        using var service = new ControllerHotkeyService(EnabledConfig(), provider);
        service.Start();
        Assert.True(WaitUntil(() => provider.SuccessPollCount >= 1), "service never polled");

        service.Stop();
        Assert.False(service.IsRunning);
        Assert.NotNull(provider.PollerThread);
        Assert.False(provider.PollerThread!.IsAlive);
        int afterStop = provider.PollCount;
        Assert.Equal(afterStop, provider.PollCount);

        service.Stop();
        Assert.False(service.IsRunning);

        service.Start();
        Assert.True(service.IsRunning);
        Assert.True(WaitUntil(() => provider.PollCount > afterStop), "restarted service did not poll");
    }

    [Fact]
    public void Status_changed_fires_only_when_status_changes_meaningfully()
    {
        var provider = new FakeGamepadProvider();
        var statuses = new ConcurrentQueue<ControllerStatusSnapshot>();
        using var service = new ControllerHotkeyService(EnabledConfig(), provider);
        service.StatusChanged += statuses.Enqueue;

        service.Start();
        Assert.True(WaitUntil(() => provider.SuccessPollCount >= 2 && !statuses.IsEmpty), "status was never published");
        int polls = provider.SuccessPollCount;

        Assert.True(WaitUntil(() => provider.SuccessPollCount >= polls + 4), "polling stalled");
        Assert.Single(statuses);

        ControllerStatusSnapshot status = statuses.Last();
        Assert.True(status.Enabled);
        Assert.True(status.HasConnectedController);
        Assert.Equal("xinput:0", status.ActiveDeviceId);
        Assert.Equal("Xbox Controller (Slot 1)", status.ActiveDeviceLabel);
        Assert.Equal("xbox", status.ActiveFamily);
        Assert.Single(status.Devices, d => d.Connected);
    }

    private static ControllerHotkeysConfig EnabledConfig(Action<ControllerHotkeysConfig>? configure = null)
    {
        var cfg = new ControllerHotkeysConfig { Enabled = true, PollHz = 60 };
        configure?.Invoke(cfg);
        return cfg;
    }

    private static bool WaitUntil(Func<bool> predicate, int timeoutMs = 3000)
    {
        var stopwatch = Stopwatch.StartNew();
        while (stopwatch.ElapsedMilliseconds < timeoutMs)
        {
            if (predicate())
            {
                return true;
            }

            Thread.Sleep(5);
        }

        return predicate();
    }

    private sealed class FakeGamepadProvider : IGamepadStateProvider
    {
        private readonly object _gate = new();
        private ControllerButtons _buttons;
        private bool _connected = true;
        private int _failuresRemaining;
        private int _failureCount;
        private int _successPollCount;
        private int _pollCount;
        private int _disposed;
        private Thread? _pollerThread;

        public int PollCount => Volatile.Read(ref _pollCount);

        public Thread? PollerThread => Volatile.Read(ref _pollerThread);

        public int SuccessPollCount => Volatile.Read(ref _successPollCount);

        public int FailureCount => Volatile.Read(ref _failureCount);

        public bool IsDisposed => Volatile.Read(ref _disposed) != 0;

        public bool Connected
        {
            get
            {
                lock (_gate)
                {
                    return _connected;
                }
            }
            set
            {
                lock (_gate)
                {
                    _connected = value;
                }
            }
        }

        public ControllerButtons Buttons
        {
            get
            {
                lock (_gate)
                {
                    return _buttons;
                }
            }
            set
            {
                lock (_gate)
                {
                    _buttons = value;
                }
            }
        }

        public int FailuresRemaining
        {
            get
            {
                lock (_gate)
                {
                    return _failuresRemaining;
                }
            }
            set
            {
                lock (_gate)
                {
                    _failuresRemaining = value;
                }
            }
        }

        public IReadOnlyList<GamepadSlotSnapshot> Poll(double monotonicSeconds)
        {
            Volatile.Write(ref _pollerThread, Thread.CurrentThread);
            Interlocked.Increment(ref _pollCount);
            lock (_gate)
            {
                if (_failuresRemaining > 0)
                {
                    _failuresRemaining--;
                    Interlocked.Increment(ref _failureCount);
                    throw new InvalidOperationException("simulated gamepad poll failure");
                }

                var snapshot = new GamepadSlotSnapshot(
                    DeviceId: "xinput:0",
                    SlotIndex: 0,
                    DisplayName: "Xbox Controller (Slot 1)",
                    DetectedFamily: "xbox",
                    Connected: _connected,
                    PacketNumber: 1,
                    Buttons: _buttons);
                Interlocked.Increment(ref _successPollCount);
                return [snapshot];
            }
        }

        public void Dispose()
        {
            Interlocked.Exchange(ref _disposed, 1);
        }
    }
}
