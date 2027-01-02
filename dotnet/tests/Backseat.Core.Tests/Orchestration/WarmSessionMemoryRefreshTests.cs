using Backseat.Core.Contracts;
using Backseat.Core.Llm;
using Backseat.Core.Memory;
using Backseat.Core.Orchestration;
using Backseat.Core.Tests.Infrastructure;
using Backseat.Core.Tests.Llm;
using Xunit;

namespace Backseat.Core.Tests.Orchestration;

public sealed class WarmSessionMemoryRefreshTests
{
    private static (AppConfig Cfg, string Profiles) MakeCfg(TempDirectory temp)
    {
        string profiles = temp.CreateDirectory("profiles");
        string guide = temp.WriteFile("profiles/poe2.md", "# Build Guide\nTarget build: Spark.\n");
        var poe2 = new GameProfile("poe2", "Path of Exile 2")
        {
            PromptFile = guide,
            GearFile = Path.Combine(profiles, "poe2_gear.md"),
            CharacterFile = Path.Combine(profiles, "poe2_character.json"),
            HandoffFile = Path.Combine(profiles, "poe2_handoff.md"),
            MemorySchema = "poe2",
        };
        var cfg = new AppConfig
        {
            ActiveProfileKey = "poe2",
            Profiles = new Dictionary<string, GameProfile>(StringComparer.Ordinal)
            {
                ["poe2"] = poe2,
            },
        };
        cfg.Memory.Enabled = true;
        cfg.Llm.CompactIdleSeconds = 0;
        cfg.Poe2.Enabled = false;
        return (cfg, profiles);
    }

    private static async Task RunTextTurnAsync(OrchestratorHarness h, string text)
    {
        Assert.True(await h.Orch.SubmitTextTurnAsync(text, speakReply: false));
        await h.Orch.WaitForTurnIdleAsync();
    }

    [Fact]
    public async Task Warm_session_refreshes_character_memory_after_agent_side_channel_apply()
    {
        using var temp = new TempDirectory();
        (AppConfig cfg, string profiles) = MakeCfg(temp);
        using var memory = new MemoryService(cfg, acquireLock: false, profilesDirectory: profiles);
        var llm = new FakeLlm
        {
            UsesWarmConversationFlag = true,
            Deltas =
            [
                "Upgraded.\n<backseat-mem>{\"reason\":\"Upgraded Spark\",\"ops\":[{\"op\":\"skills.upsert\",\"skills\":[{\"name\":\"Spark\",\"level\":4}]}]}</backseat-mem>",
            ],
        };
        var h = new OrchestratorHarness(cfg: cfg, llm: llm, memory: memory);
        try
        {
            h.Orch.MarkReady();
            await RunTextTurnAsync(h, "I upgraded Spark to level 4.");

            Assert.Equal(4, memory.View("poe2").Skills.Single(skill => skill.Name == "Spark").Level);
            string note = Assert.Single(h.Orch.PendingContextUpdates);
            Assert.Contains("[CHARACTER MEMORY UPDATED", note, StringComparison.Ordinal);
            Assert.Contains("Spark L4", note, StringComparison.Ordinal);

            llm.Deltas = ["Next answer."];
            await RunTextTurnAsync(h, "what next?");

            Assert.Equal(2, llm.Requests.Count);
            Assert.Contains("[CHARACTER MEMORY UPDATED", llm.Requests[1].ExtraContext, StringComparison.Ordinal);
            Assert.Contains("Spark L4", llm.Requests[1].ExtraContext, StringComparison.Ordinal);
            Assert.Empty(h.Orch.PendingContextUpdates);
        }
        finally
        {
            await h.Orch.CloseAsync();
        }
    }

    [Fact]
    public async Task Warm_session_gear_swap_replaces_old_slot_item_and_refreshes_context()
    {
        using var temp = new TempDirectory();
        (AppConfig cfg, string profiles) = MakeCfg(temp);
        using var memory = new MemoryService(cfg, acquireLock: false, profilesDirectory: profiles);
        memory.Apply(
            "poe2",
            new OpsRequest
            {
                Ops =
                [
                    new System.Text.Json.Nodes.JsonObject
                    {
                        ["op"] = "gear.set",
                        ["item_text"] = TestItems.Item("Storm Pelt"),
                    },
                ],
                Reason = "seed old helm",
            },
            MemoryOrigin.Ui);

        var llm = new FakeLlm
        {
            UsesWarmConversationFlag = true,
            Deltas =
            [
                "Equipped the new helm.\n<backseat-mem>{\"reason\":\"Replaced old helm\",\"ops\":[{\"op\":\"gear.set\",\"from_clipboard\":1}]}</backseat-mem>",
            ],
        };
        var h = new OrchestratorHarness(cfg: cfg, llm: llm, memory: memory);
        try
        {
            h.Orch.MarkReady();
            h.Orch.StageClipboardText(TestItems.Item("Gale Mantle"));
            await RunTextTurnAsync(h, "I equipped the recommended helm, replacing the old one.");

            Assert.Contains(memory.GearSlots("poe2"), slot => slot.Name == "Gale Mantle");
            Assert.DoesNotContain(memory.GearSlots("poe2"), slot => slot.Name == "Storm Pelt");
            string note = Assert.Single(h.Orch.PendingContextUpdates);
            Assert.Contains("Gale Mantle", note, StringComparison.Ordinal);
            Assert.DoesNotContain("Storm Pelt", note, StringComparison.Ordinal);

            llm.Deltas = ["Next answer."];
            await RunTextTurnAsync(h, "what next?");
            Assert.Contains("Gale Mantle", llm.Requests[1].ExtraContext, StringComparison.Ordinal);
        }
        finally
        {
            await h.Orch.CloseAsync();
        }
    }

    [Fact]
    public async Task Rejected_side_channel_validation_error_surfaces_not_saved_note_to_next_turn()
    {
        using var temp = new TempDirectory();
        (AppConfig cfg, string profiles) = MakeCfg(temp);
        using var memory = new MemoryService(cfg, acquireLock: false, profilesDirectory: profiles);
        var llm = new FakeLlm
        {
            Deltas =
            [
                "Saved.\n<backseat-mem>{\"reason\":\"bad level\",\"ops\":[{\"op\":\"skills.upsert\",\"skills\":[{\"name\":\"Spark\",\"level\":999}]}]}</backseat-mem>",
            ],
        };
        var h = new OrchestratorHarness(cfg: cfg, llm: llm, memory: memory);
        try
        {
            h.Orch.MarkReady();
            await RunTextTurnAsync(h, "Set Spark to level 999.");

            Assert.Empty(memory.View("poe2").Skills);
            string note = Assert.Single(h.Orch.PendingContextUpdates);
            Assert.StartsWith("[BACKSEAT MEMORY NOT SAVED (validation_error):", note, StringComparison.Ordinal);
            Assert.Contains("not saved", note, StringComparison.Ordinal);
            Assert.DoesNotContain("\u2014", note, StringComparison.Ordinal);

            llm.Deltas = ["That did not save."];
            await RunTextTurnAsync(h, "did it save?");
            Assert.Equal(2, llm.Requests.Count);
            Assert.Contains("[BACKSEAT MEMORY NOT SAVED (validation_error):", llm.Requests[1].ExtraContext, StringComparison.Ordinal);
            Assert.Empty(h.Orch.PendingContextUpdates);
        }
        finally
        {
            await h.Orch.CloseAsync();
        }
    }

    [Fact]
    public async Task Rejected_side_channel_parse_error_surfaces_not_saved_note()
    {
        using var temp = new TempDirectory();
        (AppConfig cfg, string profiles) = MakeCfg(temp);
        using var memory = new MemoryService(cfg, acquireLock: false, profilesDirectory: profiles);
        var llm = new FakeLlm
        {
            Deltas =
            [
                "Saved.\n<backseat-mem>{\"reason\":\"broken\",\"ops\":[</backseat-mem>",
            ],
        };
        var h = new OrchestratorHarness(cfg: cfg, llm: llm, memory: memory);
        try
        {
            h.Orch.MarkReady();
            await RunTextTurnAsync(h, "save something broken");

            string note = Assert.Single(h.Orch.PendingContextUpdates);
            Assert.Contains("[BACKSEAT MEMORY NOT SAVED", note, StringComparison.Ordinal);
            Assert.Contains("invalid_json", note, StringComparison.Ordinal);
        }
        finally
        {
            await h.Orch.CloseAsync();
        }
    }

    [Fact]
    public void Prompt_contract_and_gear_skill_require_gear_swap_capture_for_old_item()
    {
        using var temp = new TempDirectory();
        string memCli = temp.WriteFile("backseat-mem.cmd", "@echo off\n");
        GameProfile profile = new("poe2", "Path of Exile 2")
        {
            PromptFile = temp.WriteFile("profiles/poe2.md", "# Guide\n"),
            MemorySchema = "poe2",
        };
        string workdir = temp.Combine("work");
        var setup = new Backseat.Core.Llm.BackseatAgySetup(
            new FakeMemoryService(),
            rpcUrl: () => "http://127.0.0.1:8765",
            memToken: "token",
            memoryConfig: new MemoryConfig(),
            memCliPath: memCli);
        setup.PrepareSpawn(workdir, profile);
        string contract = setup.SystemPromptParts(profile)[^1];
        Assert.Contains("replaced the old item", contract, StringComparison.Ordinal);
        Assert.Contains("never left stale in Character Memory", contract, StringComparison.Ordinal);
        string gearSkill = File.ReadAllText(
            Path.Combine(workdir, ".agents", "skills", "gear-locker", "SKILL.md"));
        Assert.Contains("replaces the \"old\" item", gearSkill, StringComparison.Ordinal);
        Assert.Contains("previous item is overwritten", gearSkill, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Switchable_backend_reports_warm_conversation_for_cli_providers_only()
    {
        var cli = new SwitchableLlmBackend(
            new LlmConfig { Provider = LlmProviderCatalog.Codex },
            _ => new FakeLlm());
        var http = new SwitchableLlmBackend(
            new LlmConfig { Provider = LlmProviderCatalog.OpenAi },
            _ => new FakeLlm());
        try
        {
            var profile = new GameProfile("poe2", "Path of Exile 2");
            await cli.StartAsync(profile);
            await http.StartAsync(profile);
            Assert.True(cli.UsesWarmConversation);
            Assert.False(http.UsesWarmConversation);
        }
        finally
        {
            await cli.CloseAsync();
            await http.CloseAsync();
        }
    }
}
