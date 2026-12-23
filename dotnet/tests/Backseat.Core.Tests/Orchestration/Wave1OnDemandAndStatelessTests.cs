using Backseat.Core.Contracts;
using Backseat.Core.Imaging;
using Backseat.Core.Llm;
using Backseat.Core.Memory;
using Backseat.Core.Orchestration;
using Backseat.Core.Tests.Infrastructure;
using Backseat.Core.Tests.Llm;
using Xunit;

namespace Backseat.Core.Tests.Orchestration;

public sealed class Wave1OnDemandAndStatelessTests
{
    private const string LiveVideoForbidden = "live gameplay video";

    private sealed class Harness : IAsyncDisposable
    {
        public Harness(TempDirectory temp, string activeKey = "poe2", string displayName = "Path of Exile 2")
        {
            string profiles = temp.CreateDirectory("profiles");
            string prompt = temp.WriteFile($"profiles/{activeKey}.md", $"# {displayName}\n");
            var profile = new GameProfile(activeKey, displayName)
            {
                PromptFile = prompt,
                CharacterFile = Path.Combine(profiles, $"{activeKey}_character.json"),
                HandoffFile = Path.Combine(profiles, $"{activeKey}_handoff.md"),
                MemorySchema = "generic",
            };
            Cfg = new AppConfig
            {
                Profiles = new Dictionary<string, GameProfile>(StringComparer.Ordinal)
                {
                    [activeKey] = profile,
                },
                ActiveProfileKey = activeKey,
            };
            Cfg.Llm.CompactIdleSeconds = 0;
            Memory = new FakeMemory();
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
                eventSink: Sink);
        }

        public AppConfig Cfg { get; }

        public FakeMemory Memory { get; }

        public FakeLlm Llm { get; } = new();

        public FakeStt Stt { get; } = new();

        public FakeTts Tts { get; } = new();

        public FakeAudioPlayer Player { get; } = new();

        public FakeRecorder Recorder { get; } = new();

        public FakeScreenCapture Screen { get; } = new();

        public FakeClipboard Clipboard { get; } = new();

        public FakeChimes Chimes { get; } = new();

        public FakeSink Sink { get; } = new();

        public CopilotOrchestrator Orch { get; }

        public async ValueTask DisposeAsync() => await Orch.CloseAsync();
    }

    private static GameProfile CreateProfile(TempDirectory temp, string key, string displayName)
    {
        string profiles = temp.CreateDirectory("profiles");
        string prompt = temp.WriteFile($"profiles/{key}.md", $"# {displayName}\n");
        return new GameProfile(key, displayName)
        {
            PromptFile = prompt,
            CharacterFile = Path.Combine(profiles, $"{key}_character.json"),
            HandoffFile = Path.Combine(profiles, $"{key}_handoff.md"),
            MemorySchema = "generic",
        };
    }

    [Fact]
    public void Profile_policy_marks_general_stateless_and_named_games_memory_capable()
    {
        Assert.True(ProfilePolicies.IsStateless("general"));
        Assert.True(ProfilePolicies.IsStateless(" GENERAL "));
        Assert.False(ProfilePolicies.SupportsMemory("general"));
        Assert.True(ProfilePolicies.IsStateless(new GameProfile("general", "General Gaming")));

        Assert.False(ProfilePolicies.IsStateless("poe2"));
        Assert.False(ProfilePolicies.IsStateless("elden-ring"));
        Assert.True(ProfilePolicies.SupportsMemory("poe2"));
        Assert.True(ProfilePolicies.SupportsMemory("elden-ring"));
        Assert.True(ProfilePolicies.SupportsMemory(new GameProfile("factorio", "Factorio")));
        Assert.False(ProfilePolicies.SupportsMemory(new GameProfile("general", "General Gaming")));
    }

    [Fact]
    public void Embedded_soul_and_skills_ground_on_demand_inputs_and_forbid_live_video()
    {
        string soul = SoulStore.LoadDefaultTemplate();
        Assert.Contains("on-demand screenshots", soul, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("F8", soul, StringComparison.Ordinal);
        Assert.Contains("F9", soul, StringComparison.Ordinal);
        Assert.Contains("staged", soul, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("Ctrl+C", soul, StringComparison.Ordinal);
        Assert.DoesNotContain("F10", soul, StringComparison.Ordinal);
        Assert.Contains("Spoken or typed", soul, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("Client.txt", soul, StringComparison.Ordinal);
        Assert.Contains(LiveVideoForbidden, soul, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("shootout", soul, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("never pretend to watch live gameplay", soul, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("\u2014", soul);
        Assert.DoesNotContain("In combat, give fast action-first callouts", soul, StringComparison.OrdinalIgnoreCase);

        string playerProfile = EmbeddedSkills.ReadText(EmbeddedSkills.PlayerProfile);
        Assert.Contains("# Player Profile", playerProfile, StringComparison.Ordinal);
        Assert.Contains("on-demand screenshots", playerProfile, StringComparison.OrdinalIgnoreCase);
        Assert.Contains(LiveVideoForbidden, playerProfile, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("real-time shootout callouts", playerProfile, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("named game profile", playerProfile, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("3 to 4", playerProfile, StringComparison.Ordinal);
        Assert.Contains("Never ask about or promise", playerProfile, StringComparison.Ordinal);
        Assert.DoesNotContain("\u2014", playerProfile);

        string memory = EmbeddedSkills.ReadText(EmbeddedSkills.Memory);
        Assert.Contains("on-demand screenshots", memory, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("never sees live gameplay video", memory, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("real-time shootout callouts", memory, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("\u2014", memory);
    }

    [Fact]
    public void System_prompt_grounding_line_survives_custom_soul_and_forbids_live_video()
    {
        using var temp = new TempDirectory();
        string soulPath = Path.Combine(temp.Root, "SOUL.md");
        var soul = new SoulStore(soulPath);
        soul.Save("# Custom Soul\nBe terse.\n");
        GameProfile profile = CreateProfile(temp, "elden-ring", "Elden Ring");
        string memCli = temp.WriteFile("backseat-mem.cmd", "@echo off\n");
        var memory = new FakeMemoryService();
        var setup = new BackseatAgySetup(
            memory,
            rpcUrl: () => "http://127.0.0.1:8765",
            memToken: "mem-token",
            memoryConfig: new MemoryConfig(),
            memCliPath: memCli,
            soulStore: soul);
        setup.PrepareSpawn(temp.Combine("work"), profile);

        string soulBlock = MemoryRender.RenderSoulBlock(soul.Read().Content);
        Assert.Contains(MemoryRender.InputModalityGroundingLine, soulBlock, StringComparison.Ordinal);
        Assert.EndsWith("[/SOUL]", soulBlock, StringComparison.Ordinal);

        IReadOnlyList<string> parts = setup.SystemPromptParts(profile);
        string combined = string.Join("\n\n", parts);
        Assert.Contains("# Custom Soul", combined, StringComparison.Ordinal);
        Assert.Contains(MemoryRender.InputModalityGroundingLine, combined, StringComparison.Ordinal);
        Assert.Contains("on-demand screenshots", combined, StringComparison.OrdinalIgnoreCase);
        Assert.Contains(LiveVideoForbidden, combined, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("shootout", combined, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("\u2014", combined);
    }

    [Fact]
    public void Stateless_general_skips_memory_injection_and_memory_tools_across_agy_and_cli_setups()
    {
        using var temp = new TempDirectory();
        GameProfile general = CreateProfile(temp, "general", "General Gaming");
        SoulStore soul = new(Path.Combine(temp.Root, "SOUL.md"));
        soul.Save("# Custom Soul\nKeep it brief.\n");

        var agyMemory = new FakeMemoryService();
        var cliMemory = new FakeMemoryService();
        var setups = new (IAgySessionSetup Setup, string Workdir, FakeMemoryService Memory)[]
        {
            (
                new BackseatAgySetup(
                    agyMemory,
                    rpcUrl: () => "http://127.0.0.1:8765",
                    memToken: "mem-token",
                    memoryConfig: new MemoryConfig { Enabled = true, AutoCapture = true },
                    memCliPath: temp.Combine("missing", "backseat-mem.exe"),
                    soulStore: soul),
                temp.Combine("agy-general"),
                agyMemory),
            (
                new CliSessionSetup(
                    cliMemory,
                    rpcUrl: () => "http://127.0.0.1:8765",
                    memToken: "mem-token",
                    memoryConfig: new MemoryConfig { Enabled = true, AutoCapture = true },
                    memCliPath: temp.Combine("missing", "backseat-mem.exe"),
                    soulStore: soul),
                temp.Combine("cli-general"),
                cliMemory),
        };

        foreach ((IAgySessionSetup setup, string workdir, FakeMemoryService memory) in setups)
        {
            AgySpawnPlan plan = setup.PrepareSpawn(workdir, general);
            Assert.True(File.Exists(plan.ExtraArgs[1]));
            Assert.Empty(memory.Bound);
            Assert.Empty(memory.RenderCalls);
            string resolved = Path.GetFullPath(workdir);
            Assert.False(Directory.Exists(Path.Combine(resolved, ".agents", "skills", "memory")));
            Assert.False(File.Exists(Path.Combine(resolved, ".agents", "plugins", "backseat", "mcp_config.json")));
            Assert.False(File.Exists(Path.Combine(resolved, ".mcp.json")));
            Assert.False(File.Exists(
                Path.Combine(resolved, ".backseat", "bin", $"backseat-mem-{plan.SessionId}.cmd")));

            IReadOnlyList<string> parts = setup.SystemPromptParts(general);
            string combined = string.Join("\n\n", parts);
            Assert.Contains("# Custom Soul", combined, StringComparison.Ordinal);
            Assert.Contains("on-demand screenshots", combined, StringComparison.OrdinalIgnoreCase);
            Assert.Contains(LiveVideoForbidden, combined, StringComparison.OrdinalIgnoreCase);
            Assert.DoesNotContain("[DURABLE MEMORY]", combined, StringComparison.Ordinal);
            Assert.DoesNotContain("[BACKSEAT MEMORY]", combined, StringComparison.Ordinal);
            Assert.DoesNotContain("<backseat-mem>", combined, StringComparison.Ordinal);
            Assert.DoesNotContain("memory.add", combined, StringComparison.Ordinal);
            Assert.DoesNotContain("backseat-mem", combined, StringComparison.Ordinal);
            Assert.DoesNotContain("[CHARACTER MEMORY", combined, StringComparison.Ordinal);
            Assert.DoesNotContain("Memory tool shim invocation", combined, StringComparison.Ordinal);

            if (setup is CliSessionSetup cli)
            {
                Assert.DoesNotContain("BACKSEAT_MEM_URL", cli.Environment.Keys);
                Assert.DoesNotContain("BACKSEAT_PROFILE", cli.Environment.Keys);
                Assert.Null(cli.McpConfigPath);
                Assert.Null(cli.McpEndpointUrl);
            }
            else if (setup is BackseatAgySetup agy)
            {
                Assert.Null(agy.McpConfigPath);
                Assert.Null(agy.McpEndpointUrl);
            }
        }
    }

    [Fact]
    public async Task Orchestrator_strips_side_channel_and_skips_memory_writes_on_stateless_general()
    {
        using var temp = new TempDirectory();
        await using var h = new Harness(temp, activeKey: "general", displayName: "General Gaming");
        const string visible = "Use fire against that boss.";
        const string payload =
            """{"reason":"personalize","ops":[{"op":"memory.add","fact":"Prefers light hints"}]}""";
        h.Llm.Deltas = [visible, "\n<backseat-mem>", payload, "</backseat-mem>"];
        h.Orch.MarkReady();

        Assert.True(await h.Orch.SubmitTextTurnAsync("what should I use?", speakReply: false));
        await h.Orch.WaitForTurnIdleAsync();

        string tokens = string.Concat(h.Sink.Tokens.Select(token => token.Text));
        Assert.Equal(visible, tokens);
        Assert.DoesNotContain("<backseat-mem>", tokens, StringComparison.Ordinal);
        Assert.DoesNotContain("memory.add", tokens, StringComparison.Ordinal);
        (string _, string answer, _, _, _, _) = Assert.Single(h.Sink.TurnDone);
        Assert.Equal(visible, answer);
        Assert.Empty(h.Memory.Applies);
        Assert.Empty(h.Orch.PendingContextUpdates);
    }

    [Fact]
    public async Task Orchestrator_refuses_player_profile_interview_on_stateless_general()
    {
        using var temp = new TempDirectory();
        await using var h = new Harness(temp, activeKey: "general", displayName: "General Gaming");
        h.Orch.MarkReady();

        Assert.False(await h.Orch.StartPlayerProfileInterviewAsync(false));
        await h.Orch.WaitForTurnIdleAsync();

        Assert.Empty(h.Llm.Requests);
        Assert.Empty(h.Sink.Transcripts);
        Assert.Empty(h.Orch.PendingContextUpdates);
        Assert.Equal(0, h.Orch.TurnCount);
    }

    [Fact]
    public async Task Orchestrator_interview_visible_message_names_game_without_internal_jargon()
    {
        using var temp = new TempDirectory();
        await using var h = new Harness(temp, activeKey: "elden-ring", displayName: "Elden Ring");
        h.Orch.MarkReady();

        Assert.True(await h.Orch.StartPlayerProfileInterviewAsync(false));
        await h.Orch.WaitForTurnIdleAsync();

        CopilotRequest request = Assert.Single(h.Llm.Requests);
        const string expected =
            "Let's personalize my coaching profile for Elden Ring with a quick 3 to 4 question interview.";
        Assert.Equal(expected, request.Transcript);
        Assert.Equal(expected, Assert.Single(h.Sink.Transcripts).Text);
        foreach (string jargon in new[] { "memory skill", "MEMORY.md", "memory.add", "<backseat-mem>", "backseat-mem" })
        {
            Assert.DoesNotContain(jargon, request.Transcript, StringComparison.OrdinalIgnoreCase);
        }

        Assert.Contains("[PLAYER PROFILE INTERVIEW]", request.ExtraContext, StringComparison.Ordinal);
        Assert.Contains("Elden Ring", request.ExtraContext, StringComparison.Ordinal);
        Assert.Contains("one short spoken-friendly question", request.ExtraContext, StringComparison.Ordinal);
        Assert.Contains("memory.add", request.ExtraContext, StringComparison.Ordinal);
        Assert.DoesNotContain("\u2014", request.Transcript);
        Assert.DoesNotContain("\u2014", request.ExtraContext);
    }
}
