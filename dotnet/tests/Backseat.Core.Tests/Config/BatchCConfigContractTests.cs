using Backseat.Core.Config;
using Backseat.Core.Contracts;
using Backseat.Core.Tests.Infrastructure;
using Xunit;

namespace Backseat.Core.Tests.Config;

public sealed class BatchCConfigContractTests
{
    [Fact]
    public void New_config_defaults_preserve_existing_runtime_behavior()
    {
        var cfg = new AppConfig();

        Assert.Equal("hold", cfg.Audio.RecordingMode);
        Assert.Equal(900, cfg.Audio.SilenceStopMs);
        Assert.Equal(0.015, cfg.Audio.SilenceThresholdRms);
        Assert.Equal(250, cfg.Audio.MinSpeechMs);
        Assert.Equal(4000, cfg.Audio.NoSpeechTimeoutMs);
        Assert.NotNull(cfg.Ui);
        Assert.False(cfg.Ui.SpeakTypedReplies);
        Assert.False(cfg.Ui.MinimizeToTray);
        Assert.False(cfg.Ui.CloseToTray);

        ConfigValidator.ValidateConfig(cfg);

        Assert.Equal("hold", cfg.Audio.RecordingMode);
        Assert.Equal(900, cfg.Audio.SilenceStopMs);
        Assert.Equal(0.015, cfg.Audio.SilenceThresholdRms);
        Assert.Equal(250, cfg.Audio.MinSpeechMs);
        Assert.Equal(4000, cfg.Audio.NoSpeechTimeoutMs);
    }

    [Fact]
    public void Dto_and_patch_defaults_match_batch_c_contract()
    {
        var audioView = new AudioConfigView();
        Assert.Equal("hold", audioView.RecordingMode);
        Assert.Equal(900, audioView.SilenceStopMs);
        Assert.Equal(0.015, audioView.SilenceThresholdRms);
        Assert.Equal(250, audioView.MinSpeechMs);
        Assert.Equal(4000, audioView.NoSpeechTimeoutMs);

        var uiView = new UiConfigView();
        Assert.False(uiView.SpeakTypedReplies);
        Assert.False(uiView.MinimizeToTray);
        Assert.False(uiView.CloseToTray);

        var configView = new ConfigView();
        Assert.NotNull(configView.Ui);
        Assert.False(configView.Ui.SpeakTypedReplies);
        Assert.False(configView.Ui.MinimizeToTray);
        Assert.False(configView.Ui.CloseToTray);

        var audioPatch = new AudioConfigPatch();
        Assert.Null(audioPatch.RecordingMode);
        Assert.Null(audioPatch.SilenceStopMs);
        Assert.Null(audioPatch.SilenceThresholdRms);
        Assert.Null(audioPatch.MinSpeechMs);
        Assert.Null(audioPatch.NoSpeechTimeoutMs);

        var uiPatch = new UiConfigPatch();
        Assert.Null(uiPatch.SpeakTypedReplies);
        Assert.Null(uiPatch.MinimizeToTray);
        Assert.Null(uiPatch.CloseToTray);

        var patch = new ConfigPatch();
        Assert.Null(patch.Ui);
    }

    [Fact]
    public void Example_config_parses_and_reflects_all_new_defaults()
    {
        string text = File.ReadAllText(ConfigTestSupport.ExampleConfigPath);
        TomlConfigDocument doc = TomlConfigCodec.Parse(text);

        Assert.True(doc.HasTable("ui"));
        Assert.Contains("recording_mode", doc.Keys("audio"));
        Assert.Contains("silence_stop_ms", doc.Keys("audio"));
        Assert.Contains("silence_threshold_rms", doc.Keys("audio"));
        Assert.Contains("min_speech_ms", doc.Keys("audio"));
        Assert.Contains("no_speech_timeout_ms", doc.Keys("audio"));
        Assert.Contains("speak_typed_replies", doc.Keys("ui"));
        Assert.Contains("minimize_to_tray", doc.Keys("ui"));
        Assert.Contains("close_to_tray", doc.Keys("ui"));

        AppConfig cfg = new ConfigLoader().Load(ConfigTestSupport.ExampleConfigPath);

        Assert.Equal("hold", cfg.Audio.RecordingMode);
        Assert.Equal(900, cfg.Audio.SilenceStopMs);
        Assert.Equal(0.015, cfg.Audio.SilenceThresholdRms);
        Assert.Equal(250, cfg.Audio.MinSpeechMs);
        Assert.Equal(4000, cfg.Audio.NoSpeechTimeoutMs);
        Assert.False(cfg.Ui.SpeakTypedReplies);
        Assert.False(cfg.Ui.MinimizeToTray);
        Assert.False(cfg.Ui.CloseToTray);
    }

    [Fact]
    public void Toml_without_new_keys_loads_same_behavior_as_before()
    {
        using var temp = new TempDirectory();
        string path = temp.WriteFile(
            "config.toml",
            "[audio]\ninput_device = \"\"\nmin_hold_ms = 250\nchimes_enabled = true\n\n[poe2]\nenabled = true\n");

        AppConfig cfg = new ConfigLoader().Load(path);

        Assert.Equal("hold", cfg.Audio.RecordingMode);
        Assert.Equal(900, cfg.Audio.SilenceStopMs);
        Assert.Equal(0.015, cfg.Audio.SilenceThresholdRms);
        Assert.Equal(250, cfg.Audio.MinSpeechMs);
        Assert.Equal(4000, cfg.Audio.NoSpeechTimeoutMs);
        Assert.NotNull(cfg.Ui);
        Assert.False(cfg.Ui.SpeakTypedReplies);
        Assert.False(cfg.Ui.MinimizeToTray);
        Assert.False(cfg.Ui.CloseToTray);
    }

    [Fact]
    public void All_eight_new_keys_parse_with_coercions_and_normalization()
    {
        using var temp = new TempDirectory();
        string path = temp.WriteFile(
            "config.toml",
            "[audio]\n"
            + "recording_mode = \"  TAP_SILENCE  \"\n"
            + "silence_stop_ms = 1400\n"
            + "silence_threshold_rms = 0.04\n"
            + "min_speech_ms = 320\n"
            + "no_speech_timeout_ms = 6500\n"
            + "\n"
            + "[ui]\n"
            + "speak_typed_replies = true\n"
            + "minimize_to_tray = true\n"
            + "close_to_tray = false\n");

        AppConfig cfg = new ConfigLoader().Load(path);

        Assert.Equal("tap_silence", cfg.Audio.RecordingMode);
        Assert.Equal(1400, cfg.Audio.SilenceStopMs);
        Assert.Equal(0.04, cfg.Audio.SilenceThresholdRms);
        Assert.Equal(320, cfg.Audio.MinSpeechMs);
        Assert.Equal(6500, cfg.Audio.NoSpeechTimeoutMs);
        Assert.True(cfg.Ui.SpeakTypedReplies);
        Assert.True(cfg.Ui.MinimizeToTray);
        Assert.False(cfg.Ui.CloseToTray);
    }

    [Fact]
    public void Audio_and_ui_keys_reject_wrong_types()
    {
        using var temp = new TempDirectory();
        string path;

        (string Toml, string Expected)[] cases =
        [
            ("[audio]\nrecording_mode = 1\n", "[audio].recording_mode must be str, got int 1"),
            ("[audio]\nsilence_stop_ms = true\n", "[audio].silence_stop_ms must be int, got bool True"),
            ("[audio]\nsilence_threshold_rms = true\n", "[audio].silence_threshold_rms must be float, got bool True"),
            ("[audio]\nmin_speech_ms = \"250\"\n", "[audio].min_speech_ms must be int, got str '250'"),
            ("[audio]\nno_speech_timeout_ms = 4.5\n", "[audio].no_speech_timeout_ms must be int, got float 4.5"),
            ("[ui]\nspeak_typed_replies = \"true\"\n", "[ui].speak_typed_replies must be bool, got str 'true'"),
            ("[ui]\nminimize_to_tray = 1\n", "[ui].minimize_to_tray must be bool, got int 1"),
            ("[ui]\nclose_to_tray = \"false\"\n", "[ui].close_to_tray must be bool, got str 'false'"),
        ];

        foreach ((string toml, string expected) in cases)
        {
            path = temp.WriteFile("config.toml", toml);
            ConfigValidationException ex = Assert.Throws<ConfigValidationException>(
                () => new ConfigLoader().Load(path));
            Assert.Equal(expected, ex.Message);
        }
    }

    [Fact]
    public void Loader_rejects_non_table_ui_with_exact_message()
    {
        using var temp = new TempDirectory();
        string path = temp.WriteFile("config.toml", "ui = 5\n");

        ConfigValidationException ex = Assert.Throws<ConfigValidationException>(
            () => new ConfigLoader().Load(path));

        Assert.Equal("[ui] must be a table", ex.Message);
    }

    [Fact]
    public void Loader_logs_unknown_audio_and_ui_keys_and_ignores_them()
    {
        using var temp = new TempDirectory();
        string path = temp.WriteFile(
            "config.toml",
            "[audio]\nunknown_audio = 1\n\n[ui]\nunknown_ui = true\n");
        var logger = new RecordingLogger();

        AppConfig cfg = new ConfigLoader(logger).Load(path);

        Assert.Equal("hold", cfg.Audio.RecordingMode);
        Assert.False(cfg.Ui.SpeakTypedReplies);
        Assert.Contains(
            logger.Messages,
            static message => message.Contains("Ignoring unknown config key [audio].unknown_audio", StringComparison.Ordinal));
        Assert.Contains(
            logger.Messages,
            static message => message.Contains("Ignoring unknown config key [ui].unknown_ui", StringComparison.Ordinal));
    }

    [Theory]
    [InlineData("push", "audio.recording_mode must be 'hold' or 'tap_silence', got 'push'")]
    [InlineData("  ", "audio.recording_mode must be 'hold' or 'tap_silence', got '  '")]
    public void Loader_rejects_invalid_recording_mode_with_exact_message(string mode, string expected)
    {
        using var temp = new TempDirectory();
        string path = temp.WriteFile("config.toml", $"[audio]\nrecording_mode = \"{mode}\"\n");

        ConfigValidationException ex = Assert.Throws<ConfigValidationException>(
            () => new ConfigLoader().Load(path));

        Assert.Equal(expected, ex.Message);
    }

    [Theory]
    [InlineData("silence_stop_ms = 299", "audio.silence_stop_ms must be between 300 and 5000, got 299")]
    [InlineData("silence_stop_ms = 5001", "audio.silence_stop_ms must be between 300 and 5000, got 5001")]
    [InlineData("silence_threshold_rms = 0.0009", "audio.silence_threshold_rms must be between 0.001 and 0.2, got 0.0009")]
    [InlineData("silence_threshold_rms = 0.2001", "audio.silence_threshold_rms must be between 0.001 and 0.2, got 0.2001")]
    [InlineData("silence_threshold_rms = nan", "audio.silence_threshold_rms must be between 0.001 and 0.2, got nan")]
    [InlineData("silence_threshold_rms = inf", "audio.silence_threshold_rms must be between 0.001 and 0.2, got inf")]
    [InlineData("silence_threshold_rms = -inf", "audio.silence_threshold_rms must be between 0.001 and 0.2, got -inf")]
    [InlineData("min_speech_ms = 49", "audio.min_speech_ms must be between 50 and 3000, got 49")]
    [InlineData("min_speech_ms = 3001", "audio.min_speech_ms must be between 50 and 3000, got 3001")]
    [InlineData("no_speech_timeout_ms = 999", "audio.no_speech_timeout_ms must be between 1000 and 30000, got 999")]
    [InlineData("no_speech_timeout_ms = 30001", "audio.no_speech_timeout_ms must be between 1000 and 30000, got 30001")]
    public void Loader_rejects_out_of_range_audio_bounds_with_exact_messages(string line, string expected)
    {
        using var temp = new TempDirectory();
        string path = temp.WriteFile("config.toml", $"[audio]\n{line}\n");

        ConfigValidationException ex = Assert.Throws<ConfigValidationException>(
            () => new ConfigLoader().Load(path));

        Assert.Equal(expected, ex.Message);
    }

    [Fact]
    public void Audio_bounds_are_inclusive_and_always_validated_regardless_of_recording_mode()
    {
        using var temp = new TempDirectory();
        string path = temp.WriteFile(
            "config.toml",
            "[audio]\n"
            + "recording_mode = \"HOLD\"\n"
            + "silence_stop_ms = 300\n"
            + "silence_threshold_rms = 0.001\n"
            + "min_speech_ms = 50\n"
            + "no_speech_timeout_ms = 1000\n");

        AppConfig cfg = new ConfigLoader().Load(path);
        Assert.Equal("hold", cfg.Audio.RecordingMode);
        Assert.Equal(300, cfg.Audio.SilenceStopMs);
        Assert.Equal(0.001, cfg.Audio.SilenceThresholdRms);
        Assert.Equal(50, cfg.Audio.MinSpeechMs);
        Assert.Equal(1000, cfg.Audio.NoSpeechTimeoutMs);

        path = temp.WriteFile(
            "config.toml",
            "[audio]\n"
            + "recording_mode = \"Tap_Silence\"\n"
            + "silence_stop_ms = 5000\n"
            + "silence_threshold_rms = 0.2\n"
            + "min_speech_ms = 3000\n"
            + "no_speech_timeout_ms = 30000\n");

        cfg = new ConfigLoader().Load(path);
        Assert.Equal("tap_silence", cfg.Audio.RecordingMode);
        Assert.Equal(5000, cfg.Audio.SilenceStopMs);
        Assert.Equal(0.2, cfg.Audio.SilenceThresholdRms);
        Assert.Equal(3000, cfg.Audio.MinSpeechMs);
        Assert.Equal(30000, cfg.Audio.NoSpeechTimeoutMs);

        var holdWithBadTapBounds = new AppConfig();
        holdWithBadTapBounds.Audio.RecordingMode = "hold";
        holdWithBadTapBounds.Audio.NoSpeechTimeoutMs = 999;
        ConfigValidationException ex = Assert.Throws<ConfigValidationException>(
            () => ConfigValidator.ValidateConfig(holdWithBadTapBounds));
        Assert.Equal("audio.no_speech_timeout_ms must be between 1000 and 30000, got 999", ex.Message);
    }

    [Fact]
    public void ConfigValidator_normalizes_recording_mode_and_rejects_non_finite_threshold()
    {
        var cfg = new AppConfig();
        cfg.Audio.RecordingMode = "  TAP_SILENCE  ";
        ConfigValidator.ValidateConfig(cfg);
        Assert.Equal("tap_silence", cfg.Audio.RecordingMode);

        cfg = new AppConfig();
        cfg.Audio.RecordingMode = "invalid";
        ConfigValidationException modeEx = Assert.Throws<ConfigValidationException>(
            () => ConfigValidator.ValidateConfig(cfg));
        Assert.Equal("audio.recording_mode must be 'hold' or 'tap_silence', got 'invalid'", modeEx.Message);

        cfg = new AppConfig();
        cfg.Audio.SilenceThresholdRms = double.NaN;
        ConfigValidationException nanEx = Assert.Throws<ConfigValidationException>(
            () => ConfigValidator.ValidateConfig(cfg));
        Assert.Equal(
            "audio.silence_threshold_rms must be between 0.001 and 0.2, got nan",
            nanEx.Message);

        cfg = new AppConfig();
        cfg.Audio.SilenceThresholdRms = double.PositiveInfinity;
        ConfigValidationException infEx = Assert.Throws<ConfigValidationException>(
            () => ConfigValidator.ValidateConfig(cfg));
        Assert.Equal(
            "audio.silence_threshold_rms must be between 0.001 and 0.2, got inf",
            infEx.Message);
    }

    [Fact]
    public async Task Patch_accepts_persists_and_hot_reloads_all_eight_keys_with_comments_intact()
    {
        using var temp = new TempDirectory();
        const string original =
            "[audio]\n"
            + "recording_mode = \"hold\"  # mode\n"
            + "silence_stop_ms = 900  # pause\n"
            + "silence_threshold_rms = 0.015  # rms\n"
            + "min_speech_ms = 250  # min\n"
            + "no_speech_timeout_ms = 4000  # timeout\n"
            + "\n"
            + "[ui]\n"
            + "speak_typed_replies = false  # speak\n"
            + "minimize_to_tray = false  # minimize\n"
            + "close_to_tray = false  # close\n";
        string path = temp.WriteFile("config.toml", original);
        AppConfig cfg = new ConfigLoader().Load(path);
        var service = new ConfigService(path, cfg);

        ConfigPatchResult result = await service.PatchAsync(new ConfigPatch
        {
            Audio = new AudioConfigPatch
            {
                RecordingMode = "  TAP_SILENCE  ",
                SilenceStopMs = 1100,
                SilenceThresholdRms = 0.02,
                MinSpeechMs = 300,
                NoSpeechTimeoutMs = 5000,
            },
            Ui = new UiConfigPatch
            {
                SpeakTypedReplies = true,
                MinimizeToTray = true,
                CloseToTray = true,
            },
        });

        Assert.Empty(result.RestartRequired);
        Assert.Equal("tap_silence", cfg.Audio.RecordingMode);
        Assert.Equal(1100, cfg.Audio.SilenceStopMs);
        Assert.Equal(0.02, cfg.Audio.SilenceThresholdRms);
        Assert.Equal(300, cfg.Audio.MinSpeechMs);
        Assert.Equal(5000, cfg.Audio.NoSpeechTimeoutMs);
        Assert.True(cfg.Ui.SpeakTypedReplies);
        Assert.True(cfg.Ui.MinimizeToTray);
        Assert.True(cfg.Ui.CloseToTray);

        Assert.Equal("tap_silence", result.Config.Audio.RecordingMode);
        Assert.Equal(1100, result.Config.Audio.SilenceStopMs);
        Assert.Equal(0.02, result.Config.Audio.SilenceThresholdRms);
        Assert.Equal(300, result.Config.Audio.MinSpeechMs);
        Assert.Equal(5000, result.Config.Audio.NoSpeechTimeoutMs);
        Assert.True(result.Config.Ui.SpeakTypedReplies);
        Assert.True(result.Config.Ui.MinimizeToTray);
        Assert.True(result.Config.Ui.CloseToTray);

        string updated = File.ReadAllText(path);
        Assert.Equal(8, updated.Count(static c => c == '#'));
        Assert.Contains("recording_mode = \"tap_silence\"  # mode", updated, StringComparison.Ordinal);
        Assert.Contains("silence_stop_ms = 1100  # pause", updated, StringComparison.Ordinal);
        Assert.Contains("silence_threshold_rms = 0.02  # rms", updated, StringComparison.Ordinal);
        Assert.Contains("min_speech_ms = 300  # min", updated, StringComparison.Ordinal);
        Assert.Contains("no_speech_timeout_ms = 5000  # timeout", updated, StringComparison.Ordinal);
        Assert.Contains("speak_typed_replies = true  # speak", updated, StringComparison.Ordinal);
        Assert.Contains("minimize_to_tray = true  # minimize", updated, StringComparison.Ordinal);
        Assert.Contains("close_to_tray = true  # close", updated, StringComparison.Ordinal);

        AppConfig reloaded = new ConfigLoader().Load(path);
        Assert.Equal("tap_silence", reloaded.Audio.RecordingMode);
        Assert.Equal(1100, reloaded.Audio.SilenceStopMs);
        Assert.Equal(0.02, reloaded.Audio.SilenceThresholdRms);
        Assert.Equal(300, reloaded.Audio.MinSpeechMs);
        Assert.Equal(5000, reloaded.Audio.NoSpeechTimeoutMs);
        Assert.True(reloaded.Ui.SpeakTypedReplies);
        Assert.True(reloaded.Ui.MinimizeToTray);
        Assert.True(reloaded.Ui.CloseToTray);
    }

    [Fact]
    public async Task Patch_appends_missing_ui_table_and_audio_keys_without_losing_comments()
    {
        using var temp = new TempDirectory();
        string path = temp.WriteFile("config.toml", "[audio]\nmin_hold_ms = 250   # keep spacing\n");
        AppConfig cfg = new ConfigLoader().Load(path);
        var service = new ConfigService(path, cfg);

        ConfigPatchResult result = await service.PatchAsync(new ConfigPatch
        {
            Audio = new AudioConfigPatch { RecordingMode = "tap_silence", SilenceStopMs = 700 },
            Ui = new UiConfigPatch { SpeakTypedReplies = true, CloseToTray = true },
        });

        Assert.Empty(result.RestartRequired);
        string updated = File.ReadAllText(path);
        Assert.Contains("min_hold_ms = 250   # keep spacing", updated, StringComparison.Ordinal);
        Assert.Contains("[ui]", updated, StringComparison.Ordinal);
        Assert.Equal(1, updated.Count(static c => c == '#'));

        AppConfig reloaded = new ConfigLoader().Load(path);
        Assert.Equal("tap_silence", reloaded.Audio.RecordingMode);
        Assert.Equal(700, reloaded.Audio.SilenceStopMs);
        Assert.Equal(4000, reloaded.Audio.NoSpeechTimeoutMs);
        Assert.True(reloaded.Ui.SpeakTypedReplies);
        Assert.False(reloaded.Ui.MinimizeToTray);
        Assert.True(reloaded.Ui.CloseToTray);
    }

    [Fact]
    public async Task Patch_accepts_inclusive_boundary_values_for_audio_keys()
    {
        using var temp = new TempDirectory();
        string path = temp.WriteFile("config.toml", "");
        AppConfig cfg = new ConfigLoader().Load(path);
        var service = new ConfigService(path, cfg);

        ConfigPatchResult low = await service.PatchAsync(new ConfigPatch
        {
            Audio = new AudioConfigPatch
            {
                RecordingMode = "hold",
                SilenceStopMs = 300,
                SilenceThresholdRms = 0.001,
                MinSpeechMs = 50,
                NoSpeechTimeoutMs = 1000,
            },
        });
        Assert.Empty(low.RestartRequired);
        Assert.Equal(300, cfg.Audio.SilenceStopMs);
        Assert.Equal(0.001, cfg.Audio.SilenceThresholdRms);
        Assert.Equal(50, cfg.Audio.MinSpeechMs);
        Assert.Equal(1000, cfg.Audio.NoSpeechTimeoutMs);

        ConfigPatchResult high = await service.PatchAsync(new ConfigPatch
        {
            Audio = new AudioConfigPatch
            {
                RecordingMode = "TAP_SILENCE",
                SilenceStopMs = 5000,
                SilenceThresholdRms = 0.2,
                MinSpeechMs = 3000,
                NoSpeechTimeoutMs = 30000,
            },
        });
        Assert.Empty(high.RestartRequired);
        Assert.Equal("tap_silence", cfg.Audio.RecordingMode);
        Assert.Equal(5000, cfg.Audio.SilenceStopMs);
        Assert.Equal(0.2, cfg.Audio.SilenceThresholdRms);
        Assert.Equal(3000, cfg.Audio.MinSpeechMs);
        Assert.Equal(30000, cfg.Audio.NoSpeechTimeoutMs);
    }

    [Theory]
    [InlineData("recording_mode_bad")]
    [InlineData("silence_stop_low")]
    [InlineData("silence_stop_high")]
    [InlineData("threshold_low")]
    [InlineData("threshold_high")]
    [InlineData("threshold_nan")]
    [InlineData("threshold_inf")]
    [InlineData("min_speech_low")]
    [InlineData("min_speech_high")]
    [InlineData("no_speech_low")]
    [InlineData("no_speech_high")]
    public async Task Patch_rejects_invalid_audio_values_with_exact_messages_and_leaves_state_unchanged(
        string caseName)
    {
        using var temp = new TempDirectory();
        const string original = "[audio]\nmin_hold_ms = 250\n";
        string path = temp.WriteFile("config.toml", original);
        AppConfig cfg = new ConfigLoader().Load(path);
        var service = new ConfigService(path, cfg);

        (ConfigPatch Patch, string Expected) = caseName switch
        {
            "recording_mode_bad" => (
                new ConfigPatch { Audio = new AudioConfigPatch { RecordingMode = "push" } },
                "audio.recording_mode must be 'hold' or 'tap_silence', got 'push'"),
            "silence_stop_low" => (
                new ConfigPatch { Audio = new AudioConfigPatch { SilenceStopMs = 299 } },
                "audio.silence_stop_ms must be between 300 and 5000, got 299"),
            "silence_stop_high" => (
                new ConfigPatch { Audio = new AudioConfigPatch { SilenceStopMs = 5001 } },
                "audio.silence_stop_ms must be between 300 and 5000, got 5001"),
            "threshold_low" => (
                new ConfigPatch { Audio = new AudioConfigPatch { SilenceThresholdRms = 0.0009 } },
                "audio.silence_threshold_rms must be between 0.001 and 0.2, got 0.0009"),
            "threshold_high" => (
                new ConfigPatch { Audio = new AudioConfigPatch { SilenceThresholdRms = 0.2001 } },
                "audio.silence_threshold_rms must be between 0.001 and 0.2, got 0.2001"),
            "threshold_nan" => (
                new ConfigPatch { Audio = new AudioConfigPatch { SilenceThresholdRms = double.NaN } },
                "audio.silence_threshold_rms must be a finite number"),
            "threshold_inf" => (
                new ConfigPatch { Audio = new AudioConfigPatch { SilenceThresholdRms = double.PositiveInfinity } },
                "audio.silence_threshold_rms must be a finite number"),
            "min_speech_low" => (
                new ConfigPatch { Audio = new AudioConfigPatch { MinSpeechMs = 49 } },
                "audio.min_speech_ms must be between 50 and 3000, got 49"),
            "min_speech_high" => (
                new ConfigPatch { Audio = new AudioConfigPatch { MinSpeechMs = 3001 } },
                "audio.min_speech_ms must be between 50 and 3000, got 3001"),
            "no_speech_low" => (
                new ConfigPatch { Audio = new AudioConfigPatch { NoSpeechTimeoutMs = 999 } },
                "audio.no_speech_timeout_ms must be between 1000 and 30000, got 999"),
            "no_speech_high" => (
                new ConfigPatch { Audio = new AudioConfigPatch { NoSpeechTimeoutMs = 30001 } },
                "audio.no_speech_timeout_ms must be between 1000 and 30000, got 30001"),
            _ => throw new ArgumentOutOfRangeException(nameof(caseName), caseName, "Unknown test case"),
        };

        ConfigValidationException ex = await Assert.ThrowsAsync<ConfigValidationException>(
            () => service.PatchAsync(Patch));

        Assert.Equal(Expected, ex.Message);
        Assert.Equal("hold", cfg.Audio.RecordingMode);
        Assert.Equal(900, cfg.Audio.SilenceStopMs);
        Assert.Equal(0.015, cfg.Audio.SilenceThresholdRms);
        Assert.Equal(250, cfg.Audio.MinSpeechMs);
        Assert.Equal(4000, cfg.Audio.NoSpeechTimeoutMs);
        Assert.Equal(original, File.ReadAllText(path));
    }

    [Fact]
    public async Task Patch_rejects_invalid_value_alongside_valid_keys_without_partial_apply()
    {
        using var temp = new TempDirectory();
        const string original = "[ui]\nspeak_typed_replies = false\n";
        string path = temp.WriteFile("config.toml", original);
        AppConfig cfg = new ConfigLoader().Load(path);
        var service = new ConfigService(path, cfg);

        ConfigValidationException ex = await Assert.ThrowsAsync<ConfigValidationException>(
            () => service.PatchAsync(new ConfigPatch
            {
                Audio = new AudioConfigPatch { RecordingMode = "tap_silence", SilenceStopMs = 5001 },
                Ui = new UiConfigPatch { SpeakTypedReplies = true, MinimizeToTray = true },
            }));

        Assert.Equal("audio.silence_stop_ms must be between 300 and 5000, got 5001", ex.Message);
        Assert.Equal("hold", cfg.Audio.RecordingMode);
        Assert.False(cfg.Ui.SpeakTypedReplies);
        Assert.False(cfg.Ui.MinimizeToTray);
        Assert.Equal(original, File.ReadAllText(path));
    }

    [Fact]
    public void ToView_round_trips_all_new_audio_and_ui_fields()
    {
        var cfg = new AppConfig();
        cfg.Audio.RecordingMode = "tap_silence";
        cfg.Audio.SilenceStopMs = 1200;
        cfg.Audio.SilenceThresholdRms = 0.03;
        cfg.Audio.MinSpeechMs = 400;
        cfg.Audio.NoSpeechTimeoutMs = 9000;
        cfg.Ui.SpeakTypedReplies = true;
        cfg.Ui.MinimizeToTray = true;
        cfg.Ui.CloseToTray = true;

        ConfigView view = ConfigService.ToView(cfg);

        Assert.Equal("tap_silence", view.Audio.RecordingMode);
        Assert.Equal(1200, view.Audio.SilenceStopMs);
        Assert.Equal(0.03, view.Audio.SilenceThresholdRms);
        Assert.Equal(400, view.Audio.MinSpeechMs);
        Assert.Equal(9000, view.Audio.NoSpeechTimeoutMs);
        Assert.True(view.Ui.SpeakTypedReplies);
        Assert.True(view.Ui.MinimizeToTray);
        Assert.True(view.Ui.CloseToTray);
    }

    [Fact]
    public void Codec_round_trips_all_eight_keys_and_preserves_inline_comments()
    {
        const string original =
            "# lead\n"
            + "[audio]\n"
            + "silence_stop_ms = 900  # pause\n"
            + "silence_threshold_rms = 0.015  # rms\n"
            + "min_speech_ms = 250  # min\n"
            + "no_speech_timeout_ms = 4000  # timeout\n";
        TomlConfigDocument doc = TomlConfigCodec.Parse(original);

        doc.SetValue("audio", "recording_mode", "tap_silence");
        doc.SetValue("audio", "silence_stop_ms", 1100);
        doc.SetValue("audio", "silence_threshold_rms", 0.02);
        doc.SetValue("audio", "min_speech_ms", 300);
        doc.SetValue("audio", "no_speech_timeout_ms", 5000);
        doc.SetValue("ui", "speak_typed_replies", true);
        doc.SetValue("ui", "minimize_to_tray", false);
        doc.SetValue("ui", "close_to_tray", true);

        string updated = doc.ToToml();

        Assert.Contains("recording_mode = \"tap_silence\"", updated, StringComparison.Ordinal);
        Assert.Contains("silence_stop_ms = 1100  # pause", updated, StringComparison.Ordinal);
        Assert.Contains("silence_threshold_rms = 0.02  # rms", updated, StringComparison.Ordinal);
        Assert.Contains("min_speech_ms = 300  # min", updated, StringComparison.Ordinal);
        Assert.Contains("no_speech_timeout_ms = 5000  # timeout", updated, StringComparison.Ordinal);
        Assert.Contains("[ui]\nspeak_typed_replies = true\nminimize_to_tray = false\nclose_to_tray = true", updated, StringComparison.Ordinal);
        Assert.Equal(5, updated.Count(static c => c == '#'));

        (string Section, string Key, object Expected)[] expectedValues =
        [
            ("audio", "recording_mode", "tap_silence"),
            ("audio", "silence_stop_ms", 1100L),
            ("audio", "silence_threshold_rms", 0.02),
            ("audio", "min_speech_ms", 300L),
            ("audio", "no_speech_timeout_ms", 5000L),
            ("ui", "speak_typed_replies", true),
            ("ui", "minimize_to_tray", false),
            ("ui", "close_to_tray", true),
        ];

        TomlConfigDocument reparsed = TomlConfigCodec.Parse(updated);
        foreach ((string section, string key, object expected) in expectedValues)
        {
            Assert.True(reparsed.Root.TryGetValue(section, out object? sectionValue), $"Missing [{section}]");
            var table = Assert.IsType<TomlTableData>(sectionValue);
            Assert.True(table.TryGetValue(key, out object? actual), $"Missing {section}.{key}");
            Assert.Equal(expected, actual);
        }

        Assert.Equal("\"tap_silence\"", TomlConfigCodec.FormatValue("tap_silence"));
        Assert.Equal("0.015", TomlConfigCodec.FormatValue(0.015));
        Assert.Equal("900", TomlConfigCodec.FormatValue(900));
        Assert.Equal("true", TomlConfigCodec.FormatValue(true));
        Assert.Equal("false", TomlConfigCodec.FormatValue(false));
    }

    [Fact]
    public void PttMode_typed_round_trips_through_wire_strings()
    {
        Assert.Equal("typed", PttMode.Typed.ToWire());
        Assert.True(ContractEnumMaps.TryParsePttMode("typed", out PttMode parsed));
        Assert.Equal(PttMode.Typed, parsed);
        Assert.Equal(PttMode.Typed, ContractEnumMaps.ParsePttMode("typed"));
        Assert.False(ContractEnumMaps.TryParsePttMode("Typed", out _));

        (PttMode Mode, string Wire)[] all =
        [
            (PttMode.Vision, "vision"),
            (PttMode.Clipboard, "clipboard"),
            (PttMode.Voice, "voice"),
            (PttMode.Typed, "typed"),
        ];
        foreach ((PttMode mode, string wire) in all)
        {
            Assert.Equal(wire, mode.ToWire());
            Assert.Equal(mode, ContractEnumMaps.ParsePttMode(wire));
        }
    }

    [Fact]
    public void Context_usage_and_ui_settings_contracts_expose_spec_defaults_and_events()
    {
        var usage = new ContextUsageInfo();
        Assert.Equal(0, usage.InputTokens);
        Assert.Equal(0, usage.OutputTokens);
        Assert.Equal(0, usage.CacheReadTokens);
        Assert.Equal(0, usage.CacheCreationTokens);
        Assert.Equal(0, usage.ThinkingTokens);
        Assert.Equal(0, usage.TotalTokens);
        Assert.Null(usage.ContextWindowTokens);
        Assert.False(usage.IsEstimatedWindow);
        Assert.Equal("", usage.Model);

        var settings = new UiSettingsView();
        Assert.Equal("hold", settings.RecordingMode);
        Assert.False(settings.SpeakTypedReplies);
        Assert.False(settings.MinimizeToTray);
        Assert.False(settings.CloseToTray);

        var snapshot = new UiSnapshot();
        Assert.Null(snapshot.ContextUsage);
        Assert.NotNull(snapshot.Ui);
        Assert.Equal("hold", snapshot.Ui.RecordingMode);
        Assert.False(snapshot.Ui.SpeakTypedReplies);
        Assert.False(snapshot.Ui.MinimizeToTray);
        Assert.False(snapshot.Ui.CloseToTray);

        ContextUsageInfo populated = usage with
        {
            InputTokens = 12000,
            OutputTokens = 800,
            CacheReadTokens = 400,
            CacheCreationTokens = 100,
            ThinkingTokens = 300,
            TotalTokens = 14200,
            ContextWindowTokens = 1_000_000,
            IsEstimatedWindow = true,
            Model = "gemini-4-neon-low",
        };
        UiSnapshot updated = snapshot with
        {
            ContextUsage = populated,
            Ui = snapshot.Ui with { RecordingMode = "tap_silence", SpeakTypedReplies = true },
        };

        Assert.Null(snapshot.ContextUsage);
        Assert.Equal("hold", snapshot.Ui.RecordingMode);
        Assert.False(snapshot.Ui.SpeakTypedReplies);
        Assert.Equal(14200, updated.ContextUsage!.TotalTokens);
        Assert.Equal(1_000_000, updated.ContextUsage.ContextWindowTokens);
        Assert.Equal("tap_silence", updated.Ui.RecordingMode);
        Assert.True(updated.Ui.SpeakTypedReplies);

        var usageEvent = new UiContextUsageEvent(populated);
        Assert.Equal(populated, usageEvent.Usage);
        Assert.IsAssignableFrom<UiEvent>(usageEvent);

        var settingsEvent = new UiSettingsEvent(updated.Ui);
        Assert.Equal(updated.Ui, settingsEvent.Settings);
        Assert.IsAssignableFrom<UiEvent>(settingsEvent);

        var clearedEvent = new UiContextUsageEvent(null);
        Assert.Null(clearedEvent.Usage);
    }

    [Fact]
    public async Task New_interface_members_have_defaults_for_pre_existing_fakes()
    {
        IClipboard clipboard = new LegacyClipboard();
        Assert.Null(clipboard.ReadImage(new ScreenConfig()));

        ILlmBackend backend = new LegacyLlmBackend();
        Assert.Null(backend.LastContextUsage);

        IUiEventSink sink = new LegacySink();
        sink.EmitContextUsage(null);
        sink.EmitContextUsage(new ContextUsageInfo { TotalTokens = 42 });

        IOrchestrator orchestrator = new LegacyOrchestrator();
        Assert.False(await orchestrator.SubmitTextTurnAsync("hello", true));
        Assert.False(await orchestrator.SubmitTextTurnAsync("hello", false, CancellationToken.None));
        Assert.False(await orchestrator.StageClipboardImageAsync());
        Assert.False(await orchestrator.StageClipboardImageAsync(CancellationToken.None));
        orchestrator.MarkReady();
        orchestrator.MarkReady();
    }

    [Fact]
    public void Audio_frame_source_contract_raises_480_sample_frames()
    {
        var source = new LegacyFrameSource();
        IAudioFrameSource contract = source;
        int receivedSamples = -1;
        float first = 0f;
        float last = 0f;

        void OnFrame(ReadOnlySpan<float> frame16kMono)
        {
            receivedSamples = frame16kMono.Length;
            first = frame16kMono[0];
            last = frame16kMono[^1];
        }

        contract.FrameCaptured += OnFrame;
        var frame = new float[480];
        frame[0] = 0.25f;
        frame[^1] = 0.75f;
        source.Raise(frame);

        Assert.Equal(480, receivedSamples);
        Assert.Equal(0.25f, first);
        Assert.Equal(0.75f, last);
    }

    private sealed class LegacyClipboard : IClipboard
    {
        public string? ReadText(int maxChars = 12000) => null;

        public void WriteText(string text)
        {
        }
    }

    private sealed class LegacyLlmBackend : ILlmBackend
    {
        public bool SupportsCompaction => false;

        public Task StartAsync(GameProfile profile, CancellationToken ct = default) => Task.CompletedTask;

        public IAsyncEnumerable<string> AskStreamAsync(CopilotRequest request, CancellationToken ct) =>
            throw new NotSupportedException();

        public Task ResetAsync(GameProfile profile, CancellationToken ct = default) => Task.CompletedTask;

        public Task<CompactResult> CompactAsync(
            string requestText,
            Func<string, ApplyResult> accept,
            CancellationToken ct,
            double timeoutSeconds) => Task.FromResult(new CompactResult(CompactOutcomes.Skipped));

        public Task CloseAsync() => Task.CompletedTask;

        public ValueTask DisposeAsync() => ValueTask.CompletedTask;
    }

    private sealed class LegacySink : IUiEventSink
    {
        public void EmitState(UiState state, PttMode? mode = null, string detail = "", double? startedAt = null)
        {
        }

        public void EmitMicLevel(double level, double elapsedSeconds)
        {
        }

        public void EmitTranscript(
            string turnId,
            string text,
            PttMode mode,
            IReadOnlyList<AttachmentSummary> attachments)
        {
        }

        public void EmitToolStep(string turnId, string label, bool done)
        {
        }

        public void EmitToken(string turnId, string text)
        {
        }

        public void EmitTurnDone(
            string turnId,
            string answer,
            TurnTimings timings,
            string model,
            int turnCount,
            int maxTurns)
        {
        }

        public void EmitStaging(StagingState staging)
        {
        }

        public void EmitClientLog(ClientLogState state)
        {
        }

        public void EmitGearUpdated(IReadOnlyList<GearSlotInfo> slots, string? savedSlot = null)
        {
        }

        public void EmitProfileChanged(
            string activeKey,
            IReadOnlyList<ProfileSummary> profiles,
            int turnCount,
            int maxTurns)
        {
        }

        public void EmitEngine(EngineStatus engine)
        {
        }

        public void EmitError(UiErrorInfo? error)
        {
        }

        public void EmitSessionReset(int turnCount, int maxTurns)
        {
        }

        public void EmitMemoryUpdated(
            MemoryView memory,
            IReadOnlyList<MemoryChangeInfo> changes,
            string? turnId = null,
            bool handoffProvided = false,
            HandoffInfo? handoff = null)
        {
        }

        public void EmitCompaction(
            CompactionState state,
            HandoffInfo? handoff = null,
            int? turnCount = null,
            int? maxTurns = null,
            CompactionMarker? marker = null)
        {
        }
    }

    private sealed class LegacyOrchestrator : IOrchestrator
    {
        public CopilotOrchestratorSnapshot Snapshot { get; } = new();

        public Task StartAsync(CancellationToken ct) => Task.CompletedTask;

        public Task HandlePttAsync(PttEvent evt) => Task.CompletedTask;

        public Task HandleActionAsync(ActionEvent evt) => Task.CompletedTask;

        public int StageClipboardText(string text) => 0;

        public bool RemoveStagedItem(string itemId) => false;

        public void ClearStaging()
        {
        }

        public StagingState GetStagingState() => new();

        public IReadOnlyList<GearSlotInfo> GetGearSlots() => [];

        public Task<string> RequestCompactionAsync(CompactionReason reason, string when = "now") =>
            Task.FromResult(CompactOutcomes.Skipped);

        public Task<GameProfile> SwitchProfileToAsync(string key) => Task.FromResult(new GameProfile(key, key));

        public Task ResetSessionAsync() => Task.CompletedTask;

        public Task StopSpeakingAsync() => Task.CompletedTask;

        public Task CancelCurrentTurnAsync() => Task.CompletedTask;

        public Task ReloadProfilePromptAsync(string key, string content) => Task.CompletedTask;

        public void HandleBackendRecycle(string reason)
        {
        }

        public Task CloseAsync() => Task.CompletedTask;

        public ValueTask DisposeAsync() => ValueTask.CompletedTask;
    }

    private sealed class LegacyFrameSource : IAudioFrameSource
    {
        public event AudioFrameHandler? FrameCaptured;

        public void Raise(float[] frame) => FrameCaptured?.Invoke(frame);
    }
}
