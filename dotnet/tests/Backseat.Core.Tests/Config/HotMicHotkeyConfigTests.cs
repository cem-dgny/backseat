using Backseat.Core.Config;
using Backseat.Core.Contracts;
using Backseat.Core.Events;
using Backseat.Core.Hotkeys;
using Backseat.Core.Tests.Infrastructure;
using Xunit;

namespace Backseat.Core.Tests.Config;

public sealed class HotMicHotkeyConfigTests
{
    [Fact]
    public void Toggle_hot_mic_defaults_unset_and_parses_from_hotkeys()
    {
        AppConfig defaults = new();
        Assert.Equal(string.Empty, defaults.Hotkeys.ToggleHotMic);
        Assert.Equal(string.Empty, ConfigDefaultsCatalog.CreateDefaultView().Hotkeys.ToggleHotMic);
        Assert.True(ConfigDefaultsCatalog.IsKeyboardHotkeysDefault(ConfigDefaultsCatalog.CreateDefaultView()));

        var loader = new ConfigLoader();
        AppConfig cfg = loader.Parse(
            "[hotkeys]\ntoggle_hot_mic = \"CTRL+ALT+H\"\n",
            Path.Combine(Path.GetTempPath(), "hot-mic-config.toml"));

        Assert.Equal("CTRL+ALT+H", cfg.Hotkeys.ToggleHotMic);
        HotkeyValidation.ValidateHotkeyConfig(cfg.Hotkeys);
        Assert.Contains("toggle_hot_mic", HotkeyValidation.FormatHotkeys(cfg.Hotkeys), StringComparison.Ordinal);
        Assert.Equal("CTRL+ALT+H", SnapshotBuilder.HotkeysView(cfg.Hotkeys).ToggleHotMic);
    }

    [Fact]
    public void Config_validator_rejects_duplicate_toggle_hot_mic_binding()
    {
        AppConfig duplicate = new();
        duplicate.Hotkeys.ToggleHotMic = "F9";

        ArgumentException error = Assert.Throws<ArgumentException>(
            () => HotkeyValidation.ValidateHotkeyConfig(duplicate.Hotkeys));

        Assert.Contains("hotkeys.toggle_hot_mic", error.Message, StringComparison.Ordinal);
        Assert.Contains("duplicates hotkeys.ptt_vision", error.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Config_service_hot_reloads_persists_and_resets_toggle_hot_mic_without_restart()
    {
        using var temp = new TempDirectory();
        string path = temp.WriteFile("config.toml", string.Empty);
        AppConfig cfg = new ConfigLoader().Load(path);
        var service = new ConfigService(path, cfg);

        ConfigPatchResult result = await service.PatchAsync(new ConfigPatch
        {
            Hotkeys = new HotkeysConfigPatch { ToggleHotMic = "CTRL+ALT+H" },
        });

        Assert.Empty(result.RestartRequired);
        Assert.Equal("CTRL+ALT+H", cfg.Hotkeys.ToggleHotMic);
        Assert.Equal("CTRL+ALT+H", result.Config.Hotkeys.ToggleHotMic);
        Assert.False(ConfigDefaultsCatalog.IsKeyboardHotkeysDefault(service.GetView()));

        AppConfig reloaded = new ConfigLoader().Load(path);
        Assert.Equal("CTRL+ALT+H", reloaded.Hotkeys.ToggleHotMic);

        ConfigPatchResult reset = await service.PatchAsync(
            ConfigDefaultsCatalog.BuildKeyboardHotkeysResetPatch());
        Assert.Empty(reset.RestartRequired);
        Assert.Equal(string.Empty, cfg.Hotkeys.ToggleHotMic);
        Assert.True(ConfigDefaultsCatalog.IsKeyboardHotkeysDefault(service.GetView()));
    }
}
