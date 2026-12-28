using System.Text;
using Backseat.Core.Contracts;
using Backseat.Core.Storage;
using Backseat.Core.Tests.Infrastructure;
using Xunit;

namespace Backseat.Core.Tests;

public sealed class SmokeTests
{
    [Fact]
    public void AppConfig_defaults_match_contract()
    {
        var cfg = new AppConfig();

        Assert.Equal("F9", cfg.Hotkeys.PttVision);
        Assert.Equal("", cfg.Hotkeys.PttClipboard);
        Assert.Equal("", cfg.Hotkeys.PttVoiceOnly);
        Assert.Equal("F8", cfg.Hotkeys.Conversation);
        Assert.Equal("CTRL+SHIFT+X", cfg.Hotkeys.StopSpeaking);
        Assert.Equal("CTRL+F9", cfg.Hotkeys.SnapVision);
        Assert.Equal("CTRL+F10", cfg.Hotkeys.SnapClipboard);
        Assert.Equal("CTRL+SHIFT+P", cfg.Hotkeys.SwitchProfile);
        Assert.Equal("CTRL+SHIFT+R", cfg.Hotkeys.ResetMemory);
        Assert.Equal("CTRL+SHIFT+G", cfg.Hotkeys.SaveGear);
        Assert.Equal("", cfg.Hotkeys.CompactSession);
        Assert.Equal(50, cfg.Hotkeys.PollHz);

        Assert.Equal("", cfg.Audio.InputDevice);
        Assert.Equal("", cfg.Audio.OutputDevice);
        Assert.Equal(150, cfg.Audio.PrerollMs);
        Assert.Equal(250, cfg.Audio.MinHoldMs);
        Assert.Equal(30, cfg.Audio.MaxRecordS);
        Assert.True(cfg.Audio.ChimesEnabled);
        Assert.Equal(0.15, cfg.Audio.ChimesVolume);

        Assert.Equal(1600, cfg.Screen.MaxWidth);
        Assert.Equal("jpeg", cfg.Screen.Format);
        Assert.Equal(85, cfg.Screen.Quality);
        Assert.True(cfg.Screen.CaptureActiveMonitor);
        Assert.Equal(4, cfg.Screen.MaxStagedImages);
        Assert.Equal(4, cfg.Screen.MaxStagedClips);
        Assert.Equal(90, cfg.Screen.StagingTtlSeconds);
        Assert.True(cfg.Screen.DedupeLiveCapture);

        Assert.Equal("large-v3-turbo", cfg.Stt.Model);
        Assert.Equal("cuda", cfg.Stt.Device);
        Assert.Equal("int8", cfg.Stt.ComputeType);
        Assert.Equal("en", cfg.Stt.Language);
        Assert.Equal(1, cfg.Stt.BeamSize);

        Assert.Equal("af_heart", cfg.Tts.Voice);
        Assert.Equal(1.08, cfg.Tts.Speed);
        Assert.Equal("cuda", cfg.Tts.Device);

        Assert.Equal("agy", cfg.Llm.Backend);
        Assert.Equal("agy", cfg.Llm.AgyBinary);
        Assert.Equal("gemini-4-neon-low", cfg.Llm.Model);
        Assert.Equal("", cfg.Llm.Effort);
        Assert.Equal(20, cfg.Llm.MaxTurns);
        Assert.Equal(600, cfg.Llm.IdleResetSeconds);
        Assert.Equal(45, cfg.Llm.TurnTimeoutSeconds);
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

        Assert.True(cfg.Poe2.Enabled);
        Assert.Equal("", cfg.Poe2.ClientLogPath);

        Assert.Equal("poe2", cfg.ActiveProfileKey);
        Assert.Equal(["poe2", "general"], cfg.Profiles.Keys.ToArray());
        Assert.Equal("Path of Exile 2", cfg.Profiles["poe2"].DisplayName);
        Assert.Equal("poe2", cfg.Profiles["poe2"].MemorySchema);
        Assert.Equal("General Gaming", cfg.Profiles["general"].DisplayName);
        Assert.Equal("generic", cfg.Profiles["general"].MemorySchema);
    }

    [Fact]
    public void Enum_string_maps_match_contract()
    {
        Assert.Equal("vision", PttMode.Vision.ToWire());
        Assert.Equal("clipboard", PttMode.Clipboard.ToWire());
        Assert.Equal("voice", PttMode.Voice.ToWire());

        Assert.Equal("starting", UiState.Starting.ToWire());
        Assert.Equal("ready", UiState.Ready.ToWire());
        Assert.Equal("listening", UiState.Listening.ToWire());
        Assert.Equal("thinking", UiState.Thinking.ToWire());
        Assert.Equal("speaking", UiState.Speaking.ToWire());
        Assert.Equal("error", UiState.Error.ToWire());

        Assert.Equal("agent", MemoryOrigin.Agent.ToWire());
        Assert.Equal("ui", MemoryOrigin.Ui.ToWire());
        Assert.Equal("hotkey", MemoryOrigin.Hotkey.ToWire());
        Assert.Equal("cli", MemoryOrigin.Cli.ToWire());
        Assert.Equal("undo", MemoryOrigin.Undo.ToWire());
        Assert.Equal("compaction", MemoryOrigin.Compaction.ToWire());
        Assert.Equal("reset", MemoryOrigin.Reset.ToWire());
        Assert.Equal("recovered", MemoryOrigin.Recovered.ToWire());

        Assert.Equal("gear", ChangeKind.Gear.ToWire());
        Assert.Equal("skills", ChangeKind.Skills.ToWire());
        Assert.Equal("passives", ChangeKind.Passives.ToWire());
        Assert.Equal("character", ChangeKind.Character.ToWire());
        Assert.Equal("loadout", ChangeKind.Loadout.ToWire());
        Assert.Equal("goals", ChangeKind.Goals.ToWire());
        Assert.Equal("notes", ChangeKind.Notes.ToWire());
        Assert.Equal("handoff", ChangeKind.Handoff.ToWire());
        Assert.Equal("player_profile", ChangeKind.PlayerProfile.ToWire());

        Assert.Equal("manual", CompactionReason.Manual.ToWire());
        Assert.Equal("voice", CompactionReason.Voice.ToWire());
        Assert.Equal("turn_limit", CompactionReason.TurnLimit.ToWire());
        Assert.Equal("idle", CompactionReason.Idle.ToWire());

        Assert.Equal("cuda", SpeechDeviceMode.Cuda.ToWire());
        Assert.Equal("cpu", SpeechDeviceMode.Cpu.ToWire());

        Assert.Equal(PttMode.Clipboard, ContractEnumMaps.ParsePttMode("clipboard"));
        Assert.Equal(ChangeKind.Passives, ContractEnumMaps.ParseChangeKind("passives"));
        Assert.Equal(ChangeKind.PlayerProfile, ContractEnumMaps.ParseChangeKind("player_profile"));
        Assert.True(ContractEnumMaps.TryParseChangeKind("player_profile", out ChangeKind profileKind));
        Assert.Equal(ChangeKind.PlayerProfile, profileKind);
        Assert.Equal(CompactionReason.TurnLimit, ContractEnumMaps.ParseCompactionReason("turn_limit"));
        Assert.True(ContractEnumMaps.TryParseUiState("speaking", out UiState state));
        Assert.Equal(UiState.Speaking, state);
        Assert.False(ContractEnumMaps.TryParseMemoryOrigin("baseline", out _));
    }

    [Fact]
    public void MemoryOpError_busy_maps_to_exit_4_and_http_409()
    {
        var error = new MemoryOpError(MemoryErrorCodes.Busy, "Compaction is already running");

        Assert.Equal(4, error.ExitCode);
        Assert.Equal(409, error.HttpStatus);
        Assert.Equal(4, MemoryErrorMap.ExitCodeFor("busy"));
        Assert.Equal(409, MemoryErrorMap.HttpStatusFor("busy"));

        var unknown = new MemoryOpError("something_new", "boom");
        Assert.Equal(1, unknown.ExitCode);
        Assert.Equal(500, unknown.HttpStatus);
    }

    [Fact]
    public void UiSnapshot_defaults_match_python_snapshot()
    {
        var snapshot = new UiSnapshot();

        Assert.Equal(UiState.Starting, snapshot.State);
        Assert.Null(snapshot.Mode);
        Assert.Equal("", snapshot.Detail);
        Assert.Null(snapshot.StartedAt);
        Assert.Equal(0.0, snapshot.MicLevel);
        Assert.Equal(0.0, snapshot.RecordingElapsedS);
        Assert.Equal("poe2", snapshot.ActiveProfile);
        Assert.Empty(snapshot.Profiles);
        Assert.Equal(0, snapshot.TurnCount);
        Assert.Equal(20, snapshot.MaxTurns);
        Assert.Empty(snapshot.Turns);
        Assert.Equal(90.0, snapshot.Staging.TtlSeconds);
        Assert.Empty(snapshot.Staging.Images);
        Assert.Empty(snapshot.Staging.Clips);
        Assert.Equal("", snapshot.ClientLog.Zone);
        Assert.False(snapshot.ClientLog.Connected);
        Assert.Empty(snapshot.GearSlots);
        Assert.False(snapshot.Engine.SttReady);
        Assert.Equal("cuda", snapshot.Engine.Device);
        Assert.Null(snapshot.Error);
        Assert.Equal("F9", snapshot.Hotkeys.PttVision);
        Assert.Equal("", snapshot.Hotkeys.PttClipboard);
        Assert.Equal("", snapshot.Hotkeys.PttVoiceOnly);
        Assert.Equal("F8", snapshot.Hotkeys.Conversation);
        Assert.False(snapshot.ConversationActive);
        Assert.Null(snapshot.Memory);
        Assert.Null(snapshot.Handoff);
        Assert.Equal("idle", snapshot.Compaction.Status);
        Assert.Equal(16, snapshot.Compaction.AutoAtTurns);
        Assert.Empty(snapshot.CompactionMarkers);
    }

    [Fact]
    public void RepoRootLocator_finds_repo_from_simulated_dotnet_bin()
    {
        using var temp = new TempDirectory();
        string root = temp.Root;
        temp.WriteFile("config.example.toml", "[hotkeys]\n");
        temp.CreateDirectory("profiles");
        string binDir = temp.CreateDirectory(
            "dotnet",
            "src",
            "Backseat.App",
            "bin",
            "Debug",
            "net10.0-windows");

        RepoRootResult result = RepoRootLocator.Locate(
            currentDirectory: binDir,
            baseDirectory: binDir);

        Assert.Equal(Path.GetFullPath(root), result.RepositoryRoot);
        Assert.NotEqual(Path.Combine(Path.GetFullPath(root), "dotnet"), result.RepositoryRoot);
        Assert.Equal(Path.Combine(Path.GetFullPath(root), "config.toml"), result.ConfigPath);
        Assert.False(result.FromExplicitConfig);
        Assert.Contains(Path.GetFullPath(binDir), result.CheckedDirectories);
    }

    [Fact]
    public void Embedded_skills_are_valid_markdown_and_python_parity_holds_for_unchanged_skills()
    {
        RepoRootResult repo = RepoRootLocator.Locate(
            currentDirectory: AppContext.BaseDirectory,
            baseDirectory: AppContext.BaseDirectory);
        string[] expectedSkills =
        [
            EmbeddedSkills.GearLocker,
            EmbeddedSkills.CharacterMemory,
            EmbeddedSkills.PlayerProfile,
            EmbeddedSkills.Memory,
            EmbeddedSkills.SessionCompact,
        ];
        var strictUtf8 = new UTF8Encoding(encoderShouldEmitUTF8Identifier: false, throwOnInvalidBytes: true);

        foreach (string name in expectedSkills)
        {
            byte[] bytes = EmbeddedSkills.ReadBytes(name);
            Assert.NotEmpty(bytes);
            string text = strictUtf8.GetString(bytes);
            Assert.NotEmpty(text.Trim());
            Assert.StartsWith("---", text, StringComparison.Ordinal);
            Assert.Contains($"name: {name}", text, StringComparison.Ordinal);
            Assert.Contains("\n# ", text, StringComparison.Ordinal);
            Assert.DoesNotContain("\u2014", text, StringComparison.Ordinal);
        }

        string gearLocker = EmbeddedSkills.ReadText(EmbeddedSkills.GearLocker);
        Assert.Contains("# Gear Locker", gearLocker, StringComparison.Ordinal);
        Assert.Contains("## When to use", gearLocker, StringComparison.Ordinal);

        string characterMemory = EmbeddedSkills.ReadText(EmbeddedSkills.CharacterMemory);
        Assert.Contains("# Character Memory", characterMemory, StringComparison.Ordinal);
        Assert.Contains("## Use", characterMemory, StringComparison.Ordinal);
        Assert.Contains("## Never auto-save (0 tool calls)", characterMemory, StringComparison.Ordinal);
        Assert.Contains("memory.add", characterMemory, StringComparison.Ordinal);
        Assert.Contains("memory skill", characterMemory, StringComparison.Ordinal);

        string memory = EmbeddedSkills.ReadText(EmbeddedSkills.Memory);
        Assert.Contains("# Memory", memory, StringComparison.Ordinal);
        Assert.Contains("MEMORY.md", memory, StringComparison.Ordinal);
        Assert.Contains("journal/YYYY-MM.md", memory, StringComparison.Ordinal);
        Assert.Contains("memory search", memory, StringComparison.Ordinal);
        Assert.Contains("memory.topic_write", memory, StringComparison.Ordinal);
        Assert.Contains("memory.journal_add", memory, StringComparison.Ordinal);
        Assert.Contains("SOUL.md", memory, StringComparison.Ordinal);

        string playerProfile = EmbeddedSkills.ReadText(EmbeddedSkills.PlayerProfile);
        Assert.Contains("# Player Profile", playerProfile, StringComparison.Ordinal);
        Assert.Contains("## Interview flow", playerProfile, StringComparison.Ordinal);
        Assert.Contains("memory.add", playerProfile, StringComparison.Ordinal);
        Assert.Contains("MEMORY.md", playerProfile, StringComparison.Ordinal);

        string sessionCompact = EmbeddedSkills.ReadText(EmbeddedSkills.SessionCompact);
        Assert.Contains("# Session Compact", sessionCompact, StringComparison.Ordinal);
        Assert.Contains("<!-- backseat:compaction-request:start -->", sessionCompact, StringComparison.Ordinal);
        Assert.Contains("\"memory_facts\":[]", sessionCompact, StringComparison.Ordinal);
        Assert.Contains("\"journal_entries\":[]", sessionCompact, StringComparison.Ordinal);

        // gear-locker still tracks the legacy Python port verbatim when the Python tree is present.
        // character-memory evolved ahead of Python in Batch I, and memory, player-profile, and session-compact are .NET-only.
        string pythonSkillsDir = Path.Combine(repo.RepositoryRoot, "src", "game_copilot", "agent_skills");
        if (Directory.Exists(pythonSkillsDir))
        {
            foreach (string name in new[] { EmbeddedSkills.GearLocker })
            {
                string sourcePath = Path.Combine(pythonSkillsDir, name, "SKILL.md");
                byte[] expected = File.ReadAllBytes(sourcePath);
                byte[] actual = EmbeddedSkills.ReadBytes(name);

                Assert.True(expected.Length > 0, $"Missing source skill: {sourcePath}");
                Assert.Equal(expected, actual);
            }
        }
    }
}
