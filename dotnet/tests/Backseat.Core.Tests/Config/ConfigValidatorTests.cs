using Backseat.Core.Config;
using Backseat.Core.Contracts;
using Backseat.Core.Tests.Infrastructure;
using Xunit;

namespace Backseat.Core.Tests.Config;

public sealed class ConfigValidatorTests
{
    [Fact]
    public void Default_app_config_is_valid_and_matches_python_defaults()
    {
        var cfg = new AppConfig();
        ConfigValidator.ValidateConfig(cfg);

        Assert.Equal("F9", cfg.Hotkeys.PttVision);
        Assert.Equal("", cfg.Hotkeys.PttClipboard);
        Assert.Equal("", cfg.Hotkeys.PttVoiceOnly);
        Assert.Equal("F8", cfg.Hotkeys.Conversation);
        Assert.Equal(50, cfg.Hotkeys.PollHz);
        Assert.Equal("", cfg.Hotkeys.CompactSession);
        Assert.Equal("jpeg", cfg.Screen.Format);
        Assert.Equal(1600, cfg.Screen.MaxWidth);
        Assert.Equal("gemini-4-neon-low", cfg.Llm.Model);
        Assert.True(cfg.Llm.AutoCompact);
        Assert.Equal(16, cfg.Llm.CompactAtTurns);
        Assert.Equal(300, cfg.Llm.CompactIdleSeconds);
        Assert.Equal(60, cfg.Llm.CompactTimeoutSeconds);
        Assert.Equal(2500, cfg.Llm.CompactBargeWaitMs);
        Assert.True(cfg.Llm.CompactPrewarm);
        Assert.True(cfg.Memory.Enabled);
        Assert.True(cfg.Memory.AutoCapture);
        Assert.True(cfg.Memory.ConfirmMassChanges);
        Assert.Equal(72, cfg.Memory.HandoffMaxAgeHours);
        Assert.Equal(50, cfg.Memory.HistoryLimit);
        Assert.Equal("poe2", cfg.ActiveProfileKey);
        Assert.Equal(["poe2", "general"], cfg.Profiles.Keys);
        Assert.Equal("poe2", cfg.Profiles["poe2"].MemorySchema);
        Assert.Equal("generic", cfg.Profiles["general"].MemorySchema);
        Assert.Equal("", cfg.Profiles["poe2"].CharacterFile);
        Assert.Equal("", cfg.Profiles["poe2"].HandoffFile);
    }

    [Theory]
    [InlineData(9)]
    [InlineData(251)]
    public void Validate_rejects_invalid_poll_hz(int pollHz)
    {
        var cfg = new AppConfig();
        cfg.Hotkeys.PollHz = pollHz;

        ConfigValidationException ex = Assert.Throws<ConfigValidationException>(() => ConfigValidator.ValidateConfig(cfg));
        Assert.Contains("poll_hz", ex.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void Validate_rejects_conversation_duplicate_binding()
    {
        var cfg = new AppConfig();
        cfg.Hotkeys.Conversation = "F9";

        ConfigValidationException ex = Assert.Throws<ConfigValidationException>(() => ConfigValidator.ValidateConfig(cfg));
        Assert.Contains("hotkeys.conversation", ex.Message, StringComparison.Ordinal);
        Assert.Contains("duplicates", ex.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void Validate_rejects_invalid_screen_format_and_normalizes_jpg()
    {
        var cfg = new AppConfig();
        cfg.Screen.Format = "gif";
        ConfigValidationException ex = Assert.Throws<ConfigValidationException>(() => ConfigValidator.ValidateConfig(cfg));
        Assert.Contains("screen.format", ex.Message, StringComparison.Ordinal);

        cfg = new AppConfig();
        cfg.Screen.Format = "JPG";
        ConfigValidator.ValidateConfig(cfg);
        Assert.Equal("jpeg", cfg.Screen.Format);
    }

    [Theory]
    [InlineData("stt")]
    [InlineData("tts")]
    public void Validate_rejects_invalid_device(string section)
    {
        var cfg = new AppConfig();
        if (section == "stt")
        {
            cfg.Stt.Device = "mps";
        }
        else
        {
            cfg.Tts.Device = "mps";
        }

        ConfigValidationException ex = Assert.Throws<ConfigValidationException>(() => ConfigValidator.ValidateConfig(cfg));
        Assert.Contains("device", ex.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void Validate_rejects_unknown_active_profile()
    {
        var cfg = new AppConfig { ActiveProfileKey = "missing_profile" };

        ConfigValidationException ex = Assert.Throws<ConfigValidationException>(() => ConfigValidator.ValidateConfig(cfg));
        Assert.Contains("missing_profile", ex.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void Validate_rejects_empty_profiles_and_bad_memory_schema()
    {
        var empty = new AppConfig { Profiles = [] };
        ConfigValidationException emptyEx = Assert.Throws<ConfigValidationException>(() => ConfigValidator.ValidateConfig(empty));
        Assert.Equal("At least one profile must be configured", emptyEx.Message);

        var badSchema = new AppConfig();
        badSchema.Profiles["poe2"].MemorySchema = "dnd";
        ConfigValidationException schemaEx = Assert.Throws<ConfigValidationException>(() => ConfigValidator.ValidateConfig(badSchema));
        Assert.Contains("memory_schema", schemaEx.Message, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("llm", "turn_timeout_seconds", 0)]
    [InlineData("llm", "max_turns", -1)]
    [InlineData("llm", "idle_reset_seconds", -1)]
    [InlineData("tts", "speed", 3.0)]
    [InlineData("tts", "speed", 0.2)]
    [InlineData("tts", "speed", double.NaN)]
    [InlineData("tts", "speed", double.PositiveInfinity)]
    [InlineData("stt", "beam_size", 0)]
    public void Validate_rejects_out_of_range_values(string section, string key, object value)
    {
        var cfg = new AppConfig();
        switch (section)
        {
            case "llm":
                switch (key)
                {
                    case "turn_timeout_seconds":
                        cfg.Llm.TurnTimeoutSeconds = (int)value;
                        break;
                    case "max_turns":
                        cfg.Llm.MaxTurns = (int)value;
                        break;
                    case "idle_reset_seconds":
                        cfg.Llm.IdleResetSeconds = (int)value;
                        break;
                }

                break;
            case "tts":
                cfg.Tts.Speed = (double)value;
                break;
            case "stt":
                cfg.Stt.BeamSize = (int)value;
                break;
        }

        ConfigValidationException ex = Assert.Throws<ConfigValidationException>(() => ConfigValidator.ValidateConfig(cfg));
        Assert.Contains(key, ex.Message, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("llm", "compact_at_turns", 1, "compact_at_turns")]
    [InlineData("llm", "compact_idle_seconds", -1, "compact_idle_seconds")]
    [InlineData("llm", "compact_timeout_seconds", 4, "compact_timeout_seconds")]
    [InlineData("llm", "compact_timeout_seconds", 121, "compact_timeout_seconds")]
    [InlineData("llm", "compact_barge_wait_ms", -1, "compact_barge_wait_ms")]
    [InlineData("llm", "compact_barge_wait_ms", 10001, "compact_barge_wait_ms")]
    [InlineData("memory", "handoff_max_age_hours", 0, "handoff_max_age_hours")]
    [InlineData("memory", "history_limit", 4, "history_limit")]
    [InlineData("memory", "history_limit", 501, "history_limit")]
    public void Validate_rejects_memory_and_compaction_bounds(string section, string key, int value, string fragment)
    {
        var cfg = new AppConfig();
        if (section == "llm")
        {
            switch (key)
            {
                case "compact_at_turns":
                    cfg.Llm.CompactAtTurns = value;
                    break;
                case "compact_idle_seconds":
                    cfg.Llm.CompactIdleSeconds = value;
                    break;
                case "compact_timeout_seconds":
                    cfg.Llm.CompactTimeoutSeconds = value;
                    break;
                case "compact_barge_wait_ms":
                    cfg.Llm.CompactBargeWaitMs = value;
                    break;
            }
        }
        else
        {
            switch (key)
            {
                case "handoff_max_age_hours":
                    cfg.Memory.HandoffMaxAgeHours = value;
                    break;
                case "history_limit":
                    cfg.Memory.HistoryLimit = value;
                    break;
            }
        }

        ConfigValidationException ex = Assert.Throws<ConfigValidationException>(() => ConfigValidator.ValidateConfig(cfg));
        Assert.Contains(fragment, ex.Message, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(12, 12, 16, 300, "compact_at_turns")]
    [InlineData(12, 13, 16, 300, "compact_at_turns")]
    [InlineData(20, 16, 200, 200, "compact_idle_seconds")]
    [InlineData(20, 16, 200, 250, "compact_idle_seconds")]
    public void Validate_enforces_cross_field_compaction_invariants(
        int maxTurns,
        int compactAtTurns,
        int idleResetSeconds,
        int compactIdleSeconds,
        string fragment)
    {
        var cfg = new AppConfig();
        cfg.Llm.MaxTurns = maxTurns;
        cfg.Llm.CompactAtTurns = compactAtTurns;
        cfg.Llm.IdleResetSeconds = idleResetSeconds;
        cfg.Llm.CompactIdleSeconds = compactIdleSeconds;

        ConfigValidationException ex = Assert.Throws<ConfigValidationException>(() => ConfigValidator.ValidateConfig(cfg));
        Assert.Contains(fragment, ex.Message, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    [InlineData(2)]
    public void Validate_allows_max_turns_zero_one_and_two_without_compact_cross_check(int maxTurns)
    {
        var cfg = new AppConfig();
        cfg.Llm.MaxTurns = maxTurns;
        cfg.Llm.CompactAtTurns = 16;

        ConfigValidator.ValidateConfig(cfg);
    }

    [Fact]
    public void Validate_rejects_compact_at_turns_equal_to_max_turns_when_max_turns_above_two()
    {
        var cfg = new AppConfig();
        cfg.Llm.MaxTurns = 3;
        cfg.Llm.CompactAtTurns = 3;

        ConfigValidationException ex = Assert.Throws<ConfigValidationException>(() => ConfigValidator.ValidateConfig(cfg));
        Assert.Contains("compact_at_turns", ex.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void Validate_rejects_absurd_compact_idle_seconds()
    {
        var cfg = new AppConfig();
        cfg.Llm.IdleResetSeconds = 0;
        cfg.Llm.CompactIdleSeconds = 5_000_000;

        ConfigValidationException ex = Assert.Throws<ConfigValidationException>(() => ConfigValidator.ValidateConfig(cfg));
        Assert.Contains("compact_idle_seconds", ex.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void Load_out_of_range_toml_integer_throws_config_validation_not_overflow()
    {
        using var temp = new TempDirectory();
        string path = temp.WriteFile("config.toml", "[hotkeys]\npoll_hz = 9999999999999\n");

        ConfigValidationException ex = Assert.Throws<ConfigValidationException>(
            () => new ConfigLoader().Load(path));
        Assert.Contains("poll_hz", ex.Message, StringComparison.Ordinal);
    }
}
