using Backseat.Core.Contracts;
using Backseat.Core.Guides;
using Xunit;

namespace Backseat.Core.Tests.Guides;

public sealed class BuildStageMatcherTests
{
    private static ClientLogState Live(
        string zone = "",
        int? areaLevel = null,
        int? level = null,
        bool connected = true)
    {
        return new ClientLogState
        {
            Zone = zone,
            AreaLevel = areaLevel,
            Level = level,
            Connected = connected,
            Path = connected ? "Client.txt" : "",
        };
    }

    private static void AssertNoEmDash(ActiveBuildStageInfo? info)
    {
        if (info is null)
        {
            return;
        }

        Assert.DoesNotContain("\u2014", info.StageTitle, StringComparison.Ordinal);
        Assert.DoesNotContain("\u2014", info.MatchReason, StringComparison.Ordinal);
        Assert.DoesNotContain("\u2014", info.NextMilestone, StringComparison.Ordinal);
        foreach (string highlight in info.Highlights)
        {
            Assert.DoesNotContain("\u2014", highlight, StringComparison.Ordinal);
        }
    }

    [Fact]
    public void Poe2_fixture_matches_area_buckets_with_reasons_highlights_and_next_milestones()
    {
        string markdown = GuideTestSupport.ReadFixture("poe2-guide.md");
        var matcher = new BuildStageMatcher();

        ActiveBuildStageInfo? act1 = matcher.Match(markdown, Live("Clearfell", areaLevel: 4));
        Assert.NotNull(act1);
        Assert.Equal("Act 1", act1.StageTitle);
        Assert.Equal("act1", act1.Bucket);
        Assert.Equal("Act 1 \u00b7 Area 4", act1.MatchReason);
        Assert.Equal("Act 2", act1.NextMilestone);
        Assert.Equal("Essence Drain (lvl 6+): Swift Affliction, Chain", act1.Highlights[0]);
        AssertNoEmDash(act1);

        ActiveBuildStageInfo? act2 = matcher.Match(markdown, Live("Traitor's Passage", areaLevel: 21));
        Assert.NotNull(act2);
        Assert.Equal("Act 2", act2.StageTitle);
        Assert.Equal("act2", act2.Bucket);
        Assert.Equal("Act 2 \u00b7 Area 21", act2.MatchReason);
        Assert.Equal("Act 3", act2.NextMilestone);

        ActiveBuildStageInfo? act3 = matcher.Match(markdown, Live(areaLevel: 40));
        Assert.NotNull(act3);
        Assert.Equal("Act 3", act3.StageTitle);
        Assert.Equal("act3", act3.Bucket);
        Assert.Equal("Act 4 to Endgame", act3.NextMilestone);

        ActiveBuildStageInfo? cruel = matcher.Match(markdown, Live(areaLevel: 50));
        Assert.NotNull(cruel);
        Assert.Equal("Act 4 to Endgame", cruel.StageTitle);
        Assert.Equal("cruel", cruel.Bucket);
        Assert.Equal("Early Endgame", cruel.NextMilestone);

        ActiveBuildStageInfo? endgame = matcher.Match(markdown, Live(areaLevel: 70));
        Assert.NotNull(endgame);
        Assert.Equal("Early Endgame", endgame.StageTitle);
        Assert.Equal("endgame", endgame.Bucket);
        Assert.Equal("Endgame (Low Life)", endgame.NextMilestone);
        AssertNoEmDash(endgame);
    }

    [Theory]
    [InlineData(1, "Act 1", "act1")]
    [InlineData(16, "Act 1", "act1")]
    [InlineData(17, "Act 2", "act2")]
    [InlineData(32, "Act 2", "act2")]
    [InlineData(33, "Act 3", "act3")]
    [InlineData(45, "Act 3", "act3")]
    [InlineData(46, "Act 4 to Endgame", "cruel")]
    [InlineData(64, "Act 4 to Endgame", "cruel")]
    [InlineData(65, "Early Endgame", "endgame")]
    [InlineData(100, "Early Endgame", "endgame")]
    public void Area_level_boundaries_map_to_expected_stage_title_and_bucket(
        int areaLevel,
        string expectedTitle,
        string expectedBucket)
    {
        string markdown = GuideTestSupport.ReadFixture("poe2-guide.md");
        var matcher = new BuildStageMatcher();

        ActiveBuildStageInfo? info = matcher.Match(markdown, Live(areaLevel: areaLevel));

        Assert.NotNull(info);
        Assert.Equal(expectedTitle, info.StageTitle);
        Assert.Equal(expectedBucket, info.Bucket);
        Assert.Equal($"{BucketTitle(expectedBucket)} \u00b7 Area {areaLevel}", info.MatchReason);
    }

    private static string BucketTitle(string bucket)
    {
        return bucket switch
        {
            "act1" => "Act 1",
            "act2" => "Act 2",
            "act3" => "Act 3",
            "cruel" => "Cruel",
            "endgame" => "Endgame",
            _ => "",
        };
    }

    [Theory]
    [InlineData("Clearfell", "Act 1", "act1")]
    [InlineData("The Riverbank", "Act 1", "act1")]
    [InlineData("Traitor's Passage", "Act 2", "act2")]
    [InlineData("Utzaal", "Act 3", "act3")]
    [InlineData("Cruel Interlude", "Act 4 to Endgame", "cruel")]
    [InlineData("Hideout", "Early Endgame", "endgame")]
    [InlineData("Waystone Atlas", "Early Endgame", "endgame")]
    public void Zone_keywords_resolve_when_area_level_is_absent(
        string zone,
        string expectedTitle,
        string expectedBucket)
    {
        string markdown = GuideTestSupport.ReadFixture("poe2-guide.md");
        var matcher = new BuildStageMatcher();

        ActiveBuildStageInfo? info = matcher.Match(markdown, Live(zone));

        Assert.NotNull(info);
        Assert.Equal(expectedTitle, info.StageTitle);
        Assert.Equal(expectedBucket, info.Bucket);
        Assert.StartsWith($"{BucketTitle(expectedBucket)} \u00b7 ", info.MatchReason, StringComparison.Ordinal);
        Assert.Contains(zone, info.MatchReason, StringComparison.Ordinal);
    }

    [Fact]
    public void Zone_and_area_mismatch_prefers_area_level_and_reports_area_reason()
    {
        string markdown = GuideTestSupport.ReadFixture("poe2-guide.md");
        var matcher = new BuildStageMatcher();

        ActiveBuildStageInfo? info = matcher.Match(markdown, Live("Clearfell", areaLevel: 21));

        Assert.NotNull(info);
        Assert.Equal("Act 2", info.StageTitle);
        Assert.Equal("Act 2 \u00b7 Area 21", info.MatchReason);
    }

    [Fact]
    public void Explicit_title_level_ranges_select_specific_endgame_stage_and_override_default()
    {
        const string markdown = """
## Act 1 (Lvl 1-16)
- Early push

## Act 2 (Lvl 17-32)
- Mid push

## Act 3 (Lvl 33-45)
- Late push

## Act 4 to Endgame (Lvl 46-64)
- Cruel push

## Early Endgame (Lvl 65-89)
- Map push

## Endgame (Lvl 90+)
- Pinnacle push
""";
        var matcher = new BuildStageMatcher();

        ActiveBuildStageInfo? early = matcher.Match(markdown, Live(areaLevel: 70));
        Assert.NotNull(early);
        Assert.Equal("Early Endgame (Lvl 65-89)", early.StageTitle);
        Assert.Equal("Endgame (Lvl 90+)", early.NextMilestone);

        ActiveBuildStageInfo? late = matcher.Match(markdown, Live(areaLevel: 90, level: 90));
        Assert.NotNull(late);
        Assert.Equal("Endgame (Lvl 90+)", late.StageTitle);
        Assert.Equal("", late.NextMilestone);

        ActiveBuildStageInfo? rangeTitle = matcher.Match(markdown, Live(areaLevel: 25));
        Assert.NotNull(rangeTitle);
        Assert.Equal("Act 2 (Lvl 17-32)", rangeTitle.StageTitle);
    }

    [Fact]
    public void Numeric_range_only_title_is_classified_from_its_parsed_range()
    {
        const string markdown = """
## Lvl 25-40
- Mid game goals
""";
        var matcher = new BuildStageMatcher();

        ActiveBuildStageInfo? info = matcher.Match(markdown, Live(areaLevel: 28));

        Assert.NotNull(info);
        Assert.Equal("Lvl 25-40", info.StageTitle);
        Assert.Equal("act2", info.Bucket);
        Assert.Equal("", info.NextMilestone);
    }

    [Fact]
    public void Level_fallback_matches_explicit_range_and_uses_level_reason()
    {
        const string markdown = """
## Act 1 (Lvl 1-16)
- Early

## Act 2 (Lvl 20-30)
- Mid
""";
        var matcher = new BuildStageMatcher();

        ActiveBuildStageInfo? info = matcher.Match(markdown, Live(level: 25));

        Assert.NotNull(info);
        Assert.Equal("Act 2 (Lvl 20-30)", info.StageTitle);
        Assert.Equal("act2", info.Bucket);
        Assert.Equal("Act 2 \u00b7 Lv 25", info.MatchReason);
        Assert.Equal("", info.NextMilestone);
    }

    [Fact]
    public void Act_4_to_endgame_classifies_as_cruel_before_endgame_rule()
    {
        const string markdown = """
## Act 4 to Endgame
- Cruel goals
""";
        var matcher = new BuildStageMatcher();

        ActiveBuildStageInfo? info = matcher.Match(markdown, Live(areaLevel: 55));

        Assert.NotNull(info);
        Assert.Equal("cruel", info.Bucket);
        Assert.Equal("Cruel \u00b7 Area 55", info.MatchReason);
    }

    [Fact]
    public void Highlights_are_capped_formatted_truncated_and_sanitized()
    {
        string longWord = new string('x', 180);
        string emDash = "\u2014";
        string markdown = $"""
## Act 1
- **One:** Detail one
- Two
- **Three {emDash} Label:** Detail {emDash} value
- Four
- Five
- {longWord}
""";
        var matcher = new BuildStageMatcher();

        ActiveBuildStageInfo? info = matcher.Match(markdown, Live(areaLevel: 4));

        Assert.NotNull(info);
        Assert.Equal(4, info.Highlights.Count);
        Assert.Equal("One: Detail one", info.Highlights[0]);
        Assert.Equal("Two", info.Highlights[1]);
        Assert.Equal("Three - Label: Detail - value", info.Highlights[2]);
        Assert.Equal("Four", info.Highlights[3]);
        Assert.DoesNotContain(info.Highlights, static line => line.Contains('\u2014', StringComparison.Ordinal));
    }

    [Fact]
    public void Long_highlight_is_truncated_to_limit_with_ellipsis()
    {
        string longBullet = new('a', 200);
        string markdown = $"## Act 1\n- {longBullet}\n";
        var matcher = new BuildStageMatcher();

        ActiveBuildStageInfo? info = matcher.Match(markdown, Live(areaLevel: 4));

        Assert.NotNull(info);
        string highlight = Assert.Single(info.Highlights);
        Assert.Equal(BuildStageMatcher.MaxHighlightLength, highlight.Length);
        Assert.EndsWith("...", highlight, StringComparison.Ordinal);
        Assert.True(string.CompareOrdinal(highlight, longBullet) < 0);
    }

    [Fact]
    public void Long_zone_is_truncated_in_match_reason()
    {
        string zone = "Clearfell " + new string('a', 80);
        string markdown = GuideTestSupport.ReadFixture("poe2-guide.md");
        var matcher = new BuildStageMatcher();

        ActiveBuildStageInfo? info = matcher.Match(markdown, Live(zone));

        Assert.NotNull(info);
        Assert.StartsWith("Act 1 \u00b7 ", info.MatchReason, StringComparison.Ordinal);
        Assert.EndsWith("...", info.MatchReason, StringComparison.Ordinal);
        Assert.Equal("Act 1".Length + " \u00b7 ".Length + BuildStageMatcher.MaxMatchZoneLength + 3, info.MatchReason.Length);
    }

    [Fact]
    public void Disconnected_empty_generic_whitespace_and_malformed_inputs_return_null_without_throwing()
    {
        var matcher = new BuildStageMatcher();
        string poe2 = GuideTestSupport.ReadFixture("poe2-guide.md");
        string generic = GuideTestSupport.ReadFixture("generic-guide.md");

        Assert.Null(matcher.Match(poe2, Live(areaLevel: 4, connected: false)));
        Assert.Null(matcher.Match(poe2, null));
        Assert.Null(matcher.Match(poe2, Live()));
        Assert.Null(matcher.Match(null, Live(areaLevel: 4)));
        Assert.Null(matcher.Match("", Live(areaLevel: 4)));
        Assert.Null(matcher.Match("   \n\t ", Live(areaLevel: 4)));
        Assert.Null(matcher.Match(generic, Live(areaLevel: 4)));
        Assert.Null(matcher.Match("no headings here at all", Live(areaLevel: 4)));
        Assert.Null(matcher.Match("###\n## \n---\n", Live(areaLevel: 4)));
        Assert.Null(matcher.Match(poe2, new ClientLogState { Connected = true, Zone = "Somewhere Unknown" }));
        Assert.Null(matcher.Match("## Act 1\n- goal", new ClientLogState { Connected = true, Zone = "Unknown Place" }));
    }

    [Fact]
    public void Generic_profile_without_trackable_stage_titles_returns_null()
    {
        const string markdown = """
## Voice & Response Style
- Keep it short

## Gameplay & Lookup Rules
- Use search when unsure

## Current Game Notes
- None
""";
        var matcher = new BuildStageMatcher();

        Assert.Null(matcher.Match(markdown, Live(areaLevel: 10)));
    }

    [Fact]
    public void Highlight_with_only_detail_formats_without_colon()
    {
        const string markdown = """
## Act 1
- **:** Only detail
""";
        var matcher = new BuildStageMatcher();

        ActiveBuildStageInfo? info = matcher.Match(markdown, Live(areaLevel: 3));

        Assert.NotNull(info);
        Assert.Equal("Only detail", Assert.Single(info.Highlights));
    }
}
