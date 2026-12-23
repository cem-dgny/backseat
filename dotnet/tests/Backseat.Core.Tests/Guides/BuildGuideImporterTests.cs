using Backseat.Core.Contracts;
using Backseat.Core.Guides;
using Xunit;

namespace Backseat.Core.Tests.Guides;

public sealed class BuildGuideImporterTests
{
    private static readonly GameProfile Poe2 = new("poe2", "Path of Exile 2")
    {
        PromptFile = "profiles/poe2.md",
    };

    private static readonly GameProfile General = new("general", "General Gaming")
    {
        PromptFile = "profiles/general.md",
    };

    [Fact]
    public void Renders_mobalytics_build_json_to_expected_markdown()
    {
        string json = GuideTestSupport.ReadFixture("mobalytics.build.json");

        GuideImport imported = BuildGuideImporter.Import(
            content: null,
            files: [new GuideFilePayload { Name = "ed-lich.build", Content = json }],
            Poe2);

        Assert.Equal("ED Contagion Lich", imported.InferredName);
        Assert.Equal("ed-lich.build", imported.InferredSource);
        Assert.Equal(
            ("""
## Active Build: ED Contagion Lich

- **Class:** Witch
- **Ascendancy:** Lich
- **Author:** DEADRABB1T
- **Guide URL:** https://mobalytics.gg/poe-2/builds/example

### Build Overview
Chaos damage over time.

### Skill & Support Progression
- **Act 1**
  - **Essence Drain** (lvl 6+): Swift Affliction, Chain
  - **Contagion**: Unleash, Magnified Effect

### Passives
- **notables:**
- **Whispers of Doom**
- **Chaos Mastery** (weapon set 1)
- **keystones:**
- **Eldritch Battery**

### Gear & Mod Priorities
- **Weapon1:** Withered Wand
  - Blight Spire
  - 1. +1 to Chaos Spell Skills
- **Body Armour1:** Item
  - Ghostwrithe</m>
  - +100 to maximum Energy Shield
""").Replace("\r\n", "\n", StringComparison.Ordinal),
            imported.Markdown);
    }

    [Fact]
    public void Renders_variants_and_wrapper_objects_to_expected_markdown()
    {
        string json = GuideTestSupport.ReadFixture("mobalytics-wrapper.build.json");

        GuideImport imported = BuildGuideImporter.Import(
            content: json,
            files: null,
            Poe2);

        Assert.Equal("Campaign Starter", imported.InferredName);
        Assert.Equal("", imported.InferredSource);
        Assert.Equal(
            ("""
## Active Build: Campaign Starter

- **Class:** Witch
- **Ascendancy:** Lich

### Build Overview
Early campaign setup.

### Skill & Support Progression
- **Act 1**
  - **Essence Drain** (lvl 6): Chain
  - **Contagion**

### Gear & Mod Priorities
- **Weapon1:** Withered Wand [Rare]
  - +1 to Chaos Spell Skills
  - Cast Speed
- **Belt:** Long Belt

## Active Build: Endgame Low Life

- **Class:** Witch
- **Ascendancy:** Lich

### Skill & Support Progression
- Not specified

### Passives
- **nodes:**
- **Chaos Mastery**
- **keystones:**
- **Eldritch Battery**

### Gear & Mod Priorities
- **Body Armour:** Ghostwrithe (lvl 60+)
""").Replace("\r\n", "\n", StringComparison.Ordinal),
            imported.Markdown);
    }

    [Fact]
    public void Accepts_json_with_leading_bom_and_pasted_content()
    {
        string json = "\uFEFF" + GuideTestSupport.ReadFixture("mobalytics.build.json");

        GuideImport imported = BuildGuideImporter.Import(content: json, files: null, Poe2);

        Assert.Equal("ED Contagion Lich", imported.InferredName);
        Assert.StartsWith("## Active Build: ED Contagion Lich", imported.Markdown, StringComparison.Ordinal);
        Assert.DoesNotContain("skillGroups", imported.Markdown, StringComparison.Ordinal);
    }

    [Fact]
    public void Infers_names_from_active_build_h1_and_file_stems()
    {
        GuideImport active = BuildGuideImporter.Import(
            content: "## Active Build: My Build (by Someone)\nBody",
            files: null,
            Poe2);
        Assert.Equal("My Build", active.InferredName);

        GuideImport h1 = BuildGuideImporter.Import(
            content: "# My H1 Guide\nBody",
            files: null,
            Poe2);
        Assert.Equal("My H1 Guide", h1.InferredName);

        GuideImport genericH1 = BuildGuideImporter.Import(
            content: "# Profile\nBody",
            files: [new GuideFilePayload { Name = "my_cool-build.md", Content = "Plain body" }],
            Poe2);
        Assert.Equal("my cool-build", genericH1.InferredName);
        Assert.Equal("my_cool-build.md", genericH1.InferredSource);

        GuideImport fallback = BuildGuideImporter.Import(content: null, files: null, General);
        Assert.Equal("General Gaming Guide", fallback.InferredName);
        Assert.Equal("", fallback.Markdown);
        Assert.Equal("", fallback.InferredSource);
    }

    [Fact]
    public void Combines_plain_markdown_sources_in_order_and_ignores_blank_pieces()
    {
        GuideImport imported = BuildGuideImporter.Import(
            content: "  Pasted body \r\n",
            files:
            [
                new GuideFilePayload { Name = " part1.md ", Content = "Part One\r\nText" },
                new GuideFilePayload { Name = "empty.md", Content = "   " },
                new GuideFilePayload { Name = "part2.txt", Content = "\rPart Two" },
                new GuideFilePayload { Name = "   ", Content = "Unnamed content" },
            ],
            Poe2);

        Assert.Equal(
            "Pasted body\n\nPart One\nText\n\nPart Two\n\nUnnamed content",
            imported.Markdown);
        Assert.Equal("part1.md, empty.md, part2.txt", imported.InferredSource);
        Assert.Equal("part1", imported.InferredName);
    }

    [Fact]
    public void Non_build_json_falls_back_to_plain_markdown()
    {
        const string text = "{\"foo\": \"bar\"}";

        GuideImport imported = BuildGuideImporter.Import(
            content: text,
            files: [new GuideFilePayload { Name = "notes.json", Content = text }],
            Poe2);

        Assert.Equal("notes.json", imported.InferredSource);
        Assert.Equal("notes", imported.InferredName);
        Assert.Equal(text + "\n\n" + text, imported.Markdown);
        Assert.Null(BuildGuideImporter.ParseBuildJsonMarkdown("{broken"));
        Assert.Null(BuildGuideImporter.ParseBuildJsonMarkdown("not json"));
    }
}
