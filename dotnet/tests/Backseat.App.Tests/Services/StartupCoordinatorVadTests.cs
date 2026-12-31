using Backseat.App.Services;
using Backseat.Core.Contracts;
using Backseat.Core.Events;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

namespace Backseat.App.Tests.Services;

public sealed class StartupCoordinatorVadTests
{
    [Fact]
    public async Task RunAsync_warms_vad_after_kokoro_and_before_agy_for_tap_vad()
    {
        var config = TapVadConfig();
        var bus = new UiEventBus();
        var llm = new AppTestLlmBackend();
        var orchestrator = new AppTestOrchestrator();
        var vad = new AppTestVoiceActivityDetector { EnsureReadyResult = true };
        var events = new List<UiEvent>();
        using IDisposable subscription = bus.Subscribe(events.Add, new InlineSynchronizationContext());
        StartupCoordinator coordinator = CreateCoordinator(config, bus, llm, orchestrator, vad);

        await coordinator.RunAsync();

        Assert.Equal(1, vad.EnsureReadyCalls);
        Assert.True(vad.IsReady);
        Assert.Equal(UiState.Ready, bus.GetSnapshot().State);
        Assert.Equal("F8 Talk \u00B7 Tap F9 + Screenshot", bus.GetSnapshot().Detail);
        Assert.Equal(1, llm.StartCalls);
        Assert.Equal(1, orchestrator.MarkReadyCalls);
        string[] details = events.OfType<UiStateEvent>().Select(evt => evt.Detail).ToArray();
        int kokoro = Array.IndexOf(details, "Loading Kokoro TTS");
        int vadIndex = Array.IndexOf(details, "Loading Silero VAD");
        int agy = Array.IndexOf(details, "Warming agy session");
        Assert.True(kokoro >= 0);
        Assert.True(vadIndex > kokoro);
        Assert.True(agy > vadIndex);
        Assert.DoesNotContain(events.OfType<UiErrorEvent>(), _ => true);
    }

    [Fact]
    public async Task RunAsync_reaches_ready_without_error_card_when_vad_unavailable()
    {
        var config = TapVadConfig();
        var bus = new UiEventBus();
        var orchestrator = new AppTestOrchestrator();
        var vad = new AppTestVoiceActivityDetector { EnsureReadyResult = false };
        var events = new List<UiEvent>();
        using IDisposable subscription = bus.Subscribe(events.Add, new InlineSynchronizationContext());
        StartupCoordinator coordinator = CreateCoordinator(
            config,
            bus,
            new AppTestLlmBackend(),
            orchestrator,
            vad);

        await coordinator.RunAsync();

        Assert.Equal(1, vad.EnsureReadyCalls);
        Assert.False(vad.IsReady);
        Assert.Equal(UiState.Ready, bus.GetSnapshot().State);
        Assert.Equal(1, orchestrator.MarkReadyCalls);
        Assert.DoesNotContain(events.OfType<UiErrorEvent>(), _ => true);
        Assert.Null(bus.GetSnapshot().Error);
    }

    [Fact]
    public async Task RunAsync_swallows_unexpected_vad_exception_and_reaches_ready()
    {
        var config = TapVadConfig();
        var bus = new UiEventBus();
        var orchestrator = new AppTestOrchestrator();
        var vad = new AppTestVoiceActivityDetector
        {
            OnEnsureReady = _ => Task.FromException<bool>(new InvalidOperationException("vad boom")),
        };
        var events = new List<UiEvent>();
        using IDisposable subscription = bus.Subscribe(events.Add, new InlineSynchronizationContext());
        StartupCoordinator coordinator = CreateCoordinator(
            config,
            bus,
            new AppTestLlmBackend(),
            orchestrator,
            vad);

        await coordinator.RunAsync();

        Assert.Equal(1, vad.EnsureReadyCalls);
        Assert.Equal(UiState.Ready, bus.GetSnapshot().State);
        Assert.Equal(1, orchestrator.MarkReadyCalls);
        Assert.DoesNotContain(events.OfType<UiErrorEvent>(), _ => true);
        Assert.Null(bus.GetSnapshot().Error);
    }

    [Fact]
    public async Task RunAsync_tap_rms_never_calls_vad_detector_or_emits_vad_detail()
    {
        var config = TapVadConfig(detector: "rms");
        var bus = new UiEventBus();
        var vad = new AppTestVoiceActivityDetector { EnsureReadyResult = true };
        var events = new List<UiEvent>();
        using IDisposable subscription = bus.Subscribe(events.Add, new InlineSynchronizationContext());
        StartupCoordinator coordinator = CreateCoordinator(
            config,
            bus,
            new AppTestLlmBackend(),
            new AppTestOrchestrator(),
            vad);

        await coordinator.RunAsync();

        Assert.Equal(0, vad.EnsureReadyCalls);
        Assert.Equal(UiState.Ready, bus.GetSnapshot().State);
        Assert.DoesNotContain(
            events.OfType<UiStateEvent>(),
            evt => evt.Detail == "Loading Silero VAD");
        Assert.DoesNotContain(events.OfType<UiErrorEvent>(), _ => true);
    }

    [Fact]
    public async Task RunAsync_cancellation_during_vad_warmup_stops_startup_cleanly()
    {
        var config = TapVadConfig();
        var bus = new UiEventBus();
        var llm = new AppTestLlmBackend();
        var orchestrator = new AppTestOrchestrator();
        var started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var vad = new AppTestVoiceActivityDetector
        {
            OnEnsureReady = async ct =>
            {
                started.TrySetResult();
                await Task.Delay(Timeout.InfiniteTimeSpan, ct).ConfigureAwait(false);
                return true;
            },
        };
        var events = new List<UiEvent>();
        using IDisposable subscription = bus.Subscribe(events.Add, new InlineSynchronizationContext());
        StartupCoordinator coordinator = CreateCoordinator(config, bus, llm, orchestrator, vad);
        using var cts = new CancellationTokenSource();

        Task runTask = coordinator.RunAsync(cts.Token);
        await started.Task.WaitAsync(TimeSpan.FromSeconds(5));
        cts.Cancel();
        await runTask.WaitAsync(TimeSpan.FromSeconds(5));

        Assert.Equal(1, vad.EnsureReadyCalls);
        Assert.Equal(0, llm.StartCalls);
        Assert.Equal(0, orchestrator.MarkReadyCalls);
        Assert.DoesNotContain(events.OfType<UiErrorEvent>(), _ => true);
        Assert.NotEqual(UiState.Error, bus.GetSnapshot().State);
        Assert.DoesNotContain(
            events.OfType<UiStateEvent>(),
            evt => evt.Detail == "Warming agy session");
    }

    [Fact]
    public async Task RunAsync_vad_warmup_timeout_logs_warning_and_reaches_ready()
    {
        var config = TapVadConfig();
        var bus = new UiEventBus();
        var llm = new AppTestLlmBackend();
        var orchestrator = new AppTestOrchestrator();
        var logger = new RecordingLogger();
        var vad = new AppTestVoiceActivityDetector
        {
            OnEnsureReady = async ct =>
            {
                await Task.Delay(Timeout.InfiniteTimeSpan, ct).ConfigureAwait(false);
                return true;
            },
        };
        var events = new List<UiEvent>();
        using IDisposable subscription = bus.Subscribe(events.Add, new InlineSynchronizationContext());
        StartupCoordinator coordinator = CreateCoordinator(
            config,
            bus,
            llm,
            orchestrator,
            vad,
            logger,
            TimeSpan.FromMilliseconds(50));

        await coordinator.RunAsync().WaitAsync(TimeSpan.FromSeconds(5));

        Assert.Equal(1, vad.EnsureReadyCalls);
        Assert.False(vad.IsReady);
        Assert.Equal(UiState.Ready, bus.GetSnapshot().State);
        Assert.Equal(1, llm.StartCalls);
        Assert.Equal(1, orchestrator.MarkReadyCalls);
        Assert.DoesNotContain(events.OfType<UiErrorEvent>(), _ => true);
        Assert.Contains(
            logger.Entries,
            entry => entry.Level == LogLevel.Warning
                && entry.Message == "Silero VAD startup warmup timed out; tap mode will use RMS fallback.");
        Assert.DoesNotContain(
            logger.Entries,
            entry => entry.Message.Contains("Silero VAD unavailable", StringComparison.Ordinal));
    }

    [Fact]
    public async Task RunAsync_warms_vad_for_open_mic_vad_mode()
    {
        var config = new AppConfig();
        config.Audio.RecordingMode = "open_mic";
        config.Audio.SilenceDetector = "vad";
        var bus = new UiEventBus();
        var vad = new AppTestVoiceActivityDetector { EnsureReadyResult = true };
        var events = new List<UiEvent>();
        using IDisposable subscription = bus.Subscribe(events.Add, new InlineSynchronizationContext());
        StartupCoordinator coordinator = CreateCoordinator(
            config,
            bus,
            new AppTestLlmBackend(),
            new AppTestOrchestrator(),
            vad);

        await coordinator.RunAsync();

        Assert.Equal(1, vad.EnsureReadyCalls);
        Assert.True(vad.IsReady);
        Assert.Equal(UiState.Ready, bus.GetSnapshot().State);
        Assert.Equal("F8 Talk \u00b7 Open Mic \u00b7 F9 + Screenshot", bus.GetSnapshot().Detail);
        Assert.Contains(
            events.OfType<UiStateEvent>(),
            evt => evt.Detail == "Loading Silero VAD");
    }

    [Fact]
    public async Task RunAsync_warms_vad_for_controller_tap_voice_mode_during_hold_mode()
    {
        var config = new AppConfig();
        config.Audio.RecordingMode = "hold";
        config.Audio.SilenceDetector = "vad";
        config.ControllerHotkeys.Enabled = true;
        config.ControllerHotkeys.VoiceTriggerMode = "tap";
        var bus = new UiEventBus();
        var vad = new AppTestVoiceActivityDetector { EnsureReadyResult = true };
        var events = new List<UiEvent>();
        using IDisposable subscription = bus.Subscribe(events.Add, new InlineSynchronizationContext());
        StartupCoordinator coordinator = CreateCoordinator(
            config,
            bus,
            new AppTestLlmBackend(),
            new AppTestOrchestrator(),
            vad);

        await coordinator.RunAsync();

        Assert.Equal(1, vad.EnsureReadyCalls);
        Assert.True(vad.IsReady);
        Assert.Equal(UiState.Ready, bus.GetSnapshot().State);
        Assert.Equal("F8 Talk \u00b7 Hold F9 + Screenshot", bus.GetSnapshot().Detail);
        Assert.Contains(
            events.OfType<UiStateEvent>(),
            evt => evt.Detail == "Loading Silero VAD");
    }

    [Fact]
    public async Task RunAsync_hold_mode_with_controller_disabled_does_not_warm_vad()
    {
        var config = new AppConfig();
        config.Audio.RecordingMode = "hold";
        config.Audio.SilenceDetector = "vad";
        var bus = new UiEventBus();
        var vad = new AppTestVoiceActivityDetector { EnsureReadyResult = true };
        var events = new List<UiEvent>();
        using IDisposable subscription = bus.Subscribe(events.Add, new InlineSynchronizationContext());
        StartupCoordinator coordinator = CreateCoordinator(
            config,
            bus,
            new AppTestLlmBackend(),
            new AppTestOrchestrator(),
            vad);

        await coordinator.RunAsync();

        Assert.Equal(0, vad.EnsureReadyCalls);
        Assert.Equal(UiState.Ready, bus.GetSnapshot().State);
        Assert.DoesNotContain(
            events.OfType<UiStateEvent>(),
            evt => evt.Detail == "Loading Silero VAD");
    }

    private static AppConfig TapVadConfig(string detector = "vad")
    {
        var config = new AppConfig();
        config.Audio.RecordingMode = "tap_silence";
        config.Audio.SilenceDetector = detector;
        return config;
    }

    private static StartupCoordinator CreateCoordinator(
        AppConfig config,
        UiEventBus bus,
        AppTestLlmBackend llm,
        AppTestOrchestrator orchestrator,
        AppTestVoiceActivityDetector vad,
        ILogger? logger = null,
        TimeSpan? vadWarmupTimeout = null)
    {
        return new StartupCoordinator(
            config,
            bus,
            orchestrator,
            new AppTestSpeechToText(),
            new AppTestTextToSpeech(),
            llm,
            new AppTestHotkeyService(),
            logger ?? NullLogger.Instance,
            rpcServer: null,
            clientLogPoller: null,
            prepareCuda: null,
            prepareCudaWithProgress: null,
            vad: vad,
            vadWarmupTimeout: vadWarmupTimeout ?? StartupCoordinator.DefaultVadWarmupTimeout);
    }

    private sealed class InlineSynchronizationContext : SynchronizationContext
    {
        public override void Post(SendOrPostCallback d, object? state) => d(state);
    }
}
