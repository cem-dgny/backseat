using Backseat.App.Infrastructure;
using Backseat.App.Services;
using Backseat.Core.Config;
using Backseat.Core.Contracts;
using Xunit;

namespace Backseat.App.Tests.Services;

public sealed class TtsVolumeWiringTests
{
    private const string ConfigText = """
[tts]
volume = 1.6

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
    public async Task AppHost_initializes_player_volume_and_hot_reloads_without_restart()
    {
        using var temp = new TempDirectory();
        string configPath = temp.WriteFile("config.toml", ConfigText);
        using var logger = new RotatingFileLogger(temp.Combine("logs"));
        var player = new VolumeTrackingPlayer();
        AppHost host = CompositionRoot.Create(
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
                Dispatcher = new ImmediateUiDispatcher(),
                MemoryService = new AppTestMemoryService(),
                SpeechToText = new AppTestSpeechToText(),
                TextToSpeech = new AppTestTextToSpeech(),
                Hotkeys = new AppTestHotkeyService(),
                Recorder = new AppTestRecorder(),
                Player = player,
                ScreenCapture = new AppTestScreenCapture(),
                Clipboard = new AppTestClipboard(),
                AudioDeviceService = new AppTestAudioDeviceService(),
                DisableChimes = true,
                DisableClientLog = true,
                PrepareCuda = _ => Task.CompletedTask,
            });
        try
        {
            Assert.Equal(1.6, player.Volume, 9);

            ConfigPatchResult result = await host.Settings.PatchAsync(new ConfigPatch
            {
                Tts = new TtsConfigPatch { Volume = 0.5 },
            });

            Assert.Empty(result.RestartRequired);
            Assert.Equal(0.5, result.Config.Tts.Volume, 9);
            Assert.Equal(0.5, host.Settings.Config.Tts.Volume, 9);
            Assert.Equal(0.5, player.Volume, 9);

            ConfigPatchResult boosted = await host.Settings.PatchAsync(new ConfigPatch
            {
                Tts = new TtsConfigPatch { Volume = 2.0 },
            });

            Assert.Empty(boosted.RestartRequired);
            Assert.Equal(2.0, player.Volume, 9);
        }
        finally
        {
            await host.ShutdownAsync();
        }
    }

    [Fact]
    public async Task SettingsServiceAdapter_applies_volume_patch_to_player_and_rejects_invalid_values()
    {
        using var temp = new TempDirectory();
        string configPath = temp.WriteFile("config.toml", string.Empty);
        AppConfig config = new ConfigLoader().Load(configPath);
        var inner = new ConfigService(configPath, config);
        var player = new VolumeTrackingPlayer();
        using var adapter = new SettingsServiceAdapter(inner, player: player);

        ConfigPatchResult result = await adapter.PatchAsync(new ConfigPatch
        {
            Tts = new TtsConfigPatch { Volume = 1.75 },
        });

        Assert.Empty(result.RestartRequired);
        Assert.Equal(1.75, config.Tts.Volume, 9);
        Assert.Equal(1.75, player.Volume, 9);
        Assert.Equal([1.75], player.SetVolumes);

        await Assert.ThrowsAsync<ConfigValidationException>(() => adapter.PatchAsync(new ConfigPatch
        {
            Tts = new TtsConfigPatch { Volume = 2.5 },
        }));

        Assert.Equal(1.75, config.Tts.Volume, 9);
        Assert.Equal(1.75, player.Volume, 9);
        Assert.Equal([1.75], player.SetVolumes);
    }

    private sealed class VolumeTrackingPlayer : IAudioPlayer
    {
        private double _volume = 1.0;

        public List<double> SetVolumes { get; } = [];

        public double Volume
        {
            get => _volume;
            set
            {
                _volume = value;
                SetVolumes.Add(value);
            }
        }

        public void Start()
        {
        }

        public void Enqueue(SpeechPcm pcm)
        {
        }

        public void Cancel()
        {
        }

        public Task<bool> WaitUntilDoneAsync(TimeSpan? timeout = null, CancellationToken ct = default) =>
            Task.FromResult(true);

        public void Close()
        {
        }

        public void Dispose()
        {
        }
    }
}
