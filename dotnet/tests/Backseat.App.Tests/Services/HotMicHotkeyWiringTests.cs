using Backseat.App.Infrastructure;
using Backseat.App.Services;
using Backseat.Core.Config;
using Backseat.Core.Contracts;
using Xunit;

namespace Backseat.App.Tests.Services;

public sealed class HotMicHotkeyWiringTests
{
    private const string ConfigText = """
[audio]
recording_mode = "tap_silence"

[profiles]
active = "poe2"

[profiles.poe2]
display_name = "Path of Exile 2"
prompt_file = "profiles/poe2.md"

[profiles.general]
display_name = "General Gaming"
prompt_file = "profiles/general.md"
""";

    [Fact]
    public async Task AppHost_toggle_hot_mic_hotkey_switches_and_restores_previous_mode()
    {
        using var temp = new TempDirectory();
        string configPath = temp.WriteFile("config.toml", ConfigText);
        using var logger = new RotatingFileLogger(temp.Combine("logs"));
        var hotkeys = new AppTestHotkeyService();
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
                Hotkeys = hotkeys,
                Recorder = new AppTestRecorder(),
                Player = new AppTestPlayer(),
                ScreenCapture = new AppTestScreenCapture(),
                Clipboard = new AppTestClipboard(),
                AudioDeviceService = new AppTestAudioDeviceService(),
                DisableChimes = true,
                DisableClientLog = true,
                PrepareCuda = _ => Task.CompletedTask,
            });
        try
        {
            Assert.Equal("tap_silence", host.Config.Audio.RecordingMode);

            hotkeys.RaiseAction(new ActionEvent(HotkeyActionKind.ToggleHotMic, 1.0));
            await WaitUntilAsync(() =>
                host.Config.Audio.RecordingMode == "open_mic"
                && host.Shell.IsHotMicOn
                && host.WindowStateStore.Load().State.PreviousRecordingMode == "tap_silence");

            Assert.True(host.Shell.IsHotMicOn);
            Assert.Equal("tap_silence", host.WindowStateStore.Load().State.PreviousRecordingMode);

            hotkeys.RaiseAction(new ActionEvent(HotkeyActionKind.ToggleHotMic, 2.0));
            await WaitUntilAsync(() =>
                host.Config.Audio.RecordingMode == "tap_silence"
                && !host.Shell.IsHotMicOn);

            Assert.False(host.Shell.IsHotMicOn);
            Assert.Equal("tap_silence", new ConfigLoader().Load(configPath).Audio.RecordingMode);
        }
        finally
        {
            await host.ShutdownAsync();
        }
    }

    private static async Task WaitUntilAsync(Func<bool> condition)
    {
        DateTime deadline = DateTime.UtcNow.AddSeconds(5);
        while (!condition())
        {
            if (DateTime.UtcNow >= deadline)
            {
                throw new TimeoutException("Timed out waiting for Hot Mic hotkey action.");
            }

            await Task.Delay(20);
        }
    }
}
