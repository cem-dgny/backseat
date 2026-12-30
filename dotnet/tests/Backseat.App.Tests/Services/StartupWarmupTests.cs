using Backseat.App.Services;
using Backseat.Core.Contracts;
using Backseat.Core.Events;
using Backseat.Core.Security;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

namespace Backseat.App.Tests.Services;

public sealed class StartupWarmupTests
{
    [Fact]
    public async Task RunAsync_emits_ordered_warmup_steps_with_progress_and_clears_on_ready()
    {
        var config = new AppConfig();
        config.Stt.Model = "base.en";
        config.Tts.Voice = "af_heart";
        config.Llm.Model = "gemini-4-neon-low";
        config.Llm.Effort = "high";
        var bus = new UiEventBus();
        var stt = new ProgressSpeechToText();
        var tts = new ProgressTextToSpeech();
        var llm = new AppTestLlmBackend();
        var orchestrator = new AppTestOrchestrator();
        var hotkeys = new AppTestHotkeyService();
        var events = new List<UiEvent>();
        using IDisposable subscription = bus.Subscribe(events.Add, new InlineSynchronizationContext());
        var coordinator = new StartupCoordinator(
            config,
            bus,
            orchestrator,
            stt,
            tts,
            llm,
            hotkeys,
            NullLogger.Instance,
            prepareCudaWithProgress: (_, progress) =>
            {
                progress?.Report(0.5);
                return Task.CompletedTask;
            });

        await coordinator.RunAsync();

        Assert.Equal(UiState.Ready, bus.GetSnapshot().State);
        Assert.Equal("F8 Talk \u00B7 Hold F9 + Screenshot", bus.GetSnapshot().Detail);
        Assert.Null(bus.GetSnapshot().Warmup);
        Assert.Equal(1, stt.ProgressWarmupCalls);
        Assert.Equal(0, stt.ParameterlessWarmupCalls);
        Assert.Equal(1, tts.ProgressWarmupCalls);
        Assert.Equal(0, tts.ParameterlessWarmupCalls);
        Assert.Equal(1, llm.StartCalls);
        Assert.Equal(1, orchestrator.MarkReadyCalls);
        Assert.True(hotkeys.Started);

        List<WarmupProgress> warmups = events
            .OfType<UiWarmupEvent>()
            .Select(evt => evt.Progress)
            .ToList();
        Assert.NotEmpty(warmups);

        string[] order =
        [
            WarmupStepIds.Cuda,
            WarmupStepIds.ClientLog,
            WarmupStepIds.Whisper,
            WarmupStepIds.Kokoro,
            WarmupStepIds.Agy,
        ];
        int[] firstRunningEvents = order
            .Select(id => warmups.FindIndex(progress => progress.Steps.Any(
                step => step.Id == id && step.State == WarmupStepState.Running)))
            .ToArray();
        Assert.All(firstRunningEvents, index => Assert.True(index >= 0));
        Assert.Equal(firstRunningEvents.OrderBy(index => index).ToArray(), firstRunningEvents);

        Assert.Contains(warmups, progress => Step(progress, WarmupStepIds.Cuda).ProgressPercent == 50.0);
        Assert.Contains(warmups, progress => Step(progress, WarmupStepIds.Whisper).ProgressPercent == 42.0);
        Assert.Contains(warmups, progress => Step(progress, WarmupStepIds.Kokoro).ProgressPercent == 25.0);

        WarmupProgress final = warmups[^1];
        Assert.All(final.Steps, step => Assert.Equal(WarmupStepState.Done, step.State));
        Assert.Equal("cuDNN 9 downloaded", Step(final, WarmupStepIds.Cuda).Detail);
        Assert.Equal("Client log disabled", Step(final, WarmupStepIds.ClientLog).Detail);
        Assert.Equal("base.en on cuda", Step(final, WarmupStepIds.Whisper).Detail);
        Assert.Equal("af_heart on cuda", Step(final, WarmupStepIds.Kokoro).Detail);
        Assert.Equal("gemini-4-neon-low \u00b7 effort high", Step(final, WarmupStepIds.Agy).Detail);

        string[] stateDetails = events.OfType<UiStateEvent>().Select(evt => evt.Detail).ToArray();
        Assert.True(IndexOf(stateDetails, "Checking CUDA runtime & cuDNN") < IndexOf(stateDetails, "Loading Whisper STT"));
        Assert.True(IndexOf(stateDetails, "Loading Whisper STT") < IndexOf(stateDetails, "Loading Kokoro TTS"));
        Assert.True(IndexOf(stateDetails, "Loading Kokoro TTS") < IndexOf(stateDetails, "Warming agy session"));
        Assert.True(IndexOf(stateDetails, "Warming agy session") < IndexOf(stateDetails, "F8 Talk \u00B7 Hold F9 + Screenshot"));
    }

    [Fact]
    public async Task RunAsync_hold_mode_never_calls_injected_vad_detector()
    {
        var config = new AppConfig();
        var bus = new UiEventBus();
        var stt = new AppTestSpeechToText();
        var tts = new AppTestTextToSpeech();
        var llm = new AppTestLlmBackend();
        var orchestrator = new AppTestOrchestrator();
        var hotkeys = new AppTestHotkeyService();
        var vad = new AppTestVoiceActivityDetector { EnsureReadyResult = true };
        var events = new List<UiEvent>();
        using IDisposable subscription = bus.Subscribe(events.Add, new InlineSynchronizationContext());
        var coordinator = new StartupCoordinator(
            config,
            bus,
            orchestrator,
            stt,
            tts,
            llm,
            hotkeys,
            NullLogger.Instance,
            vad: vad);

        await coordinator.RunAsync();

        Assert.Equal(0, vad.EnsureReadyCalls);
        Assert.Equal(UiState.Ready, bus.GetSnapshot().State);
        Assert.Equal("F8 Talk \u00B7 Hold F9 + Screenshot", bus.GetSnapshot().Detail);
        Assert.DoesNotContain(
            events.OfType<UiStateEvent>(),
            evt => evt.Detail == "Loading Silero VAD");
    }

    [Fact]
    public async Task RunAsync_marks_cuda_failed_and_continues_when_preparation_throws()
    {
        var config = new AppConfig();
        var bus = new UiEventBus();
        var stt = new ProgressSpeechToText();
        var tts = new ProgressTextToSpeech();
        var llm = new AppTestLlmBackend();
        var orchestrator = new AppTestOrchestrator();
        var hotkeys = new AppTestHotkeyService();
        var events = new List<UiEvent>();
        using IDisposable subscription = bus.Subscribe(events.Add, new InlineSynchronizationContext());
        var coordinator = new StartupCoordinator(
            config,
            bus,
            orchestrator,
            stt,
            tts,
            llm,
            hotkeys,
            NullLogger.Instance,
            prepareCudaWithProgress: (_, _) =>
                Task.FromException(new InvalidOperationException("cuda boom")));

        await coordinator.RunAsync();

        Assert.Equal(UiState.Ready, bus.GetSnapshot().State);
        Assert.Equal(1, stt.ProgressWarmupCalls);
        Assert.Equal(1, tts.ProgressWarmupCalls);
        Assert.Equal(1, llm.StartCalls);
        List<UiWarmupEvent> warmups = events.OfType<UiWarmupEvent>().ToList();
        Assert.Contains(warmups, evt =>
            Step(evt.Progress, WarmupStepIds.Cuda).State == WarmupStepState.Failed);
        WarmupStepInfo finalCuda = Step(warmups[^1].Progress, WarmupStepIds.Cuda);
        Assert.Equal(WarmupStepState.Failed, finalCuda.State);
        Assert.Equal("CUDA preparation failed; CPU fallback", finalCuda.Detail);
        Assert.All(
            warmups[^1].Progress.Steps.Where(step => step.Id != WarmupStepIds.Cuda),
            step => Assert.Equal(WarmupStepState.Done, step.State));
        Assert.DoesNotContain(events.OfType<UiErrorEvent>(), evt => evt.Error?.Code == "startup_failed");
    }

    [Fact]
    public async Task RunAsync_marks_running_speech_step_failed_and_emits_startup_error()
    {
        var config = new AppConfig();
        var bus = new UiEventBus();
        var stt = new ProgressSpeechToText
        {
            OnWarmup = () => throw new InvalidOperationException("whisper boom"),
        };
        var tts = new ProgressTextToSpeech();
        var llm = new AppTestLlmBackend();
        var orchestrator = new AppTestOrchestrator();
        var hotkeys = new AppTestHotkeyService();
        var events = new List<UiEvent>();
        using IDisposable subscription = bus.Subscribe(events.Add, new InlineSynchronizationContext());
        var coordinator = new StartupCoordinator(
            config,
            bus,
            orchestrator,
            stt,
            tts,
            llm,
            hotkeys,
            NullLogger.Instance);

        await coordinator.RunAsync();

        Assert.Equal("startup_failed", bus.GetSnapshot().Error?.Code);
        Assert.Equal(UiState.Error, bus.GetSnapshot().State);
        Assert.Equal(0, tts.ProgressWarmupCalls);
        Assert.Equal(0, llm.StartCalls);
        Assert.Equal(0, hotkeys.StartCalls);
        Assert.Equal(0, orchestrator.MarkReadyCalls);
        List<WarmupProgress> warmups = events
            .OfType<UiWarmupEvent>()
            .Select(evt => evt.Progress)
            .ToList();
        WarmupStepInfo failedWhisper = Step(warmups[^1], WarmupStepIds.Whisper);
        Assert.Equal(WarmupStepState.Failed, failedWhisper.State);
        Assert.Equal("whisper boom", failedWhisper.Detail);
        Assert.Null(failedWhisper.ProgressPercent);
        UiErrorEvent errorEvent = Assert.Single(events.OfType<UiErrorEvent>());
        Assert.Equal("startup_failed", errorEvent.Error?.Code);
        Assert.Equal("whisper boom", errorEvent.Error?.Message);
    }

    [Fact]
    public async Task RunAsync_marks_agy_failed_and_reaches_ready_when_llm_startup_fails()
    {
        var config = new AppConfig();
        var bus = new UiEventBus();
        var stt = new ProgressSpeechToText();
        var tts = new ProgressTextToSpeech();
        var llm = new AppTestLlmBackend
        {
            OnStart = _ => throw new InvalidOperationException("agy boom"),
        };
        var orchestrator = new AppTestOrchestrator();
        var hotkeys = new AppTestHotkeyService();
        var events = new List<UiEvent>();
        using IDisposable subscription = bus.Subscribe(events.Add, new InlineSynchronizationContext());
        var coordinator = new StartupCoordinator(
            config,
            bus,
            orchestrator,
            stt,
            tts,
            llm,
            hotkeys,
            NullLogger.Instance);

        await coordinator.RunAsync();

        Assert.Equal(UiState.Ready, bus.GetSnapshot().State);
        Assert.Equal("LLM unavailable; hotkeys active", bus.GetSnapshot().Detail);
        Assert.Null(bus.GetSnapshot().Warmup);
        Assert.True(hotkeys.Started);
        Assert.Equal(1, orchestrator.MarkReadyCalls);
        UiErrorEvent error = Assert.Single(events.OfType<UiErrorEvent>());
        Assert.Equal("llm_startup_failed", error.Error?.Code);
        Assert.Equal("Check agy installation and login, then retry.", error.Error?.Hint);
        List<WarmupProgress> warmups = events
            .OfType<UiWarmupEvent>()
            .Select(evt => evt.Progress)
            .ToList();
        Assert.NotEmpty(warmups);
        Assert.All(
            warmups,
            progress => Assert.Equal("Warming agy session", Step(progress, WarmupStepIds.Agy).Label));
        WarmupProgress failed = warmups[^1];
        WarmupStepInfo agy = Step(failed, WarmupStepIds.Agy);
        Assert.Equal(WarmupStepState.Failed, agy.State);
        Assert.Equal("agy boom", agy.Detail);
        Assert.All(
            failed.Steps.Where(step => step.Id != WarmupStepIds.Agy),
            step => Assert.Equal(WarmupStepState.Done, step.State));
    }

    [Fact]
    public async Task RunAsync_non_agy_provider_uses_provider_aware_warmup_copy()
    {
        var config = new AppConfig();
        config.Llm.Provider = "claude";
        config.Llm.Model = "sonnet";
        var bus = new UiEventBus();
        var stt = new ProgressSpeechToText();
        var tts = new ProgressTextToSpeech();
        var llm = new AppTestLlmBackend();
        var orchestrator = new AppTestOrchestrator();
        var hotkeys = new AppTestHotkeyService();
        var events = new List<UiEvent>();
        using IDisposable subscription = bus.Subscribe(events.Add, new InlineSynchronizationContext());
        var coordinator = new StartupCoordinator(
            config,
            bus,
            orchestrator,
            stt,
            tts,
            llm,
            hotkeys,
            NullLogger.Instance);

        await coordinator.RunAsync();

        Assert.Equal(UiState.Ready, bus.GetSnapshot().State);
        Assert.Equal(1, llm.StartCalls);
        string[] stateDetails = events.OfType<UiStateEvent>().Select(evt => evt.Detail).ToArray();
        Assert.Contains("Warming claude session", stateDetails);
        Assert.DoesNotContain("Warming agy session", stateDetails);
        List<WarmupProgress> warmups = events
            .OfType<UiWarmupEvent>()
            .Select(evt => evt.Progress)
            .ToList();
        Assert.NotEmpty(warmups);
        Assert.All(
            warmups,
            progress => Assert.Equal("Warming claude session", Step(progress, WarmupStepIds.Agy).Label));
    }

    [Fact]
    public async Task RunAsync_non_agy_llm_failure_hint_names_provider()
    {
        var config = new AppConfig();
        config.Llm.Provider = "codex";
        config.Llm.Model = "gpt-5.4";
        var bus = new UiEventBus();
        var llm = new AppTestLlmBackend
        {
            OnStart = _ => throw new InvalidOperationException("codex boom"),
        };
        var events = new List<UiEvent>();
        using IDisposable subscription = bus.Subscribe(events.Add, new InlineSynchronizationContext());
        var coordinator = new StartupCoordinator(
            config,
            bus,
            new AppTestOrchestrator(),
            new ProgressSpeechToText(),
            new ProgressTextToSpeech(),
            llm,
            new AppTestHotkeyService(),
            NullLogger.Instance);

        await coordinator.RunAsync();

        UiErrorEvent error = Assert.Single(events.OfType<UiErrorEvent>());
        Assert.Equal("llm_startup_failed", error.Error?.Code);
        Assert.Equal("Check codex installation and login, then retry.", error.Error?.Hint);
        List<WarmupProgress> warmups = events
            .OfType<UiWarmupEvent>()
            .Select(evt => evt.Progress)
            .ToList();
        Assert.All(
            warmups,
            progress => Assert.Equal("Warming codex session", Step(progress, WarmupStepIds.Agy).Label));
    }

    [Fact]
    public async Task RunAsync_codex_blank_model_displays_codex_default_in_warmup_detail()
    {
        var config = new AppConfig();
        config.Llm.Provider = "codex";
        config.Llm.Model = "";
        var bus = new UiEventBus();
        var stt = new ProgressSpeechToText();
        var tts = new ProgressTextToSpeech();
        var llm = new AppTestLlmBackend();
        var orchestrator = new AppTestOrchestrator();
        var hotkeys = new AppTestHotkeyService();
        var events = new List<UiEvent>();
        using IDisposable subscription = bus.Subscribe(events.Add, new InlineSynchronizationContext());
        var coordinator = new StartupCoordinator(
            config,
            bus,
            orchestrator,
            stt,
            tts,
            llm,
            hotkeys,
            NullLogger.Instance);

        await coordinator.RunAsync();

        Assert.Equal(UiState.Ready, bus.GetSnapshot().State);
        Assert.Equal(1, llm.StartCalls);
        List<WarmupProgress> warmups = events
            .OfType<UiWarmupEvent>()
            .Select(evt => evt.Progress)
            .ToList();
        Assert.NotEmpty(warmups);
        Assert.All(
            warmups,
            progress => Assert.Equal("Warming codex session", Step(progress, WarmupStepIds.Agy).Label));
        Assert.Equal("Codex default", Step(warmups[^1], WarmupStepIds.Agy).Detail);
    }

    [Fact]
    public async Task RunAsync_keeps_old_prepare_cuda_seam_and_legacy_speech_fakes_working()
    {
        var config = new AppConfig();
        var bus = new UiEventBus();
        var stt = new AppTestSpeechToText();
        var tts = new AppTestTextToSpeech();
        var llm = new AppTestLlmBackend();
        var orchestrator = new AppTestOrchestrator();
        var hotkeys = new AppTestHotkeyService();
        var events = new List<UiEvent>();
        using IDisposable subscription = bus.Subscribe(events.Add, new InlineSynchronizationContext());
        int prepareCudaCalls = 0;
        var coordinator = new StartupCoordinator(
            config,
            bus,
            orchestrator,
            stt,
            tts,
            llm,
            hotkeys,
            NullLogger.Instance,
            prepareCuda: _ =>
            {
                prepareCudaCalls++;
                return Task.CompletedTask;
            });

        await coordinator.RunAsync();

        Assert.Equal(1, prepareCudaCalls);
        Assert.Equal(1, stt.WarmupCalls);
        Assert.Equal(1, tts.WarmupCalls);
        Assert.Equal(UiState.Ready, bus.GetSnapshot().State);
        WarmupProgress final = events.OfType<UiWarmupEvent>().Last().Progress;
        Assert.All(final.Steps, step => Assert.Equal(WarmupStepState.Done, step.State));
        Assert.Equal("CUDA 13 / cuDNN 9 checked", Step(final, WarmupStepIds.Cuda).Detail);
    }

    [Fact]
    public async Task RunAsync_local_llm_failure_shows_local_server_guidance_not_api_key()
    {
        var config = new AppConfig();
        config.Llm.Provider = "local";
        config.Llm.Model = "llama3.2:latest";
        var bus = new UiEventBus();
        var events = new List<UiEvent>();
        using IDisposable subscription = bus.Subscribe(events.Add, new InlineSynchronizationContext());
        var llm = new AppTestLlmBackend
        {
            OnStart = _ => throw new InvalidOperationException("local server offline"),
        };
        var coordinator = new StartupCoordinator(
            config,
            bus,
            new AppTestOrchestrator(),
            new ProgressSpeechToText(),
            new ProgressTextToSpeech(),
            llm,
            new AppTestHotkeyService(),
            NullLogger.Instance,
            secretStore: new InMemorySecretStore());

        await coordinator.RunAsync();

        UiErrorEvent error = Assert.Single(events.OfType<UiErrorEvent>());
        Assert.Equal("llm_startup_failed", error.Error?.Code);
        Assert.Equal("LLM backend failed to start", error.Error?.Title);
        Assert.Equal(
            "Start Ollama or LM Studio and check your Local server URL in Settings -> AI & Model, then retry.",
            error.Error?.Hint);
        Assert.DoesNotContain("API key", error.Error?.Message ?? string.Empty, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("API key", error.Error?.Hint ?? string.Empty, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task RunAsync_local_llm_without_saved_key_reaches_ready_without_api_key_error()
    {
        var config = new AppConfig();
        config.Llm.Provider = "local";
        config.Llm.Model = "llama3.2:latest";
        var bus = new UiEventBus();
        var events = new List<UiEvent>();
        using IDisposable subscription = bus.Subscribe(events.Add, new InlineSynchronizationContext());
        var llm = new AppTestLlmBackend();
        var coordinator = new StartupCoordinator(
            config,
            bus,
            new AppTestOrchestrator(),
            new ProgressSpeechToText(),
            new ProgressTextToSpeech(),
            llm,
            new AppTestHotkeyService(),
            NullLogger.Instance,
            secretStore: new InMemorySecretStore());

        await coordinator.RunAsync();

        Assert.Empty(events.OfType<UiErrorEvent>());
        Assert.Equal(UiState.Ready, bus.GetSnapshot().State);
        Assert.Equal(1, llm.StartCalls);
        Assert.True(bus.GetSnapshot().Engine.LlmReady);
    }

    private static WarmupStepInfo Step(WarmupProgress progress, string id) =>
        Assert.Single(progress.Steps, step => step.Id == id);

    private static int IndexOf(string[] details, string value)
    {
        int index = Array.IndexOf(details, value);
        Assert.True(index >= 0, $"Missing state detail '{value}'");
        return index;
    }

    private sealed class InlineSynchronizationContext : SynchronizationContext
    {
        public override void Post(SendOrPostCallback d, object? state) => d(state);
    }

    private sealed class ProgressSpeechToText : ISpeechToText
    {
        public string ModelName { get; set; } = "base.en";

        public string ConfiguredDevice { get; set; } = "cuda";

        public string ActiveDevice { get; set; } = "cuda";

        public int ProgressWarmupCalls { get; private set; }

        public int ParameterlessWarmupCalls { get; private set; }

        public Action? OnWarmup { get; set; }

        public void Warmup()
        {
            ParameterlessWarmupCalls++;
            OnWarmup?.Invoke();
        }

        public void Warmup(IProgress<double>? progress)
        {
            ProgressWarmupCalls++;
            progress?.Report(0.42);
            OnWarmup?.Invoke();
        }

        public string Transcribe(float[] audio16kMono, string initialPrompt) => "";
    }

    private sealed class ProgressTextToSpeech : ITextToSpeech
    {
        public string Voice { get; set; } = "af_heart";

        public string ConfiguredDevice { get; set; } = "cuda";

        public string ActiveDevice { get; set; } = "cuda";

        public int ProgressWarmupCalls { get; private set; }

        public int ParameterlessWarmupCalls { get; private set; }

        public Action? OnWarmup { get; set; }

        public void Warmup()
        {
            ParameterlessWarmupCalls++;
            OnWarmup?.Invoke();
        }

        public void Warmup(IProgress<double>? progress)
        {
            ProgressWarmupCalls++;
            progress?.Report(0.25);
            OnWarmup?.Invoke();
        }

        public SpeechPcm Synthesize(string text) => new([], 24000);
    }
}
