using System.IO;
using System.Windows.Controls;
using System.Windows.Threading;
using Backseat.App.Tests.Infrastructure;
using Backseat.App.Infrastructure;
using Backseat.App.Services;
using Backseat.App.Tests.Services;
using Backseat.App.ViewModels;
using Backseat.Core.Contracts;
using Backseat.Core.Events;
using Backseat.Core.State;
using Backseat.Speech.PocketTts;
using Backseat.Windows.Audio;
using Microsoft.Extensions.Logging.Abstractions;
using System.Reflection;
using Xunit;

namespace Backseat.App.Tests.Ui;

public sealed class TtsEngineSwapSettingsViewModelTests
{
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

[tts]
engine = "zonos"
voice = "af_heart"
pocket_voice = "alba"
supertonic_voice = "F2"
zonos_voice = "savannah"
speed = 1.08
""";

    [Fact]
    public Task Voice_combo_tracks_hot_swaps_in_one_settings_view() => StaTestApplication.RunOnSta(async () =>
    {
        using var temp = new TempDirectory();
        string path = WriteConfig(temp);
        File.WriteAllText(path, ConfigText.Replace("F2", "F1"));
        using var logger = new RotatingFileLogger(temp.Combine("logs"));
        AppHost host = CreateHost(temp, path, logger, new SwapEngineOptions());
        try
        {
            await StartHostAsync(host);
            var vm = host.Shell.Settings;
            await vm.EnsureLoadedAsync();
            vm.OpenSection(SettingsSection.VoiceAndAudio);
            var view = new Views.SettingsView { DataContext = vm };
            VisualFixture.RenderPng(view, 760, 800);
            foreach (var (engine, expected) in new[]
            {
                (TtsEngineCatalog.Kokoro, "af_heart"),
                (TtsEngineCatalog.PocketTts, "alba"),
                (TtsEngineCatalog.Supertonic, "F1"),
                (TtsEngineCatalog.Zonos, "savannah"),
                (TtsEngineCatalog.Kokoro, "af_heart"),
            })
            {
                var use = vm.TtsEngineRows.Single(row => row.EngineKey == engine).UseCommand;
                Assert.True(use.CanExecute(null), engine);
                use.Execute(null);
                await vm.FlushPendingSaveAsync();
                await WaitUntilAsync(host, () => host.Bus.Snapshot.Engine.TtsEngine == engine && vm.CanTestVoice);
                await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
                VisualFixture.RenderPng(view, 760, 800);
                Assert.Equal(expected, vm.ActiveTtsVoice);
                bool kokoro = engine == TtsEngineCatalog.Kokoro;
                var combo = (ComboBox)view.FindName(kokoro ? "KokoroVoiceCombo" : "CuratedVoiceCombo");
                if (kokoro)
                {
                    Assert.Equal(expected, combo.Text);
                    continue;
                }
                var option = vm.VoiceOptions.Single(v => v.Id == expected);
                Assert.Equal(expected, combo.SelectedValue);
                Assert.Equal(option, combo.SelectedItem);
                Assert.Equal(option, combo.SelectionBoxItem);
                Assert.Equal(option.Label, combo.Text);
            }
        }
        finally
        {
            await host.ShutdownAsync();
        }
    });

    [Fact]
    public Task Direct_pocket_alba_to_zonos_savannah_to_pocket_alba_same_index_swap_tracks_combo()
        => StaTestApplication.RunOnSta(async () =>
    {
        using var temp = new TempDirectory();
        string path = WriteConfig(temp);
        using var logger = new RotatingFileLogger(temp.Combine("logs"));
        AppHost host = CreateHost(temp, path, logger, new SwapEngineOptions());
        try
        {
            await StartHostAsync(host);
            var vm = host.Shell.Settings;
            await vm.EnsureLoadedAsync();
            vm.OpenSection(SettingsSection.VoiceAndAudio);
            var view = new Views.SettingsView { DataContext = vm };
            VisualFixture.RenderPng(view, 760, 800);
            var combo = (ComboBox)view.FindName("CuratedVoiceCombo");
            foreach (var (engine, expected) in new[]
            {
                (TtsEngineCatalog.PocketTts, "alba"),
                (TtsEngineCatalog.Zonos, "savannah"),
                (TtsEngineCatalog.PocketTts, "alba"),
            })
            {
                var use = vm.TtsEngineRows.Single(row => row.EngineKey == engine).UseCommand;
                Assert.True(use.CanExecute(null), engine);
                use.Execute(null);
                await vm.FlushPendingSaveAsync();
                await WaitUntilAsync(host, () => host.Bus.Snapshot.Engine.TtsEngine == engine && vm.CanTestVoice);
                await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
                VisualFixture.RenderPng(view, 760, 800);
                Assert.Equal(expected, vm.ActiveTtsVoice);
                Assert.Equal(expected, vm.ActiveCuratedVoiceId);
                Assert.Equal(expected, vm.VoiceOptions[0].Id);
                var option = vm.VoiceOptions.Single(v => v.Id == expected);
                Assert.Equal(option, vm.VoiceOptions[0]);
                Assert.Equal(expected, combo.SelectedValue);
                Assert.Equal(option, combo.SelectedItem);
                Assert.Equal(0, combo.SelectedIndex);
                Assert.Equal(option, combo.SelectionBoxItem);
                Assert.Equal(option.Label, combo.Text);
            }
        }
        finally
        {
            await host.ShutdownAsync();
        }
    });

    [Fact]
    public async Task AppHost_hot_swap_across_all_tts_engines_clears_loading_and_enables_voice_preview()
    {
        using var temp = new TempDirectory();
        string configPath = WriteConfig(temp);
        using var logger = new RotatingFileLogger(temp.Combine("logs"));
        var options = new SwapEngineOptions();
        AppHost host = CreateHost(temp, configPath, logger, options);
        try
        {
            await StartHostAsync(host);

            SettingsViewModel settings = host.Shell.Settings;
            await settings.EnsureLoadedAsync();
            await WaitUntilAsync(
                host,
                () => host.Bus.Snapshot.Engine.TtsEngine == TtsEngineCatalog.Zonos
                    && host.Bus.Snapshot.Engine.TtsReady
                    && settings.CanTestVoice
                    && settings.VoicePreviewHint.Length == 0);

            foreach (string engine in new[]
                     {
                         TtsEngineCatalog.Supertonic,
                         TtsEngineCatalog.Zonos,
                         TtsEngineCatalog.PocketTts,
                         TtsEngineCatalog.Supertonic,
                         TtsEngineCatalog.Kokoro,
                         TtsEngineCatalog.Zonos,
                     })
            {
                settings.TtsEngine = engine;
                await settings.FlushPendingSaveAsync();

                await WaitUntilAsync(
                    host,
                    () => host.Bus.Snapshot.Engine.TtsEngine == engine
                        && host.Bus.Snapshot.Engine.TtsReady
                        && settings.TtsEngine == engine
                        && settings.CanTestVoice
                        && settings.VoicePreviewHint.Length == 0
                        && string.IsNullOrEmpty(host.Bus.Snapshot.Engine.TtsWarmupError),
                    () => $"target={engine} draft={settings.TtsEngine} "
                        + $"busEngine={host.Bus.Snapshot.Engine.TtsEngine} busReady={host.Bus.Snapshot.Engine.TtsReady} "
                        + $"canTest={settings.CanTestVoice} hint={settings.VoicePreviewHint} "
                        + $"error={host.Bus.Snapshot.Engine.TtsWarmupError}");
            }

            Assert.True(settings.CanTestVoice);
            Assert.Equal(string.Empty, settings.VoicePreviewHint);
            Assert.True(settings.ToggleVoiceTestCommand.CanExecute(null));
        }
        finally
        {
            await host.ShutdownAsync();
        }
    }

    [Fact]
    public async Task AppHost_hot_swap_from_zonos_to_supertonic_transitions_loading_to_ready()
    {
        using var temp = new TempDirectory();
        string configPath = WriteConfig(temp);
        using var logger = new RotatingFileLogger(temp.Combine("logs"));
        using var warmupGate = new ManualResetEventSlim();
        using var warmupStarted = new ManualResetEventSlim();
        var options = new SwapEngineOptions
        {
            SupertonicWarmupGate = warmupGate,
            SupertonicWarmupStarted = warmupStarted,
        };
        AppHost host = CreateHost(temp, configPath, logger, options);
        try
        {
            await StartHostAsync(host);
            SettingsViewModel settings = host.Shell.Settings;
            await settings.EnsureLoadedAsync();
            await WaitUntilAsync(
                host,
                () => host.Bus.Snapshot.Engine.TtsEngine == TtsEngineCatalog.Zonos
                    && host.Bus.Snapshot.Engine.TtsReady
                    && settings.CanTestVoice);
            Assert.Equal(string.Empty, settings.VoicePreviewHint);

            settings.TtsEngine = TtsEngineCatalog.Supertonic;
            await settings.FlushPendingSaveAsync();

            Assert.True(await Task.Run(() => warmupStarted.Wait(TimeSpan.FromSeconds(2))));
            await WaitUntilAsync(
                host,
                () => host.Bus.Snapshot.Engine.TtsEngine == TtsEngineCatalog.Supertonic
                    && !host.Bus.Snapshot.Engine.TtsReady
                    && !settings.CanTestVoice
                    && settings.VoicePreviewHint == "Voice engine is still loading...");
            Assert.False(settings.CanTestVoice);
            Assert.Equal("Voice engine is still loading...", settings.VoicePreviewHint);
            Assert.False(settings.ToggleVoiceTestCommand.CanExecute(null));

            warmupGate.Set();
            await WaitUntilAsync(
                host,
                () => host.Bus.Snapshot.Engine.TtsEngine == TtsEngineCatalog.Supertonic
                    && host.Bus.Snapshot.Engine.TtsReady
                    && settings.CanTestVoice
                    && settings.VoicePreviewHint.Length == 0
                    && string.IsNullOrEmpty(host.Bus.Snapshot.Engine.TtsWarmupError));

            Assert.True(settings.CanTestVoice);
            Assert.Equal(string.Empty, settings.VoicePreviewHint);
            Assert.True(settings.ToggleVoiceTestCommand.CanExecute(null));

            settings.TtsEngine = TtsEngineCatalog.Zonos;
            await settings.FlushPendingSaveAsync();
            await WaitUntilAsync(
                host,
                () => host.Bus.Snapshot.Engine.TtsEngine == TtsEngineCatalog.Zonos
                    && host.Bus.Snapshot.Engine.TtsReady
                    && settings.CanTestVoice
                    && settings.VoicePreviewHint.Length == 0);
        }
        finally
        {
            warmupGate.Set();
            await host.ShutdownAsync();
        }
    }

    [Fact]
    public async Task AppHost_hot_swap_warmup_failure_clears_loading_and_surfaces_error()
    {
        using var temp = new TempDirectory();
        string configPath = WriteConfig(temp);
        using var logger = new RotatingFileLogger(temp.Combine("logs"));
        var options = new SwapEngineOptions
        {
            SupertonicWarmupException = new InvalidOperationException(
                "Supertonic 3 ONNX sessions failed to load."),
        };
        AppHost host = CreateHost(temp, configPath, logger, options);
        try
        {
            await StartHostAsync(host);
            SettingsViewModel settings = host.Shell.Settings;
            await settings.EnsureLoadedAsync();
            await WaitUntilAsync(
                host,
                () => host.Bus.Snapshot.Engine.TtsEngine == TtsEngineCatalog.Zonos
                    && host.Bus.Snapshot.Engine.TtsReady
                    && settings.CanTestVoice);

            settings.TtsEngine = TtsEngineCatalog.Supertonic;
            await settings.FlushPendingSaveAsync();

            await WaitUntilAsync(
                host,
                () => host.Bus.Snapshot.Engine.TtsEngine == TtsEngineCatalog.Supertonic
                    && !host.Bus.Snapshot.Engine.TtsReady
                    && host.Bus.Snapshot.Engine.TtsWarmupError.Contains(
                        "Supertonic 3 ONNX sessions failed to load",
                        StringComparison.Ordinal)
                    && !settings.CanTestVoice
                    && settings.VoicePreviewHint.Contains(
                        "Supertonic 3 ONNX sessions failed to load",
                        StringComparison.Ordinal));

            Assert.False(settings.CanTestVoice);
            Assert.Contains("Voice engine failed to start", settings.VoicePreviewHint, StringComparison.Ordinal);
            Assert.Contains(
                "Supertonic 3 ONNX sessions failed to load.",
                settings.VoicePreviewHint,
                StringComparison.Ordinal);
            Assert.DoesNotContain("still loading", settings.VoicePreviewHint, StringComparison.OrdinalIgnoreCase);
            Assert.False(settings.ToggleVoiceTestCommand.CanExecute(null));

            settings.TtsEngine = TtsEngineCatalog.Zonos;
            await settings.FlushPendingSaveAsync();
            await WaitUntilAsync(
                host,
                () => host.Bus.Snapshot.Engine.TtsEngine == TtsEngineCatalog.Zonos
                    && host.Bus.Snapshot.Engine.TtsReady
                    && string.IsNullOrEmpty(host.Bus.Snapshot.Engine.TtsWarmupError)
                    && settings.CanTestVoice
                    && settings.VoicePreviewHint.Length == 0);
        }
        finally
        {
            await host.ShutdownAsync();
        }
    }

    [Fact]
    public async Task AppHost_unsubscribes_tts_state_changed_handler_during_shutdown()
    {
        using var temp = new TempDirectory();
        string configPath = WriteConfig(temp);
        using var logger = new RotatingFileLogger(temp.Combine("logs"));
        AppHost host = CreateHost(temp, configPath, logger, new SwapEngineOptions());
        try
        {
            await StartHostAsync(host);
            SwitchableTextToSpeech switchable = Assert.IsType<SwitchableTextToSpeech>(host.TextToSpeech);
            Assert.NotNull(GetStateChangedHandler(switchable));

            await host.ShutdownAsync();

            Assert.True(host.IsShutdown);
            Assert.Null(GetStateChangedHandler(switchable));
        }
        finally
        {
            await host.ShutdownAsync();
        }
    }

    private static string WriteConfig(TempDirectory temp)
    {
        string configPath = temp.WriteFile("config.toml", ConfigText);
        temp.WriteFile("profiles/poe2.md", "# Path of Exile 2");
        temp.WriteFile("profiles/general.md", "# General Gaming");
        return configPath;
    }

    private static AppHost CreateHost(
        TempDirectory temp,
        string configPath,
        RotatingFileLogger logger,
        SwapEngineOptions options)
    {
        var dispatcher = new DrainingUiDispatcher();
        var pocketManager = new FakePocketTtsModelManager
        {
            Status = new PocketTtsModelStatus(
                PocketTtsDownloadState.Ready,
                true,
                FakePocketTtsModelManager.TotalCoreBytes,
                FakePocketTtsModelManager.TotalCoreBytes,
                1.0,
                ["alba"]),
        };
        var supertonicManager = new FakeSupertonicModelManager
        {
            Status = new TtsEngineDownloadStatus(
                TtsEngineDownloadState.Ready,
                true,
                FakeSupertonicModelManager.TotalCoreBytes,
                FakeSupertonicModelManager.TotalCoreBytes,
                1.0,
                ["F1", "F2"]),
        };
        var zonosManager = new SwapFakeZonosModelManager();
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
                PocketTtsModelManager = pocketManager,
                SupertonicModelManager = supertonicManager,
                ZonosModelManager = zonosManager,
                SwitchableTextToSpeechFactory = (config, pocket, supertonic, zonos) =>
                    new SwitchableTextToSpeech(
                        config,
                        kokoroFactory: () => options.Create(config, TtsEngineCatalog.Kokoro),
                        pocketFactory: () => options.Create(config, TtsEngineCatalog.PocketTts),
                        supertonicFactory: () => options.Create(config, TtsEngineCatalog.Supertonic),
                        zonosFactory: () => options.Create(config, TtsEngineCatalog.Zonos),
                        logger: NullLogger.Instance,
                        pocketModelManager: pocket,
                        supertonicModelManager: supertonic,
                        zonosModelManager: zonos,
                        isKokoroModelDownloaded: () => true),
                LlmBackend = new AppTestLlmBackend(),
                Hotkeys = new AppTestHotkeyService(),
                Recorder = new AppTestRecorder(),
                Player = new AppTestPlayer(),
                ScreenCapture = new AppTestScreenCapture(),
                Clipboard = new AppTestClipboard(),
                ClipboardWatcher = new SwapFakeClipboardWatcher(),
                AudioDeviceService = new AppTestAudioDeviceService(),
                LlmModelDiscoveryService = new FakeLlmModelDiscoveryService(),
                DisableChimes = true,
                DisableClientLog = true,
                PrepareCuda = _ => Task.CompletedTask,
            });
    }

    private static Delegate? GetStateChangedHandler(SwitchableTextToSpeech switchable)
    {
        FieldInfo? field = typeof(SwitchableTextToSpeech).GetField(
            "StateChanged",
            BindingFlags.Instance | BindingFlags.NonPublic);
        return field?.GetValue(switchable) as Delegate;
    }

    private static async Task StartHostAsync(AppHost host)
    {
        await host.StartAsync();
        await WaitUntilAsync(
            host,
            () => host.Bus.Snapshot.State == UiState.Ready
                && host.Shell.Live.State == UiState.Ready,
            () => $"state={host.Bus.Snapshot.State} live={host.Shell.Live.State}");
    }

    private static async Task WaitUntilAsync(
        AppHost host,
        Func<bool> condition,
        Func<string>? describe = null)
    {
        DateTime deadline = DateTime.UtcNow.AddSeconds(10);
        while (true)
        {
            (host.Dispatcher as DrainingUiDispatcher)?.Drain();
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

        (host.Dispatcher as DrainingUiDispatcher)?.Drain();
        Assert.True(
            condition(),
            describe is null
                ? "Timed out waiting for expected TTS swap state."
                : "Timed out waiting for expected TTS swap state: " + describe());
    }

    private sealed class SwapEngineOptions
    {
        public ManualResetEventSlim? SupertonicWarmupGate { get; init; }

        public ManualResetEventSlim? SupertonicWarmupStarted { get; init; }

        public Exception? SupertonicWarmupException { get; init; }

        public SwapFakeTextToSpeech Create(
            AppConfig config,
            string engineKey)
        {
            string voice = engineKey switch
            {
                TtsEngineCatalog.PocketTts => TtsEngineCatalog.NormalizePocketVoice(config.Tts.PocketVoice),
                TtsEngineCatalog.Supertonic => TtsEngineCatalog.NormalizeSupertonicVoice(config.Tts.SupertonicVoice),
                TtsEngineCatalog.Zonos => TtsEngineCatalog.NormalizeZonosVoice(config.Tts.ZonosVoice),
                _ => config.Tts.Voice,
            };
            var engine = new SwapFakeTextToSpeech
            {
                Voice = voice,
                ConfiguredDevice = "cpu",
                ActiveDevice = "cpu",
            };
            if (TtsEngineCatalog.IsSupertonic(engineKey))
            {
                engine.WarmupGate = SupertonicWarmupGate;
                engine.WarmupStarted = SupertonicWarmupStarted;
                engine.WarmupException = SupertonicWarmupException;
            }

            return engine;
        }
    }

    private sealed class SwapFakeTextToSpeech : IStreamingTextToSpeech, IDisposable
    {
        public string Voice { get; set; } = "af_heart";

        public string ConfiguredDevice { get; set; } = "cpu";

        public string ActiveDevice { get; set; } = "cpu";

        public bool IsReady { get; set; }

        public ManualResetEventSlim? WarmupGate { get; set; }

        public ManualResetEventSlim? WarmupStarted { get; set; }

        public Exception? WarmupException { get; set; }

        public int WarmupCalls { get; private set; }

        public int DisposeCount { get; private set; }

        public void Warmup() => Warmup(null);

        public void Warmup(IProgress<double>? progress)
        {
            WarmupStarted?.Set();
            WarmupGate?.Wait(TimeSpan.FromSeconds(5));
            if (WarmupException is not null)
            {
                throw WarmupException;
            }

            WarmupCalls++;
            IsReady = true;
        }

        public SpeechPcm Synthesize(string text) => new([0.1f], 44100);

        public SpeechPcm SynthesizeWith(string text, string voice, double speed) => new([0.1f], 44100);

        public void SynthesizeStream(
            string text,
            string voice,
            double speed,
            Action<SpeechPcm> onChunk,
            CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            onChunk(new SpeechPcm([0.1f], 44100));
        }

        public void Dispose()
        {
            DisposeCount++;
            IsReady = false;
        }
    }

    private sealed class SwapFakeZonosModelManager : IZonosModelManager
    {
        public string EngineKey => TtsEngineCatalog.Zonos;

        public bool IsServerBinaryInstalled => true;

        public bool AreWeightsInstalled => true;

        public string ServerExecutablePath => @"C:\temp\zonos3-server.exe";

        public string ModelsDirectory => @"C:\temp\zonos3-mini";

        public TtsEngineDownloadStatus GetStatus() => new(
            TtsEngineDownloadState.Ready,
            true,
            0,
            1_000_000,
            1.0,
            ["savannah"]);

        public Task<TtsEngineDownloadStatus> EnsureCoreModelsAsync(
            IProgress<double>? progress = null,
            CancellationToken ct = default) => Task.FromResult(GetStatus());

        public Task<string> EnsureVoiceAsync(
            string voiceId,
            IProgress<double>? progress = null,
            CancellationToken ct = default) => Task.FromResult(@"C:\temp\voice.safetensors");

        public void CancelActiveDownload()
        {
        }
    }

    private sealed class SwapFakeClipboardWatcher : IClipboardWatcher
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
