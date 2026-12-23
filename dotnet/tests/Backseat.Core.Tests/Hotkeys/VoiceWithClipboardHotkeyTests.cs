using Backseat.Core.Config;
using Backseat.Core.Contracts;
using Backseat.Core.Hotkeys;
using Backseat.Core.Tests.Infrastructure;
using Xunit;

namespace Backseat.Core.Tests.Hotkeys;

public sealed class VoiceWithClipboardHotkeyTests
{
    [Fact]
    public void Defaults_keep_talk_f8_and_screenshot_f9_and_unbind_voice_with_clipboard()
    {
        var cfg = new HotkeysConfig();
        Assert.Equal("F8", cfg.Conversation);
        Assert.Equal("F9", cfg.PttVision);
        Assert.Equal("", cfg.PttClipboard);
        HotkeyValidation.ValidateHotkeyConfig(cfg);

        var app = new AppConfig();
        ConfigValidator.ValidateConfig(app);
        Assert.Equal("F8", app.Hotkeys.Conversation);
        Assert.Equal("F9", app.Hotkeys.PttVision);
        Assert.Equal("", app.Hotkeys.PttClipboard);

        var view = new HotkeysConfigView();
        Assert.Equal("F8", view.Conversation);
        Assert.Equal("F9", view.PttVision);
        Assert.Equal("", view.PttClipboard);
    }

    [Fact]
    public void Loader_accepts_legacy_custom_empty_and_whitespace_voice_with_clipboard_values()
    {
        using var temp = new TempDirectory();

        string legacy = temp.WriteFile("legacy.toml", "[hotkeys]\nptt_clipboard = \"F10\"\n");
        AppConfig legacyConfig = new ConfigLoader().Load(legacy);
        Assert.Equal("F10", legacyConfig.Hotkeys.PttClipboard);
        ConfigValidator.ValidateConfig(legacyConfig);

        string custom = temp.WriteFile("custom.toml", "[hotkeys]\nptt_clipboard = \" Ctrl+Shift+C \"\n");
        AppConfig customConfig = new ConfigLoader().Load(custom);
        Assert.Equal("Ctrl+Shift+C", customConfig.Hotkeys.PttClipboard);
        ConfigValidator.ValidateConfig(customConfig);

        string whitespace = temp.WriteFile("whitespace.toml", "[hotkeys]\nptt_clipboard = \"   \"\n");
        AppConfig whitespaceConfig = new ConfigLoader().Load(whitespace);
        Assert.Equal("", whitespaceConfig.Hotkeys.PttClipboard);
        ConfigValidator.ValidateConfig(whitespaceConfig);

        string empty = temp.WriteFile("empty.toml", "[hotkeys]\nptt_clipboard = \"\"\n");
        AppConfig emptyConfig = new ConfigLoader().Load(empty);
        Assert.Equal("", emptyConfig.Hotkeys.PttClipboard);
        ConfigValidator.ValidateConfig(emptyConfig);
    }

    [Fact]
    public async Task ConfigService_patch_roundtrips_bind_custom_and_clear_for_voice_with_clipboard()
    {
        using var temp = new TempDirectory();
        const string original = "[hotkeys]\nconversation = \"F8\"\nptt_vision = \"F9\"\nptt_clipboard = \"\"\n";
        string path = temp.WriteFile("config.toml", original);
        AppConfig cfg = new ConfigLoader().Load(path);
        var service = new ConfigService(path, cfg);

        ConfigPatchResult bound = await service.PatchAsync(new ConfigPatch
        {
            Hotkeys = new HotkeysConfigPatch { PttClipboard = "F10" },
        });
        Assert.Equal("F10", bound.Config.Hotkeys.PttClipboard);
        Assert.Empty(bound.RestartRequired);
        Assert.Contains("ptt_clipboard = \"F10\"", File.ReadAllText(path), StringComparison.Ordinal);
        Assert.Equal("F10", new ConfigLoader().Load(path).Hotkeys.PttClipboard);

        var customService = new ConfigService(path, new ConfigLoader().Load(path));
        ConfigPatchResult custom = await customService.PatchAsync(new ConfigPatch
        {
            Hotkeys = new HotkeysConfigPatch { PttClipboard = "Ctrl+Shift+C" },
        });
        Assert.Equal("Ctrl+Shift+C", custom.Config.Hotkeys.PttClipboard);
        Assert.Empty(custom.RestartRequired);
        Assert.Contains("ptt_clipboard = \"Ctrl+Shift+C\"", File.ReadAllText(path), StringComparison.Ordinal);
        Assert.Equal("Ctrl+Shift+C", new ConfigLoader().Load(path).Hotkeys.PttClipboard);

        var clearService = new ConfigService(path, new ConfigLoader().Load(path));
        ConfigPatchResult cleared = await clearService.PatchAsync(new ConfigPatch
        {
            Hotkeys = new HotkeysConfigPatch { PttClipboard = "" },
        });
        Assert.Equal("", cleared.Config.Hotkeys.PttClipboard);
        Assert.Empty(cleared.RestartRequired);
        Assert.Contains("ptt_clipboard = \"\"", File.ReadAllText(path), StringComparison.Ordinal);
        Assert.Equal("", new ConfigLoader().Load(path).Hotkeys.PttClipboard);

        var whitespaceService = new ConfigService(path, new ConfigLoader().Load(path));
        ConfigPatchResult normalized = await whitespaceService.PatchAsync(new ConfigPatch
        {
            Hotkeys = new HotkeysConfigPatch { PttClipboard = "   " },
        });
        Assert.Equal("", normalized.Config.Hotkeys.PttClipboard);
        Assert.Empty(normalized.RestartRequired);
        Assert.Equal("", new ConfigLoader().Load(path).Hotkeys.PttClipboard);
    }

    [Fact]
    public void Validation_treats_whitespace_voice_with_clipboard_as_unbound_and_reports_disabled()
    {
        var cfg = new HotkeysConfig { PttClipboard = "   " };
        HotkeyValidation.ValidateHotkeyConfig(cfg);

        string formatted = HotkeyValidation.FormatHotkeys(cfg);
        string clipboardLine = Assert.Single(
            formatted.Split('\n'),
            candidate => candidate.TrimStart().StartsWith("clipboard ", StringComparison.Ordinal));
        Assert.Contains("disabled", clipboardLine, StringComparison.Ordinal);

        cfg.PttClipboard = "F8";
        ArgumentException ex = Assert.Throws<ArgumentException>(() => HotkeyValidation.ValidateHotkeyConfig(cfg));
        Assert.Contains("hotkeys.conversation", ex.Message, StringComparison.Ordinal);
        Assert.Contains("ptt_clipboard", ex.Message, StringComparison.Ordinal);
        Assert.Contains("duplicates", ex.Message, StringComparison.Ordinal);
    }
}
