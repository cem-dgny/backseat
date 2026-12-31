using Backseat.Core.Config;
using Backseat.Core.Contracts;
using Backseat.Core.Events;
using Backseat.Core.Hotkeys;
using Backseat.Core.Tests.Infrastructure;
using Xunit;

namespace Backseat.Core.Tests.Config;

public sealed class OpenMicConfigContractTests
{
    [Fact]
    public void Config_parses_open_mic_and_toggle_mic_mute_with_expected_defaults()
    {
        AppConfig defaults = new();
        Assert.Equal("", defaults.Hotkeys.ToggleMicMute);
        Assert.Equal("hold", defaults.Audio.RecordingMode);
        Assert.Equal(150, defaults.Audio.PrerollMs);

        ConfigView defaultView = ConfigDefaultsCatalog.CreateDefaultView();
        Assert.Equal("", defaultView.Hotkeys.ToggleMicMute);
        Assert.Equal("hold", defaultView.Audio.RecordingMode);
        Assert.True(ConfigDefaultsCatalog.IsKeyboardHotkeysDefault(defaultView));

        var loader = new ConfigLoader();
        AppConfig cfg = loader.Parse(
            "[audio]\nrecording_mode = \"open_mic\"\n\n[hotkeys]\ntoggle_mic_mute = \"CTRL+ALT+M\"\n",
            Path.Combine(Path.GetTempPath(), "open-mic-config.toml"));

        Assert.Equal("open_mic", cfg.Audio.RecordingMode);
        Assert.Equal("CTRL+ALT+M", cfg.Hotkeys.ToggleMicMute);
        HotkeyValidation.ValidateHotkeyConfig(cfg.Hotkeys);
        Assert.Contains("toggle_mic_mute", HotkeyValidation.FormatHotkeys(cfg.Hotkeys), StringComparison.Ordinal);
    }

    [Fact]
    public void Config_validator_rejects_unknown_recording_mode_and_duplicate_toggle_mic_mute()
    {
        AppConfig invalid = new();
        invalid.Audio.RecordingMode = "push";
        ConfigValidationException modeError = Assert.Throws<ConfigValidationException>(
            () => ConfigValidator.ValidateConfig(invalid));
        Assert.Equal(
            "audio.recording_mode must be 'hold' or 'tap_silence', got 'push'",
            modeError.Message);

        AppConfig duplicate = new();
        duplicate.Hotkeys.ToggleMicMute = "F9";
        ArgumentException hotkeyError = Assert.Throws<ArgumentException>(
            () => HotkeyValidation.ValidateHotkeyConfig(duplicate.Hotkeys));
        Assert.Contains("hotkeys.toggle_mic_mute", hotkeyError.Message, StringComparison.Ordinal);
        Assert.Contains("duplicates hotkeys.ptt_vision", hotkeyError.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Config_service_hot_reloads_open_mic_and_toggle_mic_mute_without_restart()
    {
        using var temp = new TempDirectory();
        string path = temp.WriteFile("config.toml", string.Empty);
        AppConfig cfg = new ConfigLoader().Load(path);
        var service = new ConfigService(path, cfg);

        ConfigPatchResult result = await service.PatchAsync(new ConfigPatch
        {
            Audio = new AudioConfigPatch { RecordingMode = "open_mic" },
            Hotkeys = new HotkeysConfigPatch { ToggleMicMute = "CTRL+ALT+M" },
        });

        Assert.Empty(result.RestartRequired);
        Assert.Equal("open_mic", cfg.Audio.RecordingMode);
        Assert.Equal("CTRL+ALT+M", cfg.Hotkeys.ToggleMicMute);
        Assert.Equal("open_mic", result.Config.Audio.RecordingMode);
        Assert.Equal("CTRL+ALT+M", result.Config.Hotkeys.ToggleMicMute);

        AppConfig reloaded = new ConfigLoader().Load(path);
        Assert.Equal("open_mic", reloaded.Audio.RecordingMode);
        Assert.Equal("CTRL+ALT+M", reloaded.Hotkeys.ToggleMicMute);

        ConfigPatchResult reset = await service.PatchAsync(
            ConfigDefaultsCatalog.BuildKeyboardHotkeysResetPatch());
        Assert.Empty(reset.RestartRequired);
        Assert.Equal("", cfg.Hotkeys.ToggleMicMute);
        Assert.True(ConfigDefaultsCatalog.IsKeyboardHotkeysDefault(service.GetView()));
    }

    [Fact]
    public async Task Snapshot_builder_and_bus_expose_open_mic_and_mic_state_fields()
    {
        var cfg = new AppConfig();
        cfg.Audio.RecordingMode = "open_mic";
        cfg.Hotkeys.ToggleMicMute = "CTRL+ALT+M";

        UiSnapshot initial = SnapshotBuilder.CreateInitial(cfg);
        Assert.Equal("open_mic", initial.Ui.RecordingMode);
        Assert.Equal("CTRL+ALT+M", initial.Hotkeys.ToggleMicMute);
        Assert.False(initial.IsMicMuted);
        Assert.False(initial.IsOpenMicActive);

        UiSnapshot cloned = SnapshotBuilder.Clone(initial with
        {
            IsMicMuted = true,
            IsOpenMicActive = true,
        });
        Assert.True(cloned.IsMicMuted);
        Assert.True(cloned.IsOpenMicActive);
        Assert.Equal("open_mic", cloned.Ui.RecordingMode);
        Assert.Equal("CTRL+ALT+M", cloned.Hotkeys.ToggleMicMute);

        var bus = new UiEventBus(initial);
        bus.EmitMicState(true, false);
        Assert.True(bus.GetSnapshot().IsMicMuted);
        Assert.False(bus.GetSnapshot().IsOpenMicActive);

        bus.EmitMicState(false, true);
        Assert.False(bus.GetSnapshot().IsMicMuted);
        Assert.True(bus.GetSnapshot().IsOpenMicActive);

        ConfigView view = ConfigService.ToView(cfg);
        Assert.Equal("open_mic", view.Audio.RecordingMode);
        Assert.Equal("CTRL+ALT+M", view.Hotkeys.ToggleMicMute);

        await Task.CompletedTask;
    }
}
