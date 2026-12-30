using Backseat.Core.Contracts;
using Backseat.Core.Imaging;
using Backseat.Core.Llm;
using Backseat.Core.Memory;
using Backseat.Core.Orchestration;
using Backseat.Core.Tests.Infrastructure;
using Xunit;

namespace Backseat.Core.Tests.Orchestration;

public sealed class SoulCoachingOrchestratorTests
{
    private sealed class PromptRecordingLlm : FakeLlm
    {
        public Func<GameProfile, string>? PromptBuilder { get; set; }

        public List<(string ProfileKey, string Prompt)> Prompts { get; } = [];

        public override Task StartAsync(GameProfile profile, CancellationToken ct = default)
        {
            Capture(profile);
            return base.StartAsync(profile, ct);
        }

        public override Task ResetAsync(GameProfile profile, CancellationToken ct = default)
        {
            Capture(profile);
            return base.ResetAsync(profile, ct);
        }

        private void Capture(GameProfile profile)
        {
            if (PromptBuilder is not null)
            {
                Prompts.Add((profile.Key, PromptBuilder(profile)));
            }
        }
    }

    private sealed class Harness : IAsyncDisposable
    {
        public Harness(TempDirectory temp)
        {
            string profiles = temp.CreateDirectory("profiles");
            string poe2Prompt = temp.WriteFile("profiles/poe2.md", "# PoE2\n");
            string hadesPrompt = temp.WriteFile("profiles/hades.md", "# Hades\n");
            var poe2 = new GameProfile("poe2", "Path of Exile 2")
            {
                PromptFile = poe2Prompt,
                GearFile = Path.Combine(profiles, "poe2_gear.md"),
                CharacterFile = Path.Combine(profiles, "poe2_character.json"),
                HandoffFile = Path.Combine(profiles, "poe2_handoff.md"),
                MemorySchema = "poe2",
            };
            var hades = new GameProfile("hades", "Hades II")
            {
                PromptFile = hadesPrompt,
                CharacterFile = Path.Combine(profiles, "hades_character.json"),
                HandoffFile = Path.Combine(profiles, "hades_handoff.md"),
                MemorySchema = "generic",
            };
            Cfg = new AppConfig
            {
                ActiveProfileKey = "poe2",
                Profiles = new Dictionary<string, GameProfile>(StringComparer.Ordinal)
                {
                    ["poe2"] = poe2,
                    ["hades"] = hades,
                },
            };
            Cfg.Llm.CompactIdleSeconds = 0;
            Cfg.Memory.Enabled = true;
            Memory = new MemoryService(Cfg, acquireLock: false, profilesDirectory: profiles);
            Soul = new SoulStore(Path.Combine(temp.Root, SoulStore.FileName));
            string memCli = temp.WriteFile("backseat-mem.cmd", "@echo off\n");
            Setup = new BackseatAgySetup(
                Memory,
                rpcUrl: () => "http://127.0.0.1:8765",
                memToken: "mem-token",
                memoryConfig: Cfg.Memory,
                memCliPath: memCli,
                soulStore: Soul,
                coachingStore: Soul.CoachingStore);
            Llm = new PromptRecordingLlm
            {
                PromptBuilder = profile => string.Join("\n\n", Setup.SystemPromptParts(profile)),
            };
            Orch = new CopilotOrchestrator(
                Cfg,
                Stt,
                Tts,
                Llm,
                Recorder,
                Player,
                Screen,
                Clipboard,
                chimes: Chimes.Player,
                staging: new StagingManager(Cfg.Screen),
                memory: Memory,
                soulStore: Soul,
                coachingStore: Soul.CoachingStore);
        }

        public AppConfig Cfg { get; }

        public FakeStt Stt { get; } = new();

        public FakeTts Tts { get; } = new();

        public PromptRecordingLlm Llm { get; }

        public FakeAudioPlayer Player { get; } = new();

        public FakeRecorder Recorder { get; } = new();

        public FakeScreenCapture Screen { get; } = new();

        public FakeClipboard Clipboard { get; } = new();

        public FakeChimes Chimes { get; } = new();

        public MemoryService Memory { get; }

        public SoulStore Soul { get; }

        public BackseatAgySetup Setup { get; }

        public CopilotOrchestrator Orch { get; }

        public async ValueTask DisposeAsync()
        {
            await Orch.CloseAsync();
            Memory.Dispose();
        }
    }

    [Fact]
    public async Task Profile_switch_rebuilds_prompt_with_new_game_coaching_and_global_personality()
    {
        using var temp = new TempDirectory();
        await using var h = new Harness(temp);
        h.Soul.EnsureSeeded();
        h.Soul.ApplyStructuredUpdate(
            new SoulUpdateRequest { Tone = "hype_friendly", ReplyLength = "balanced" },
            profileKey: "poe2");
        h.Soul.CoachingStore.SaveState(
            "poe2",
            new GameCoachingState(SoulSpoilerGuard.NoSpoilers, ["Builds & Gear", "Boss Mechanics"], "PoE2 only reminder."),
            "Path of Exile 2",
            "poe2");
        h.Soul.CoachingStore.SaveState(
            "hades",
            new GameCoachingState(SoulSpoilerGuard.FullInfo, Array.Empty<string>(), "Hades only reminder."),
            "Hades II",
            "generic");
        h.Orch.MarkReady();

        await h.Orch.SwitchProfileToAsync("hades");
        (string hadesKey, string hadesPrompt) = h.Llm.Prompts[^1];
        Assert.Equal("hades", hadesKey);
        Assert.Contains("- Tone: Hype & friendly", hadesPrompt, StringComparison.Ordinal);
        Assert.Contains("- Reply length: Balanced", hadesPrompt, StringComparison.Ordinal);
        Assert.Contains("[GAME COACHING: Hades II]", hadesPrompt, StringComparison.Ordinal);
        Assert.Contains("- Spoiler guard: Full info", hadesPrompt, StringComparison.Ordinal);
        Assert.Contains("Hades only reminder.", hadesPrompt, StringComparison.Ordinal);
        Assert.DoesNotContain("PoE2 only reminder.", hadesPrompt, StringComparison.Ordinal);
        Assert.DoesNotContain("Coaching focus:", hadesPrompt, StringComparison.Ordinal);

        await h.Orch.SwitchProfileToAsync("poe2");
        (string poe2Key, string poe2Prompt) = h.Llm.Prompts[^1];
        Assert.Equal("poe2", poe2Key);
        Assert.Contains("[GAME COACHING: Path of Exile 2]", poe2Prompt, StringComparison.Ordinal);
        Assert.Contains("- Spoiler guard: No spoilers", poe2Prompt, StringComparison.Ordinal);
        Assert.Contains("- Coaching focus: Builds & Gear, Boss Mechanics", poe2Prompt, StringComparison.Ordinal);
        Assert.Contains("PoE2 only reminder.", poe2Prompt, StringComparison.Ordinal);
        Assert.DoesNotContain("Hades only reminder.", poe2Prompt, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Active_profile_coaching_change_enqueues_combined_context_only_for_active_game()
    {
        using var temp = new TempDirectory();
        await using var h = new Harness(temp);
        h.Soul.EnsureSeeded();
        h.Soul.ApplyStructuredUpdate(
            new SoulUpdateRequest { Tone = "dry_tactical", ReplyLength = "detailed" },
            profileKey: "poe2");
        h.Orch.MarkReady();
        _ = h.Orch.Context.Take();

        h.Soul.CoachingStore.SaveState(
            "poe2",
            new GameCoachingState(SoulSpoilerGuard.NoSpoilers, ["Boss Mechanics"], "Fresh callout rule."),
            "Path of Exile 2",
            "poe2");
        string queued = Assert.Single(h.Orch.Context.Snapshot());
        Assert.StartsWith("[SOUL UPDATED]", queued, StringComparison.Ordinal);
        Assert.Contains("- Tone: Dry & tactical", queued, StringComparison.Ordinal);
        Assert.Contains("[GAME COACHING: Path of Exile 2]", queued, StringComparison.Ordinal);
        Assert.Contains("- Spoiler guard: No spoilers", queued, StringComparison.Ordinal);
        Assert.Contains("- Coaching focus: Boss Mechanics", queued, StringComparison.Ordinal);
        Assert.Contains("Fresh callout rule.", queued, StringComparison.Ordinal);

        _ = h.Orch.Context.Take();
        h.Soul.CoachingStore.SaveState(
            "hades",
            new GameCoachingState(SoulSpoilerGuard.FullInfo, Array.Empty<string>(), "Inactive rule."),
            "Hades II",
            "generic");
        Assert.Empty(h.Orch.Context.Snapshot());

        await h.Orch.SwitchProfileToAsync("hades");
        _ = h.Orch.Context.Take();
        h.Soul.CoachingStore.SaveState(
            "hades",
            new GameCoachingState(SoulSpoilerGuard.FullInfo, Array.Empty<string>(), "Now active rule."),
            "Hades II",
            "generic");
        string hadesQueued = Assert.Single(h.Orch.Context.Snapshot());
        Assert.Contains("[GAME COACHING: Hades II]", hadesQueued, StringComparison.Ordinal);
        Assert.Contains("Now active rule.", hadesQueued, StringComparison.Ordinal);
        Assert.DoesNotContain("Fresh callout rule.", hadesQueued, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Profile_scoped_soul_update_enqueues_single_combined_context_without_duplicates()
    {
        using var temp = new TempDirectory();
        await using var h = new Harness(temp);
        h.Soul.EnsureSeeded();
        h.Orch.MarkReady();
        _ = h.Orch.Context.Take();

        h.Soul.ApplyStructuredUpdate(
            new SoulUpdateRequest
            {
                Tone = "hype_friendly",
                SpoilerGuard = "no_spoilers",
                AddFocusAreas = ["Builds & Gear"],
                AddCustomInstruction = "Keep boss callouts brief.",
                Reason = "Player asked",
            },
            MemoryOrigin.Agent,
            "turn-1",
            profileKey: "poe2");

        string queued = Assert.Single(h.Orch.Context.Snapshot());
        Assert.StartsWith("[SOUL UPDATED]", queued, StringComparison.Ordinal);
        Assert.Contains("- Tone: Hype & friendly", queued, StringComparison.Ordinal);
        Assert.Contains("[GAME COACHING: Path of Exile 2]", queued, StringComparison.Ordinal);
        Assert.Contains("- Spoiler guard: No spoilers", queued, StringComparison.Ordinal);
        Assert.Contains("- Coaching focus: Builds & Gear", queued, StringComparison.Ordinal);
        Assert.Contains("- Keep boss callouts brief.", queued, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Inactive_profile_soul_and_coaching_updates_enqueue_nothing_for_active_game()
    {
        using var temp = new TempDirectory();
        await using var h = new Harness(temp);
        h.Soul.EnsureSeeded();
        h.Orch.MarkReady();
        _ = h.Orch.Context.Take();

        h.Soul.ApplyStructuredUpdate(
            new SoulUpdateRequest
            {
                SpoilerGuard = "no_spoilers",
                AddCustomInstruction = "Inactive soul update rule.",
            },
            MemoryOrigin.Agent,
            "turn-inactive",
            profileKey: "hades");
        Assert.Empty(h.Orch.Context.Snapshot());

        h.Soul.CoachingStore.SaveState(
            "hades",
            new GameCoachingState(SoulSpoilerGuard.FullInfo, Array.Empty<string>(), "Inactive direct rule."),
            "Hades II",
            "generic");
        Assert.Empty(h.Orch.Context.Snapshot());

        h.Soul.ApplyStructuredUpdate(
            new SoulUpdateRequest
            {
                SpoilerGuard = "full_info",
                AddCustomInstruction = "Active soul update rule.",
            },
            MemoryOrigin.Agent,
            "turn-active",
            profileKey: "poe2");
        string queued = Assert.Single(h.Orch.Context.Snapshot());
        Assert.Contains("[GAME COACHING: Path of Exile 2]", queued, StringComparison.Ordinal);
        Assert.Contains("Active soul update rule.", queued, StringComparison.Ordinal);
        Assert.DoesNotContain("Inactive", queued, StringComparison.Ordinal);
    }
}
