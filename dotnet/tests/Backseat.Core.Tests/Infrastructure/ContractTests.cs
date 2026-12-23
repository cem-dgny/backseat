using Backseat.Core.Contracts;
using Xunit;

namespace Backseat.Core.Tests.Infrastructure;

public sealed class ContractTests
{
    [Fact]
    public void Default_profiles_and_profile_helpers_match_python()
    {
        var cfg = new AppConfig();

        Assert.Equal(
            "Path of Exile 2, PoE2, Exalted Orb, Divine Orb, Chaos Orb, Vaal, Spirit, DPS",
            cfg.Profiles["poe2"].WhisperPrompt);
        Assert.Equal(
            "gaming, boss, build, loadout, HUD, quest, inventory, DPS",
            cfg.Profiles["general"].WhisperPrompt);
        Assert.Equal(PromptDefaults.Poe2, cfg.Profiles["poe2"].SystemPrompt);
        Assert.Equal(PromptDefaults.General, cfg.Profiles["general"].SystemPrompt);

        GameProfile active = cfg.ActiveProfile();
        Assert.Equal("poe2", active.Key);
        Assert.Equal("general", cfg.CycleProfile().Key);
        Assert.Equal("general", cfg.ActiveProfileKey);
        Assert.Equal("poe2", cfg.CycleProfile().Key);

        cfg.ActiveProfileKey = "missing";
        Assert.Equal("poe2", cfg.ActiveProfile().Key);
    }

    [Fact]
    public void EffectiveSystemPrompt_reads_files_fresh_from_disk()
    {
        using var temp = new TempDirectory();
        string promptPath = temp.WriteFile("profiles/poe2.md", "  Prompt from file  \n");
        string gearPath = temp.WriteFile("profiles/poe2_gear.md", "  Gear from file  \n");
        var profile = new GameProfile("poe2", "Path of Exile 2")
        {
            SystemPrompt = " Inline prompt ",
            PromptFile = promptPath,
            GearFile = gearPath,
        };

        Assert.Equal(
            "Inline prompt\n\nPrompt from file\n\nGear from file",
            profile.EffectiveSystemPrompt());

        temp.WriteFile("profiles/poe2.md", "Updated prompt\n");
        temp.WriteFile("profiles/poe2_gear.md", "Updated gear\n");
        Assert.Equal(
            "Inline prompt\n\nUpdated prompt\n\nUpdated gear",
            profile.EffectiveSystemPrompt());

        File.Delete(gearPath);
        Assert.Equal("Inline prompt\n\nUpdated prompt", profile.EffectiveSystemPrompt());
    }

    [Fact]
    public void EffectiveSystemPrompt_falls_back_to_general_prompt()
    {
        using var temp = new TempDirectory();
        var profile = new GameProfile("general", "General Gaming")
        {
            PromptFile = temp.Combine("missing.md"),
            GearFile = temp.Combine("missing_gear.md"),
        };

        Assert.Equal(PromptDefaults.General, profile.EffectiveSystemPrompt());
    }

    [Fact]
    public void Memory_error_codes_map_to_exact_exit_codes_and_http_statuses()
    {
        (string Code, int Exit, int Http)[] expected =
        [
            ("invalid_json", 2, 400),
            ("bad_inbox_path", 2, 400),
            ("validation_error", 2, 422),
            ("needs_confirmation", 3, 409),
            ("not_applicable", 4, 412),
            ("clipboard_unavailable", 4, 412),
            ("profile_mismatch", 4, 412),
            ("unknown_session", 4, 412),
            ("busy", 4, 409),
            ("forbidden", 4, 403),
            ("history_conflict", 4, 409),
            ("history_pruned", 4, 409),
            ("unauthorized", 5, 401),
            ("unreachable", 5, 503),
            ("timeout", 5, 504),
            ("owner_locked", 6, 423),
            ("io_error", 7, 500),
            ("internal_error", 1, 500),
            ("unknown_code", 1, 500),
        ];

        foreach ((string code, int exit, int http) in expected)
        {
            Assert.Equal(exit, MemoryErrorMap.ExitCodeFor(code));
            Assert.Equal(http, MemoryErrorMap.HttpStatusFor(code));
            var error = new MemoryOpError(code, "message", "hint");
            Assert.Equal(exit, error.ExitCode);
            Assert.Equal(http, error.HttpStatus);
            Assert.Equal("message", error.Message);
            Assert.Equal("hint", error.Hint);
        }
    }

    [Fact]
    public void Dto_defaults_match_python_models()
    {
        var turn = new TurnRecord();
        Assert.Equal("", turn.TurnId);
        Assert.Equal("", turn.Question);
        Assert.Equal("", turn.Answer);
        Assert.Equal(PttMode.Vision, turn.Mode);
        Assert.Empty(turn.Attachments);
        Assert.Empty(turn.ToolSteps);
        Assert.Null(turn.SttMs);
        Assert.Null(turn.TtftMs);
        Assert.Null(turn.TtsMs);
        Assert.Null(turn.TotalMs);
        Assert.Equal("", turn.Model);
        Assert.Equal("thinking", turn.Status);
        Assert.Null(turn.ErrorMessage);
        Assert.Empty(turn.MemoryChanges);

        var state = new CompactionState();
        Assert.Equal("idle", state.Status);
        Assert.Null(state.Reason);
        Assert.Null(state.StartedAt);
        Assert.Null(state.LastCompletedAt);
        Assert.Null(state.LastOutcome);
        Assert.Null(state.LastError);
        Assert.Equal(16, state.AutoAtTurns);

        var handoff = new Handoff();
        Assert.Equal(CompactionReason.Manual, handoff.Reason);
        Assert.Equal(0, handoff.TurnsSummarized);
        Assert.Equal("", handoff.Character);
        Assert.Empty(handoff.CurrentGoal);
        Assert.Empty(handoff.RecentDecisions);
        Assert.Empty(handoff.OpenQuestions);
        Assert.Empty(handoff.ActiveWarnings);
        Assert.False(handoff.Stale);

        var view = new ConfigView();
        Assert.Equal("F9", view.Hotkeys.PttVision);
        Assert.Equal("", view.Hotkeys.PttVoiceOnly);
        Assert.Equal(0.15, view.Audio.ChimesVolume);
        Assert.Equal(1600, view.Screen.MaxWidth);
        Assert.Equal(1, new SttConfig().BeamSize);
        Assert.Equal("int8", new SttConfigView().ComputeType);
        Assert.Equal(1.08, view.Tts.Speed);
        Assert.Equal("gemini-4-neon-low", view.Llm.Model);
        Assert.Equal(60, view.Llm.CompactTimeoutSeconds);
        Assert.Equal(50, view.Memory.HistoryLimit);
        Assert.Equal("", view.Poe2.ClientLogPath);
        Assert.Equal("poe2", view.ActiveProfile);

        var memory = new MemoryView();
        Assert.Equal("generic", memory.SchemaKey);
        Assert.Equal(0, memory.Rev);
        Assert.Empty(memory.Sections);
        Assert.NotNull(memory.Character);
        Assert.Empty(memory.Skills);
        Assert.Null(memory.Passives);
        Assert.Null(memory.LoadError);

        Assert.Equal(CompactOutcomes.Done, "done");
        Assert.Equal(CompactOutcomes.Skipped, "skipped");
        Assert.Equal(CompactOutcomes.Failed, "failed");
        Assert.Equal(CompactOutcomes.Cancelled, "cancelled");
    }

    [Fact]
    public void Embedded_skills_helper_reports_missing_resources_cleanly()
    {
        Assert.True(EmbeddedSkills.TryReadBytes(EmbeddedSkills.GearLocker, out byte[]? gear));
        Assert.NotNull(gear);
        Assert.Contains("name: gear-locker", EmbeddedSkills.ReadText(EmbeddedSkills.GearLocker), StringComparison.Ordinal);
        Assert.Contains("name: character-memory", EmbeddedSkills.ReadText(EmbeddedSkills.CharacterMemory), StringComparison.Ordinal);
        Assert.Contains("name: session-compact", EmbeddedSkills.ReadText(EmbeddedSkills.SessionCompact), StringComparison.Ordinal);
        Assert.False(EmbeddedSkills.TryReadBytes("does-not-exist", out _));
        Assert.Throws<KeyNotFoundException>(() => EmbeddedSkills.ReadBytes("does-not-exist"));
    }

    [Fact]
    public void SystemClock_advances_monotonically()
    {
        var clock = new SystemClock();
        double first = clock.MonotonicSeconds;
        double wall = clock.UnixSeconds;
        DateTimeOffset utc = clock.UtcNow;
        double second = clock.MonotonicSeconds;

        Assert.True(second >= first);
        Assert.True(wall > 0);
        Assert.Equal(DateTimeOffset.UtcNow.Offset, utc.Offset);
    }
}
