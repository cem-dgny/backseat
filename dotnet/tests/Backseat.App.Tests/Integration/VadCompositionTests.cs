using System.IO;
using Backseat.App.Infrastructure;
using Backseat.App.Services;
using Backseat.App.Tests.Services;
using Backseat.Core.Contracts;
using Backseat.Core.Events;
using Backseat.Speech.Vad;
using Xunit;

namespace Backseat.App.Tests.Integration;

public sealed class VadCompositionTests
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
""";

    [Fact]
    public async Task AppHost_wires_injected_detector_into_services_and_disposes_once()
    {
        using var temp = new TempDirectory();
        string configPath = temp.WriteFile("config.toml", ConfigText);
        using var logger = new RotatingFileLogger(temp.Combine("logs"));
        var vad = new AppTestVoiceActivityDetector { IsReady = true };
        var host = CompositionRoot.Create(
            new StartupOptions
            {
                ConfigPath = configPath,
                RepositoryRoot = temp.Root,
                SessionWorkdir = temp.Combine("session"),
                LogDirectory = temp.Combine("logs"),
            },
            CreateDependencies(logger, vad: vad));

        Assert.Same(vad, host.VoiceActivityDetector);
        Assert.NotNull(host.AudioTestService);
        Assert.NotNull(host.Shell.Settings);
        Assert.False(vad.Disposed);

        await host.ShutdownAsync();
        Assert.Equal(1, vad.DisposeCalls);

        await host.ShutdownAsync();
        Assert.Equal(1, vad.DisposeCalls);
    }

    [Fact]
    public async Task AppHost_defaults_to_silero_detector_without_startup_io()
    {
        using var temp = new TempDirectory();
        string configPath = temp.WriteFile("config.toml", ConfigText);
        using var logger = new RotatingFileLogger(temp.Combine("logs"));
        var host = CompositionRoot.Create(
            new StartupOptions
            {
                ConfigPath = configPath,
                RepositoryRoot = temp.Root,
                SessionWorkdir = temp.Combine("session"),
                LogDirectory = temp.Combine("logs"),
            },
            CreateDependencies(logger, vad: null));

        Assert.IsType<SileroVoiceActivityDetector>(host.VoiceActivityDetector);
        Assert.False(host.VoiceActivityDetector.IsReady);
        Assert.NotNull(host.AudioTestService);
        Assert.NotNull(host.Shell.Settings);

        await host.ShutdownAsync();
        Assert.True(host.IsShutdown);
    }

    [Fact]
    public async Task AppHost_hold_mode_startup_never_warms_vad_or_creates_model_file()
    {
        using var temp = new TempDirectory();
        string configPath = temp.WriteFile("config.toml", ConfigText);
        using var logger = new RotatingFileLogger(temp.Combine("logs"));
        var vad = new AppTestVoiceActivityDetector { EnsureReadyResult = true };
        string modelPath = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "game-copilot",
            "models",
            "vad",
            "silero_vad.onnx");
        bool existedBefore = File.Exists(modelPath);
        var events = new List<UiEvent>();
        var host = CompositionRoot.Create(
            new StartupOptions
            {
                ConfigPath = configPath,
                RepositoryRoot = temp.Root,
                SessionWorkdir = temp.Combine("session"),
                LogDirectory = temp.Combine("logs"),
            },
            CreateDependencies(logger, vad: vad));
        using IDisposable subscription = host.Bus.Subscribe(events.Add, new InlineSynchronizationContext());

        await host.StartAsync();

        Assert.Equal(0, vad.EnsureReadyCalls);
        Assert.Equal(UiState.Ready, host.Bus.Snapshot.State);
        Assert.Equal("F8 Talk \u00B7 Hold F9 + Screenshot", host.Bus.Snapshot.Detail);
        Assert.DoesNotContain(
            events.OfType<UiStateEvent>(),
            evt => evt.Detail == "Loading Silero VAD");
        Assert.Equal(existedBefore, File.Exists(modelPath));

        await host.ShutdownAsync();
        Assert.Equal(1, vad.DisposeCalls);
    }

    private static AppHostDependencies CreateDependencies(
        RotatingFileLogger logger,
        IVoiceActivityDetector? vad)
    {
        return new AppHostDependencies
        {
            Logger = logger,
            Dispatcher = new ImmediateUiDispatcher(),
            MemoryService = new AppTestMemoryService(),
            SpeechToText = new AppTestSpeechToText(),
            TextToSpeech = new AppTestTextToSpeech(),
            LlmBackend = new AppTestLlmBackend(),
            Orchestrator = new AppTestOrchestrator(),
            Hotkeys = new AppTestHotkeyService(),
            Recorder = new AppTestRecorder(),
            Player = new AppTestPlayer(),
            ScreenCapture = new AppTestScreenCapture(),
            Clipboard = new AppTestClipboard(),
            AudioDeviceService = new AppTestAudioDeviceService(),
            VoiceActivityDetector = vad,
            DisableChimes = true,
            DisableClientLog = true,
            PrepareCuda = _ => Task.CompletedTask,
        };
    }

    private sealed class InlineSynchronizationContext : SynchronizationContext
    {
        public override void Post(SendOrPostCallback d, object? state) => d(state);
    }
}
