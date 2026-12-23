using Backseat.Core.Config;
using Backseat.Core.Contracts;
using Backseat.Core.Events;
using Backseat.Core.Tests.Infrastructure;
using Xunit;

namespace Backseat.Core.Tests.Config;

public sealed class BatchD3ConfigContractTests
{
    [Fact]
    public void Audio_vad_defaults_and_dtos_match_batch_d3_contract()
    {
        var cfg = new AppConfig();
        Assert.Equal("vad", cfg.Audio.SilenceDetector);
        Assert.Equal(0.5, cfg.Audio.VadThreshold);

        var audioView = new AudioConfigView();
        Assert.Equal("vad", audioView.SilenceDetector);
        Assert.Equal(0.5, audioView.VadThreshold);

        var audioPatch = new AudioConfigPatch();
        Assert.Null(audioPatch.SilenceDetector);
        Assert.Null(audioPatch.VadThreshold);

        var configView = new ConfigView();
        Assert.Equal("vad", configView.Audio.SilenceDetector);
        Assert.Equal(0.5, configView.Audio.VadThreshold);

        var uiSettings = new UiSettingsView();
        Assert.Equal("vad", uiSettings.SilenceDetector);
        Assert.Equal(0.5, uiSettings.VadThreshold);

        var snapshot = new UiSnapshot();
        Assert.Equal("vad", snapshot.Ui.SilenceDetector);
        Assert.Equal(0.5, snapshot.Ui.VadThreshold);

        ConfigValidator.ValidateConfig(cfg);
        Assert.Equal("vad", cfg.Audio.SilenceDetector);
        Assert.Equal(0.5, cfg.Audio.VadThreshold);
    }

    [Fact]
    public void Example_config_includes_vad_keys_and_retains_60_comments()
    {
        string text = File.ReadAllText(ConfigTestSupport.ExampleConfigPath);
        TomlConfigDocument doc = TomlConfigCodec.Parse(text);

        Assert.Equal(text, doc.ToToml());
        Assert.Equal(60, text.Count(static c => c == '#'));

        Assert.True(doc.HasTable("audio"));
        Assert.Contains("silence_detector", doc.Keys("audio"));
        Assert.Contains("vad_threshold", doc.Keys("audio"));
        Assert.Contains(
            "silence_detector = \"vad\"       # Tap mode: \"vad\" (Silero VAD) or \"rms\" (volume threshold)",
            text,
            StringComparison.Ordinal);
        Assert.Contains(
            "vad_threshold = 0.5            # Tap mode: speech probability cutoff (0.1..0.95) when using Silero VAD",
            text,
            StringComparison.Ordinal);

        AppConfig cfg = new ConfigLoader().Load(ConfigTestSupport.ExampleConfigPath);
        Assert.Equal("vad", cfg.Audio.SilenceDetector);
        Assert.Equal(0.5, cfg.Audio.VadThreshold);
    }

    [Fact]
    public void Loader_defaults_vad_fields_when_absent()
    {
        using var temp = new TempDirectory();
        string path = temp.WriteFile(
            "config.toml",
            "[audio]\nrecording_mode = \"tap_silence\"\nsilence_stop_ms = 900\n");

        AppConfig cfg = new ConfigLoader().Load(path);

        Assert.Equal("tap_silence", cfg.Audio.RecordingMode);
        Assert.Equal("vad", cfg.Audio.SilenceDetector);
        Assert.Equal(0.5, cfg.Audio.VadThreshold);
    }

    [Theory]
    [InlineData("silence_detector = \"rms\"", "rms")]
    [InlineData("silence_detector = \"vad\"", "vad")]
    [InlineData("silence_detector = \" VAD \"", "vad")]
    [InlineData("silence_detector = \"Rms\"", "rms")]
    public void Loader_reads_and_normalizes_silence_detector(string line, string expected)
    {
        using var temp = new TempDirectory();
        string path = temp.WriteFile("config.toml", $"[audio]\n{line}\n");

        AppConfig cfg = new ConfigLoader().Load(path);

        Assert.Equal(expected, cfg.Audio.SilenceDetector);
    }

    [Theory]
    [InlineData("vad_threshold = 0.1", 0.1)]
    [InlineData("vad_threshold = 0.5", 0.5)]
    [InlineData("vad_threshold = 0.95", 0.95)]
    public void Loader_reads_vad_threshold_boundaries(string line, double expected)
    {
        using var temp = new TempDirectory();
        string path = temp.WriteFile("config.toml", $"[audio]\n{line}\n");

        AppConfig cfg = new ConfigLoader().Load(path);

        Assert.Equal(expected, cfg.Audio.VadThreshold);
    }

    [Theory]
    [InlineData("silence_detector = 1", "[audio].silence_detector must be str, got int 1")]
    [InlineData("silence_detector = true", "[audio].silence_detector must be str, got bool True")]
    [InlineData("silence_detector = 0.5", "[audio].silence_detector must be str, got float 0.5")]
    [InlineData("vad_threshold = true", "[audio].vad_threshold must be float, got bool True")]
    [InlineData("vad_threshold = \"0.5\"", "[audio].vad_threshold must be float, got str '0.5'")]
    public void Loader_rejects_wrong_type_for_vad_fields_with_exact_messages(string line, string expected)
    {
        using var temp = new TempDirectory();
        string path = temp.WriteFile("config.toml", $"[audio]\n{line}\n");

        ConfigValidationException ex = Assert.Throws<ConfigValidationException>(
            () => new ConfigLoader().Load(path));

        Assert.Equal(expected, ex.Message);
    }

    [Theory]
    [InlineData("fast", "audio.silence_detector must be 'vad' or 'rms', got 'fast'")]
    [InlineData("  ", "audio.silence_detector must be 'vad' or 'rms', got '  '")]
    [InlineData("", "audio.silence_detector must be 'vad' or 'rms', got ''")]
    public void Loader_rejects_invalid_silence_detector_with_exact_message(string detector, string expected)
    {
        using var temp = new TempDirectory();
        string path = temp.WriteFile("config.toml", $"[audio]\nsilence_detector = \"{detector}\"\n");

        ConfigValidationException ex = Assert.Throws<ConfigValidationException>(
            () => new ConfigLoader().Load(path));

        Assert.Equal(expected, ex.Message);
    }

    [Theory]
    [InlineData("vad_threshold = 0.09", "audio.vad_threshold must be between 0.1 and 0.95, got 0.09")]
    [InlineData("vad_threshold = 0.951", "audio.vad_threshold must be between 0.1 and 0.95, got 0.951")]
    [InlineData("vad_threshold = nan", "audio.vad_threshold must be between 0.1 and 0.95, got nan")]
    [InlineData("vad_threshold = inf", "audio.vad_threshold must be between 0.1 and 0.95, got inf")]
    [InlineData("vad_threshold = -inf", "audio.vad_threshold must be between 0.1 and 0.95, got -inf")]
    public void Loader_rejects_out_of_range_vad_threshold_with_exact_message(string line, string expected)
    {
        using var temp = new TempDirectory();
        string path = temp.WriteFile("config.toml", $"[audio]\n{line}\n");

        ConfigValidationException ex = Assert.Throws<ConfigValidationException>(
            () => new ConfigLoader().Load(path));

        Assert.Equal(expected, ex.Message);
    }

    [Fact]
    public void VAD_fields_are_validated_regardless_of_recording_mode_and_detector()
    {
        using var temp = new TempDirectory();
        string path = temp.WriteFile(
            "config.toml",
            "[audio]\nrecording_mode = \"hold\"\nsilence_detector = \"fast\"\n");

        ConfigValidationException detectorEx = Assert.Throws<ConfigValidationException>(
            () => new ConfigLoader().Load(path));
        Assert.Equal(
            "audio.silence_detector must be 'vad' or 'rms', got 'fast'",
            detectorEx.Message);

        path = temp.WriteFile(
            "config.toml",
            "[audio]\nrecording_mode = \"hold\"\nsilence_detector = \"rms\"\nvad_threshold = 0.09\n");

        ConfigValidationException thresholdEx = Assert.Throws<ConfigValidationException>(
            () => new ConfigLoader().Load(path));
        Assert.Equal(
            "audio.vad_threshold must be between 0.1 and 0.95, got 0.09",
            thresholdEx.Message);

        var cfg = new AppConfig();
        cfg.Audio.RecordingMode = "hold";
        cfg.Audio.SilenceDetector = "rms";
        cfg.Audio.VadThreshold = 0.951;
        ConfigValidationException directEx = Assert.Throws<ConfigValidationException>(
            () => ConfigValidator.ValidateConfig(cfg));
        Assert.Equal(
            "audio.vad_threshold must be between 0.1 and 0.95, got 0.951",
            directEx.Message);
    }

    [Fact]
    public void ConfigValidator_normalizes_silence_detector_and_rejects_invalid_values()
    {
        var cfg = new AppConfig();
        cfg.Audio.SilenceDetector = "  VAD  ";
        ConfigValidator.ValidateConfig(cfg);
        Assert.Equal("vad", cfg.Audio.SilenceDetector);

        cfg = new AppConfig();
        cfg.Audio.SilenceDetector = "  RMS  ";
        ConfigValidator.ValidateConfig(cfg);
        Assert.Equal("rms", cfg.Audio.SilenceDetector);

        cfg = new AppConfig();
        cfg.Audio.SilenceDetector = "silero";
        ConfigValidationException detectorEx = Assert.Throws<ConfigValidationException>(
            () => ConfigValidator.ValidateConfig(cfg));
        Assert.Equal(
            "audio.silence_detector must be 'vad' or 'rms', got 'silero'",
            detectorEx.Message);

        cfg = new AppConfig();
        cfg.Audio.VadThreshold = double.NaN;
        ConfigValidationException nanEx = Assert.Throws<ConfigValidationException>(
            () => ConfigValidator.ValidateConfig(cfg));
        Assert.Equal(
            "audio.vad_threshold must be between 0.1 and 0.95, got nan",
            nanEx.Message);

        cfg = new AppConfig();
        cfg.Audio.VadThreshold = double.PositiveInfinity;
        ConfigValidationException infEx = Assert.Throws<ConfigValidationException>(
            () => ConfigValidator.ValidateConfig(cfg));
        Assert.Equal(
            "audio.vad_threshold must be between 0.1 and 0.95, got inf",
            infEx.Message);

        cfg = new AppConfig();
        cfg.Audio.VadThreshold = double.NegativeInfinity;
        ConfigValidationException negInfEx = Assert.Throws<ConfigValidationException>(
            () => ConfigValidator.ValidateConfig(cfg));
        Assert.Equal(
            "audio.vad_threshold must be between 0.1 and 0.95, got -inf",
            negInfEx.Message);
    }

    [Fact]
    public async Task Patch_accepts_persists_and_hot_reloads_vad_fields_with_comments_intact()
    {
        using var temp = new TempDirectory();
        const string original =
            "[audio]\n"
            + "recording_mode = \"tap_silence\"  # mode\n"
            + "silence_detector = \"vad\"  # detector\n"
            + "vad_threshold = 0.5  # threshold\n";
        string path = temp.WriteFile("config.toml", original);
        AppConfig cfg = new ConfigLoader().Load(path);
        var service = new ConfigService(path, cfg);

        ConfigPatchResult result = await service.PatchAsync(new ConfigPatch
        {
            Audio = new AudioConfigPatch
            {
                SilenceDetector = "  RMS  ",
                VadThreshold = 0.75,
            },
        });

        Assert.Empty(result.RestartRequired);
        Assert.Equal("rms", cfg.Audio.SilenceDetector);
        Assert.Equal(0.75, cfg.Audio.VadThreshold);
        Assert.Equal("rms", result.Config.Audio.SilenceDetector);
        Assert.Equal(0.75, result.Config.Audio.VadThreshold);
        Assert.Equal("rms", service.GetView().Audio.SilenceDetector);
        Assert.Equal(0.75, service.GetView().Audio.VadThreshold);

        string updated = File.ReadAllText(path);
        Assert.Equal(3, updated.Count(static c => c == '#'));
        Assert.Contains("silence_detector = \"rms\"  # detector", updated, StringComparison.Ordinal);
        Assert.Contains("vad_threshold = 0.75  # threshold", updated, StringComparison.Ordinal);
        Assert.Contains("recording_mode = \"tap_silence\"  # mode", updated, StringComparison.Ordinal);

        AppConfig reloaded = new ConfigLoader().Load(path);
        Assert.Equal("rms", reloaded.Audio.SilenceDetector);
        Assert.Equal(0.75, reloaded.Audio.VadThreshold);
    }

    [Fact]
    public async Task Patch_accepts_boundary_vad_thresholds_and_normalizes_detector()
    {
        using var temp = new TempDirectory();
        string path = temp.WriteFile("config.toml", "");
        AppConfig cfg = new ConfigLoader().Load(path);
        var service = new ConfigService(path, cfg);

        ConfigPatchResult low = await service.PatchAsync(new ConfigPatch
        {
            Audio = new AudioConfigPatch { SilenceDetector = " VAD ", VadThreshold = 0.1 },
        });
        Assert.Empty(low.RestartRequired);
        Assert.Equal("vad", cfg.Audio.SilenceDetector);
        Assert.Equal(0.1, cfg.Audio.VadThreshold);

        ConfigPatchResult mid = await service.PatchAsync(new ConfigPatch
        {
            Audio = new AudioConfigPatch { SilenceDetector = "vad", VadThreshold = 0.5 },
        });
        Assert.Empty(mid.RestartRequired);
        Assert.Equal("vad", cfg.Audio.SilenceDetector);
        Assert.Equal(0.5, cfg.Audio.VadThreshold);

        ConfigPatchResult high = await service.PatchAsync(new ConfigPatch
        {
            Audio = new AudioConfigPatch { SilenceDetector = "Rms", VadThreshold = 0.95 },
        });
        Assert.Empty(high.RestartRequired);
        Assert.Equal("rms", cfg.Audio.SilenceDetector);
        Assert.Equal(0.95, cfg.Audio.VadThreshold);

        AppConfig reloaded = new ConfigLoader().Load(path);
        Assert.Equal("rms", reloaded.Audio.SilenceDetector);
        Assert.Equal(0.95, reloaded.Audio.VadThreshold);
    }

    [Fact]
    public async Task Patch_vad_keys_are_hot_reloadable_and_absent_from_restart_order()
    {
        using var temp = new TempDirectory();
        string path = temp.WriteFile("config.toml", "");
        AppConfig cfg = new ConfigLoader().Load(path);
        var service = new ConfigService(path, cfg);

        ConfigPatchResult result = await service.PatchAsync(new ConfigPatch
        {
            Audio = new AudioConfigPatch
            {
                InputDevice = "Mic A",
                SilenceDetector = "rms",
                VadThreshold = 0.8,
            },
        });

        Assert.Empty(result.RestartRequired);
        Assert.Equal("Mic A", cfg.Audio.InputDevice);
        Assert.Equal("rms", cfg.Audio.SilenceDetector);
        Assert.Equal(0.8, cfg.Audio.VadThreshold);
    }

    [Theory]
    [InlineData("detector_invalid_raw")]
    [InlineData("detector_empty")]
    [InlineData("detector_whitespace")]
    [InlineData("threshold_low")]
    [InlineData("threshold_high")]
    [InlineData("threshold_nan")]
    [InlineData("threshold_inf")]
    [InlineData("threshold_neg_inf")]
    public async Task Patch_rejects_invalid_vad_values_with_exact_messages_and_leaves_state_unchanged(
        string caseName)
    {
        using var temp = new TempDirectory();
        const string original = "[audio]\nmin_hold_ms = 250\n";
        string path = temp.WriteFile("config.toml", original);
        AppConfig cfg = new ConfigLoader().Load(path);
        var service = new ConfigService(path, cfg);

        (ConfigPatch Patch, string Expected) = caseName switch
        {
            "detector_invalid_raw" => (
                new ConfigPatch { Audio = new AudioConfigPatch { SilenceDetector = " fast " } },
                "audio.silence_detector must be 'vad' or 'rms', got ' fast '"),
            "detector_empty" => (
                new ConfigPatch { Audio = new AudioConfigPatch { SilenceDetector = string.Empty } },
                "audio.silence_detector must be 'vad' or 'rms', got ''"),
            "detector_whitespace" => (
                new ConfigPatch { Audio = new AudioConfigPatch { SilenceDetector = "   " } },
                "audio.silence_detector must be 'vad' or 'rms', got '   '"),
            "threshold_low" => (
                new ConfigPatch { Audio = new AudioConfigPatch { VadThreshold = 0.09 } },
                "audio.vad_threshold must be between 0.1 and 0.95, got 0.09"),
            "threshold_high" => (
                new ConfigPatch { Audio = new AudioConfigPatch { VadThreshold = 0.951 } },
                "audio.vad_threshold must be between 0.1 and 0.95, got 0.951"),
            "threshold_nan" => (
                new ConfigPatch { Audio = new AudioConfigPatch { VadThreshold = double.NaN } },
                "audio.vad_threshold must be between 0.1 and 0.95, got nan"),
            "threshold_inf" => (
                new ConfigPatch { Audio = new AudioConfigPatch { VadThreshold = double.PositiveInfinity } },
                "audio.vad_threshold must be between 0.1 and 0.95, got inf"),
            "threshold_neg_inf" => (
                new ConfigPatch { Audio = new AudioConfigPatch { VadThreshold = double.NegativeInfinity } },
                "audio.vad_threshold must be between 0.1 and 0.95, got -inf"),
            _ => throw new ArgumentOutOfRangeException(nameof(caseName), caseName, "Unknown test case"),
        };

        ConfigValidationException ex = await Assert.ThrowsAsync<ConfigValidationException>(
            () => service.PatchAsync(Patch));

        Assert.Equal(Expected, ex.Message);
        Assert.Equal("vad", cfg.Audio.SilenceDetector);
        Assert.Equal(0.5, cfg.Audio.VadThreshold);
        Assert.Equal(original, File.ReadAllText(path));
    }

    [Fact]
    public async Task Patch_rejects_invalid_vad_value_alongside_valid_keys_without_partial_apply()
    {
        using var temp = new TempDirectory();
        const string original = "[audio]\nmin_hold_ms = 250\n[ui]\nspeak_typed_replies = false\n";
        string path = temp.WriteFile("config.toml", original);
        AppConfig cfg = new ConfigLoader().Load(path);
        var service = new ConfigService(path, cfg);

        ConfigValidationException ex = await Assert.ThrowsAsync<ConfigValidationException>(
            () => service.PatchAsync(new ConfigPatch
            {
                Audio = new AudioConfigPatch
                {
                    SilenceDetector = "rms",
                    VadThreshold = 0.951,
                },
                Ui = new UiConfigPatch { SpeakTypedReplies = true },
            }));

        Assert.Equal("audio.vad_threshold must be between 0.1 and 0.95, got 0.951", ex.Message);
        Assert.Equal("vad", cfg.Audio.SilenceDetector);
        Assert.Equal(0.5, cfg.Audio.VadThreshold);
        Assert.False(cfg.Ui.SpeakTypedReplies);
        Assert.Equal(original, File.ReadAllText(path));
    }

    [Fact]
    public async Task Patch_on_example_config_preserves_45_comments_and_roundtrips_vad_fields()
    {
        using var temp = new TempDirectory();
        string path = temp.Combine("config.toml");
        File.Copy(ConfigTestSupport.ExampleConfigPath, path);
        AppConfig cfg = new ConfigLoader().Load(path);
        var service = new ConfigService(path, cfg);

        ConfigPatchResult result = await service.PatchAsync(new ConfigPatch
        {
            Audio = new AudioConfigPatch
            {
                RecordingMode = "tap_silence",
                SilenceDetector = "rms",
                VadThreshold = 0.65,
            },
        });

        Assert.Empty(result.RestartRequired);
        string original = File.ReadAllText(ConfigTestSupport.ExampleConfigPath);
        string updated = File.ReadAllText(path);
        Assert.Equal(60, original.Count(static c => c == '#'));
        Assert.Equal(original.Count(static c => c == '#'), updated.Count(static c => c == '#'));
        Assert.Contains("recording_mode = \"tap_silence\"", updated, StringComparison.Ordinal);
        Assert.Contains(
            "silence_detector = \"rms\"       # Tap mode: \"vad\" (Silero VAD) or \"rms\" (volume threshold)",
            updated,
            StringComparison.Ordinal);
        Assert.Contains(
            "vad_threshold = 0.65            # Tap mode: speech probability cutoff (0.1..0.95) when using Silero VAD",
            updated,
            StringComparison.Ordinal);

        AppConfig reloaded = new ConfigLoader().Load(path);
        Assert.Equal("tap_silence", reloaded.Audio.RecordingMode);
        Assert.Equal("rms", reloaded.Audio.SilenceDetector);
        Assert.Equal(0.65, reloaded.Audio.VadThreshold);
    }

    [Fact]
    public void ToView_round_trips_vad_fields()
    {
        var cfg = new AppConfig();
        cfg.Audio.SilenceDetector = "rms";
        cfg.Audio.VadThreshold = 0.7;

        ConfigView view = ConfigService.ToView(cfg);

        Assert.Equal("rms", view.Audio.SilenceDetector);
        Assert.Equal(0.7, view.Audio.VadThreshold);
    }

    [Fact]
    public void UiSettingsView_maps_normalizes_and_clones_vad_fields()
    {
        var cfg = new AppConfig();
        UiSettingsView defaults = SnapshotBuilder.UiSettingsView(cfg);
        Assert.Equal("vad", defaults.SilenceDetector);
        Assert.Equal(0.5, defaults.VadThreshold);

        cfg.Audio.SilenceDetector = "  VAD  ";
        cfg.Audio.VadThreshold = 0.8;
        UiSettingsView normalizedVad = SnapshotBuilder.UiSettingsView(cfg);
        Assert.Equal("vad", normalizedVad.SilenceDetector);
        Assert.Equal(0.8, normalizedVad.VadThreshold);

        cfg.Audio.SilenceDetector = "rms";
        UiSettingsView rms = SnapshotBuilder.UiSettingsView(cfg);
        Assert.Equal("rms", rms.SilenceDetector);
        Assert.Equal(0.8, rms.VadThreshold);

        cfg.Audio.SilenceDetector = "bogus";
        cfg.Audio.VadThreshold = 0.25;
        UiSettingsView fallback = SnapshotBuilder.UiSettingsView(cfg);
        Assert.Equal("rms", fallback.SilenceDetector);
        Assert.Equal(0.25, fallback.VadThreshold);

        cfg.Audio.SilenceDetector = string.Empty;
        Assert.Equal("rms", SnapshotBuilder.UiSettingsView(cfg).SilenceDetector);

        UiSettingsView uiClone = SnapshotBuilder.CloneUiSettings(rms);
        Assert.Equal("rms", uiClone.SilenceDetector);
        Assert.Equal(0.8, uiClone.VadThreshold);

        UiSettingsView nullClone = SnapshotBuilder.CloneUiSettings(null);
        Assert.Equal("vad", nullClone.SilenceDetector);
        Assert.Equal(0.5, nullClone.VadThreshold);
    }

    [Fact]
    public void Snapshot_ui_settings_carry_vad_fields_through_initial_snapshot_and_bus_updates()
    {
        var cfg = new AppConfig();
        cfg.Audio.SilenceDetector = "rms";
        cfg.Audio.VadThreshold = 0.6;

        UiSnapshot initial = SnapshotBuilder.CreateInitial(cfg);
        Assert.Equal("rms", initial.Ui.SilenceDetector);
        Assert.Equal(0.6, initial.Ui.VadThreshold);

        var bus = new UiEventBus(initial);
        Assert.Equal("rms", bus.GetSnapshot().Ui.SilenceDetector);
        Assert.Equal(0.6, bus.GetSnapshot().Ui.VadThreshold);

        bus.SetUiSettings(new UiSettingsView
        {
            RecordingMode = "tap_silence",
            SilenceDetector = "vad",
            VadThreshold = 0.7,
        });

        UiSnapshot snapshot = bus.GetSnapshot();
        Assert.Equal("tap_silence", snapshot.Ui.RecordingMode);
        Assert.Equal("vad", snapshot.Ui.SilenceDetector);
        Assert.Equal(0.7, snapshot.Ui.VadThreshold);

        UiSnapshot cloned = SnapshotBuilder.Clone(snapshot);
        Assert.Equal("vad", cloned.Ui.SilenceDetector);
        Assert.Equal(0.7, cloned.Ui.VadThreshold);
    }
}
