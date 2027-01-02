using Backseat.Core.Contracts;
using Backseat.Core.Poe2;
using Backseat.Core.Tests.Guides;
using Backseat.Core.Tests.Infrastructure;
using Xunit;

namespace Backseat.Core.Tests.Orchestration;

public sealed class Poe2PromptContextOrchestratorTests
{
    private const string EquippedBoots = """
        Item Class: Boots
        Rarity: Rare
        Blood March
        Silk Slippers
        --------
        Energy Shield: 59
        +28 to maximum Mana
        """;

    private const string EquippedHelm = """
        Item Class: Helmets
        Rarity: Rare
        Damnation Shelter
        Feathered Tiara
        --------
        Energy Shield: 41
        +13 to maximum Life
        """;

    private const string CandidateBoots = """
        Item Class: Boots
        Rarity: Rare
        Woe Sole
        Silk Slippers
        --------
        Energy Shield: 44
        +31 to maximum Life
        """;

    private const string CandidateHelmUnmet = """
        Item Class: Helmets
        Rarity: Rare
        Brood Guardian
        Feathered Tiara
        --------
        Requires: Level 30, 15 (unmet) Str, 15 (unmet) Dex
        --------
        Energy Shield: 20
        """;

    private static AppConfig GuideConfig(string promptPath)
    {
        var cfg = new AppConfig();
        cfg.Profiles["poe2"].SystemPrompt = "";
        cfg.Profiles["poe2"].PromptFile = promptPath;
        cfg.Profiles["poe2"].MemorySchema = "poe2";
        return cfg;
    }

    [Fact]
    public async Task Active_stage_and_next_stage_are_injected_once_and_on_demand_stages_load()
    {
        using var temp = new TempDirectory();
        string guide = BuildGuidePromptTestData.BuildEightStageGuide();
        string promptPath = temp.WriteFile("profiles/poe2.md", guide);
        string clientLogPath = temp.WriteFile(
            "Client.txt",
            "2026/12/31 01:00:00 1 1c2d [DEBUG Client 1] Generating level 21 area \"G2_2\" with seed 1\n"
            + "2026/12/31 01:00:00 1 1c2d [INFO Client 1] : You have entered Traitor's Passage.\n");
        var tracker = new ClientLogTracker(clientLogPath);
        var cfg = GuideConfig(promptPath);
        var harness = new OrchestratorHarness(cfg: cfg, clientLog: tracker, transcript: "Which item should I pick?");
        try
        {
            harness.Orch.MarkReady();
            await harness.RunPttAsync(PttMode.Voice);

            FakeLlm llm = Assert.IsType<FakeLlm>(harness.Llm);
            CopilotRequest first = Assert.Single(llm.Requests);
            Assert.Contains("[LIVE POE2 STATE]", first.ExtraContext, StringComparison.Ordinal);
            Assert.Contains("[BUILD GUIDE: ACTIVE STAGE AND NEXT STAGE]", first.ExtraContext, StringComparison.Ordinal);
            Assert.Contains("Active stage: Act 2 - SPARK", first.ExtraContext, StringComparison.Ordinal);
            Assert.Contains("Next stage: Act 3 - SPARK", first.ExtraContext, StringComparison.Ordinal);
            Assert.Contains(BuildGuidePromptTestData.StageMarker(1), first.ExtraContext, StringComparison.Ordinal);
            Assert.Contains(BuildGuidePromptTestData.StageMarker(2), first.ExtraContext, StringComparison.Ordinal);
            for (int index = 0; index < BuildGuidePromptTestData.StageTitles.Length; index++)
            {
                if (index is 1 or 2)
                {
                    continue;
                }

                Assert.DoesNotContain(
                    BuildGuidePromptTestData.StageMarker(index),
                    first.ExtraContext,
                    StringComparison.Ordinal);
            }

            string systemPrompt = cfg.Profiles["poe2"].EffectiveSystemPrompt();
            Assert.Contains("Full Build Guide stages (8)", systemPrompt, StringComparison.Ordinal);
            Assert.Contains("Build Guide Stage Index", systemPrompt, StringComparison.Ordinal);
            Assert.Contains("Act 2 - SPARK", systemPrompt, StringComparison.Ordinal);
            Assert.DoesNotContain("STAGE1MARKER", systemPrompt, StringComparison.Ordinal);
            Assert.DoesNotContain("STAGE2MARKER", systemPrompt, StringComparison.Ordinal);

            int turnOneChars = systemPrompt.Length + first.ExtraContext.Length;
            int savedChars = guide.Length - turnOneChars;
            Assert.True(
                guide.Length >= 48_000,
                $"Expected the eight-stage guide fixture to be at least 48k chars (got {guide.Length}).");
            Assert.True(
                savedChars >= 30_000,
                $"Expected at least 30k Turn 1 char savings (full={guide.Length}, turn1={turnOneChars}).");
            Assert.True(savedChars / 4 >= 7_000, $"Expected at least ~7k saved tokens, got {savedChars / 4}.");

            await harness.RunPttAsync(PttMode.Voice, 2.0, 3.0);
            CopilotRequest second = llm.Requests[1];
            Assert.DoesNotContain("[BUILD GUIDE: ACTIVE STAGE AND NEXT STAGE]", second.ExtraContext, StringComparison.Ordinal);
            Assert.DoesNotContain("STAGE2MARKER", second.ExtraContext, StringComparison.Ordinal);

            harness.Stt.Transcript = "What does the guide say for Act 6?";
            await harness.RunPttAsync(PttMode.Voice, 4.0, 5.0);
            CopilotRequest third = llm.Requests[2];
            Assert.Contains("[BUILD GUIDE: ON-DEMAND STAGES]", third.ExtraContext, StringComparison.Ordinal);
            Assert.Contains("Act 6 - SPARK", third.ExtraContext, StringComparison.Ordinal);
            Assert.Contains(BuildGuidePromptTestData.StageMarker(5), third.ExtraContext, StringComparison.Ordinal);
            Assert.DoesNotContain(BuildGuidePromptTestData.StageMarker(0), third.ExtraContext, StringComparison.Ordinal);
            Assert.DoesNotContain("[BUILD GUIDE: ACTIVE STAGE AND NEXT STAGE]", third.ExtraContext, StringComparison.Ordinal);
        }
        finally
        {
            await harness.Orch.CloseAsync();
        }
    }

    [Fact]
    public async Task First_turn_falls_back_to_first_and_next_stage_without_client_log()
    {
        using var temp = new TempDirectory();
        string promptPath = temp.WriteFile("profiles/poe2.md", BuildGuidePromptTestData.BuildEightStageGuide());
        var harness = new OrchestratorHarness(cfg: GuideConfig(promptPath), transcript: "hello");
        try
        {
            harness.Orch.MarkReady();
            await harness.RunPttAsync(PttMode.Voice);

            CopilotRequest request = Assert.Single(Assert.IsType<FakeLlm>(harness.Llm).Requests);
            Assert.Contains("[BUILD GUIDE: ACTIVE STAGE AND NEXT STAGE]", request.ExtraContext, StringComparison.Ordinal);
            Assert.Contains("Active stage: Act 1 - SPARK", request.ExtraContext, StringComparison.Ordinal);
            Assert.Contains("Next stage: Act 2 - SPARK", request.ExtraContext, StringComparison.Ordinal);
            Assert.Contains("live stage not available", request.ExtraContext, StringComparison.Ordinal);
            Assert.Contains(BuildGuidePromptTestData.StageMarker(0), request.ExtraContext, StringComparison.Ordinal);
            Assert.Contains(BuildGuidePromptTestData.StageMarker(1), request.ExtraContext, StringComparison.Ordinal);
            Assert.DoesNotContain(BuildGuidePromptTestData.StageMarker(2), request.ExtraContext, StringComparison.Ordinal);
        }
        finally
        {
            await harness.Orch.CloseAsync();
        }
    }

    [Fact]
    public async Task Clipboard_item_turn_injects_slot_matched_equipped_item_context()
    {
        var memory = new FakeMemory
        {
            GearSlotData =
            [
                new GearSlotInfo
                {
                    Slot = "Boots",
                    Occupied = true,
                    Name = "Blood March",
                    RawText = EquippedBoots,
                },
                new GearSlotInfo
                {
                    Slot = "Helm",
                    Occupied = true,
                    Name = "Damnation Shelter",
                    RawText = EquippedHelm,
                },
            ],
        };
        var harness = new OrchestratorHarness(
            memory: memory,
            clipboard: CandidateBoots,
            transcript: "Is this an upgrade?");
        try
        {
            harness.Orch.MarkReady();
            await harness.RunPttAsync(PttMode.Clipboard);

            CopilotRequest request = Assert.Single(Assert.IsType<FakeLlm>(harness.Llm).Requests);
            Assert.Equal([CandidateBoots], request.ClipboardItems);
            Assert.Contains("[EQUIPPED ITEM COMPARISON: slot-matched gear from Character State]", request.ExtraContext, StringComparison.Ordinal);
            Assert.Contains("Woe Sole (Boots): equipped Boots = Blood March", request.ExtraContext, StringComparison.Ordinal);
            Assert.Contains("Equipped Boots (Blood March):", request.ExtraContext, StringComparison.Ordinal);
            Assert.Contains("Energy Shield: 59", request.ExtraContext, StringComparison.Ordinal);
            Assert.DoesNotContain("Damnation Shelter", request.ExtraContext, StringComparison.Ordinal);
            Assert.Contains("Artificer's Orb", request.ExtraContext, StringComparison.Ordinal);
            Assert.Contains("unmet Strength", request.ExtraContext, StringComparison.Ordinal);
        }
        finally
        {
            await harness.Orch.CloseAsync();
        }
    }

    [Fact]
    public async Task Multi_item_clipboard_turn_injects_all_candidates_and_unmet_markers()
    {
        var memory = new FakeMemory
        {
            GearSlotData =
            [
                new GearSlotInfo
                {
                    Slot = "Boots",
                    Occupied = true,
                    Name = "Blood March",
                    RawText = EquippedBoots,
                },
                new GearSlotInfo
                {
                    Slot = "Helm",
                    Occupied = true,
                    Name = "Damnation Shelter",
                    RawText = EquippedHelm,
                },
            ],
        };
        var harness = new OrchestratorHarness(memory: memory, transcript: "Which item should I pick?");
        try
        {
            harness.Orch.MarkReady();
            harness.Staging.AddClipboard(CandidateBoots);
            harness.Staging.AddClipboard(CandidateHelmUnmet);
            await harness.RunPttAsync(PttMode.Clipboard);

            CopilotRequest request = Assert.Single(Assert.IsType<FakeLlm>(harness.Llm).Requests);
            Assert.Equal(2, request.ClipboardItems.Count);
            Assert.Contains("Clipboard items: 2 candidates", request.ExtraContext, StringComparison.Ordinal);
            Assert.Contains("Woe Sole (Boots): equipped Boots = Blood March", request.ExtraContext, StringComparison.Ordinal);
            Assert.Contains("Brood Guardian (Helm): equipped Helm = Damnation Shelter", request.ExtraContext, StringComparison.Ordinal);
            Assert.Contains("15 (unmet) Str", request.ExtraContext, StringComparison.Ordinal);
            Assert.Contains("15 (unmet) Dex", request.ExtraContext, StringComparison.Ordinal);
            Assert.Contains("rank every candidate in one compact line each", request.ExtraContext, StringComparison.Ordinal);
        }
        finally
        {
            await harness.Orch.CloseAsync();
        }
    }
}
