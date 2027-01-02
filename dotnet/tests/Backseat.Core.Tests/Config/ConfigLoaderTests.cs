using Backseat.Core.Config;
using Backseat.Core.Contracts;
using Backseat.Core.Tests.Infrastructure;
using Xunit;

namespace Backseat.Core.Tests.Config;

public sealed class ConfigLoaderTests
{
    [Fact]
    public void Load_example_config_matches_python_reference()
    {
        AppConfig cfg = new ConfigLoader().Load(ConfigTestSupport.ExampleConfigPath);

        Assert.Equal("F9", cfg.Hotkeys.PttVision);
        Assert.Equal("", cfg.Hotkeys.PttClipboard);
        Assert.Equal("", cfg.Hotkeys.PttVoiceOnly);
        Assert.Equal("F8", cfg.Hotkeys.Conversation);
        Assert.Equal("CTRL+F9", cfg.Hotkeys.SnapVision);
        Assert.Equal(50, cfg.Hotkeys.PollHz);
        Assert.Equal("", cfg.Hotkeys.CompactSession);
        Assert.Equal(250, cfg.Audio.MinHoldMs);
        Assert.Equal(1600, cfg.Screen.MaxWidth);
        Assert.Equal("jpeg", cfg.Screen.Format);
        Assert.Equal(85, cfg.Screen.Quality);
        Assert.Equal(10, cfg.Screen.MaxStagedClips);
        Assert.Equal("cuda", cfg.Stt.Device);
        Assert.Equal("af_heart", cfg.Tts.Voice);
        Assert.Equal(1.08, cfg.Tts.Speed);
        Assert.Equal("agy", cfg.Llm.Backend);
        Assert.Equal("gemini-4-neon-low", cfg.Llm.Model);
        Assert.Equal(20, cfg.Llm.MaxTurns);
        Assert.Equal(600, cfg.Llm.IdleResetSeconds);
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
        GameProfile poe2 = cfg.Profiles["poe2"];
        Assert.Equal("Path of Exile 2", poe2.DisplayName);
        Assert.Equal(
            Path.GetFullPath(Path.Combine(ConfigTestSupport.RepoRoot, "profiles", "poe2.md")),
            poe2.PromptFile);
        Assert.Equal(
            Path.GetFullPath(Path.Combine(ConfigTestSupport.RepoRoot, "profiles", "poe2_character.json")),
            poe2.CharacterFile);
        Assert.Equal(
            Path.GetFullPath(Path.Combine(ConfigTestSupport.RepoRoot, "profiles", "poe2_handoff.md")),
            poe2.HandoffFile);
        Assert.Equal("poe2", poe2.MemorySchema);
        Assert.Equal("generic", cfg.Profiles["general"].MemorySchema);

        string prompt = poe2.EffectiveSystemPrompt();
        Assert.Contains("Path of Exile 2", prompt, StringComparison.Ordinal);
        Assert.Contains("search_web", prompt, StringComparison.Ordinal);
    }

    [Fact]
    public void Load_missing_config_auto_copies_example_byte_for_byte()
    {
        using var temp = new TempDirectory();
        string example = Path.Combine(temp.Root, "config.example.toml");
        File.Copy(ConfigTestSupport.ExampleConfigPath, example);
        string target = Path.Combine(temp.Root, "config.toml");

        AppConfig cfg = new ConfigLoader().Load(target);

        Assert.True(File.Exists(target));
        Assert.Equal(File.ReadAllBytes(example), File.ReadAllBytes(target));
        Assert.Equal("poe2", cfg.ActiveProfileKey);
        Assert.Equal("CTRL+F9", cfg.Hotkeys.SnapVision);
    }

    [Fact]
    public void Load_migrates_legacy_compact_timeout_default_to_60_and_preserves_explicit_values()
    {
        using var temp = new TempDirectory();
        string legacyPath = temp.WriteFile("legacy.toml", "[llm]\ncompact_timeout_seconds = 20\n");
        AppConfig legacy = new ConfigLoader().Load(legacyPath);
        Assert.Equal(60, legacy.Llm.CompactTimeoutSeconds);

        string customPath = temp.WriteFile("custom.toml", "[llm]\ncompact_timeout_seconds = 45\n");
        AppConfig custom = new ConfigLoader().Load(customPath);
        Assert.Equal(45, custom.Llm.CompactTimeoutSeconds);
    }

    [Fact]
    public void Load_missing_config_without_example_returns_defaults_and_does_not_write()
    {
        using var temp = new TempDirectory();
        string target = Path.Combine(temp.Root, "config.toml");

        AppConfig cfg = new ConfigLoader().Load(target);

        Assert.False(File.Exists(target));
        Assert.Equal("F9", cfg.Hotkeys.PttVision);
        Assert.Equal("poe2", cfg.ActiveProfileKey);
        Assert.Equal(2, cfg.Profiles.Count);
    }

    [Fact]
    public void Load_missing_config_with_create_if_missing_false_returns_defaults_even_when_example_exists()
    {
        using var temp = new TempDirectory();
        string example = Path.Combine(temp.Root, "config.example.toml");
        File.Copy(ConfigTestSupport.ExampleConfigPath, example);
        string target = Path.Combine(temp.Root, "config.toml");

        AppConfig cfg = new ConfigLoader().Load(target, createIfMissing: false);

        Assert.False(File.Exists(target));
        Assert.Equal("F9", cfg.Hotkeys.PttVision);
        Assert.Equal("poe2", cfg.ActiveProfileKey);
    }

    [Fact]
    public void Load_wrong_value_type_is_a_clear_error()
    {
        using var temp = new TempDirectory();
        string path = temp.WriteFile("config.toml", "[llm]\nturn_timeout_seconds = \"45\"\n");

        ConfigValidationException ex = Assert.Throws<ConfigValidationException>(() => new ConfigLoader().Load(path));
        Assert.Equal("[llm].turn_timeout_seconds must be int, got str '45'", ex.Message);
    }

    [Fact]
    public void Load_bool_is_not_accepted_as_number_and_string_is_not_accepted_as_bool()
    {
        using var temp = new TempDirectory();
        string path = temp.WriteFile("config.toml", "[audio]\nmin_hold_ms = true\n");
        ConfigValidationException numberEx = Assert.Throws<ConfigValidationException>(() => new ConfigLoader().Load(path));
        Assert.Equal("[audio].min_hold_ms must be int, got bool True", numberEx.Message);

        path = temp.WriteFile("config.toml", "[screen]\ncapture_active_monitor = \"false\"\n");
        ConfigValidationException boolEx = Assert.Throws<ConfigValidationException>(() => new ConfigLoader().Load(path));
        Assert.Equal("[screen].capture_active_monitor must be bool, got str 'false'", boolEx.Message);
    }

    [Fact]
    public void Load_accepts_int_for_float_field()
    {
        using var temp = new TempDirectory();
        string path = temp.WriteFile("config.toml", "[tts]\nspeed = 1\n");

        AppConfig cfg = new ConfigLoader().Load(path);

        Assert.Equal(1.0, cfg.Tts.Speed);
    }

    [Fact]
    public void Load_logs_unknown_key_and_ignores_it()
    {
        using var temp = new TempDirectory();
        string path = temp.WriteFile("config.toml", "[hotkeys]\nptt_vison = \"F8\"\n");
        var logger = new RecordingLogger();

        AppConfig cfg = new ConfigLoader(logger).Load(path);

        Assert.Equal("F9", cfg.Hotkeys.PttVision);
        Assert.Contains(logger.Messages, static message => message.Contains("ptt_vison", StringComparison.Ordinal));
        Assert.Contains(
            logger.Messages,
            static message => message.Contains("Ignoring unknown config key [hotkeys].ptt_vison", StringComparison.Ordinal));
    }

    [Fact]
    public void Load_ignores_unknown_top_level_section()
    {
        using var temp = new TempDirectory();
        string path = temp.WriteFile("config.toml", "[mystery]\nvalue = 1\n");

        AppConfig cfg = new ConfigLoader().Load(path);

        Assert.Equal("poe2", cfg.ActiveProfileKey);
    }

    [Fact]
    public void Load_rejects_non_table_section()
    {
        using var temp = new TempDirectory();
        string path = temp.WriteFile("config.toml", "llm = 5\n");

        ConfigValidationException ex = Assert.Throws<ConfigValidationException>(() => new ConfigLoader().Load(path));
        Assert.Equal("[llm] must be a table", ex.Message);
    }

    [Fact]
    public void Load_rejects_invalid_hotkey_binding()
    {
        using var temp = new TempDirectory();
        string path = temp.WriteFile("config.toml", "[hotkeys]\nptt_vision = \"F99\"\n");

        ConfigValidationException ex = Assert.Throws<ConfigValidationException>(() => new ConfigLoader().Load(path));
        Assert.Contains("F99", ex.Message, StringComparison.Ordinal);
        Assert.Contains("hotkeys.ptt_vision", ex.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void Load_rejects_conflicting_hotkeys_and_modifier_only()
    {
        using var temp = new TempDirectory();
        string path = temp.WriteFile("config.toml", "[hotkeys]\nptt_vision = \"F9\"\nptt_clipboard = \"F9\"\n");
        ConfigValidationException duplicate = Assert.Throws<ConfigValidationException>(() => new ConfigLoader().Load(path));
        Assert.Contains("duplicates", duplicate.Message, StringComparison.Ordinal);

        path = temp.WriteFile(
            "config.toml",
            "[hotkeys]\nptt_vision = \"F9\"\nstop_speaking = \"CTRL+SHIFT+X\"\nsnap_vision = \"CONTROL+SHIFT+X\"\n");
        ConfigValidationException alias = Assert.Throws<ConfigValidationException>(() => new ConfigLoader().Load(path));
        Assert.Contains("duplicates", alias.Message, StringComparison.Ordinal);

        path = temp.WriteFile("config.toml", "[hotkeys]\nptt_vision = \"CTRL\"\n");
        ConfigValidationException modifier = Assert.Throws<ConfigValidationException>(() => new ConfigLoader().Load(path));
        Assert.Contains("Modifier-only", modifier.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void Load_allows_empty_optional_hotkeys()
    {
        using var temp = new TempDirectory();
        string path = temp.WriteFile("config.toml", "[hotkeys]\nptt_voice_only = \"\"\ncompact_session = \"\"\n");

        AppConfig cfg = new ConfigLoader().Load(path);

        Assert.Equal("", cfg.Hotkeys.PttVoiceOnly);
        Assert.Equal("", cfg.Hotkeys.CompactSession);
    }

    [Fact]
    public void Load_conversation_hotkey_and_defaults_to_f8_when_absent()
    {
        using var temp = new TempDirectory();
        string path = temp.WriteFile("config.toml", "[hotkeys]\nptt_voice_only = \"\"\n");
        AppConfig cfg = new ConfigLoader().Load(path);
        Assert.Equal("F8", cfg.Hotkeys.Conversation);

        path = temp.WriteFile("config.toml", "[hotkeys]\nconversation = \"F7\"\n");
        cfg = new ConfigLoader().Load(path);
        Assert.Equal("F7", cfg.Hotkeys.Conversation);

        path = temp.WriteFile("config.toml", "[hotkeys]\nconversation = \"\"\n");
        cfg = new ConfigLoader().Load(path);
        Assert.Equal("", cfg.Hotkeys.Conversation);
    }

    [Fact]
    public void Load_legacy_voice_only_binding_disables_default_conversation_without_error()
    {
        using var temp = new TempDirectory();
        string path = temp.WriteFile("config.toml", "[hotkeys]\nptt_voice_only = \"F8\"\n");
        var logger = new RecordingLogger();

        AppConfig cfg = new ConfigLoader(logger).Load(path);

        Assert.Equal("F8", cfg.Hotkeys.PttVoiceOnly);
        Assert.Equal("", cfg.Hotkeys.Conversation);
        Assert.Contains(
            logger.Messages,
            static message => message.Contains("hotkeys.conversation defaulted to ''", StringComparison.Ordinal)
                && message.Contains("ptt_voice_only", StringComparison.Ordinal));
    }

    [Fact]
    public void Load_legacy_guard_covers_any_explicit_binding_but_ignores_unknown_keys()
    {
        using var temp = new TempDirectory();
        string path = temp.WriteFile("config.toml", "[hotkeys]\nptt_vision = \"F8\"\n");
        var logger = new RecordingLogger();

        AppConfig cfg = new ConfigLoader(logger).Load(path);
        Assert.Equal("", cfg.Hotkeys.Conversation);
        Assert.Contains(logger.Messages, static message => message.Contains("ptt_vision", StringComparison.Ordinal));

        path = temp.WriteFile("config.toml", "[hotkeys]\nptt_vison = \"F8\"\n");
        logger = new RecordingLogger();
        cfg = new ConfigLoader(logger).Load(path);
        Assert.Equal("F8", cfg.Hotkeys.Conversation);
        Assert.DoesNotContain(
            logger.Messages,
            static message => message.Contains("hotkeys.conversation defaulted to ''", StringComparison.Ordinal));
    }

    [Fact]
    public void Load_explicit_duplicate_conversation_binding_is_rejected()
    {
        using var temp = new TempDirectory();
        string path = temp.WriteFile(
            "config.toml",
            "[hotkeys]\nconversation = \"F8\"\nptt_voice_only = \"F8\"\n");

        ConfigValidationException ex = Assert.Throws<ConfigValidationException>(() => new ConfigLoader().Load(path));
        Assert.Contains("duplicates", ex.Message, StringComparison.Ordinal);
        Assert.Contains("hotkeys.conversation", ex.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void Load_compact_session_hotkey_and_rejects_unknown_token()
    {
        using var temp = new TempDirectory();
        string path = temp.WriteFile("config.toml", "[hotkeys]\ncompact_session = \"CTRL+ALT+C\"\n");
        AppConfig cfg = new ConfigLoader().Load(path);
        Assert.Equal("CTRL+ALT+C", cfg.Hotkeys.CompactSession);

        path = temp.WriteFile("config.toml", "[hotkeys]\ncompact_session = \"NOTAKEY+C\"\n");
        ConfigValidationException ex = Assert.Throws<ConfigValidationException>(() => new ConfigLoader().Load(path));
        Assert.Contains("compact_session", ex.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void Load_profile_prompt_file_reloads_from_disk()
    {
        using var temp = new TempDirectory();
        string mdPath = temp.WriteFile("profiles/elden.md", "# Elden Ring\nStrength build.");
        string path = temp.WriteFile(
            "config.toml",
            "[profiles]\nactive = \"elden\"\n\n[profiles.elden]\ndisplay_name = \"Elden Ring\"\nprompt_file = \"profiles/elden.md\"\n");

        AppConfig cfg = new ConfigLoader().Load(path);
        GameProfile profile = cfg.ActiveProfile();
        Assert.Equal("# Elden Ring\nStrength build.", profile.EffectiveSystemPrompt());

        File.WriteAllText(mdPath, "# Elden Ring\nDexterity bleed build.");
        Assert.Equal("# Elden Ring\nDexterity bleed build.", profile.EffectiveSystemPrompt());
    }

    [Fact]
    public void Load_profile_prompt_file_combines_with_inline_and_falls_back_when_missing()
    {
        using var temp = new TempDirectory();
        string mdPath = temp.WriteFile("notes.md", "Build: Lightning Arrow.");
        string path = temp.WriteFile(
            "config.toml",
            "[profiles]\nactive = \"poe2\"\n\n[profiles.poe2]\ndisplay_name = \"PoE2\"\nsystem_prompt = \"Be brief.\"\nprompt_file = \"notes.md\"\n");
        var logger = new RecordingLogger();

        AppConfig cfg = new ConfigLoader().Load(path);
        Assert.Equal("Be brief.\n\nBuild: Lightning Arrow.", cfg.ActiveProfile().EffectiveSystemPrompt());

        File.Delete(mdPath);
        Assert.Equal("Be brief.", cfg.ActiveProfile().EffectiveSystemPrompt(logger));
        Assert.Contains(logger.Messages, static message => message.Contains("prompt_file", StringComparison.Ordinal));
    }

    [Fact]
    public void Load_profile_prompt_file_wrong_type_is_rejected()
    {
        using var temp = new TempDirectory();
        string path = temp.WriteFile("config.toml", "[profiles.poe2]\nprompt_file = 123\n");

        ConfigValidationException ex = Assert.Throws<ConfigValidationException>(() => new ConfigLoader().Load(path));
        Assert.Contains("prompt_file", ex.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void Load_profile_memory_files_derive_defaults_and_support_explicit_disable()
    {
        using var temp = new TempDirectory();
        string path = temp.WriteFile(
            "config.toml",
            "[profiles]\nactive = \"poe2\"\n\n"
            + "[profiles.poe2]\ndisplay_name = \"Path of Exile 2\"\n\n"
            + "[profiles.elden]\ndisplay_name = \"Elden Ring\"\n"
            + "character_file = \"\"\n"
            + "handoff_file = \"state/elden_handoff.md\"\n"
            + "memory_schema = \"generic\"\n");

        AppConfig cfg = new ConfigLoader().Load(path);

        GameProfile poe2 = cfg.Profiles["poe2"];
        Assert.Equal(
            Path.GetFullPath(Path.Combine(temp.Root, "profiles", "poe2_character.json")),
            poe2.CharacterFile);
        Assert.Equal(
            Path.GetFullPath(Path.Combine(temp.Root, "profiles", "poe2_handoff.md")),
            poe2.HandoffFile);
        Assert.Equal("poe2", poe2.MemorySchema);

        GameProfile elden = cfg.Profiles["elden"];
        Assert.Equal("", elden.CharacterFile);
        Assert.Equal(
            Path.GetFullPath(Path.Combine(temp.Root, "state", "elden_handoff.md")),
            elden.HandoffFile);
        Assert.Equal("generic", elden.MemorySchema);
    }

    [Fact]
    public void Load_profile_memory_schema_derives_by_key_and_rejects_unknown_value()
    {
        using var temp = new TempDirectory();
        string path = temp.WriteFile(
            "config.toml",
            "[profiles]\nactive = \"elden\"\n\n[profiles.elden]\ndisplay_name = \"Elden Ring\"\n");
        Assert.Equal("generic", new ConfigLoader().Load(path).Profiles["elden"].MemorySchema);

        path = temp.WriteFile(
            "config.toml",
            "[profiles]\nactive = \"poe2\"\n\n[profiles.poe2]\ndisplay_name = \"PoE2\"\n");
        Assert.Equal("poe2", new ConfigLoader().Load(path).Profiles["poe2"].MemorySchema);

        path = temp.WriteFile(
            "config.toml",
            "[profiles.poe2]\ndisplay_name = \"PoE2\"\nmemory_schema = \"dnd\"\n");
        ConfigValidationException ex = Assert.Throws<ConfigValidationException>(() => new ConfigLoader().Load(path));
        Assert.Contains("memory_schema", ex.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void Load_without_profiles_uses_builtin_default_profiles()
    {
        using var temp = new TempDirectory();
        string path = temp.WriteFile("config.toml", "[llm]\nmax_turns = 20\n");

        AppConfig cfg = new ConfigLoader().Load(path);

        Assert.Equal(["poe2", "general"], cfg.Profiles.Keys);
        Assert.Equal("poe2", cfg.ActiveProfileKey);
        Assert.Equal(PromptDefaults.Poe2, cfg.Profiles["poe2"].SystemPrompt);
        Assert.Equal(PromptDefaults.General, cfg.Profiles["general"].SystemPrompt);
    }

    [Fact]
    public void Load_legacy_max_turns_and_idle_reset_are_scaled()
    {
        using var temp = new TempDirectory();
        string path = temp.WriteFile(
            "config.toml",
            File.ReadAllText(ConfigTestSupport.FixturePath("Config", "legacy_compaction.toml")));
        AppConfig cfg = new ConfigLoader().Load(path);
        Assert.Equal(10, cfg.Llm.MaxTurns);
        Assert.Equal(8, cfg.Llm.CompactAtTurns);
        Assert.Equal(120, cfg.Llm.IdleResetSeconds);
        Assert.Equal(60, cfg.Llm.CompactIdleSeconds);

        path = temp.WriteFile("config.toml", "[llm]\nmax_turns = 3\n");
        cfg = new ConfigLoader().Load(path);
        Assert.Equal(3, cfg.Llm.MaxTurns);
        Assert.Equal(2, cfg.Llm.CompactAtTurns);

        path = temp.WriteFile("config.toml", "[llm]\nmax_turns = 0\nidle_reset_seconds = 0\n");
        cfg = new ConfigLoader().Load(path);
        Assert.Equal(0, cfg.Llm.MaxTurns);
        Assert.Equal(16, cfg.Llm.CompactAtTurns);
        Assert.Equal(0, cfg.Llm.CompactIdleSeconds);
    }

    [Fact]
    public void Load_explicit_bad_compact_values_are_not_scaled()
    {
        using var temp = new TempDirectory();
        string path = temp.WriteFile("config.toml", "[llm]\nmax_turns = 10\ncompact_at_turns = 10\n");
        ConfigValidationException first = Assert.Throws<ConfigValidationException>(() => new ConfigLoader().Load(path));
        Assert.Contains("compact_at_turns", first.Message, StringComparison.Ordinal);

        path = temp.WriteFile("config.toml", "[llm]\nidle_reset_seconds = 120\ncompact_idle_seconds = 200\n");
        ConfigValidationException second = Assert.Throws<ConfigValidationException>(() => new ConfigLoader().Load(path));
        Assert.Contains("compact_idle_seconds", second.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void Load_allows_max_turns_one_and_two_and_rejects_three_equal_to_compact()
    {
        using var temp = new TempDirectory();
        foreach (int turns in new[] { 1, 2 })
        {
            string path = temp.WriteFile("config.toml", $"[llm]\nmax_turns = {turns}\n");
            AppConfig cfg = new ConfigLoader().Load(path);
            Assert.Equal(turns, cfg.Llm.MaxTurns);
            ConfigValidator.ValidateConfig(cfg);
        }

        string badPath = temp.WriteFile("config.toml", "[llm]\nmax_turns = 3\ncompact_at_turns = 3\n");
        ConfigValidationException ex = Assert.Throws<ConfigValidationException>(() => new ConfigLoader().Load(badPath));
        Assert.Contains("compact_at_turns", ex.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void Load_rejects_malformed_toml()
    {
        using var temp = new TempDirectory();
        string path = temp.WriteFile("config.toml", "[llm\nmax_turns = 20\n");

        ConfigValidationException ex = Assert.ThrowsAny<ConfigValidationException>(() => new ConfigLoader().Load(path));
        Assert.Contains("Invalid TOML", ex.Message, StringComparison.Ordinal);
    }
}
