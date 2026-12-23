using Backseat.Core.Config;
using Backseat.Core.Contracts;
using Backseat.Core.Tests.Infrastructure;
using Xunit;

namespace Backseat.Core.Tests.Config;

public sealed class ControllerHotkeysConfigTests
{
    private const string BaseConfig =
        "# top comment\n"
        + "[hotkeys]\n"
        + "ptt_vision = \"F9\"  # keep hotkey comment\n"
        + "\n"
        + "[controller_hotkeys]\n"
        + "enabled = false                # keep enabled comment\n"
        + "device_mode = \"auto\"           # keep device mode comment\n"
        + "device_slot = 0                # keep slot comment\n"
        + "glyph_style = \"auto\"           # keep glyph comment\n"
        + "activation_mode = \"chord\"      # keep activation comment\n"
        + "hold_threshold_ms = 400        # keep threshold comment\n"
        + "voice_trigger_mode = \"tap\"     # keep voice trigger comment\n"
        + "poll_hz = 60                   # keep poll comment\n"
        + "conversation = \"\"              # keep conversation comment\n"
        + "ptt_vision = \"VIEW+DPAD_UP\"     # keep ptt vision comment\n"
        + "ptt_clipboard = \"\"             # keep ptt clipboard comment\n"
        + "ptt_voice_only = \"\"            # keep ptt voice comment\n"
        + "stop_speaking = \"\"             # keep stop comment\n"
        + "toggle_mute = \"\"               # keep mute comment\n"
        + "snap_vision = \"\"               # keep snap comment\n";

    [Fact]
    public void Missing_controller_hotkeys_section_loads_clean_defaults_without_warnings()
    {
        using var temp = new TempDirectory();
        string path = temp.WriteFile("config.toml", "[hotkeys]\nptt_vision = \"F9\"\n");
        var logger = new RecordingLogger();

        AppConfig cfg = new ConfigLoader(logger).Load(path);

        Assert.Empty(logger.Messages);
        Assert.False(cfg.ControllerHotkeys.Enabled);
        Assert.Equal("auto", cfg.ControllerHotkeys.DeviceMode);
        Assert.Equal(0, cfg.ControllerHotkeys.DeviceSlot);
        Assert.Equal("auto", cfg.ControllerHotkeys.GlyphStyle);
        Assert.Equal("chord", cfg.ControllerHotkeys.ActivationMode);
        Assert.Equal(400, cfg.ControllerHotkeys.HoldThresholdMs);
        Assert.Equal("tap", cfg.ControllerHotkeys.VoiceTriggerMode);
        Assert.Equal(60, cfg.ControllerHotkeys.PollHz);
        Assert.Equal("", cfg.ControllerHotkeys.Conversation);
        Assert.Equal("", cfg.ControllerHotkeys.PttVision);
        Assert.Equal("", cfg.ControllerHotkeys.PttClipboard);
        Assert.Equal("", cfg.ControllerHotkeys.PttVoiceOnly);
        Assert.Equal("", cfg.ControllerHotkeys.StopSpeaking);
        Assert.Equal("", cfg.ControllerHotkeys.ToggleMute);
        Assert.Equal("", cfg.ControllerHotkeys.SnapVision);
    }

    [Fact]
    public async Task Patch_all_controller_hotkeys_fields_roundtrips_and_preserves_comments()
    {
        using var temp = new TempDirectory();
        string path = temp.WriteFile("config.toml", BaseConfig);
        int originalCommentCount = BaseConfig.Count(static c => c == '#');
        AppConfig cfg = new ConfigLoader().Load(path);
        var service = new ConfigService(path, cfg);

        ConfigPatchResult result = await service.PatchAsync(new ConfigPatch
        {
            ControllerHotkeys = new ControllerHotkeysConfigPatch
            {
                Enabled = true,
                DeviceMode = " SLOT ",
                DeviceSlot = 2,
                GlyphStyle = "PlayStation",
                ActivationMode = "LONG_PRESS",
                HoldThresholdMs = 650,
                VoiceTriggerMode = "Hold",
                PollHz = 30,
                Conversation = "dpad_up + view",
                PttVision = "view+dpad_right",
                PttClipboard = "dpad_down+view",
                PttVoiceOnly = "lb+rb",
                StopSpeaking = "view+dpad_left",
                ToggleMute = "touchpad+view",
                SnapVision = "r3+l3",
            },
        });

        Assert.Empty(result.RestartRequired);
        AssertControllerValues(result.Config.ControllerHotkeys);
        AssertControllerValues(cfg.ControllerHotkeys);

        string updated = File.ReadAllText(path);
        Assert.Equal(originalCommentCount, updated.Count(static c => c == '#'));
        Assert.Contains("# keep enabled comment", updated, StringComparison.Ordinal);
        Assert.Contains("# keep conversation comment", updated, StringComparison.Ordinal);
        Assert.Contains("conversation = \"VIEW+DPAD_UP\"", updated, StringComparison.Ordinal);
        Assert.Contains("ptt_vision = \"VIEW+DPAD_RIGHT\"", updated, StringComparison.Ordinal);
        Assert.Contains("ptt_clipboard = \"VIEW+DPAD_DOWN\"", updated, StringComparison.Ordinal);
        Assert.Contains("ptt_voice_only = \"LB+RB\"", updated, StringComparison.Ordinal);
        Assert.Contains("stop_speaking = \"VIEW+DPAD_LEFT\"", updated, StringComparison.Ordinal);
        Assert.Contains("toggle_mute = \"VIEW+TOUCHPAD\"", updated, StringComparison.Ordinal);
        Assert.Contains("snap_vision = \"L3+R3\"", updated, StringComparison.Ordinal);

        AppConfig reloaded = new ConfigLoader().Load(path);
        AssertControllerValues(reloaded.ControllerHotkeys);
    }

    [Fact]
    public async Task Every_controller_hotkeys_patch_reports_no_restart_required()
    {
        using var temp = new TempDirectory();
        string path = temp.WriteFile("config.toml", BaseConfig);
        AppConfig cfg = new ConfigLoader().Load(path);
        var service = new ConfigService(path, cfg);

        string[] keys =
        [
            "enabled",
            "device_mode",
            "device_slot",
            "glyph_style",
            "activation_mode",
            "hold_threshold_ms",
            "voice_trigger_mode",
            "poll_hz",
            "conversation",
            "ptt_vision",
            "ptt_clipboard",
            "ptt_voice_only",
            "stop_speaking",
            "toggle_mute",
            "snap_vision",
        ];

        foreach (string key in keys)
        {
            ConfigPatchResult result = await service.PatchAsync(new ConfigPatch
            {
                ControllerHotkeys = BuildControllerPatch(key),
            });

            Assert.Empty(result.RestartRequired);
        }
    }

    [Fact]
    public void ConfigValidator_normalizes_enums_and_canonicalizes_chords()
    {
        var cfg = new AppConfig();
        cfg.ControllerHotkeys.DeviceMode = " SLOT ";
        cfg.ControllerHotkeys.GlyphStyle = "NINTENDO";
        cfg.ControllerHotkeys.ActivationMode = "LONG_PRESS";
        cfg.ControllerHotkeys.VoiceTriggerMode = "HOLD";
        cfg.ControllerHotkeys.Conversation = " dpad_up + view ";
        cfg.ControllerHotkeys.PttVision = "view+dpad_right";
        cfg.ControllerHotkeys.StopSpeaking = "dpad_left+view";

        ConfigValidator.ValidateConfig(cfg);

        Assert.Equal("slot", cfg.ControllerHotkeys.DeviceMode);
        Assert.Equal("nintendo", cfg.ControllerHotkeys.GlyphStyle);
        Assert.Equal("long_press", cfg.ControllerHotkeys.ActivationMode);
        Assert.Equal("hold", cfg.ControllerHotkeys.VoiceTriggerMode);
        Assert.Equal("VIEW+DPAD_UP", cfg.ControllerHotkeys.Conversation);
        Assert.Equal("VIEW+DPAD_RIGHT", cfg.ControllerHotkeys.PttVision);
        Assert.Equal("VIEW+DPAD_LEFT", cfg.ControllerHotkeys.StopSpeaking);
    }

    [Theory]
    [InlineData("duplicate-within-patch", "duplicates")]
    [InlineData("duplicate-against-existing", "duplicates")]
    [InlineData("invalid-button-name", "controller_hotkeys.ptt_vision")]
    [InlineData("too-many-buttons", "at most 2 buttons")]
    [InlineData("hold-threshold-low", "hold_threshold_ms")]
    [InlineData("hold-threshold-high", "hold_threshold_ms")]
    [InlineData("device-slot-low", "device_slot")]
    [InlineData("device-slot-high", "device_slot")]
    [InlineData("poll-hz-low", "poll_hz")]
    [InlineData("poll-hz-high", "poll_hz")]
    [InlineData("invalid-device-mode", "device_mode")]
    [InlineData("invalid-glyph-style", "glyph_style")]
    [InlineData("invalid-activation-mode", "activation_mode")]
    [InlineData("invalid-voice-trigger-mode", "voice_trigger_mode")]
    public async Task Patch_rejections_throw_and_leave_disk_and_memory_unchanged(
        string caseName,
        string expectedFragment)
    {
        using var temp = new TempDirectory();
        string path = temp.WriteFile("config.toml", BaseConfig);
        AppConfig cfg = new ConfigLoader().Load(path);
        var service = new ConfigService(path, cfg);
        string originalText = File.ReadAllText(path);
        ControllerHotkeysConfig expected = cfg.ControllerHotkeys.Clone();

        ConfigPatch patch = BuildInvalidPatch(caseName);

        ConfigValidationException ex = await Assert.ThrowsAsync<ConfigValidationException>(
            () => service.PatchAsync(patch));

        Assert.Contains(expectedFragment, ex.Message, StringComparison.Ordinal);
        Assert.Equal(originalText, File.ReadAllText(path));
        Assert.Equal(expected.Enabled, cfg.ControllerHotkeys.Enabled);
        Assert.Equal(expected.DeviceMode, cfg.ControllerHotkeys.DeviceMode);
        Assert.Equal(expected.DeviceSlot, cfg.ControllerHotkeys.DeviceSlot);
        Assert.Equal(expected.GlyphStyle, cfg.ControllerHotkeys.GlyphStyle);
        Assert.Equal(expected.ActivationMode, cfg.ControllerHotkeys.ActivationMode);
        Assert.Equal(expected.HoldThresholdMs, cfg.ControllerHotkeys.HoldThresholdMs);
        Assert.Equal(expected.VoiceTriggerMode, cfg.ControllerHotkeys.VoiceTriggerMode);
        Assert.Equal(expected.PollHz, cfg.ControllerHotkeys.PollHz);
        Assert.Equal(expected.Conversation, cfg.ControllerHotkeys.Conversation);
        Assert.Equal(expected.PttVision, cfg.ControllerHotkeys.PttVision);
        Assert.Equal(expected.PttClipboard, cfg.ControllerHotkeys.PttClipboard);
        Assert.Equal(expected.PttVoiceOnly, cfg.ControllerHotkeys.PttVoiceOnly);
        Assert.Equal(expected.StopSpeaking, cfg.ControllerHotkeys.StopSpeaking);
        Assert.Equal(expected.ToggleMute, cfg.ControllerHotkeys.ToggleMute);
        Assert.Equal(expected.SnapVision, cfg.ControllerHotkeys.SnapVision);
    }

    private static void AssertControllerValues(ControllerHotkeysConfig config)
    {
        Assert.True(config.Enabled);
        Assert.Equal("slot", config.DeviceMode);
        Assert.Equal(2, config.DeviceSlot);
        Assert.Equal("playstation", config.GlyphStyle);
        Assert.Equal("long_press", config.ActivationMode);
        Assert.Equal(650, config.HoldThresholdMs);
        Assert.Equal("hold", config.VoiceTriggerMode);
        Assert.Equal(30, config.PollHz);
        Assert.Equal("VIEW+DPAD_UP", config.Conversation);
        Assert.Equal("VIEW+DPAD_RIGHT", config.PttVision);
        Assert.Equal("VIEW+DPAD_DOWN", config.PttClipboard);
        Assert.Equal("LB+RB", config.PttVoiceOnly);
        Assert.Equal("VIEW+DPAD_LEFT", config.StopSpeaking);
        Assert.Equal("VIEW+TOUCHPAD", config.ToggleMute);
        Assert.Equal("L3+R3", config.SnapVision);
    }

    private static void AssertControllerValues(ControllerHotkeysConfigView config)
    {
        Assert.True(config.Enabled);
        Assert.Equal("slot", config.DeviceMode);
        Assert.Equal(2, config.DeviceSlot);
        Assert.Equal("playstation", config.GlyphStyle);
        Assert.Equal("long_press", config.ActivationMode);
        Assert.Equal(650, config.HoldThresholdMs);
        Assert.Equal("hold", config.VoiceTriggerMode);
        Assert.Equal(30, config.PollHz);
        Assert.Equal("VIEW+DPAD_UP", config.Conversation);
        Assert.Equal("VIEW+DPAD_RIGHT", config.PttVision);
        Assert.Equal("VIEW+DPAD_DOWN", config.PttClipboard);
        Assert.Equal("LB+RB", config.PttVoiceOnly);
        Assert.Equal("VIEW+DPAD_LEFT", config.StopSpeaking);
        Assert.Equal("VIEW+TOUCHPAD", config.ToggleMute);
        Assert.Equal("L3+R3", config.SnapVision);
    }

    private static ControllerHotkeysConfigPatch BuildControllerPatch(string key)
    {
        return key switch
        {
            "enabled" => new ControllerHotkeysConfigPatch { Enabled = true },
            "device_mode" => new ControllerHotkeysConfigPatch { DeviceMode = "slot" },
            "device_slot" => new ControllerHotkeysConfigPatch { DeviceSlot = 1 },
            "glyph_style" => new ControllerHotkeysConfigPatch { GlyphStyle = "xbox" },
            "activation_mode" => new ControllerHotkeysConfigPatch { ActivationMode = "long_press" },
            "hold_threshold_ms" => new ControllerHotkeysConfigPatch { HoldThresholdMs = 500 },
            "voice_trigger_mode" => new ControllerHotkeysConfigPatch { VoiceTriggerMode = "hold" },
            "poll_hz" => new ControllerHotkeysConfigPatch { PollHz = 45 },
            "conversation" => new ControllerHotkeysConfigPatch { Conversation = "VIEW+TOUCHPAD" },
            "ptt_vision" => new ControllerHotkeysConfigPatch { PttVision = "VIEW+DPAD_RIGHT" },
            "ptt_clipboard" => new ControllerHotkeysConfigPatch { PttClipboard = "VIEW+DPAD_DOWN" },
            "ptt_voice_only" => new ControllerHotkeysConfigPatch { PttVoiceOnly = "VIEW+DPAD_LEFT" },
            "stop_speaking" => new ControllerHotkeysConfigPatch { StopSpeaking = "LB+RB" },
            "toggle_mute" => new ControllerHotkeysConfigPatch { ToggleMute = "L3+R3" },
            "snap_vision" => new ControllerHotkeysConfigPatch { SnapVision = "VIEW+LB" },
            _ => throw new ArgumentOutOfRangeException(nameof(key), key, "Unknown controller config key."),
        };
    }

    private static ConfigPatch BuildInvalidPatch(string caseName)
    {
        return caseName switch
        {
            "duplicate-within-patch" => new ConfigPatch
            {
                ControllerHotkeys = new ControllerHotkeysConfigPatch
                {
                    Conversation = "VIEW+DPAD_UP",
                    PttVision = "dpad_up + view",
                },
            },
            "duplicate-against-existing" => new ConfigPatch
            {
                ControllerHotkeys = new ControllerHotkeysConfigPatch
                {
                    Conversation = "dpad_up + view",
                },
            },
            "invalid-button-name" => new ConfigPatch
            {
                ControllerHotkeys = new ControllerHotkeysConfigPatch
                {
                    PttVision = "VIEW+NOT_A_BUTTON",
                },
            },
            "too-many-buttons" => new ConfigPatch
            {
                ControllerHotkeys = new ControllerHotkeysConfigPatch
                {
                    SnapVision = "VIEW+DPAD_UP+A",
                },
            },
            "hold-threshold-low" => new ConfigPatch
            {
                ControllerHotkeys = new ControllerHotkeysConfigPatch
                {
                    HoldThresholdMs = 249,
                },
            },
            "hold-threshold-high" => new ConfigPatch
            {
                ControllerHotkeys = new ControllerHotkeysConfigPatch
                {
                    HoldThresholdMs = 801,
                },
            },
            "device-slot-low" => new ConfigPatch
            {
                ControllerHotkeys = new ControllerHotkeysConfigPatch
                {
                    DeviceSlot = -1,
                },
            },
            "device-slot-high" => new ConfigPatch
            {
                ControllerHotkeys = new ControllerHotkeysConfigPatch
                {
                    DeviceSlot = 4,
                },
            },
            "poll-hz-low" => new ConfigPatch
            {
                ControllerHotkeys = new ControllerHotkeysConfigPatch
                {
                    PollHz = 29,
                },
            },
            "poll-hz-high" => new ConfigPatch
            {
                ControllerHotkeys = new ControllerHotkeysConfigPatch
                {
                    PollHz = 61,
                },
            },
            "invalid-device-mode" => new ConfigPatch
            {
                ControllerHotkeys = new ControllerHotkeysConfigPatch
                {
                    DeviceMode = "bogus",
                },
            },
            "invalid-glyph-style" => new ConfigPatch
            {
                ControllerHotkeys = new ControllerHotkeysConfigPatch
                {
                    GlyphStyle = "bogus",
                },
            },
            "invalid-activation-mode" => new ConfigPatch
            {
                ControllerHotkeys = new ControllerHotkeysConfigPatch
                {
                    ActivationMode = "double_tap",
                },
            },
            "invalid-voice-trigger-mode" => new ConfigPatch
            {
                ControllerHotkeys = new ControllerHotkeysConfigPatch
                {
                    VoiceTriggerMode = "bogus",
                },
            },
            _ => throw new ArgumentOutOfRangeException(nameof(caseName), caseName, "Unknown invalid patch case."),
        };
    }
}
