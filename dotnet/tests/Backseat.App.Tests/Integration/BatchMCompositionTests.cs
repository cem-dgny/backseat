using System.Collections.Concurrent;
using System.Diagnostics;
using System.IO;
using System.Windows;
using Backseat.App.Infrastructure;
using Backseat.App.Services;
using Backseat.App.Tests.Services;
using Backseat.App.Tests.Ui;
using Backseat.Core.Audio;
using Backseat.Core.Config;
using Backseat.Core.Contracts;
using Backseat.Core.Events;
using Backseat.Core.Llm;
using Backseat.Core.Orchestration;
using Xunit;

namespace Backseat.App.Tests.Integration;

public sealed class BatchMCompositionTests
{
    private static DrainingUiDispatcher? _dispatcher;

    private const string ConfigText = """
[profiles]
active = "poe2"

[profiles.poe2]
display_name = "Path of Exile 2"
prompt_file = "profiles/poe2.md"
gear_file = "profiles/poe2_gear.md"
character_file = "profiles/poe2_character.json"
handoff_file = "profiles/poe2_handoff.md"
memory_schema = "poe2"

[profiles.general]
display_name = "General Gaming"
prompt_file = "profiles/general.md"
character_file = "profiles/general_character.json"
handoff_file = "profiles/general_handoff.md"
memory_schema = "generic"
""";

    [Fact]
    public async Task AppHost_starts_cleanly_with_controller_hotkeys_disabled_by_default()
    {
        using var temp = new TempDirectory();
        string configPath = WriteConfig(temp);
        using var logger = new RotatingFileLogger(temp.Combine("logs"));
        var controller = new FakeControllerHotkeyService();
        AppHost host = CreateHost(temp, configPath, logger, controller: controller);
        try
        {
            Assert.Same(controller, host.ControllerHotkeys);
            Assert.False(host.ControllerHotkeys.CurrentStatus.Enabled);
            Assert.False(host.ControllerHotkeys.IsRunning);

            await host.StartAsync();
            await WaitUntilAsync(() => host.Shell.Live.State == UiState.Ready);

            Assert.False(host.Config.ControllerHotkeys.Enabled);
            Assert.False(host.ControllerHotkeys.CurrentStatus.Enabled);
            Assert.False(host.ControllerHotkeys.IsRunning);
            Assert.Equal(1, controller.StartCalls);
            Assert.False(controller.Disposed);
        }
        finally
        {
            await host.ShutdownAsync();
        }

        Assert.True(controller.Disposed);
    }

    [Fact]
    public async Task Controller_force_tap_ptt_runs_tap_vision_turn_while_keyboard_mode_is_hold()
    {
        using var temp = new TempDirectory();
        string configPath = WriteConfig(temp);
        using var logger = new RotatingFileLogger(temp.Combine("logs"));
        var hotkeys = new AppTestHotkeyService();
        var controller = new FakeControllerHotkeyService();
        AppHost host = CreateHost(
            temp,
            configPath,
            logger,
            hotkeys: hotkeys,
            controller: controller);
        try
        {
            await host.StartAsync();
            await WaitUntilAsync(() => host.Shell.Live.State == UiState.Ready);
            Assert.Equal("hold", host.Config.Audio.RecordingMode);

            hotkeys.RaisePtt(new PttEvent(PttMode.Vision, PttAction.Press, 1.0));
            await WaitUntilAsync(() => host.Bus.Snapshot.State == UiState.Listening);
            Assert.Equal("Hold vision PTT", host.Bus.Snapshot.Detail);

            controller.RaisePtt(new PttEvent(
                PttMode.Vision,
                PttAction.Press,
                2.0,
                ForceTapMode: true));
            await WaitUntilAsync(
                () => host.Bus.Snapshot.Detail == "Pause to send or tap to finish");

            Assert.Equal(UiState.Listening, host.Bus.Snapshot.State);
            Assert.Equal(PttMode.Vision, host.Bus.Snapshot.Mode);
            Assert.Equal("hold", host.Config.Audio.RecordingMode);
        }
        finally
        {
            await host.ShutdownAsync();
        }
    }

    [Fact]
    public async Task Controller_toggle_mute_flips_config_stops_speech_and_updates_ui_bus()
    {
        using var temp = new TempDirectory();
        string configPath = WriteConfig(temp);
        using var logger = new RotatingFileLogger(temp.Combine("logs"));
        AppHost? hostRef = null;
        var player = new RecordingAudioPlayer(() => hostRef?.Config.Audio.TtsMuted ?? false);
        var controller = new FakeControllerHotkeyService();
        var settingsEvents = new ConcurrentQueue<UiSettingsEvent>();
        AppHost host = CreateHost(
            temp,
            configPath,
            logger,
            controller: controller,
            player: player,
            disableChimes: false);
        hostRef = host;
        using IDisposable subscription = host.Bus.Subscribe(evt =>
        {
            if (evt is UiSettingsEvent settings)
            {
                settingsEvents.Enqueue(settings);
            }
        });
        try
        {
            await host.StartAsync();
            await WaitUntilAsync(() => host.Shell.Live.State == UiState.Ready);
            Assert.False(host.Config.Audio.TtsMuted);
            Assert.False(host.Bus.Snapshot.Ui.TtsMuted);

            host.Bus.EmitState(UiState.Speaking, detail: "Answer playing");
            int cancelsBefore = player.CancelCalls;

            controller.RaiseAction(new ActionEvent(HotkeyActionKind.ToggleMute, 1.0));
            await WaitUntilAsync(() => host.Config.Audio.TtsMuted);
            await WaitUntilAsync(() => host.Bus.Snapshot.Ui.TtsMuted);
            await WaitUntilAsync(() => host.Bus.Snapshot.Detail == "Controller: Voice muted");

            Assert.True(host.Config.Audio.TtsMuted);
            Assert.True(host.Bus.Snapshot.Ui.TtsMuted);
            Assert.True(player.CancelCalls > cancelsBefore);
            Assert.Equal(UiState.Ready, host.Bus.Snapshot.State);
            IReadOnlyList<SpeechPcm> afterMute = player.EnqueuedSnapshot();
            IReadOnlyList<bool> mutedFlagsAtEnqueue = player.MutedAtEnqueueSnapshot();
            Assert.NotEmpty(afterMute);
            Assert.Equal(1320, afterMute[0].Samples.Length);
            Assert.False(mutedFlagsAtEnqueue[0]);

            controller.RaiseAction(new ActionEvent(HotkeyActionKind.ToggleMute, 2.0));
            await WaitUntilAsync(() => !host.Config.Audio.TtsMuted);
            await WaitUntilAsync(() => !host.Bus.Snapshot.Ui.TtsMuted);
            await WaitUntilAsync(() => host.Bus.Snapshot.Detail == "Controller: Voice unmuted");

            Assert.False(host.Config.Audio.TtsMuted);
            Assert.False(host.Bus.Snapshot.Ui.TtsMuted);
            Assert.Equal(cancelsBefore + 1, player.CancelCalls);
            IReadOnlyList<SpeechPcm> afterUnmute = player.EnqueuedSnapshot();
            Assert.Equal(2, afterUnmute.Count);
            Assert.Equal(1320, afterUnmute[1].Samples.Length);
            Assert.Contains(settingsEvents, evt => evt.Settings.TtsMuted);
            Assert.Contains(settingsEvents, evt => !evt.Settings.TtsMuted);
        }
        finally
        {
            await host.ShutdownAsync();
        }
    }

    [Fact]
    public async Task Keyboard_and_controller_hotkeys_coexist_without_collisions()
    {
        using var temp = new TempDirectory();
        string configPath = WriteConfig(temp);
        using var logger = new RotatingFileLogger(temp.Combine("logs"));
        var hotkeys = new AppTestHotkeyService();
        var controller = new FakeControllerHotkeyService(new ControllerHotkeysConfig
        {
            Enabled = true,
            PttVision = "VIEW+DPAD_RIGHT",
            SnapVision = "L3+R3",
        });
        var orchestrator = new AppTestOrchestrator();
        AppHost host = CreateHost(
            temp,
            configPath,
            logger,
            hotkeys: hotkeys,
            controller: controller,
            orchestrator: orchestrator);
        try
        {
            await host.StartAsync();
            await WaitUntilAsync(() => host.Shell.Live.State == UiState.Ready);

            hotkeys.RaisePtt(new PttEvent(PttMode.Vision, PttAction.Press, 1.0));
            controller.RaisePtt(new PttEvent(
                PttMode.Voice,
                PttAction.Press,
                1.1,
                ForceTapMode: true));
            hotkeys.RaiseAction(new ActionEvent(HotkeyActionKind.SnapVision, 1.2));
            controller.RaiseAction(new ActionEvent(HotkeyActionKind.SnapVision, 1.3));

            await WaitUntilAsync(
                () => orchestrator.PttEvents.Count == 2 && orchestrator.ActionEvents.Count == 2);

            Assert.Equal(
                [
                    new PttEvent(PttMode.Vision, PttAction.Press, 1.0),
                    new PttEvent(PttMode.Voice, PttAction.Press, 1.1, ForceTapMode: true),
                ],
                orchestrator.PttEvents);
            Assert.Equal(
                [HotkeyActionKind.SnapVision, HotkeyActionKind.SnapVision],
                orchestrator.ActionEvents.Select(evt => evt.Action).ToArray());
            Assert.Equal(1, hotkeys.StartCalls);
            Assert.Equal(1, controller.StartCalls);
        }
        finally
        {
            await host.ShutdownAsync();
        }
    }

    [Fact]
    public async Task Controller_stop_speaking_plays_ack_chime_and_publishes_detail()
    {
        using var temp = new TempDirectory();
        string configPath = WriteConfig(temp);
        using var logger = new RotatingFileLogger(temp.Combine("logs"));
        var player = new RecordingAudioPlayer();
        var controller = new FakeControllerHotkeyService();
        AppHost host = CreateHost(
            temp,
            configPath,
            logger,
            controller: controller,
            player: player,
            disableChimes: false);
        try
        {
            await host.StartAsync();
            await WaitUntilAsync(() => host.Shell.Live.State == UiState.Ready);

            host.Bus.EmitState(UiState.Speaking, detail: "Answer playing");
            int cancelsBefore = player.CancelCalls;

            controller.RaiseAction(new ActionEvent(HotkeyActionKind.StopSpeaking, 1.0));
            await WaitUntilAsync(
                () => host.Bus.Snapshot.State == UiState.Ready
                    && host.Bus.Snapshot.Detail == "Controller: Stopped speaking");

            Assert.True(player.CancelCalls > cancelsBefore);
            IReadOnlyList<SpeechPcm> enqueued = player.EnqueuedSnapshot();
            Assert.Contains(enqueued, pcm => pcm.Samples.Length == 600);
        }
        finally
        {
            await host.ShutdownAsync();
        }
    }

    [Fact]
    public async Task Settings_patch_controller_hotkeys_reloads_live_without_restart_required()
    {
        using var temp = new TempDirectory();
        string configPath = WriteConfig(temp);
        using var logger = new RotatingFileLogger(temp.Combine("logs"));
        var controller = new FakeControllerHotkeyService();
        AppHost host = CreateHost(temp, configPath, logger, controller: controller);
        try
        {
            await host.StartAsync();
            await WaitUntilAsync(() => host.Shell.Live.State == UiState.Ready);

            ConfigPatchResult result = await host.Settings.PatchAsync(new ConfigPatch
            {
                ControllerHotkeys = new ControllerHotkeysConfigPatch
                {
                    Enabled = true,
                    PttVision = "VIEW+DPAD_RIGHT",
                    ToggleMute = "VIEW+DPAD_LEFT",
                },
            });

            Assert.Empty(result.RestartRequired);
            Assert.True(host.Config.ControllerHotkeys.Enabled);
            Assert.Equal("VIEW+DPAD_RIGHT", host.Config.ControllerHotkeys.PttVision);
            Assert.Equal("VIEW+DPAD_LEFT", host.Config.ControllerHotkeys.ToggleMute);
            IReadOnlyList<ControllerHotkeysConfig> reloads = controller.Reloads;
            Assert.Single(reloads);
            Assert.True(reloads[0].Enabled);
            Assert.Equal("VIEW+DPAD_RIGHT", reloads[0].PttVision);
            Assert.Equal("VIEW+DPAD_LEFT", reloads[0].ToggleMute);
            Assert.True(controller.IsRunning);

            ConfigPatchResult audioResult = await host.Settings.PatchAsync(new ConfigPatch
            {
                Audio = new AudioConfigPatch { ChimesEnabled = false },
            });

            Assert.Empty(audioResult.RestartRequired);
            Assert.Single(controller.Reloads);
        }
        finally
        {
            await host.ShutdownAsync();
        }
    }

    [Fact]
    public async Task AppHost_dispose_stops_and_disposes_controller_hotkeys_within_budget()
    {
        using var temp = new TempDirectory();
        string configPath = WriteConfig(temp);
        using var logger = new RotatingFileLogger(temp.Combine("logs"));
        var controller = new FakeControllerHotkeyService(new ControllerHotkeysConfig
        {
            Enabled = true,
            PttVision = "VIEW+DPAD_RIGHT",
        });
        AppHost host = CreateHost(temp, configPath, logger, controller: controller);

        await host.StartAsync();
        await WaitUntilAsync(() => host.Shell.Live.State == UiState.Ready);
        Assert.True(controller.IsRunning);

        var stopwatch = Stopwatch.StartNew();
        host.Dispose();
        stopwatch.Stop();

        Assert.True(controller.StopCalls >= 1);
        Assert.True(controller.DisposeCalls >= 1);
        Assert.True(controller.Disposed);
        Assert.False(controller.IsRunning);
        Assert.True(host.IsShutdown);
        Assert.True(
            stopwatch.Elapsed <= AppHost.TotalShutdownBudget,
            $"Dispose took {stopwatch.Elapsed} which exceeds {AppHost.TotalShutdownBudget}.");
    }

    [Fact]
    public async Task Controller_status_changes_flow_into_settings_view_model_and_wire_recorder_and_diagnostics()
    {
        using var temp = new TempDirectory();
        string configPath = WriteConfig(temp);
        using var logger = new RotatingFileLogger(temp.Combine("logs"));
        var controller = new FakeControllerHotkeyService();
        AppHost host = CreateHost(temp, configPath, logger, controller: controller);
        try
        {
            await host.StartAsync();
            await WaitUntilAsync(() => host.Shell.Live.State == UiState.Ready);
            await host.Shell.Settings.LoadAsync();

            Assert.False(host.Shell.Settings.HasConnectedController);
            Assert.Contains("No controller detected", host.Shell.Settings.ControllerStatusText);
            Assert.True(host.Shell.Settings.TestControllerCommand.CanExecute(null));

            var connected = new ControllerStatusSnapshot(
                Enabled: true,
                HasConnectedController: true,
                ActiveDeviceId: "slot:0",
                ActiveDeviceLabel: "Xbox Controller (Slot 1)",
                ActiveFamily: "xbox",
                Devices: []);
            controller.RaiseStatus(connected);

            await WaitUntilAsync(
                () => host.Shell.Settings.HasConnectedController
                    && host.Shell.Settings.ControllerStatusText == "Xbox Controller (Slot 1)"
                    && host.Shell.Settings.ControllerRecorder.DetectedFamily == "xbox",
                () => $"connected={host.Shell.Settings.HasConnectedController}, text={host.Shell.Settings.ControllerStatusText}, family={host.Shell.Settings.ControllerRecorder.DetectedFamily}");

            Assert.True(host.Shell.Settings.TestControllerCommand.CanExecute(null));

            var firstField = host.Shell.Settings.ControllerRecorder.Fields[0];
            host.Shell.Settings.ControllerRecorder.BeginRecording(firstField);
            Assert.True(host.Shell.Settings.ControllerRecorder.IsRecording);
            Assert.True(controller.SuppressDispatch);

            host.Shell.Settings.ControllerRecorder.CancelRecording();
            Assert.False(host.Shell.Settings.ControllerRecorder.IsRecording);
            Assert.False(controller.SuppressDispatch);

            var disconnected = new ControllerStatusSnapshot(
                Enabled: true,
                HasConnectedController: false,
                ActiveDeviceId: null,
                ActiveDeviceLabel: "No controller detected",
                ActiveFamily: "generic",
                Devices: []);
            controller.RaiseStatus(disconnected);

            await WaitUntilAsync(
                () => !host.Shell.Settings.HasConnectedController
                    && host.Shell.Settings.ControllerStatusText.Contains("No controller detected", StringComparison.Ordinal));
        }
        finally
        {
            await host.ShutdownAsync();
        }
    }

    private static string WriteConfig(TempDirectory temp)
    {
        string configPath = temp.WriteFile("config.toml", ConfigText);
        temp.WriteFile("profiles/poe2.md", "# Path of Exile 2\n");
        temp.WriteFile("profiles/general.md", "# General Gaming\n");
        return configPath;
    }

    private static AppHost CreateHost(
        TempDirectory temp,
        string configPath,
        RotatingFileLogger logger,
        AppTestHotkeyService? hotkeys = null,
        FakeControllerHotkeyService? controller = null,
        IOrchestrator? orchestrator = null,
        IAudioPlayer? player = null,
        bool disableChimes = true)
    {
        var dispatcher = new DrainingUiDispatcher();
        _dispatcher = dispatcher;
        return CompositionRoot.Create(
            new StartupOptions
            {
                ConfigPath = configPath,
                RepositoryRoot = temp.Root,
                SessionWorkdir = temp.Combine("session"),
                LogDirectory = temp.Combine("logs"),
            },
            new AppHostDependencies
            {
                Logger = logger,
                Dispatcher = dispatcher,
                SpeechToText = new AppTestSpeechToText(),
                TextToSpeech = new AppTestTextToSpeech(),
                LlmBackend = new AppTestLlmBackend(),
                Orchestrator = orchestrator,
                Hotkeys = hotkeys ?? new AppTestHotkeyService(),
                ControllerHotkeys = controller,
                Recorder = new AppTestRecorder(),
                Player = player ?? new AppTestPlayer(),
                ScreenCapture = new AppTestScreenCapture(),
                Clipboard = new AppTestClipboard(),
                ClipboardWatcher = new FakeClipboardWatcher(),
                AudioDeviceService = new AppTestAudioDeviceService(),
                LlmModelDiscoveryService = new FakeLlmModelDiscoveryService(),
                DisableChimes = disableChimes,
                DisableClientLog = true,
                PrepareCuda = _ => Task.CompletedTask,
            });
    }

    private static async Task WaitUntilAsync(
        Func<bool> condition,
        Func<string>? describe = null)
    {
        DateTime deadline = DateTime.UtcNow.AddSeconds(10);
        while (true)
        {
            _dispatcher?.Drain();
            if (condition())
            {
                return;
            }

            if (DateTime.UtcNow >= deadline)
            {
                break;
            }

            await Task.Delay(10);
        }

        _dispatcher?.Drain();
        Assert.True(
            condition(),
            describe is null
                ? "Timed out waiting for expected composition state."
                : "Timed out waiting for expected composition state: " + describe());
    }

    private sealed class FakeClipboardWatcher : IClipboardWatcher
    {
        public event Action<uint>? ClipboardUpdated
        {
            add { }
            remove { }
        }

        public bool IsRunning { get; private set; }

        public void Start() => IsRunning = true;

        public void Stop() => IsRunning = false;

        public void Dispose() => IsRunning = false;
    }

    private sealed class FakeControllerHotkeyService : IControllerHotkeyService
    {
        private readonly object _gate = new();
        private readonly List<ControllerHotkeysConfig> _reloads = [];
        private ControllerHotkeysConfig _config;
        private ControllerStatusSnapshot _status;

        public FakeControllerHotkeyService(ControllerHotkeysConfig? config = null)
        {
            _config = (config ?? new ControllerHotkeysConfig()).Clone();
            _status = BuildStatus(_config.Enabled);
        }

        public event Action<PttEvent>? PttReceived;

        public event Action<ActionEvent>? ActionReceived;

        public event Action<ControllerStatusSnapshot>? StatusChanged;

        public event Action<GamepadSlotSnapshot>? RawInputSampled;

        public bool IsRunning { get; private set; }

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

        public bool SuppressDispatch { get; set; }

        public int StartCalls { get; private set; }

        public int StopCalls { get; private set; }

        public int DisposeCalls { get; private set; }

        public bool Disposed { get; private set; }

        public IReadOnlyList<ControllerHotkeysConfig> Reloads
        {
            get
            {
                lock (_gate)
                {
                    return _reloads.Select(config => config.Clone()).ToArray();
                }
            }
        }

        public void Start()
        {
            StartCalls++;
            IsRunning = _config.Enabled;
        }

        public void Stop()
        {
            StopCalls++;
            IsRunning = false;
        }

        public void Reload(ControllerHotkeysConfig cfg)
        {
            ArgumentNullException.ThrowIfNull(cfg);
            lock (_gate)
            {
                _config = cfg.Clone();
                _reloads.Add(_config.Clone());
                _status = BuildStatus(_config.Enabled);
                IsRunning = _config.Enabled;
            }
        }

        public void Dispose()
        {
            DisposeCalls++;
            Disposed = true;
            IsRunning = false;
        }

        public void RaisePtt(PttEvent evt) => PttReceived?.Invoke(evt);

        public void RaiseAction(ActionEvent evt) => ActionReceived?.Invoke(evt);

        public void RaiseStatus(ControllerStatusSnapshot status) => StatusChanged?.Invoke(status);

        public void RaiseRawInput(GamepadSlotSnapshot snapshot) => RawInputSampled?.Invoke(snapshot);

        private static ControllerStatusSnapshot BuildStatus(bool enabled) =>
            new(enabled, false, null, "No controller detected", "generic", []);
    }

    private sealed class RecordingAudioPlayer : IAudioPlayer
    {
        private readonly object _gate = new();
        private readonly Func<bool> _isMuted;
        private readonly List<SpeechPcm> _enqueued = [];
        private readonly List<bool> _mutedAtEnqueue = [];

        public RecordingAudioPlayer(Func<bool>? isMuted = null)
        {
            _isMuted = isMuted ?? (() => false);
        }

        public int CancelCalls { get; private set; }

        public int StartCalls { get; private set; }

        public int CloseCalls { get; private set; }

        public bool Disposed { get; private set; }

        public void Start() => StartCalls++;

        public void Enqueue(SpeechPcm pcm)
        {
            lock (_gate)
            {
                _enqueued.Add(pcm);
                _mutedAtEnqueue.Add(_isMuted());
            }
        }

        public void Cancel() => CancelCalls++;

        public Task<bool> WaitUntilDoneAsync(TimeSpan? timeout = null, CancellationToken ct = default) =>
            Task.FromResult(true);

        public void Close() => CloseCalls++;

        public void Dispose() => Disposed = true;

        public IReadOnlyList<SpeechPcm> EnqueuedSnapshot()
        {
            lock (_gate)
            {
                return _enqueued.ToArray();
            }
        }

        public IReadOnlyList<bool> MutedAtEnqueueSnapshot()
        {
            lock (_gate)
            {
                return _mutedAtEnqueue.ToArray();
            }
        }
    }
}
