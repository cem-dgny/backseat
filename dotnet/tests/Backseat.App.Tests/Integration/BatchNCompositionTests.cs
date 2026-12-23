using System.IO;
using System.Runtime.CompilerServices;
using Backseat.App.Infrastructure;
using Backseat.App.Services;
using Backseat.App.Tests.Services;
using Backseat.App.Tests.Ui;
using Backseat.Core.Contracts;
using Backseat.Core.Events;
using Backseat.Core.Orchestration;
using Backseat.Core.State;
using Backseat.Speech;
using Backseat.Speech.PocketTts;
using Backseat.Windows.Audio;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

namespace Backseat.App.Tests.Integration;

public sealed class BatchNCompositionTests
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
    public async Task AppHost_default_kokoro_config_does_not_call_pocket_model_manager()
    {
        using var temp = new TempDirectory();
        string configPath = temp.WriteFile("config.toml", ConfigText);
        using var logger = new RotatingFileLogger(temp.Combine("logs"));
        var manager = new RecordingPocketTtsModelManager();

        AppHost host = CreateHost(temp, configPath, logger, manager);
        try
        {
            Assert.Equal(TtsEngineCatalog.Kokoro, host.Config.Tts.Engine);
            Assert.Equal(TtsEngineCatalog.Kokoro, host.Bus.Snapshot.Engine.TtsEngine);
            Assert.Same(manager, host.PocketTtsModelManager);
            Assert.IsType<SwitchableTextToSpeech>(host.TextToSpeech);
            Assert.Equal(0, manager.EnsureCoreCalls);
            Assert.Equal(0, manager.EnsureVoiceCalls);

            _ = host.TextToSpeech.ListVoices();

            Assert.Equal(0, manager.EnsureCoreCalls);
            Assert.Equal(0, manager.EnsureVoiceCalls);
        }
        finally
        {
            await host.ShutdownAsync();
        }
    }

    [Fact]
    public async Task AppHost_pocket_tts_config_initializes_cpu_only_switchable_and_skips_cudnn()
    {
        using var temp = new TempDirectory();
        string configPath = temp.WriteFile(
            "config.toml",
            ConfigText
                + "\n[stt]\ndevice = \"cpu\"\n"
                + "\n[tts]\nengine = \"pocket_tts\"\npocket_voice = \"marius\"\n");
        using var logger = new RotatingFileLogger(temp.Combine("logs"));
        var manager = new RecordingPocketTtsModelManager();

        AppHost host = CreateHost(temp, configPath, logger, manager);
        try
        {
            Assert.Equal(TtsEngineCatalog.PocketTts, host.Config.Tts.Engine);
            SwitchableTextToSpeech switchable = Assert.IsType<SwitchableTextToSpeech>(host.TextToSpeech);
            Assert.Equal("cpu", switchable.ActiveDevice);
            Assert.Equal("cpu", switchable.ConfiguredDevice);
            Assert.Equal("marius", switchable.Voice);
            Assert.False(CudaRuntimeBootstrap.RequiresCudnn9(host.Config.Tts.Device, host.Config.Tts.Engine));
            Assert.False(CudaRuntimeBootstrap.RequiresCudaRuntime(
                host.Config.Stt.Device,
                host.Config.Tts.Device,
                host.Config.Tts.Engine));

            await AppHost.PrepareCudaRuntimeAsync(
                host.Config,
                logger,
                new AppHostDependencies { AutoInstallCudnn = true },
                CancellationToken.None);

            string logText = File.ReadAllText(logger.LogFilePath);
            Assert.Contains("STT and TTS are configured for CPU", logText, StringComparison.Ordinal);
            Assert.DoesNotContain("CUDA discovery:", logText, StringComparison.Ordinal);
            Assert.Equal(0, manager.EnsureCoreCalls);
        }
        finally
        {
            await host.ShutdownAsync();
        }
    }

    [Fact]
    public async Task Live_switch_kokoro_to_pocket_tts_patch_has_no_restart_and_updates_engine_status()
    {
        using var temp = new TempDirectory();
        string configPath = temp.WriteFile("config.toml", ConfigText);
        using var logger = new RotatingFileLogger(temp.Combine("logs"));
        var manager = new RecordingPocketTtsModelManager();

        AppHost host = CreateHost(temp, configPath, logger, manager);
        try
        {
            ConfigPatchResult result = await host.Settings.PatchAsync(new ConfigPatch
            {
                Tts = new TtsConfigPatch { Engine = TtsEngineCatalog.PocketTts },
            });

            Assert.Empty(result.RestartRequired);
            Assert.Equal(TtsEngineCatalog.PocketTts, host.Config.Tts.Engine);
            Assert.Equal(TtsEngineCatalog.DefaultKokoroVoice, host.Config.Tts.Voice);
            Assert.Equal(TtsEngineCatalog.DefaultPocketVoice, host.Config.Tts.PocketVoice);
            Assert.Equal(TtsEngineCatalog.PocketTts, host.Bus.Snapshot.Engine.TtsEngine);
            Assert.Equal("cpu", host.Bus.Snapshot.Engine.TtsDevice);
            Assert.Equal(TtsEngineCatalog.DefaultPocketVoice, host.Bus.Snapshot.Engine.TtsVoice);
            SwitchableTextToSpeech switchable = Assert.IsType<SwitchableTextToSpeech>(host.TextToSpeech);
            Assert.Equal(TtsEngineCatalog.PocketTts, switchable.ActiveEngineKey);

            ConfigPatchResult deviceResult = await host.Settings.PatchAsync(new ConfigPatch
            {
                Tts = new TtsConfigPatch { Device = "cpu" },
            });
            Assert.Empty(deviceResult.RestartRequired);

            ConfigPatchResult switchedBack = await host.Settings.PatchAsync(new ConfigPatch
            {
                Tts = new TtsConfigPatch { Engine = TtsEngineCatalog.Kokoro },
            });
            Assert.Empty(switchedBack.RestartRequired);
            Assert.Equal(TtsEngineCatalog.Kokoro, host.Bus.Snapshot.Engine.TtsEngine);
            Assert.Equal(TtsEngineCatalog.DefaultKokoroVoice, host.Bus.Snapshot.Engine.TtsVoice);
            Assert.Equal(TtsEngineCatalog.DefaultKokoroVoice, host.Config.Tts.Voice);
            Assert.Equal(TtsEngineCatalog.DefaultPocketVoice, host.Config.Tts.PocketVoice);
            Assert.Equal(TtsEngineCatalog.Kokoro, switchable.ActiveEngineKey);
            Assert.Equal(0, manager.EnsureCoreCalls);
        }
        finally
        {
            await host.ShutdownAsync();
        }
    }

    [Fact]
    public async Task AudioTestService_PlayPreviewAsync_routes_explicit_engine_to_synthesize_with_engine()
    {
        var tts = new PreviewTextToSpeech();
        var outputFactory = new RecordingOutputSinkFactory();
        var engineCalls = new List<(string Engine, string Text, string Voice, double Speed)>();
        using var service = new AudioTestService(
            devices: new NullAudioDeviceEnumerator(),
            outputSinks: outputFactory,
            textToSpeech: tts,
            synthesizeWithEngine: (engine, text, voice, speed, ct) =>
            {
                ct.ThrowIfCancellationRequested();
                engineCalls.Add((engine, text, voice, speed));
                return new SpeechPcm(new float[2400], 24000);
            });

        VoicePreviewResult result = await service.PlayPreviewAsync(
            new VoicePreviewRequest(
                "Pocket preview.",
                "alba",
                1.1,
                Engine: TtsEngineCatalog.PocketTts));

        Assert.True(result.Ok, result.Error);
        var call = Assert.Single(engineCalls);
        Assert.Equal(TtsEngineCatalog.PocketTts, call.Engine);
        Assert.Equal("Pocket preview.", call.Text);
        Assert.Equal("alba", call.Voice);
        Assert.Equal(1.1, call.Speed);
        Assert.Equal(0, tts.SynthesizeWithCalls);
        Assert.NotNull(outputFactory.LastSink);
    }

    [Fact]
    public async Task CopilotOrchestrator_streams_audio_chunks_directly_to_player_in_order()
    {
        var config = new AppConfig();
        config.Tts.Engine = TtsEngineCatalog.PocketTts;
        config.Tts.PocketVoice = "marius";
        config.Tts.Voice = "af_heart";
        config.Audio.ChimesEnabled = false;
        config.Memory.Enabled = false;
        using var releaseSecondChunk = new ManualResetEventSlim(false);
        var tts = new StreamingTextToSpeech(releaseSecondChunk);
        var player = new AppTestPlayer();
        var llm = new SingleSentenceLlmBackend("Hello from streaming.");
        var orchestrator = new CopilotOrchestrator(
            config,
            new AppTestSpeechToText(),
            tts,
            llm,
            new AppTestRecorder(),
            player,
            new AppTestScreenCapture(),
            new AppTestClipboard());
        try
        {
            await orchestrator.StartAsync(CancellationToken.None);
            orchestrator.MarkReady();

            Assert.True(await orchestrator.SubmitTextTurnAsync("hi", speakReply: true));

            await WaitUntilAsync(
                () => player.Enqueued.Count >= 1,
                () => $"enqueued={player.Enqueued.Count}");
            Assert.Single(player.Enqueued);
            Assert.Equal(new float[] { 0.1f, 0.2f }, player.Enqueued[0].Samples);
            Assert.Equal(1, tts.StreamCalls);
            Assert.Equal("marius", Assert.Single(tts.StreamedVoices));

            releaseSecondChunk.Set();

            await WaitUntilAsync(
                () => player.Enqueued.Count == 2 && orchestrator.LastCompletedTurnId is not null,
                () => $"enqueued={player.Enqueued.Count} completed={orchestrator.LastCompletedTurnId}");
            Assert.Equal(new float[] { 0.1f, 0.2f }, player.Enqueued[0].Samples);
            Assert.Equal(new float[] { 0.3f, 0.4f, 0.5f }, player.Enqueued[1].Samples);
            Assert.All(player.Enqueued, chunk => Assert.Equal(24000, chunk.SampleRate));
        }
        finally
        {
            releaseSecondChunk.Set();
            await orchestrator.CloseAsync();
            await orchestrator.DisposeAsync();
        }
    }

    [Fact]
    public async Task StartupCoordinator_pocket_tts_warmup_uses_pocket_labels_and_publishes_cpu_status()
    {
        var config = new AppConfig();
        config.Tts.Engine = TtsEngineCatalog.PocketTts;
        config.Tts.PocketVoice = "marius";
        var bus = new UiEventBus();
        var tts = new AppTestTextToSpeech
        {
            Voice = "marius",
            ConfiguredDevice = "cpu",
            ActiveDevice = "cpu",
        };
        var llm = new AppTestLlmBackend();
        var orchestrator = new AppTestOrchestrator();
        var hotkeys = new AppTestHotkeyService();
        var events = new List<UiEvent>();
        using IDisposable subscription = bus.Subscribe(events.Add, new InlineSynchronizationContext());
        int warmedUpCallbacks = 0;
        var coordinator = new StartupCoordinator(
            config,
            bus,
            orchestrator,
            new AppTestSpeechToText(),
            tts,
            llm,
            hotkeys,
            NullLogger.Instance,
            onTtsWarmedUp: () => warmedUpCallbacks++);

        await coordinator.RunAsync();

        Assert.Equal(UiState.Ready, bus.GetSnapshot().State);
        Assert.Equal(1, warmedUpCallbacks);
        Assert.True(bus.GetSnapshot().Engine.TtsReady);
        Assert.Equal(TtsEngineCatalog.PocketTts, bus.GetSnapshot().Engine.TtsEngine);
        Assert.Equal("cpu", bus.GetSnapshot().Engine.TtsDevice);
        Assert.Equal("marius", bus.GetSnapshot().Engine.TtsVoice);
        Assert.Contains(
            events.OfType<UiStateEvent>(),
            evt => evt.Detail == "Loading Kyutai Pocket TTS");
        List<WarmupProgress> warmups = events
            .OfType<UiWarmupEvent>()
            .Select(evt => evt.Progress)
            .ToList();
        Assert.NotEmpty(warmups);
        Assert.All(
            warmups,
            progress => Assert.Equal(
                "Loading Kyutai Pocket TTS",
                Assert.Single(progress.Steps, step => step.Id == WarmupStepIds.Kokoro).Label));
        WarmupStepInfo finalTts = Assert.Single(
            warmups[^1].Steps,
            step => step.Id == WarmupStepIds.Kokoro);
        Assert.Equal(WarmupStepState.Done, finalTts.State);
        Assert.Equal("marius on cpu", finalTts.Detail);
    }

    [Fact]
    public async Task StartupCoordinator_pocket_tts_warmup_failure_is_non_fatal_and_reaches_ready()
    {
        var config = new AppConfig();
        config.Tts.Engine = TtsEngineCatalog.PocketTts;
        config.Tts.PocketVoice = "alba";
        var bus = new UiEventBus();
        var tts = new FailingTextToSpeech("models unavailable");
        var llm = new AppTestLlmBackend();
        var orchestrator = new AppTestOrchestrator();
        var hotkeys = new AppTestHotkeyService();
        var events = new List<UiEvent>();
        using IDisposable subscription = bus.Subscribe(events.Add, new InlineSynchronizationContext());
        int warmedUpCallbacks = 0;
        var coordinator = new StartupCoordinator(
            config,
            bus,
            orchestrator,
            new AppTestSpeechToText(),
            tts,
            llm,
            hotkeys,
            NullLogger.Instance,
            onTtsWarmedUp: () => warmedUpCallbacks++);

        await coordinator.RunAsync();

        Assert.Equal(UiState.Ready, bus.GetSnapshot().State);
        Assert.Equal(1, orchestrator.MarkReadyCalls);
        Assert.True(hotkeys.Started);
        Assert.Equal(1, warmedUpCallbacks);
        Assert.False(bus.GetSnapshot().Engine.TtsReady);
        Assert.Equal(TtsEngineCatalog.PocketTts, bus.GetSnapshot().Engine.TtsEngine);
        Assert.Equal("cpu", bus.GetSnapshot().Engine.TtsDevice);
        Assert.Equal("alba", bus.GetSnapshot().Engine.TtsVoice);
        UiErrorEvent error = Assert.Single(events.OfType<UiErrorEvent>());
        Assert.Equal("tts_startup_failed", error.Error?.Code);
        Assert.NotNull(error.Error);
        Assert.True(error.Error!.Recoverable);
        Assert.Contains("Download Pocket TTS in Settings", error.Error.Hint, StringComparison.Ordinal);
        List<WarmupProgress> warmups = events
            .OfType<UiWarmupEvent>()
            .Select(evt => evt.Progress)
            .ToList();
        Assert.NotEmpty(warmups);
        WarmupStepInfo finalTts = Assert.Single(
            warmups[^1].Steps,
            step => step.Id == WarmupStepIds.Kokoro);
        Assert.Equal(WarmupStepState.Failed, finalTts.State);
        Assert.Equal("models unavailable", finalTts.Detail);
    }

    private static AppHost CreateHost(
        TempDirectory temp,
        string configPath,
        RotatingFileLogger logger,
        IPocketTtsModelManager pocketTtsModelManager)
    {
        var dispatcher = new DrainingUiDispatcher();
        _dispatcher = dispatcher;
        temp.WriteFile("profiles/poe2.md", "# Path of Exile 2");
        temp.WriteFile("profiles/general.md", "# General Gaming");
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
                MemoryService = new AppTestMemoryService(),
                SpeechToText = new AppTestSpeechToText(),
                PocketTtsModelManager = pocketTtsModelManager,
                LlmBackend = new AppTestLlmBackend(),
                Orchestrator = null,
                Hotkeys = new AppTestHotkeyService(),
                Recorder = new AppTestRecorder(),
                Player = new AppTestPlayer(),
                ScreenCapture = new AppTestScreenCapture(),
                Clipboard = new AppTestClipboard(),
                ClipboardWatcher = new FakeClipboardWatcher(),
                AudioDeviceService = new AppTestAudioDeviceService(),
                LlmModelDiscoveryService = new FakeLlmModelDiscoveryService(),
                DisableChimes = true,
                DisableClientLog = true,
                PrepareCuda = _ => Task.CompletedTask,
            });
    }

    private static async Task WaitUntilAsync(Func<bool> condition, Func<string>? describe = null)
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

    private sealed class RecordingPocketTtsModelManager : IPocketTtsModelManager
    {
        private int _getStatusCalls;
        private int _ensureCoreCalls;
        private int _ensureVoiceCalls;

        public PocketTtsModelStatus Status { get; set; } = new(
            PocketTtsDownloadState.NotDownloaded,
            false,
            0,
            125_459_750L,
            0.0,
            []);

        public int GetStatusCalls => Volatile.Read(ref _getStatusCalls);

        public int EnsureCoreCalls => Volatile.Read(ref _ensureCoreCalls);

        public int EnsureVoiceCalls => Volatile.Read(ref _ensureVoiceCalls);

        public PocketTtsModelStatus GetStatus()
        {
            Interlocked.Increment(ref _getStatusCalls);
            return Status;
        }

        public Task<PocketTtsModelStatus> EnsureCoreModelsAsync(
            IProgress<double>? progress = null,
            CancellationToken ct = default)
        {
            Interlocked.Increment(ref _ensureCoreCalls);
            return Task.FromResult(Status);
        }

        public Task<string> EnsureVoiceAsync(
            string voiceId,
            IProgress<double>? progress = null,
            CancellationToken ct = default)
        {
            Interlocked.Increment(ref _ensureVoiceCalls);
            return Task.FromResult(voiceId);
        }

        public void CancelActiveDownload()
        {
        }
    }

    private sealed class PreviewTextToSpeech : ITextToSpeech
    {
        public string Voice => "af_heart";

        public string ConfiguredDevice => "cpu";

        public string ActiveDevice => "cpu";

        public bool IsReady => true;

        public int SynthesizeWithCalls { get; private set; }

        public void Warmup()
        {
        }

        public SpeechPcm Synthesize(string text) => new([0.1f], 24000);

        public SpeechPcm SynthesizeWith(string text, string voice, double speed)
        {
            SynthesizeWithCalls++;
            return new SpeechPcm([0.1f], 24000);
        }

        public IReadOnlyList<VoiceOption> ListVoices() => [new VoiceOption("alba", "Alba")];
    }

    private sealed class NullAudioDeviceEnumerator : IAudioDeviceEnumerator
    {
        public IReadOnlyList<AudioEndpoint> Enumerate(AudioEndpointFlow flow) => [];

        public AudioEndpoint? GetDefault(AudioEndpointFlow flow, AudioEndpointRole role) => null;

        public void Dispose()
        {
        }
    }

    private sealed class RecordingOutputSink : IAudioOutputSink
    {
        public RecordingOutputSink(int sampleRate)
        {
            SampleRate = sampleRate;
        }

        public int SampleRate { get; }

        public TimeSpan BufferedDuration => TimeSpan.Zero;

        public bool IsFaulted => false;

        public Exception? FaultException => null;

        public int WriteCalls { get; private set; }

        public void Start()
        {
        }

        public void Write(ReadOnlySpan<float> samples)
        {
            WriteCalls++;
        }

        public void Flush()
        {
        }

        public void Abort()
        {
        }

        public void Dispose()
        {
        }
    }

    private sealed class RecordingOutputSinkFactory : IAudioOutputSinkFactory
    {
        public RecordingOutputSink? LastSink { get; private set; }

        public IAudioOutputSink Create(string? deviceId, int sampleRate)
        {
            var sink = new RecordingOutputSink(sampleRate);
            LastSink = sink;
            return sink;
        }
    }

    private sealed class StreamingTextToSpeech : IStreamingTextToSpeech
    {
        private readonly ManualResetEventSlim _releaseSecondChunk;

        public StreamingTextToSpeech(ManualResetEventSlim releaseSecondChunk)
        {
            _releaseSecondChunk = releaseSecondChunk;
        }

        public string Voice => "alba";

        public string ConfiguredDevice => "cpu";

        public string ActiveDevice => "cpu";

        public bool IsReady => true;

        public int StreamCalls { get; private set; }

        public List<string> StreamedVoices { get; } = [];

        public void Warmup()
        {
        }

        public SpeechPcm Synthesize(string text) => new([], 24000);

        public SpeechPcm SynthesizeWith(string text, string voice, double speed) => new([], 24000);

        public void SynthesizeStream(
            string text,
            string voice,
            double speed,
            Action<SpeechPcm> onChunk,
            CancellationToken cancellationToken)
        {
            StreamCalls++;
            StreamedVoices.Add(voice);
            cancellationToken.ThrowIfCancellationRequested();
            onChunk(new SpeechPcm([0.1f, 0.2f], 24000));
            _releaseSecondChunk.Wait(TimeSpan.FromSeconds(5));
            cancellationToken.ThrowIfCancellationRequested();
            onChunk(new SpeechPcm([0.3f, 0.4f, 0.5f], 24000));
        }
    }

    private sealed class SingleSentenceLlmBackend(string sentence) : ILlmBackend
    {
        public bool SupportsCompaction => true;

        public Task StartAsync(GameProfile profile, CancellationToken ct = default) => Task.CompletedTask;

        public async IAsyncEnumerable<string> AskStreamAsync(
            CopilotRequest request,
            [EnumeratorCancellation] CancellationToken ct = default)
        {
            await Task.CompletedTask.ConfigureAwait(false);
            yield return sentence;
        }

        public Task ResetAsync(GameProfile profile, CancellationToken ct = default) => Task.CompletedTask;

        public Task<CompactResult> CompactAsync(
            string requestText,
            Func<string, ApplyResult> accept,
            CancellationToken ct,
            double timeoutSeconds) =>
            Task.FromResult(new CompactResult("done"));

        public Task CloseAsync() => Task.CompletedTask;

        public ValueTask DisposeAsync() => ValueTask.CompletedTask;
    }

    private sealed class FailingTextToSpeech(string message) : ITextToSpeech
    {
        public string Voice => "alba";

        public string ConfiguredDevice => "cpu";

        public string ActiveDevice => "cpu";

        public void Warmup() => throw new InvalidOperationException(message);

        public void Warmup(IProgress<double>? progress) => throw new InvalidOperationException(message);

        public SpeechPcm Synthesize(string text) => new([], 24000);
    }

    private sealed class InlineSynchronizationContext : SynchronizationContext
    {
        public override void Post(SendOrPostCallback d, object? state) => d(state);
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
}
