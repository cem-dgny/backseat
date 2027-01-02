using Backseat.Core.Contracts;
using Backseat.Core.Guides;
using Xunit;

namespace Backseat.Core.Tests.Guides;

public sealed class BuildGuidePromptContextTests
{
    private const string TrailingProfileBullet = BuildGuidePromptTestData.TrailingProfileBullet;

    private static ClientLogState LiveAt(int areaLevel, string zone = "")
    {
        return new ClientLogState
        {
            Connected = true,
            AreaLevel = areaLevel,
            Zone = zone,
            Path = "Client.txt",
        };
    }

    [Fact]
    public void Compact_system_prompt_keeps_rules_index_and_trailing_profile_and_drops_stage_bodies()
    {
        string full = BuildGuidePromptTestData.BuildEightStageGuide();
        string compact = BuildGuidePromptContext.CompactSystemPrompt(full);

        Assert.Contains("# Path of Exile 2 Companion Profile", compact, StringComparison.Ordinal);
        Assert.Contains("## Gameplay & Lookup Rules", compact, StringComparison.Ordinal);
        Assert.Contains("## Build Guide Stage Index", compact, StringComparison.Ordinal);
        Assert.Contains("Full Build Guide stages (8)", compact, StringComparison.Ordinal);
        foreach (string title in BuildGuidePromptTestData.StageTitles)
        {
            Assert.Contains(title, compact, StringComparison.Ordinal);
        }

        for (int index = 0; index < BuildGuidePromptTestData.StageTitles.Length; index++)
        {
            Assert.DoesNotContain(
                BuildGuidePromptTestData.StageMarker(index),
                compact,
                StringComparison.Ordinal);
        }

        Assert.Contains(TrailingProfileBullet, compact, StringComparison.Ordinal);
        Assert.DoesNotContain("\u2014", compact, StringComparison.Ordinal);
        Assert.True(
            compact.Length < full.Length / 4,
            $"Expected compact system prompt under a quarter of the full guide ({compact.Length} vs {full.Length}).");
    }

    [Fact]
    public void Active_stage_block_contains_only_active_and_next_stage_and_saves_turn_one_tokens()
    {
        string full = BuildGuidePromptTestData.BuildEightStageGuide();
        BuildGuidePromptContext.SplitBuildGuide split = BuildGuidePromptContext.Split(full);
        Assert.Equal(8, split.Stages.Count);

        var matcher = new BuildStageMatcher();
        ActiveBuildStageInfo? live = matcher.Match(full, LiveAt(21, "Traitor's Passage"));
        Assert.NotNull(live);
        Assert.Contains("Act 2 - SPARK", live!.StageTitle, StringComparison.Ordinal);

        BuildGuidePromptContext.ActiveStagePrompt prompt =
            BuildGuidePromptContext.BuildActiveStagePrompt(split, live);
        Assert.NotNull(prompt.Block);
        Assert.Equal(1, prompt.ActiveIndex);
        Assert.Equal(2, prompt.NextIndex);
        Assert.Contains("Active stage: Act 2 - SPARK", prompt.Block!, StringComparison.Ordinal);
        Assert.Contains("Next stage: Act 3 - SPARK", prompt.Block!, StringComparison.Ordinal);
        Assert.Contains(BuildGuidePromptTestData.StageMarker(1), prompt.Block!, StringComparison.Ordinal);
        Assert.Contains(BuildGuidePromptTestData.StageMarker(2), prompt.Block!, StringComparison.Ordinal);
        for (int index = 0; index < BuildGuidePromptTestData.StageTitles.Length; index++)
        {
            if (index is 1 or 2)
            {
                continue;
            }

            Assert.DoesNotContain(
                BuildGuidePromptTestData.StageMarker(index),
                prompt.Block!,
                StringComparison.Ordinal);
        }

        string compact = BuildGuidePromptContext.CompactSystemPrompt(full);
        int turnOneChars = compact.Length + prompt.Block!.Length;
        int fullChars = full.Length;
        int savedChars = fullChars - turnOneChars;
        int estimatedSavedTokens = savedChars / 4;

        Assert.True(fullChars >= 48_000, $"Synthetic guide should match the ~48.5k Turn 1 guide size (got {fullChars}).");
        Assert.True(
            savedChars >= 30_000,
            $"Expected at least 30k saved chars on Turn 1, got {savedChars} (full={fullChars}, turn1={turnOneChars}).");
        Assert.True(
            estimatedSavedTokens >= 8_000,
            $"Expected at least ~8k estimated saved tokens, got {estimatedSavedTokens}.");
        Assert.DoesNotContain("\u2014", prompt.Block!, StringComparison.Ordinal);
    }

    [Fact]
    public void Active_stage_falls_back_to_first_stage_when_live_state_is_missing()
    {
        BuildGuidePromptContext.SplitBuildGuide split =
            BuildGuidePromptContext.Split(BuildGuidePromptTestData.BuildEightStageGuide());

        BuildGuidePromptContext.ActiveStagePrompt prompt =
            BuildGuidePromptContext.BuildActiveStagePrompt(split, active: null);

        Assert.NotNull(prompt.Block);
        Assert.Equal(0, prompt.ActiveIndex);
        Assert.Equal(1, prompt.NextIndex);
        Assert.Contains("Active stage: Act 1 - SPARK", prompt.Block!, StringComparison.Ordinal);
        Assert.Contains("live stage not available", prompt.Block!, StringComparison.Ordinal);
        Assert.Contains(BuildGuidePromptTestData.StageMarker(0), prompt.Block!, StringComparison.Ordinal);
        Assert.Contains(BuildGuidePromptTestData.StageMarker(1), prompt.Block!, StringComparison.Ordinal);
        Assert.DoesNotContain(BuildGuidePromptTestData.StageMarker(2), prompt.Block!, StringComparison.Ordinal);
    }

    [Fact]
    public void Requested_other_stage_or_endgame_or_full_guide_is_loaded_on_demand()
    {
        BuildGuidePromptContext.SplitBuildGuide split =
            BuildGuidePromptContext.Split(BuildGuidePromptTestData.BuildEightStageGuide());

        Assert.Null(
            BuildGuidePromptContext.BuildRequestedStagesBlock(
                split,
                "Which item should I pick?",
                activeIndex: 1,
                nextIndex: 2));

        string? act5 = BuildGuidePromptContext.BuildRequestedStagesBlock(
            split,
            "What does the guide say for Act 5?",
            activeIndex: 1,
            nextIndex: 2);
        Assert.NotNull(act5);
        Assert.Contains("[BUILD GUIDE: ON-DEMAND STAGES]", act5!, StringComparison.Ordinal);
        Assert.Contains("Act 5 - SPARK", act5!, StringComparison.Ordinal);
        Assert.Contains(BuildGuidePromptTestData.StageMarker(4), act5!, StringComparison.Ordinal);
        Assert.DoesNotContain(BuildGuidePromptTestData.StageMarker(0), act5!, StringComparison.Ordinal);
        Assert.DoesNotContain(BuildGuidePromptTestData.StageMarker(3), act5!, StringComparison.Ordinal);

        string? endgame = BuildGuidePromptContext.BuildRequestedStagesBlock(
            split,
            "What should I do in the endgame?",
            activeIndex: 1,
            nextIndex: 2);
        Assert.NotNull(endgame);
        Assert.Contains(BuildGuidePromptTestData.StageMarker(6), endgame!, StringComparison.Ordinal);
        Assert.Contains(BuildGuidePromptTestData.StageMarker(7), endgame!, StringComparison.Ordinal);
        Assert.DoesNotContain(BuildGuidePromptTestData.StageMarker(0), endgame!, StringComparison.Ordinal);

        string? cruel = BuildGuidePromptContext.BuildRequestedStagesBlock(
            split,
            "What does the cruel section say?",
            activeIndex: 1,
            nextIndex: 2);
        Assert.NotNull(cruel);
        Assert.Contains(BuildGuidePromptTestData.StageMarker(3), cruel!, StringComparison.Ordinal);

        string? fullGuide = BuildGuidePromptContext.BuildRequestedStagesBlock(
            split,
            "Show me the full guide please.",
            activeIndex: 1,
            nextIndex: 2);
        Assert.NotNull(fullGuide);
        for (int index = 0; index < BuildGuidePromptTestData.StageTitles.Length; index++)
        {
            if (index is 1 or 2)
            {
                continue;
            }

            Assert.Contains(
                BuildGuidePromptTestData.StageMarker(index),
                fullGuide!,
                StringComparison.Ordinal);
        }

        Assert.Null(
            BuildGuidePromptContext.BuildRequestedStagesBlock(
                split,
                "What about Act 2?",
                activeIndex: 1,
                nextIndex: 2));
        Assert.Null(
            BuildGuidePromptContext.BuildRequestedStagesBlock(
                split,
                "What about Act 3?",
                activeIndex: 1,
                nextIndex: 2));
    }

    [Fact]
    public void Small_or_unstructured_guides_are_not_compacted()
    {
        const string twoStages = "## Act 1\n- One\n\n## Act 2\n- Two\n";
        Assert.Equal(twoStages, BuildGuidePromptContext.CompactSystemPrompt(twoStages));
        BuildGuidePromptContext.ActiveStagePrompt prompt =
            BuildGuidePromptContext.BuildActiveStagePrompt(
                BuildGuidePromptContext.Split(twoStages),
                active: null);
        Assert.Null(prompt.Block);
        Assert.Null(
            BuildGuidePromptContext.BuildRequestedStagesBlock(
                BuildGuidePromptContext.Split(twoStages),
                "show me the full guide",
                activeIndex: 0,
                nextIndex: 1));

        const string singleBuild = "# Path of Exile 2 Companion Profile\n\n"
            + "## Active Build: [1.0] ED Contagion Lich\n- Essence Drain\n";
        Assert.Equal(singleBuild, BuildGuidePromptContext.CompactSystemPrompt(singleBuild));

        const string plain = "Just notes without headings.";
        Assert.Equal(plain, BuildGuidePromptContext.CompactSystemPrompt(plain));
        Assert.Empty(BuildGuidePromptContext.Split(plain).Stages);
    }

    [Fact]
    public void Split_handles_fenced_headings_and_non_stage_sections()
    {
        const string markdown = "# Guide\n\n"
            + "## Act 1\n- Step one\n```\n## Act 2\n```\n- Step two\n\n"
            + "## Player Profile\n- Short answers\n\n"
            + "## Act 2\n- Step three\n";

        BuildGuidePromptContext.SplitBuildGuide split = BuildGuidePromptContext.Split(markdown);

        Assert.Equal(["Act 1", "Act 2"], split.Stages.Select(stage => stage.Title).ToArray());
        Assert.Contains("## Act 2", split.Stages[0].Markdown, StringComparison.Ordinal);
        Assert.Contains("Step two", split.Stages[0].Markdown, StringComparison.Ordinal);
        Assert.DoesNotContain("Step three", split.Stages[0].Markdown, StringComparison.Ordinal);
        Assert.Contains("Player Profile", split.Trailing, StringComparison.Ordinal);
        Assert.Contains("Short answers", split.Trailing, StringComparison.Ordinal);
        Assert.Contains("Step three", split.Stages[1].Markdown, StringComparison.Ordinal);
    }
}
