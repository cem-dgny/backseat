using Backseat.Core.Config;
using Backseat.Core.Contracts;
using Backseat.Core.Tests.Infrastructure;
using Xunit;

namespace Backseat.Core.Tests.Config;

public sealed class ConfigServiceTests
{
    [Fact]
    public void GetView_matches_config_view_contract()
    {
        using var temp = new TempDirectory();
        var cfg = new AppConfig();
        var service = new ConfigService(temp.Combine("config.toml"), cfg);

        ConfigView view = service.GetView();

        Assert.Equal("F9", view.Hotkeys.PttVision);
        Assert.Equal("", view.Hotkeys.PttClipboard);
        Assert.Equal("", view.Hotkeys.PttVoiceOnly);
        Assert.Equal("F8", view.Hotkeys.Conversation);
        Assert.Equal("CTRL+SHIFT+X", view.Hotkeys.StopSpeaking);
        Assert.Equal("", view.Hotkeys.CompactSession);
        Assert.Equal("", view.Audio.InputDevice);
        Assert.Equal("", view.Audio.OutputDevice);
        Assert.True(view.Audio.ChimesEnabled);
        Assert.Equal(0.15, view.Audio.ChimesVolume);
        Assert.Equal(250, view.Audio.MinHoldMs);
        Assert.Equal(30, view.Audio.MaxRecordS);
        Assert.Equal(1600, view.Screen.MaxWidth);
        Assert.Equal("jpeg", view.Screen.Format);
        Assert.Equal(85, view.Screen.Quality);
        Assert.True(view.Screen.CaptureActiveMonitor);
        Assert.Equal(4, view.Screen.MaxStagedImages);
        Assert.Equal(10, view.Screen.MaxStagedClips);
        Assert.Equal(90, view.Screen.StagingTtlSeconds);
        Assert.True(view.Screen.DedupeLiveCapture);
        Assert.Equal("large-v3-turbo", view.Stt.Model);
        Assert.Equal("cuda", view.Stt.Device);
        Assert.Equal("int8", view.Stt.ComputeType);
        Assert.Equal("en", view.Stt.Language);
        Assert.Equal("af_heart", view.Tts.Voice);
        Assert.Equal(1.08, view.Tts.Speed);
        Assert.Equal("cuda", view.Tts.Device);
        Assert.Equal("agy", view.Llm.Backend);
        Assert.Equal("gemini-4-neon-low", view.Llm.Model);
        Assert.Equal("", view.Llm.Effort);
        Assert.Equal(20, view.Llm.MaxTurns);
        Assert.Equal(600, view.Llm.IdleResetSeconds);
        Assert.Equal(45, view.Llm.TurnTimeoutSeconds);
        Assert.True(view.Llm.AutoCompact);
        Assert.Equal(16, view.Llm.CompactAtTurns);
        Assert.Equal(300, view.Llm.CompactIdleSeconds);
        Assert.Equal(60, view.Llm.CompactTimeoutSeconds);
        Assert.Equal(2500, view.Llm.CompactBargeWaitMs);
        Assert.True(view.Llm.CompactPrewarm);
        Assert.True(view.Memory.Enabled);
        Assert.True(view.Memory.AutoCapture);
        Assert.True(view.Memory.ConfirmMassChanges);
        Assert.Equal(72, view.Memory.HandoffMaxAgeHours);
        Assert.Equal(50, view.Memory.HistoryLimit);
        Assert.True(view.Poe2.Enabled);
        Assert.Equal("", view.Poe2.ClientLogPath);
        Assert.Equal("poe2", view.ActiveProfile);
    }

    [Fact]
    public async Task Patch_marks_poe2_enabled_restart_required_and_persists()
    {
        using var temp = new TempDirectory();
        string path = temp.WriteFile("config.toml", "[poe2]\nenabled = true\n");
        AppConfig cfg = new ConfigLoader().Load(path);
        var service = new ConfigService(path, cfg);

        ConfigPatchResult result = await service.PatchAsync(
            new ConfigPatch { Poe2 = new Poe2ConfigPatch { Enabled = false } });

        Assert.Equal(["poe2.enabled"], result.RestartRequired);
        Assert.False(cfg.Poe2.Enabled);
        Assert.False(result.Config.Poe2.Enabled);
        Assert.False(new ConfigLoader().Load(path).Poe2.Enabled);
    }

    [Fact]
    public async Task Patch_hot_reloadable_keys_never_report_restart_required()
    {
        using var temp = new TempDirectory();
        string path = temp.WriteFile("config.toml", "");
        AppConfig cfg = new ConfigLoader().Load(path);
        var service = new ConfigService(path, cfg);

        ConfigPatchResult result = await service.PatchAsync(new ConfigPatch
        {
            Hotkeys = new HotkeysConfigPatch { PttVision = "F11", SnapVision = "CTRL+F9" },
            Audio = new AudioConfigPatch { ChimesEnabled = false, ChimesVolume = 0.4, TtsMuted = true },
            Llm = new LlmConfigPatch { MaxTurns = 20, AutoCompact = false, CompactPrewarm = false },
            Memory = new MemoryConfigPatch
            {
                Enabled = false,
                AutoCapture = false,
                ConfirmMassChanges = false,
                HandoffMaxAgeHours = 48,
                HistoryLimit = 30,
            },
            Tts = new TtsConfigPatch { Voice = "af_bella", Speed = 1.2 },
        });

        Assert.Empty(result.RestartRequired);
        Assert.Equal("F11", cfg.Hotkeys.PttVision);
        Assert.False(cfg.Audio.ChimesEnabled);
        Assert.Equal(0.4, cfg.Audio.ChimesVolume);
        Assert.True(cfg.Audio.TtsMuted);
        Assert.False(cfg.Llm.AutoCompact);
        Assert.False(cfg.Llm.CompactPrewarm);
        Assert.False(cfg.Memory.Enabled);
        Assert.False(cfg.Memory.AutoCapture);
        Assert.False(cfg.Memory.ConfirmMassChanges);
        Assert.Equal(48, cfg.Memory.HandoffMaxAgeHours);
        Assert.Equal(30, cfg.Memory.HistoryLimit);
        Assert.Equal("af_bella", cfg.Tts.Voice);
        Assert.Equal(1.2, cfg.Tts.Speed);
        Assert.Equal("F11", result.Config.Hotkeys.PttVision);

        AppConfig reloaded = new ConfigLoader().Load(path);
        Assert.Equal("F11", reloaded.Hotkeys.PttVision);
        Assert.Equal("CTRL+F9", reloaded.Hotkeys.SnapVision);
        Assert.False(reloaded.Audio.ChimesEnabled);
        Assert.Equal(0.4, reloaded.Audio.ChimesVolume);
        Assert.True(reloaded.Audio.TtsMuted);
        Assert.False(reloaded.Llm.AutoCompact);
        Assert.False(reloaded.Llm.CompactPrewarm);
        Assert.False(reloaded.Memory.Enabled);
        Assert.Equal(30, reloaded.Memory.HistoryLimit);
        Assert.Equal("af_bella", reloaded.Tts.Voice);
        Assert.Equal(1.2, reloaded.Tts.Speed);
    }

    [Fact]
    public async Task Patch_restart_required_uses_canonical_order_and_hot_reload_filter()
    {
        using var temp = new TempDirectory();
        string path = temp.WriteFile("config.toml", "");
        AppConfig cfg = new ConfigLoader().Load(path);
        var service = new ConfigService(path, cfg);

        ConfigPatchResult result = await service.PatchAsync(new ConfigPatch
        {
            Hotkeys = new HotkeysConfigPatch { SnapVision = "CTRL+F9", CompactSession = "CTRL+ALT+C" },
            Audio = new AudioConfigPatch
            {
                InputDevice = "Mic A",
                OutputDevice = "Spk B",
                MinHoldMs = 300,
                MaxRecordS = 20,
                ChimesEnabled = false,
                ChimesVolume = 0.4,
            },
            Llm = new LlmConfigPatch { Model = "alt-model", Effort = "low", MaxTurns = 20 },
            Memory = new MemoryConfigPatch { HistoryLimit = 30 },
            Poe2 = new Poe2ConfigPatch { Enabled = false, ClientLogPath = "C:/logs/Client.txt" },
            Tts = new TtsConfigPatch { Voice = "af_bella", Speed = 1.2 },
        });

        Assert.Equal(
            [
                "audio.min_hold_ms",
                "audio.max_record_s",
                "poe2.client_log_path",
                "poe2.enabled",
            ],
            result.RestartRequired);
        Assert.Equal("Mic A", cfg.Audio.InputDevice);
        Assert.Equal("Spk B", cfg.Audio.OutputDevice);
        Assert.Equal(300, cfg.Audio.MinHoldMs);
        Assert.Equal(20, cfg.Audio.MaxRecordS);
        Assert.Equal("alt-model", cfg.Llm.Model);
        Assert.Equal("low", cfg.Llm.Effort);
        Assert.Equal("CTRL+ALT+C", cfg.Hotkeys.CompactSession);
        Assert.Equal("af_bella", cfg.Tts.Voice);
        Assert.Equal(1.2, cfg.Tts.Speed);
        Assert.False(cfg.Poe2.Enabled);
        Assert.Equal("C:/logs/Client.txt", cfg.Poe2.ClientLogPath);
        Assert.Equal(30, cfg.Memory.HistoryLimit);

        AppConfig reloaded = new ConfigLoader().Load(path);
        Assert.Equal("CTRL+ALT+C", reloaded.Hotkeys.CompactSession);
        Assert.Equal("Mic A", reloaded.Audio.InputDevice);
        Assert.Equal(300, reloaded.Audio.MinHoldMs);
        Assert.Equal("alt-model", reloaded.Llm.Model);
        Assert.Equal("af_bella", reloaded.Tts.Voice);
        Assert.Equal(1.2, reloaded.Tts.Speed);
        Assert.False(reloaded.Poe2.Enabled);
        Assert.Equal("C:/logs/Client.txt", reloaded.Poe2.ClientLogPath);
    }

    [Fact]
    public async Task Patch_preserves_explicit_compaction_settings_and_rejects_conflicts_without_changes()
    {
        using var temp = new TempDirectory();
        string path = temp.WriteFile(
            "config.toml",
            "[llm]\nmax_turns = 20\ncompact_at_turns = 12\nidle_reset_seconds = 600\ncompact_idle_seconds = 180\n");
        AppConfig cfg = new ConfigLoader().Load(path);
        var service = new ConfigService(path, cfg);

        await service.PatchAsync(new ConfigPatch { Llm = new LlmConfigPatch { MaxTurns = 15 } });
        Assert.Equal(12, cfg.Llm.CompactAtTurns);
        string text = File.ReadAllText(path);
        Assert.Contains("compact_at_turns = 12", text, StringComparison.Ordinal);
        Assert.Equal(12, new ConfigLoader().Load(path).Llm.CompactAtTurns);

        string before = File.ReadAllText(path);
        ConfigValidationException maxTurnsEx = await Assert.ThrowsAsync<ConfigValidationException>(
            () => service.PatchAsync(new ConfigPatch { Llm = new LlmConfigPatch { MaxTurns = 10 } }));
        Assert.Contains("compact_at_turns", maxTurnsEx.Message, StringComparison.Ordinal);
        Assert.Equal(15, cfg.Llm.MaxTurns);
        Assert.Equal(12, cfg.Llm.CompactAtTurns);
        Assert.Equal(before, File.ReadAllText(path));

        await service.PatchAsync(new ConfigPatch { Llm = new LlmConfigPatch { IdleResetSeconds = 0 } });
        Assert.Equal(0, cfg.Llm.IdleResetSeconds);
        Assert.Equal(180, cfg.Llm.CompactIdleSeconds);
        Assert.Contains("compact_idle_seconds = 180", File.ReadAllText(path), StringComparison.Ordinal);

        before = File.ReadAllText(path);
        ConfigValidationException idleEx = await Assert.ThrowsAsync<ConfigValidationException>(
            () => service.PatchAsync(new ConfigPatch { Llm = new LlmConfigPatch { IdleResetSeconds = 120 } }));
        Assert.Contains("compact_idle_seconds", idleEx.Message, StringComparison.Ordinal);
        Assert.Equal(0, cfg.Llm.IdleResetSeconds);
        Assert.Equal(180, cfg.Llm.CompactIdleSeconds);
        Assert.Equal(before, File.ReadAllText(path));
    }

    [Fact]
    public async Task Patch_max_turns_zero_keeps_explicit_compaction()
    {
        using var temp = new TempDirectory();
        string path = temp.WriteFile(
            "config.toml",
            "[llm]\nmax_turns = 20\ncompact_at_turns = 12\n");
        AppConfig cfg = new ConfigLoader().Load(path);
        var service = new ConfigService(path, cfg);

        await service.PatchAsync(new ConfigPatch { Llm = new LlmConfigPatch { MaxTurns = 0 } });

        Assert.Equal(0, cfg.Llm.MaxTurns);
        Assert.Equal(12, cfg.Llm.CompactAtTurns);
        string text = File.ReadAllText(path);
        Assert.Contains("compact_at_turns = 12", text, StringComparison.Ordinal);
        AppConfig reloaded = new ConfigLoader().Load(path);
        Assert.Equal(0, reloaded.Llm.MaxTurns);
        Assert.Equal(12, reloaded.Llm.CompactAtTurns);
    }

    [Fact]
    public async Task Patch_auto_scales_only_unset_compaction_keys_and_writes_derived_values()
    {
        using var temp = new TempDirectory();
        string path = temp.WriteFile(
            "config.toml",
            "[llm]\nmax_turns = 20\nidle_reset_seconds = 600\n");
        AppConfig cfg = new ConfigLoader().Load(path);
        var service = new ConfigService(path, cfg);

        await service.PatchAsync(new ConfigPatch
        {
            Llm = new LlmConfigPatch { MaxTurns = 10, IdleResetSeconds = 120 },
        });

        Assert.Equal(8, cfg.Llm.CompactAtTurns);
        Assert.Equal(60, cfg.Llm.CompactIdleSeconds);
        string text = File.ReadAllText(path);
        Assert.Contains("compact_at_turns = 8", text, StringComparison.Ordinal);
        Assert.Contains("compact_idle_seconds = 60", text, StringComparison.Ordinal);
        AppConfig reloaded = new ConfigLoader().Load(path);
        Assert.Equal(10, reloaded.Llm.MaxTurns);
        Assert.Equal(8, reloaded.Llm.CompactAtTurns);
        Assert.Equal(120, reloaded.Llm.IdleResetSeconds);
        Assert.Equal(60, reloaded.Llm.CompactIdleSeconds);

        path = temp.WriteFile("config.toml", "[llm]\nmax_turns = 20\n");
        cfg = new ConfigLoader().Load(path);
        service = new ConfigService(path, cfg);
        await service.PatchAsync(new ConfigPatch { Llm = new LlmConfigPatch { MaxTurns = 0 } });
        Assert.Equal(0, cfg.Llm.MaxTurns);
        Assert.Equal(16, cfg.Llm.CompactAtTurns);
        Assert.DoesNotContain("compact_at_turns", File.ReadAllText(path), StringComparison.Ordinal);
        AppConfig reloadedZero = new ConfigLoader().Load(path);
        Assert.Equal(16, reloadedZero.Llm.CompactAtTurns);
    }

    [Fact]
    public async Task Patch_conversation_hotkey_hot_reloads_persists_and_roundtrips()
    {
        using var temp = new TempDirectory();
        string path = temp.WriteFile("config.toml", "[hotkeys]\nconversation = \"F8\"\nptt_voice_only = \"\"\n");
        AppConfig cfg = new ConfigLoader().Load(path);
        var service = new ConfigService(path, cfg);

        ConfigPatchResult result = await service.PatchAsync(
            new ConfigPatch { Hotkeys = new HotkeysConfigPatch { Conversation = "F7" } });

        Assert.Empty(result.RestartRequired);
        Assert.Equal("F7", result.Config.Hotkeys.Conversation);
        Assert.Equal("F7", cfg.Hotkeys.Conversation);
        Assert.Equal("F7", service.GetView().Hotkeys.Conversation);
        Assert.Contains("conversation = \"F7\"", File.ReadAllText(path), StringComparison.Ordinal);

        AppConfig reloaded = new ConfigLoader().Load(path);
        Assert.Equal("F7", reloaded.Hotkeys.Conversation);
        Assert.Equal("", reloaded.Hotkeys.PttVoiceOnly);
    }

    [Fact]
    public async Task Patch_rejects_conversation_duplicate_binding_without_changes()
    {
        using var temp = new TempDirectory();
        const string original =
            "[hotkeys]\nconversation = \"F7\"\nptt_voice_only = \"F8\"\n";
        string path = temp.WriteFile("config.toml", original);
        AppConfig cfg = new ConfigLoader().Load(path);
        var service = new ConfigService(path, cfg);

        ConfigValidationException ex = await Assert.ThrowsAsync<ConfigValidationException>(
            () => service.PatchAsync(
                new ConfigPatch { Hotkeys = new HotkeysConfigPatch { Conversation = "F8" } }));

        Assert.Contains("duplicates", ex.Message, StringComparison.Ordinal);
        Assert.Equal("F7", cfg.Hotkeys.Conversation);
        Assert.Equal(original, File.ReadAllText(path));
    }

    [Fact]
    public async Task Patch_rejects_conflicting_hotkey_alias_and_leaves_file_and_memory_unchanged()
    {
        using var temp = new TempDirectory();
        const string original =
            "[hotkeys]\nptt_vision = \"F9\"\nstop_speaking = \"CTRL+SHIFT+X\"\n";
        string path = temp.WriteFile("config.toml", original);
        AppConfig cfg = new ConfigLoader().Load(path);
        var service = new ConfigService(path, cfg);

        ConfigValidationException ex = await Assert.ThrowsAsync<ConfigValidationException>(
            () => service.PatchAsync(new ConfigPatch
            {
                Hotkeys = new HotkeysConfigPatch { SnapVision = "CONTROL+SHIFT+X" },
            }));

        Assert.Contains("duplicates", ex.Message, StringComparison.Ordinal);
        Assert.Equal(original, File.ReadAllText(path));
        Assert.Equal("CTRL+F9", cfg.Hotkeys.SnapVision);
    }

    [Fact]
    public async Task Patch_rejects_invalid_hotkey_binding_with_field_prefix()
    {
        using var temp = new TempDirectory();
        const string original = "[hotkeys]\nptt_vision = \"F9\"\n";
        string path = temp.WriteFile("config.toml", original);
        AppConfig cfg = new ConfigLoader().Load(path);
        var service = new ConfigService(path, cfg);

        ConfigValidationException ex = await Assert.ThrowsAsync<ConfigValidationException>(
            () => service.PatchAsync(new ConfigPatch
            {
                Hotkeys = new HotkeysConfigPatch { PttClipboard = "F99" },
            }));

        Assert.Contains("hotkeys.ptt_clipboard: Unknown key name in hotkey binding: 'F99'", ex.Message, StringComparison.Ordinal);
        Assert.Equal(original, File.ReadAllText(path));
        Assert.Equal("", cfg.Hotkeys.PttClipboard);
    }

    [Theory]
    [InlineData("audio_chimes", "audio.chimes_volume")]
    [InlineData("audio_min_hold", "audio.min_hold_ms")]
    [InlineData("audio_max_record", "audio.max_record_s")]
    [InlineData("llm_max_turns", "llm.max_turns")]
    [InlineData("llm_compact_at", "llm.compact_at_turns")]
    [InlineData("llm_compact_idle", "llm.compact_idle_seconds")]
    [InlineData("llm_compact_timeout", "llm.compact_timeout_seconds")]
    [InlineData("llm_barge_wait", "llm.compact_barge_wait_ms")]
    [InlineData("memory_handoff_age", "memory.handoff_max_age_hours")]
    [InlineData("memory_history_limit", "memory.history_limit")]
    [InlineData("tts_speed_high", "tts.speed")]
    [InlineData("tts_speed_low", "tts.speed")]
    [InlineData("tts_speed_nan", "must be a finite number")]
    public async Task Patch_invalid_values_reject_entire_patch_without_memory_or_disk_changes(
        string caseName,
        string expectedFragment)
    {
        using var temp = new TempDirectory();
        const string original = "[tts]\nvoice = \"af_heart\"\n";
        string path = temp.WriteFile("config.toml", original);
        AppConfig cfg = new ConfigLoader().Load(path);
        var service = new ConfigService(path, cfg);

        ConfigPatch patch = BuildInvalidPatch(caseName);
        ConfigValidationException ex = await Assert.ThrowsAsync<ConfigValidationException>(() => service.PatchAsync(patch));

        Assert.Contains(expectedFragment, ex.Message, StringComparison.Ordinal);
        Assert.Equal("af_heart", cfg.Tts.Voice);
        Assert.Equal(1.08, cfg.Tts.Speed);
        Assert.Equal(original, File.ReadAllText(path));
    }

    [Fact]
    public async Task Patch_preserves_real_config_example_comments_and_formatting()
    {
        using var temp = new TempDirectory();
        string path = temp.Combine("config.toml");
        File.Copy(ConfigTestSupport.ExampleConfigPath, path);
        string original = File.ReadAllText(path)
            .Replace("model = \"gemini-4-neon-low\"", "model = \"gemini-4-neon\"", StringComparison.Ordinal);
        File.WriteAllText(path, original);
        AppConfig cfg = new ConfigLoader().Load(path);
        var service = new ConfigService(path, cfg);

        ConfigPatchResult result = await service.PatchAsync(new ConfigPatch
        {
            Hotkeys = new HotkeysConfigPatch { PttVision = "F11" },
            Audio = new AudioConfigPatch { ChimesVolume = 0.25 },
            Llm = new LlmConfigPatch { Effort = "high" },
            Tts = new TtsConfigPatch { Speed = 1.15 },
        });

        Assert.Empty(result.RestartRequired);
        string updated = File.ReadAllText(path);
        Assert.Equal(60, original.Count(static c => c == '#'));
        Assert.Equal(original.Count(static c => c == '#'), updated.Count(static c => c == '#'));

        string[] oldLines = original.Split('\n');
        string[] newLines = updated.Split('\n');
        Assert.Equal(oldLines.Length, newLines.Length);

        (string Prefix, string Replacement)[] modifications =
        [
            ("ptt_vision = ", "ptt_vision = \"F11\""),
            ("chimes_volume = ", "chimes_volume = 0.25"),
            ("effort = ", "effort = \"high\""),
            ("speed = ", "speed = 1.15"),
        ];

        var modifiedIndexes = new HashSet<int>();
        foreach ((string prefix, string replacement) in modifications)
        {
            int index = Array.FindIndex(oldLines, line => line.StartsWith(prefix, StringComparison.Ordinal));
            Assert.True(index >= 0, $"Missing line with prefix {prefix}");
            modifiedIndexes.Add(index);
            string expectedLine = ReplaceValueToken(oldLines[index], prefix, replacement);
            Assert.Equal(expectedLine, newLines[index]);
        }

        for (int i = 0; i < oldLines.Length; i++)
        {
            if (!modifiedIndexes.Contains(i))
            {
                Assert.Equal(oldLines[i], newLines[i]);
            }
        }

        Assert.Contains(
            "# Hold: Voice + Screenshot",
            newLines[Array.FindIndex(newLines, static line => line.StartsWith("ptt_vision = ", StringComparison.Ordinal))],
            StringComparison.Ordinal);
        Assert.Contains(
            "# Optional agy --effort override: none, low, medium, high, xhigh, max. Leave empty when the model already includes an effort suffix",
            newLines[Array.FindIndex(newLines, static line => line.StartsWith("effort = ", StringComparison.Ordinal))],
            StringComparison.Ordinal);

        AppConfig reloaded = new ConfigLoader().Load(path);
        Assert.Equal("F11", reloaded.Hotkeys.PttVision);
        Assert.Equal(0.25, reloaded.Audio.ChimesVolume);
        Assert.Equal("gemini-4-neon", reloaded.Llm.Model);
        Assert.Equal("high", reloaded.Llm.Effort);
        Assert.Equal(1.15, reloaded.Tts.Speed);
    }

    [Theory]
    [InlineData("\n")]
    [InlineData("\r\n")]
    public async Task Patch_inserts_missing_key_and_missing_table_without_losing_comments(string eol)
    {
        using var temp = new TempDirectory();
        string fixture = File.ReadAllText(ConfigTestSupport.FixturePath("Config", "commented_audio.toml"))
            .ReplaceLineEndings(eol);
        string path = temp.WriteFile("config.toml", fixture);
        AppConfig cfg = new ConfigLoader().Load(path);
        var service = new ConfigService(path, cfg);

        await service.PatchAsync(new ConfigPatch
        {
            Audio = new AudioConfigPatch { ChimesVolume = 0.2 },
            Tts = new TtsConfigPatch { Speed = 1.25 },
        });

        string text = File.ReadAllText(path);
        Assert.Contains("# top comment", text, StringComparison.Ordinal);
        Assert.Contains("# keep spacing", text, StringComparison.Ordinal);
        Assert.Contains("# between sections", text, StringComparison.Ordinal);
        Assert.Contains("chimes_volume = 0.2", text, StringComparison.Ordinal);
        Assert.DoesNotContain('\n', text.Replace(eol, string.Empty));
        if (eol == "\n")
        {
            Assert.DoesNotContain('\r', text);
        }

        string[] lines = text.Split(eol);
        int minHoldIndex = Array.FindIndex(lines, static line => line.StartsWith("min_hold_ms = ", StringComparison.Ordinal));
        int chimesIndex = Array.FindIndex(lines, static line => line.StartsWith("chimes_volume = ", StringComparison.Ordinal));
        int betweenIndex = Array.IndexOf(lines, "# between sections");
        int ttsIndex = Array.IndexOf(lines, "[tts]");
        Assert.True(minHoldIndex >= 0 && chimesIndex > minHoldIndex && betweenIndex > chimesIndex && ttsIndex > betweenIndex);

        AppConfig reloaded = new ConfigLoader().Load(path);
        Assert.Equal(250, reloaded.Audio.MinHoldMs);
        Assert.Equal(0.2, reloaded.Audio.ChimesVolume);
        Assert.Equal(1.25, reloaded.Tts.Speed);
        Assert.True(reloaded.Poe2.Enabled);
    }

    [Fact]
    public async Task Patch_missing_config_file_creates_file_and_cleans_temp_files()
    {
        using var temp = new TempDirectory();
        string path = temp.Combine("config.toml");
        var cfg = new AppConfig();
        var service = new ConfigService(path, cfg);

        await service.PatchAsync(new ConfigPatch { Tts = new TtsConfigPatch { Speed = 1.3 } });

        Assert.True(File.Exists(path));
        Assert.Single(Directory.GetFiles(temp.Root));
        AppConfig reloaded = new ConfigLoader().Load(path);
        Assert.Equal(1.3, reloaded.Tts.Speed);
        Assert.Equal(1.3, cfg.Tts.Speed);
    }

    [Fact]
    public async Task Patch_quotes_and_escapes_string_values_and_roundtrips()
    {
        using var temp = new TempDirectory();
        string path = temp.WriteFile("config.toml", "[audio]\ninput_device = \"\"\n");
        AppConfig cfg = new ConfigLoader().Load(path);
        var service = new ConfigService(path, cfg);
        const string value = "Mic \"Pro\" \\ Path";

        await service.PatchAsync(new ConfigPatch { Audio = new AudioConfigPatch { InputDevice = value } });

        string text = File.ReadAllText(path);
        Assert.Contains("input_device = \"Mic \\\"Pro\\\" \\\\ Path\"", text, StringComparison.Ordinal);
        AppConfig reloaded = new ConfigLoader().Load(path);
        Assert.Equal(value, reloaded.Audio.InputDevice);
        Assert.Equal(value, cfg.Audio.InputDevice);
    }

    [Fact]
    public async Task Patch_write_failure_leaves_memory_and_file_unchanged()
    {
        using var temp = new TempDirectory();
        const string original = "[tts]\nspeed = 1.08\n";
        string path = temp.WriteFile("config.toml", original);
        AppConfig cfg = new ConfigLoader().Load(path);
        var store = new ThrowingFileStore();
        var service = new ConfigService(path, cfg, store);

        await Assert.ThrowsAsync<IOException>(
            () => service.PatchAsync(new ConfigPatch { Tts = new TtsConfigPatch { Speed = 1.5 } }));

        Assert.Equal(1, store.CallCount);
        Assert.Equal(1.08, cfg.Tts.Speed);
        Assert.Equal(original, File.ReadAllText(path));
    }

    [Fact]
    public async Task Patch_rejects_null_with_config_validation_exception()
    {
        using var temp = new TempDirectory();
        var service = new ConfigService(temp.Combine("config.toml"), new AppConfig());

        await Assert.ThrowsAsync<ConfigValidationException>(() => service.PatchAsync(null!));
    }

    private static ConfigPatch BuildInvalidPatch(string caseName)
    {
        return caseName switch
        {
            "audio_chimes" => new ConfigPatch
            {
                Audio = new AudioConfigPatch { ChimesVolume = 1.5 },
                Tts = new TtsConfigPatch { Voice = "af_bella" },
            },
            "audio_min_hold" => new ConfigPatch
            {
                Audio = new AudioConfigPatch { MinHoldMs = 49 },
                Tts = new TtsConfigPatch { Voice = "af_bella" },
            },
            "audio_max_record" => new ConfigPatch
            {
                Audio = new AudioConfigPatch { MaxRecordS = 0 },
                Tts = new TtsConfigPatch { Voice = "af_bella" },
            },
            "llm_max_turns" => new ConfigPatch
            {
                Llm = new LlmConfigPatch { MaxTurns = -1 },
                Tts = new TtsConfigPatch { Voice = "af_bella" },
            },
            "llm_compact_at" => new ConfigPatch
            {
                Llm = new LlmConfigPatch { CompactAtTurns = 1 },
                Tts = new TtsConfigPatch { Voice = "af_bella" },
            },
            "llm_compact_idle" => new ConfigPatch
            {
                Llm = new LlmConfigPatch { CompactIdleSeconds = -1 },
                Tts = new TtsConfigPatch { Voice = "af_bella" },
            },
            "llm_compact_timeout" => new ConfigPatch
            {
                Llm = new LlmConfigPatch { CompactTimeoutSeconds = 4 },
                Tts = new TtsConfigPatch { Voice = "af_bella" },
            },
            "llm_barge_wait" => new ConfigPatch
            {
                Llm = new LlmConfigPatch { CompactBargeWaitMs = 10001 },
                Tts = new TtsConfigPatch { Voice = "af_bella" },
            },
            "memory_handoff_age" => new ConfigPatch
            {
                Memory = new MemoryConfigPatch { HandoffMaxAgeHours = 0 },
                Tts = new TtsConfigPatch { Voice = "af_bella" },
            },
            "memory_history_limit" => new ConfigPatch
            {
                Memory = new MemoryConfigPatch { HistoryLimit = 501 },
                Tts = new TtsConfigPatch { Voice = "af_bella" },
            },
            "tts_speed_high" => new ConfigPatch
            {
                Tts = new TtsConfigPatch { Voice = "af_bella", Speed = 3.0 },
            },
            "tts_speed_low" => new ConfigPatch
            {
                Tts = new TtsConfigPatch { Voice = "af_bella", Speed = 0.2 },
            },
            "tts_speed_nan" => new ConfigPatch
            {
                Tts = new TtsConfigPatch { Voice = "af_bella", Speed = double.NaN },
            },
            _ => throw new ArgumentOutOfRangeException(nameof(caseName), caseName, "Unknown test case."),
        };
    }

    private static string ReplaceValueToken(string oldLine, string prefix, string replacement)
    {
        string valueText = replacement[prefix.Length..];
        if (oldLine.Length > prefix.Length && oldLine[prefix.Length] == '"')
        {
            int valueEnd = oldLine.IndexOf('"', prefix.Length + 1);
            if (valueEnd >= 0)
            {
                return oldLine[..prefix.Length] + valueText + oldLine[(valueEnd + 1)..];
            }
        }

        int end = prefix.Length;
        while (end < oldLine.Length && !char.IsWhiteSpace(oldLine[end]) && oldLine[end] != '#')
        {
            end++;
        }

        return oldLine[..prefix.Length] + valueText + oldLine[end..];
    }

    private sealed class ThrowingFileStore : IAtomicFileStore
    {
        public int CallCount { get; private set; }

        public void WriteText(string path, string content)
        {
            CallCount++;
            throw new IOException("disk full");
        }
    }
}
