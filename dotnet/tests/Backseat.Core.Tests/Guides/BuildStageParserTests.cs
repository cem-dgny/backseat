using Backseat.Core.Guides;
using Xunit;

namespace Backseat.Core.Tests.Guides;

public sealed class BuildStageParserTests
{
    [Fact]
    public void Parses_poe2_progression_stages_links_and_gear_targets()
    {
        string markdown = GuideTestSupport.ReadFixture("poe2-guide.md");

        IReadOnlyList<BuildStage> stages = BuildStageParser.Parse(markdown);

        Assert.Equal(
            [
                "Act 1",
                "Act 2",
                "Act 3",
                "Act 4 to Endgame",
                "Early Endgame",
                "Endgame (Low Life)",
            ],
            stages.Select(stage => stage.Title).ToArray());
        Assert.Equal(stages.Count, stages.Select(stage => stage.Id).Distinct().Count());

        BuildStage act1 = stages[0];
        BuildSection skillSection = Assert.Single(
            act1.Sections,
            section => section.Title.Contains("Skill", StringComparison.Ordinal));
        Assert.Equal(
            new BuildBullet { Label = "Essence Drain (lvl 6+)", Detail = "Swift Affliction, Chain" },
            skillSection.Bullets[0]);
        Assert.Equal(
            new BuildBullet { Label = "Unearth, Entangle", Detail = "" },
            skillSection.Bullets[2]);

        BuildSection campaignGear = Assert.Single(
            act1.Sections,
            section => section.Title.Contains("Gear", StringComparison.Ordinal));
        Assert.Equal("Weapon 1 (Withered Wand)", campaignGear.Bullets[0].Label);
        Assert.Equal("+1 Chaos Spell Skills, Cast Speed", campaignGear.Bullets[0].Detail);

        BuildSection endgameGear = Assert.Single(
            stages[4].Sections,
            section => section.Title.Contains("Gear", StringComparison.Ordinal));
        Assert.Contains(
            endgameGear.Bullets,
            bullet => bullet.Label == "Belt (Unique)" && bullet.Detail == "Ingenuity");

        string serialized = string.Join(
            "\n",
            stages.Select(stage => $"{stage.Id}|{stage.Title}|{stage.Subtitle}|"
                + string.Join(",", stage.Sections.Select(section =>
                    $"{section.Title}:{string.Join(";", section.Bullets.Select(b => b.Label + "=" + b.Detail))}"))));
        Assert.DoesNotContain("**", serialized, StringComparison.Ordinal);
        Assert.DoesNotContain("###", serialized, StringComparison.Ordinal);
        Assert.DoesNotContain("\u2014", serialized, StringComparison.Ordinal);
    }

    [Fact]
    public void Falls_back_to_top_level_headings_for_generic_profiles()
    {
        string markdown = GuideTestSupport.ReadFixture("generic-guide.md");

        IReadOnlyList<BuildStage> stages = BuildStageParser.Parse(markdown);

        Assert.Equal(
            [
                "Voice & Response Style",
                "Gameplay & Lookup Rules",
                "Current Game Notes",
            ],
            stages.Select(stage => stage.Title).ToArray());
        Assert.Contains("fast, concise", stages[0].Sections[0].Paragraphs[0], StringComparison.Ordinal);
        Assert.Equal(
            new BuildBullet { Label = "Keep answers to 1 to 3 short spoken sentences.", Detail = "" },
            stages[0].Sections[0].Bullets[0]);
        Assert.Equal(
            new BuildBullet { Label = "If unsure, use search_web right away.", Detail = "" },
            stages[1].Sections[0].Bullets[1]);
        Assert.Empty(stages[2].Sections);
    }

    [Fact]
    public void Supports_explicit_heading_stages_and_plain_markdown()
    {
        const string markdown = """
## Act 1
- First step: open the gate
### Gear
- **Helm:** Life
## Act 2
- Second step
""";

        IReadOnlyList<BuildStage> headingStages = BuildStageParser.Parse(markdown);

        Assert.Equal(["Act 1", "Act 2"], headingStages.Select(stage => stage.Title).ToArray());
        Assert.Equal(
            ["Act 1", "Gear"],
            headingStages[0].Sections.Select(section => section.Title).ToArray());
        Assert.Equal(
            new BuildBullet { Label = "First step", Detail = "open the gate" },
            headingStages[0].Sections[0].Bullets[0]);
        Assert.Equal(
            new BuildBullet { Label = "Helm", Detail = "Life" },
            headingStages[0].Sections[1].Bullets[0]);

        IReadOnlyList<BuildStage> plain = BuildStageParser.Parse("Just one note.\n- Keep it simple");

        BuildStage only = Assert.Single(plain);
        Assert.Equal("Notes", only.Title);
        Assert.Equal("notes", only.Id);
        Assert.Equal("Just one note.", only.Sections[0].Paragraphs[0]);
        Assert.Equal(new BuildBullet { Label = "Keep it simple", Detail = "" }, only.Sections[0].Bullets[0]);
        Assert.Empty(BuildStageParser.Parse("   "));
    }

    [Fact]
    public void Cleans_em_dashes_markup_and_assigns_unique_slugs()
    {
        const string markdown = "## Act 1 \u2014 Leveling\n"
            + "- **Helm:** Life\n"
            + "## Act 1 - Leveling\n"
            + "- Second step\n"
            + "## Act 1: Leveling\n"
            + "- Third step\n";

        IReadOnlyList<BuildStage> stages = BuildStageParser.Parse(markdown);

        Assert.Equal(3, stages.Count);
        Assert.Equal("Act 1 - Leveling", stages[0].Title);
        Assert.Equal("act-1-leveling", stages[0].Id);
        Assert.Equal("act-1-leveling-2", stages[1].Id);
        Assert.Equal("act-1-leveling-3", stages[2].Id);
        Assert.Equal("Act 1 - Leveling", stages[1].Title);

        IReadOnlyList<BuildStage> amp = BuildStageParser.Parse("## A & B\n- One");
        Assert.Equal("a-and-b", Assert.Single(amp).Id);
    }

    [Fact]
    public void Parses_content_edges_code_fences_quotes_headings_and_long_colons()
    {
        const string markdown = """
## Act 1
Paragraph line one
> quoted line
Paragraph line two

```
ignored code fence
```
- **Bold label**: bold detail
- https://example.com/path
- Plain colon label: detail here
1. Ordered item
- This colon is deliberately placed after the seventy-two character boundary check so it stays one label: nope
""";

        IReadOnlyList<BuildStage> stage = BuildStageParser.Parse(markdown);

        BuildStage act1 = Assert.Single(stage);
        BuildSection first = Assert.Single(act1.Sections);
        Assert.Equal(
            ["Paragraph line one quoted line Paragraph line two", "ignored code fence"],
            first.Paragraphs);
        Assert.Equal(
            new BuildBullet { Label = "Bold label", Detail = "bold detail" },
            first.Bullets[0]);
        Assert.Equal(
            new BuildBullet { Label = "https://example.com/path", Detail = "" },
            first.Bullets[1]);
        Assert.Equal(
            new BuildBullet { Label = "Plain colon label", Detail = "detail here" },
            first.Bullets[2]);
        Assert.Equal(
            new BuildBullet { Label = "Ordered item", Detail = "" },
            first.Bullets[3]);
        Assert.Equal("", first.Bullets[4].Detail);
        Assert.Contains("nope", first.Bullets[4].Label, StringComparison.Ordinal);
    }

    [Fact]
    public void Extracts_bold_stage_groups_with_heading_subtitles()
    {
        const string markdown = """
## Build Plan
### Skills
- **Act 1:**
  - Essence Drain: Chain
  - **Contagion**: Unleash

- **Act 2:**
  - Bonestorm
""";

        IReadOnlyList<BuildStage> stages = BuildStageParser.Parse(markdown);

        Assert.Equal(["Act 1", "Act 2"], stages.Select(stage => stage.Title).ToArray());
        Assert.Equal("Skills", stages[0].Subtitle);
        Assert.Equal("Skills", stages[0].Sections[0].Title);
        Assert.Equal(
            new BuildBullet { Label = "Essence Drain", Detail = "Chain" },
            stages[0].Sections[0].Bullets[0]);
        Assert.Equal(
            new BuildBullet { Label = "Contagion", Detail = "Unleash" },
            stages[0].Sections[0].Bullets[1]);
        Assert.Equal(new BuildBullet { Label = "Bonestorm", Detail = "" }, stages[1].Sections[0].Bullets[0]);
    }

    [Fact]
    public void ParseHighlights_prefers_first_useful_stage_and_skips_meta_headings()
    {
        const string markdown = """
# Path of Exile 2 Copilot Profile

## Voice & Response Style
- Never use markdown.

## Active Build: ED Contagion Lich
### Act 1
- **Essence Drain:** Chain
- Contagion: Unleash
- Unearth
- Entangle

#### Gear
- **Weapon:** Withered Wand
""";

        IReadOnlyList<BuildHighlightSection> highlights = BuildStageParser.ParseHighlights(markdown);

        Assert.Equal(2, highlights.Count);
        Assert.Equal("Act 1", highlights[0].Heading);
        Assert.Equal(
            [
                "Essence Drain: Chain",
                "Contagion: Unleash",
                "Unearth: ",
                "Entangle: ",
            ],
            highlights[0].Bullets);
        Assert.Equal("Act 1 \u00b7 Gear", highlights[1].Heading);
        Assert.Equal(["Weapon: Withered Wand"], highlights[1].Bullets);
    }

    [Fact]
    public void ParseHighlights_falls_back_to_scanning_headings_and_bullets()
    {
        const string markdown = """
## Voice & Response Style
- Ignored meta

### Build Notes
- **Gear:** Life
- **Resistances:** Fire
- Third
- Fourth
- Fifth ignored

### Extra
- **Ring:** Chaos
""";

        IReadOnlyList<BuildHighlightSection> highlights = BuildStageParser.ParseHighlights(markdown);

        Assert.Equal(2, highlights.Count);
        Assert.Equal("Build Notes", highlights[0].Heading);
        Assert.Equal(["Gear: Life", "Resistances: Fire", "Third", "Fourth"], highlights[0].Bullets);
        Assert.Equal("Extra", highlights[1].Heading);
        Assert.Equal(["Ring: Chaos"], highlights[1].Bullets);
    }
}
