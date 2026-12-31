using System.Collections.Concurrent;
using System.IO;
using Backseat.App.Infrastructure;
using Backseat.App.Services;
using Backseat.App.Tests.Services;
using Backseat.App.Tests.Ui;
using Backseat.App.ViewModels;
using Backseat.Core.Config;
using Backseat.Core.Contracts;
using Backseat.Core.Events;
using Backseat.Core.State;
using Backseat.Speech;
using Backseat.Speech.PocketTts;
using Backseat.Windows.Audio;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

namespace Backseat.App.Tests.Integration;

public sealed class BatchOCompositionTests
{
    private static DrainingUiDispatcher? _dispatcher;

    private const long SupertonicCoreBytes = 398_376_209L;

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
    public async Task AppHost_wires_supertonic_model_manager_into_settings_and_switchable_tts()
    {
        using var temp = new TempDirectory();
        string configPath = WriteConfig(temp);
        using var logger = new RotatingFileLogger(temp.Combine("logs"));
        var manager = new FakeSupertonicModelManager();
        AppHost host = CreateHost(temp, configPath, logger, manager);
        try
        {
            Assert.Same(manager, host.SupertonicModelManager);
            Assert.Equal(TtsEngineCatalog.Kokoro, host.Config.Tts.Engine);

            TtsEngineRowViewModel supertonicRow = Assert.Single(
                host.Shell.Settings.TtsEngineRows,
                row => row.EngineKey == TtsEngineCatalog.Supertonic);
            Assert.True(supertonicRow.CanDownload);

            manager.Status = new TtsEngineDownloadStatus(
                TtsEngineDownloadState.Ready,
                true,
                SupertonicCoreBytes,
                SupertonicCoreBytes,
                1.0,
                [TtsEngineCatalog.DefaultSupertonicVoice]);
            host.Shell.Settings.RefreshTtsModelStatuses();
            _dispatcher?.Drain();
            Assert.True(host.Shell.Settings.IsSupertonicReady);
            Assert.True(supertonicRow.IsReady);

            SwitchableTextToSpeech switchable = Assert.IsType<SwitchableTextToSpeech>(host.TextToSpeech);
            int statusCallsBefore = manager.GetStatusCalls;
            await switchable.SwitchEngineAsync(TtsEngineCatalog.Supertonic);

            Assert.True(
                manager.GetStatusCalls > statusCallsBefore,
                "SwitchableTextToSpeech must observe the injected Supertonic model manager.");
            Assert.Equal(TtsEngineCatalog.Supertonic, switchable.ActiveEngineKey);
            Assert.Equal(TtsEngineCatalog.DefaultSupertonicVoice, switchable.Voice);
            Assert.Equal("cpu", switchable.ConfiguredDevice);
            Assert.Equal("cpu", switchable.ActiveDevice);
        }
        finally
        {
            await host.ShutdownAsync();
        }
    }

    [Fact]
    public async Task SettingsServiceAdapter_live_switches_engines_and_preserves_independent_voices()
    {
        using var temp = new TempDirectory();
        string configPath = temp.WriteFile("config.toml", """
[tts]
engine = "kokoro"
voice = "af_heart"
pocket_voice = "alba"
supertonic_voice = "F1"
supertonic_lang = "en"
supertonic_steps = 5
speed = 1.08
""");
        AppConfig config = new ConfigLoader().Load(configPath);
        var inner = new ConfigService(configPath, config);
        var bus = new UiEventBus(SnapshotBuilder.CreateInitial(config, SnapshotBuilder.DefaultEngine(config)));
        var created = new List<string>();
        using var switchable = new SwitchableTextToSpeech(
            config,
            kokoroFactory: () =>
            {
                created.Add(TtsEngineCatalog.Kokoro);
                return new FakeStreamingTextToSpeech { Voice = "af_heart", ConfiguredDevice = "cuda", ActiveDevice = "cuda" };
            },
            pocketFactory: () =>
            {
                created.Add(TtsEngineCatalog.PocketTts);
                return new FakeStreamingTextToSpeech { Voice = "alba" };
            },
            supertonicFactory: () =>
            {
                created.Add(TtsEngineCatalog.Supertonic);
                return new FakeStreamingTextToSpeech { Voice = "F1" };
            },
            isKokoroModelDownloaded: () => false);
        using var adapter = new SettingsServiceAdapter(
            inner,
            bus,
            onTtsEngineChanged: (engineKey, ct) => switchable.SwitchEngineAsync(engineKey, ct));

        ConfigPatchResult toSupertonic = await adapter.PatchAsync(new ConfigPatch
        {
            Tts = new TtsConfigPatch { Engine = TtsEngineCatalog.Supertonic },
        });

        Assert.Empty(toSupertonic.RestartRequired);
        Assert.Equal(TtsEngineCatalog.Supertonic, config.Tts.Engine);
        Assert.Equal("af_heart", config.Tts.Voice);
        Assert.Equal("alba", config.Tts.PocketVoice);
        Assert.Equal("F1", config.Tts.SupertonicVoice);
        Assert.Equal(TtsEngineCatalog.Supertonic, switchable.ActiveEngineKey);
        Assert.Equal("F1", switchable.Voice);
        Assert.Equal("cpu", switchable.ConfiguredDevice);
        Assert.Equal(TtsEngineCatalog.Supertonic, bus.Snapshot.Engine.TtsEngine);
        Assert.Equal("cpu", bus.Snapshot.Engine.TtsDevice);
        Assert.Equal("F1", bus.Snapshot.Engine.TtsVoice);

        ConfigPatchResult tuneSupertonic = await adapter.PatchAsync(new ConfigPatch
        {
            Tts = new TtsConfigPatch
            {
                SupertonicVoice = "M2",
                SupertonicLanguage = "fr",
                SupertonicSteps = 8,
                Speed = 1.25,
            },
        });

        Assert.Empty(tuneSupertonic.RestartRequired);
        Assert.Equal("M2", config.Tts.SupertonicVoice);
        Assert.Equal("fr", config.Tts.SupertonicLanguage);
        Assert.Equal(8, config.Tts.SupertonicSteps);
        Assert.Equal(1.25, config.Tts.Speed);
        Assert.Equal("af_heart", config.Tts.Voice);
        Assert.Equal("alba", config.Tts.PocketVoice);
        Assert.Equal("M2", switchable.Voice);
        Assert.Equal("M2", bus.Snapshot.Engine.TtsVoice);
        Assert.Equal("cpu", bus.Snapshot.Engine.TtsDevice);

        ConfigPatchResult deviceUnderSupertonic = await adapter.PatchAsync(new ConfigPatch
        {
            Tts = new TtsConfigPatch { Device = "cpu" },
        });
        Assert.Empty(deviceUnderSupertonic.RestartRequired);
        Assert.Equal("cpu", config.Tts.Device);

        ConfigPatchResult restoreDeviceUnderSupertonic = await adapter.PatchAsync(new ConfigPatch
        {
            Tts = new TtsConfigPatch { Device = "cuda" },
        });
        Assert.Empty(restoreDeviceUnderSupertonic.RestartRequired);
        Assert.Equal("cuda", config.Tts.Device);

        ConfigPatchResult toPocket = await adapter.PatchAsync(new ConfigPatch
        {
            Tts = new TtsConfigPatch { Engine = TtsEngineCatalog.PocketTts },
        });

        Assert.Empty(toPocket.RestartRequired);
        Assert.Equal(TtsEngineCatalog.PocketTts, config.Tts.Engine);
        Assert.Equal("alba", config.Tts.PocketVoice);
        Assert.Equal("M2", config.Tts.SupertonicVoice);
        Assert.Equal("fr", config.Tts.SupertonicLanguage);
        Assert.Equal(8, config.Tts.SupertonicSteps);
        Assert.Equal(1.25, config.Tts.Speed);
        Assert.Equal("alba", switchable.Voice);
        Assert.Equal(TtsEngineCatalog.PocketTts, bus.Snapshot.Engine.TtsEngine);
        Assert.Equal("alba", bus.Snapshot.Engine.TtsVoice);
        Assert.Equal("cpu", bus.Snapshot.Engine.TtsDevice);

        ConfigPatchResult toKokoro = await adapter.PatchAsync(new ConfigPatch
        {
            Tts = new TtsConfigPatch { Engine = TtsEngineCatalog.Kokoro },
        });

        Assert.Empty(toKokoro.RestartRequired);
        Assert.Equal(TtsEngineCatalog.Kokoro, config.Tts.Engine);
        Assert.Equal("af_heart", config.Tts.Voice);
        Assert.Equal("alba", config.Tts.PocketVoice);
        Assert.Equal("M2", config.Tts.SupertonicVoice);
        Assert.Equal("fr", config.Tts.SupertonicLanguage);
        Assert.Equal(8, config.Tts.SupertonicSteps);
        Assert.Equal(1.25, config.Tts.Speed);
        Assert.Equal("af_heart", switchable.Voice);
        Assert.Equal(TtsEngineCatalog.Kokoro, bus.Snapshot.Engine.TtsEngine);
        Assert.Equal("af_heart", bus.Snapshot.Engine.TtsVoice);
        Assert.Equal("cuda", bus.Snapshot.Engine.TtsDevice);
        Assert.Empty(created);

        AppConfig persisted = new ConfigLoader().Load(configPath);
        Assert.Equal(TtsEngineCatalog.Kokoro, persisted.Tts.Engine);
        Assert.Equal("af_heart", persisted.Tts.Voice);
        Assert.Equal("alba", persisted.Tts.PocketVoice);
        Assert.Equal("M2", persisted.Tts.SupertonicVoice);
        Assert.Equal("fr", persisted.Tts.SupertonicLanguage);
        Assert.Equal(8, persisted.Tts.SupertonicSteps);
        Assert.Equal(1.25, persisted.Tts.Speed);
    }

    [Fact]
    public async Task AppHost_supertonic_startup_with_missing_models_is_non_fatal_and_reaches_ready()
    {
        using var temp = new TempDirectory();
        string configPath = WriteConfig(
            temp,
            ConfigText + "\n[tts]\nengine = \"supertonic\"\nsupertonic_voice = \"F1\"\n");
        using var logger = new RotatingFileLogger(temp.Combine("logs"));
        var manager = new FakeSupertonicModelManager
        {
            Status = new TtsEngineDownloadStatus(
                TtsEngineDownloadState.Error,
                false,
                0,
                SupertonicCoreBytes,
                0.0,
                [],
                "Supertonic 3 models are not downloaded."),
        };
        AppHost host = CreateHost(temp, configPath, logger, manager);
        var events = new ConcurrentQueue<UiEvent>();
        using IDisposable subscription = host.Bus.Subscribe(
            evt => events.Enqueue(evt),
            new InlineSynchronizationContext());
        try
        {
            await host.StartAsync();
            await WaitUntilAsync(
                () => host.Bus.Snapshot.State == UiState.Ready && host.Shell.Live.State == UiState.Ready,
                () => $"state={host.Bus.Snapshot.State} live={host.Shell.Live.State}");

            Assert.Equal(UiState.Ready, host.Bus.Snapshot.State);
            Assert.Equal(1, manager.EnsureCoreCalls);
            EngineStatus engine = host.Bus.Snapshot.Engine;
            Assert.Equal(TtsEngineCatalog.Supertonic, engine.TtsEngine);
            Assert.Equal("cpu", engine.TtsDevice);
            Assert.Equal("F1", engine.TtsVoice);
            Assert.False(engine.TtsReady);

            List<UiErrorEvent> errors = events.OfType<UiErrorEvent>().ToList();
            UiErrorEvent errorEvent = Assert.Single(
                errors,
                evt => evt.Error?.Code == "tts_startup_failed");
            Assert.NotNull(errorEvent.Error);
            Assert.True(errorEvent.Error!.Recoverable);
            Assert.Equal("Supertonic 3 failed to start", errorEvent.Error.Title);
            Assert.Contains("Supertonic 3 models are not available", errorEvent.Error.Message, StringComparison.Ordinal);
            Assert.Contains(
                "Download Supertonic 3 in Settings -> Voice & Audio",
                errorEvent.Error.Hint,
                StringComparison.Ordinal);

            List<WarmupProgress> warmups = events
                .OfType<UiWarmupEvent>()
                .Select(evt => evt.Progress)
                .ToList();
            Assert.NotEmpty(warmups);
            Assert.All(
                warmups,
                progress => Assert.Equal(
                    "Loading Supertonic 3",
                    Assert.Single(progress.Steps, step => step.Id == WarmupStepIds.Kokoro).Label));
            Assert.Contains(
                warmups,
                progress => Assert.Single(
                    progress.Steps,
                    step => step.Id == WarmupStepIds.Kokoro).Detail == "Supertonic 3 CPU cache");
            WarmupStepInfo finalTts = Assert.Single(
                warmups[^1].Steps,
                step => step.Id == WarmupStepIds.Kokoro);
            Assert.Equal(WarmupStepState.Failed, finalTts.State);
            Assert.Contains("Supertonic 3 models are not available", finalTts.Detail, StringComparison.Ordinal);
            Assert.Contains(
                events.OfType<UiStateEvent>(),
                evt => evt.Detail == "Loading Supertonic 3");

            Assert.True(host.Shell.Settings.IsSupertonicError);
        }
        finally
        {
            await host.ShutdownAsync();
        }
    }

    [Fact]
    public async Task AudioTestService_preview_routes_supertonic_engine_and_plays_44khz_pcm()
    {
        var config = new AppConfig();
        config.Tts.Engine = TtsEngineCatalog.Supertonic;
        config.Tts.SupertonicVoice = TtsEngineCatalog.DefaultSupertonicVoice;
        config.Tts.Speed = 1.08;
        var supertonic = new FakeStreamingTextToSpeech
        {
            Voice = "F1",
            ConfiguredDevice = "cpu",
            ActiveDevice = "cpu",
            IsReady = true,
        };
        int kokoroCalls = 0;
        int pocketCalls = 0;
        using var switchable = new SwitchableTextToSpeech(
            config,
            kokoroFactory: () =>
            {
                kokoroCalls++;
                return new FakeStreamingTextToSpeech { Voice = "af_heart" };
            },
            pocketFactory: () =>
            {
                pocketCalls++;
                return new FakeStreamingTextToSpeech { Voice = "alba" };
            },
            supertonicFactory: () => supertonic,
            isKokoroModelDownloaded: () => false);
        switchable.Warmup();

        var outputFactory = new RecordingOutputSinkFactory();
        using var service = new AudioTestService(
            devices: new NullAudioDeviceEnumerator(),
            outputSinks: outputFactory,
            textToSpeech: switchable,
            synthesizeWithEngine: switchable.SynthesizeWithEngine);

        VoicePreviewResult result = await service.PlayPreviewAsync(
            new VoicePreviewRequest(
                "Supertonic preview.",
                "M2",
                1.25,
                Engine: TtsEngineCatalog.Supertonic));

        Assert.True(result.Ok, result.Error);
        Assert.False(result.Cancelled);
        Assert.Equal(string.Empty, result.Error);
        Assert.Equal(1, supertonic.StreamCalls);
        Assert.Equal("Supertonic preview.", supertonic.LastText);
        Assert.Equal("M2", supertonic.LastVoice);
        Assert.Equal(1.25, supertonic.LastSpeed);
        Assert.Equal(0, kokoroCalls);
        Assert.Equal(0, pocketCalls);
        Assert.Equal([44100], outputFactory.SampleRates);
        Assert.NotNull(outputFactory.LastSink);
        Assert.Equal(44100, outputFactory.LastSink!.SampleRate);
        Assert.True(outputFactory.LastSink.WriteCalls > 0, "Expected WasapiPlayer to write preview audio.");
        Assert.True(outputFactory.LastSink.SamplesWritten > 0, "Expected preview samples to reach the sink.");
    }

    [Fact]
    public void WarmupProgressTracker_uses_supertonic_3_cpu_labels_and_detail()
    {
        var tracker = new WarmupProgressTracker(ttsEngine: TtsEngineCatalog.Supertonic);

        WarmupStepInfo tts = Assert.Single(
            tracker.Current.Steps,
            step => step.Id == WarmupStepIds.Kokoro);
        Assert.Equal("Loading Supertonic 3", tts.Label);
        Assert.Equal("Supertonic 3 CPU cache", tts.Detail);
    }

    [Fact]
    public async Task StartupCoordinator_supertonic_warmup_uses_supertonic_labels_and_reports_cpu_status()
    {
        var config = new AppConfig();
        config.Tts.Engine = TtsEngineCatalog.Supertonic;
        config.Tts.SupertonicVoice = TtsEngineCatalog.DefaultSupertonicVoice;
        var bus = new UiEventBus();
        var tts = new AppTestTextToSpeech
        {
            Voice = TtsEngineCatalog.DefaultSupertonicVoice,
            ConfiguredDevice = "cpu",
            ActiveDevice = "cpu",
        };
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
            new AppTestLlmBackend(),
            hotkeys,
            NullLogger.Instance,
            onTtsWarmedUp: () => warmedUpCallbacks++);

        await coordinator.RunAsync();

        Assert.Equal(UiState.Ready, bus.GetSnapshot().State);
        Assert.Equal(1, warmedUpCallbacks);
        Assert.True(hotkeys.Started);
        Assert.True(bus.GetSnapshot().Engine.TtsReady);
        Assert.Equal(TtsEngineCatalog.Supertonic, bus.GetSnapshot().Engine.TtsEngine);
        Assert.Equal("cpu", bus.GetSnapshot().Engine.TtsDevice);
        Assert.Equal("F1", bus.GetSnapshot().Engine.TtsVoice);
        Assert.Contains(events.OfType<UiStateEvent>(), evt => evt.Detail == "Loading Supertonic 3");

        List<WarmupProgress> warmups = events
            .OfType<UiWarmupEvent>()
            .Select(evt => evt.Progress)
            .ToList();
        Assert.NotEmpty(warmups);
        Assert.All(
            warmups,
            progress => Assert.Equal(
                "Loading Supertonic 3",
                Assert.Single(progress.Steps, step => step.Id == WarmupStepIds.Kokoro).Label));
        WarmupStepInfo finalTts = Assert.Single(
            warmups[^1].Steps,
            step => step.Id == WarmupStepIds.Kokoro);
        Assert.Equal(WarmupStepState.Done, finalTts.State);
        Assert.Equal("F1 on cpu", finalTts.Detail);
    }

    [Fact]
    public void SnapshotBuilder_reports_cpu_tts_device_for_cpu_only_engines()
    {
        var config = new AppConfig();
        config.Tts.Device = "cuda";

        config.Tts.Engine = TtsEngineCatalog.Supertonic;
        EngineStatus supertonic = SnapshotBuilder.DefaultEngine(config);
        Assert.Equal(TtsEngineCatalog.Supertonic, supertonic.TtsEngine);
        Assert.Equal("cpu", supertonic.TtsDevice);

        config.Tts.Engine = TtsEngineCatalog.PocketTts;
        Assert.Equal("cpu", SnapshotBuilder.DefaultEngine(config).TtsDevice);

        config.Tts.Engine = TtsEngineCatalog.Kokoro;
        Assert.Equal("cuda", SnapshotBuilder.DefaultEngine(config).TtsDevice);
    }

    [Fact]
    public async Task PrepareCudaRuntimeAsync_skips_cuda_bootstrap_for_supertonic_cpu_only_tts()
    {
        Assert.False(CudaRuntimeBootstrap.RequiresCudaRuntime(
            "cpu",
            "cuda",
            TtsEngineCatalog.Supertonic));
        Assert.False(CudaRuntimeBootstrap.RequiresCudnn9("cuda", TtsEngineCatalog.Supertonic));
        Assert.False(CudaRuntimeBootstrap.RequiresCudnn9("cuda", TtsEngineCatalog.PocketTts));
        Assert.True(CudaRuntimeBootstrap.RequiresCudnn9("cuda", TtsEngineCatalog.Kokoro));

        using var temp = new TempDirectory();
        string configPath = temp.WriteFile(
            "config.toml",
            ConfigText
                + "\n[stt]\ndevice = \"cpu\"\n"
                + "\n[tts]\nengine = \"supertonic\"\n");
        using var logger = new RotatingFileLogger(temp.Combine("logs"));
        AppConfig config = new ConfigLoader().Load(configPath);
        Assert.Equal(TtsEngineCatalog.Supertonic, config.Tts.Engine);

        await AppHost.PrepareCudaRuntimeAsync(
            config,
            logger,
            new AppHostDependencies { AutoInstallCudnn = true },
            CancellationToken.None);

        string logText = File.ReadAllText(logger.LogFilePath);
        Assert.Contains("STT and TTS are configured for CPU", logText, StringComparison.Ordinal);
        Assert.DoesNotContain("CUDA discovery:", logText, StringComparison.Ordinal);
    }

    private static string WriteConfig(TempDirectory temp, string? configText = null)
    {
        string configPath = temp.WriteFile("config.toml", configText ?? ConfigText);
        temp.WriteFile("profiles/poe2.md", "# Path of Exile 2");
        temp.WriteFile("profiles/general.md", "# General Gaming");
        return configPath;
    }

    private static AppHost CreateHost(
        TempDirectory temp,
        string configPath,
        RotatingFileLogger logger,
        ISupertonicModelManager supertonicModelManager)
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
                MemoryService = new AppTestMemoryService(),
                SpeechToText = new AppTestSpeechToText(),
                PocketTtsModelManager = new RecordingPocketTtsModelManager(),
                SupertonicModelManager = supertonicModelManager,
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

    private sealed class FakeSupertonicModelManager : ISupertonicModelManager
    {
        private int _getStatusCalls;
        private int _ensureCoreCalls;

        public string EngineKey => TtsEngineCatalog.Supertonic;

        public TtsEngineDownloadStatus Status { get; set; } = new(
            TtsEngineDownloadState.NotDownloaded,
            false,
            0,
            SupertonicCoreBytes,
            0.0,
            []);

        public int GetStatusCalls => Volatile.Read(ref _getStatusCalls);

        public int EnsureCoreCalls => Volatile.Read(ref _ensureCoreCalls);

        public TtsEngineDownloadStatus GetStatus()
        {
            Interlocked.Increment(ref _getStatusCalls);
            return Status;
        }

        public Task<TtsEngineDownloadStatus> EnsureCoreModelsAsync(
            IProgress<double>? progress = null,
            CancellationToken ct = default)
        {
            Interlocked.Increment(ref _ensureCoreCalls);
            progress?.Report(1.0);
            return Task.FromResult(Status);
        }

        public Task<string> EnsureVoiceAsync(
            string voiceId,
            IProgress<double>? progress = null,
            CancellationToken ct = default)
        {
            progress?.Report(1.0);
            return Task.FromResult($"C:\\models\\supertonic-3\\voice_styles\\{voiceId}.json");
        }

        public void CancelActiveDownload()
        {
        }
    }

    private sealed class RecordingPocketTtsModelManager : IPocketTtsModelManager
    {
        public PocketTtsModelStatus GetStatus() => new(
            PocketTtsDownloadState.NotDownloaded,
            false,
            0,
            125_459_750L,
            0.0,
            []);

        public Task<PocketTtsModelStatus> EnsureCoreModelsAsync(
            IProgress<double>? progress = null,
            CancellationToken ct = default) =>
            Task.FromResult(GetStatus());

        public Task<string> EnsureVoiceAsync(
            string voiceId,
            IProgress<double>? progress = null,
            CancellationToken ct = default) =>
            Task.FromResult(voiceId);

        public void CancelActiveDownload()
        {
        }
    }

    private sealed class FakeStreamingTextToSpeech : IStreamingTextToSpeech
    {
        public string Voice { get; set; } = "af_heart";

        public string ConfiguredDevice { get; set; } = "cpu";

        public string ActiveDevice { get; set; } = "cpu";

        public bool IsReady { get; set; }

        public int StreamCalls { get; private set; }

        public string LastText { get; private set; } = string.Empty;

        public string LastVoice { get; private set; } = string.Empty;

        public double LastSpeed { get; private set; }

        public void Warmup()
        {
            IsReady = true;
        }

        public SpeechPcm Synthesize(string text) => new([0.1f, 0.2f, -0.2f], 44100);

        public SpeechPcm SynthesizeWith(string text, string voice, double speed) =>
            new([0.1f, 0.2f, -0.2f], 44100);

        public void SynthesizeStream(
            string text,
            string voice,
            double speed,
            Action<SpeechPcm> onChunk,
            CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            StreamCalls++;
            LastText = text;
            LastVoice = voice;
            LastSpeed = speed;
            onChunk(new SpeechPcm([0.1f, 0.2f, -0.2f], 44100));
        }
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
        private int _writeCalls;
        private long _samplesWritten;

        public RecordingOutputSink(int sampleRate)
        {
            SampleRate = sampleRate;
        }

        public int SampleRate { get; }

        public TimeSpan BufferedDuration => TimeSpan.Zero;

        public bool IsFaulted => false;

        public Exception? FaultException => null;

        public int WriteCalls => Volatile.Read(ref _writeCalls);

        public long SamplesWritten => Interlocked.Read(ref _samplesWritten);

        public void Start()
        {
        }

        public void Write(ReadOnlySpan<float> samples)
        {
            Interlocked.Increment(ref _writeCalls);
            Interlocked.Add(ref _samplesWritten, samples.Length);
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
        private readonly List<int> _sampleRates = [];

        public RecordingOutputSink? LastSink { get; private set; }

        public IReadOnlyList<int> SampleRates
        {
            get
            {
                lock (_sampleRates)
                {
                    return [.. _sampleRates];
                }
            }
        }

        public IAudioOutputSink Create(string? deviceId, int sampleRate)
        {
            var sink = new RecordingOutputSink(sampleRate);
            LastSink = sink;
            lock (_sampleRates)
            {
                _sampleRates.Add(sampleRate);
            }

            return sink;
        }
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
