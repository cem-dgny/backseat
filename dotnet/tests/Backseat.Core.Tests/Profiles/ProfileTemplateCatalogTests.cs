using Backseat.Core.Guides;
using Backseat.Core.Profiles;
using Xunit;

namespace Backseat.Core.Tests.Profiles;

public sealed class ProfileTemplateCatalogTests
{
    [Fact]
    public void Catalog_exposes_exact_five_immutable_templates()
    {
        IReadOnlyList<Backseat.Core.Contracts.ProfileTemplate> templates = ProfileTemplateCatalog.Templates;

        Assert.Equal(5, templates.Count);
        Assert.Equal(["general", "poe2", "souls", "crpg", "coop"], templates.Select(t => t.Id).ToArray());
        Assert.Equal(
            ["General Gaming", "Action RPG (PoE2)", "Souls / Action", "CRPG / Strategy", "Co-op / Shooter"],
            templates.Select(t => t.Label).ToArray());
        Assert.Equal(
            ["General Gaming", "Path of Exile 2", "Souls / Action", "CRPG / Strategy", "Co-op / Shooter"],
            templates.Select(t => t.DefaultDisplayName).ToArray());
        Assert.Equal(
            ["general", "poe2", "souls", "crpg", "coop"],
            templates.Select(t => t.DefaultKey).ToArray());
        Assert.Equal(
            ["generic", "poe2", "generic", "generic", "generic"],
            templates.Select(t => t.MemorySchema).ToArray());
        Assert.Equal(
            [
                "Fast spoken answers for any game with optional lookup notes.",
                "Path of Exile 2 gear, gems, and campaign stage tracking.",
                "Boss patterns, dodge timing, and weapon upgrade advice.",
                "Quests, companions, builds, and tactical combat answers.",
                "Loadouts, objectives, boss phases, and team coordination.",
            ],
            templates.Select(t => t.Description).ToArray());

        Assert.Equal(
            "gaming, boss, build, loadout, HUD, quest, inventory, damage, cooldown, DPS, buff, debuff",
            templates[0].WhisperPrompt);
        Assert.Equal(
            "Path of Exile 2, PoE2, Exalted Orb, Divine Orb, Chaos Orb, Vaal Orb, Regal, Alchemy, Spirit, "
                + "Energy Shield, Evasion, Armour, DPS, affixes, prefix, suffix, implicit, corrupted, Ascendancy, "
                + "Waystone, Breach, Delirium, Ritual, Expedition, Atlas",
            templates[1].WhisperPrompt);
        Assert.Equal("boss, build, weapon, parry, dodge, stamina, posture, upgrade, shortcut, phase", templates[2].WhisperPrompt);
        Assert.Equal("quest, companion, dialogue, build, class, spell, inventory, tactics, turn, initiative", templates[3].WhisperPrompt);
        Assert.Equal("loadout, mission, objective, boss, loot, build, team, gear, ability, cooldown", templates[4].WhisperPrompt);
    }

    [Fact]
    public void Every_starter_and_whisper_prompt_is_non_empty_plain_text_without_em_dashes_or_emoji()
    {
        foreach (var template in ProfileTemplateCatalog.Templates)
        {
            Assert.False(string.IsNullOrWhiteSpace(template.StarterPrompt), template.Id);
            Assert.False(string.IsNullOrWhiteSpace(template.WhisperPrompt), template.Id);
            AssertNoForbiddenCharacters(template.StarterPrompt, template.Id);
            AssertNoForbiddenCharacters(template.WhisperPrompt, template.Id);
            Assert.DoesNotContain("\r", template.StarterPrompt, StringComparison.Ordinal);
            Assert.DoesNotContain("\r", template.WhisperPrompt, StringComparison.Ordinal);
        }
    }

    private static void AssertNoForbiddenCharacters(string text, string templateId)
    {
        Assert.DoesNotContain("\u2014", text, StringComparison.Ordinal);
        foreach (char ch in text)
        {
            Assert.False(char.IsSurrogate(ch), $"{templateId} contains surrogate character U+{(int)ch:X4}");
            bool isEmoji = ch is (>= '\u2600' and <= '\u27BF')
                or '\uFE0F'
                or '\u200D'
                or (>= '\uD83C' and <= '\uDBFF');
            Assert.False(isEmoji, $"{templateId} contains emoji-range character U+{(int)ch:X4}");
        }
    }

    [Fact]
    public void Find_returns_matching_template_and_null_for_null_or_unknown()
    {
        Assert.Equal("poe2", ProfileTemplateCatalog.Find("poe2")?.Id);
        Assert.Equal("general", ProfileTemplateCatalog.Find(" GENERAL ")?.Id);
        Assert.Null(ProfileTemplateCatalog.Find(null));
        Assert.Null(ProfileTemplateCatalog.Find(""));
        Assert.Null(ProfileTemplateCatalog.Find("unknown"));
    }

    [Fact]
    public void Poe2_starter_contains_expected_headings_and_parses_through_build_stage_parser()
    {
        var poe2 = ProfileTemplateCatalog.Find("poe2");
        Assert.NotNull(poe2);

        Assert.Contains("## Act 1", poe2.StarterPrompt, StringComparison.Ordinal);
        Assert.Contains("## Act 2", poe2.StarterPrompt, StringComparison.Ordinal);
        Assert.Contains("## Act 3", poe2.StarterPrompt, StringComparison.Ordinal);
        Assert.Contains("## Act 4 to Endgame", poe2.StarterPrompt, StringComparison.Ordinal);
        Assert.Contains("## Early Endgame", poe2.StarterPrompt, StringComparison.Ordinal);
        Assert.Contains("## Endgame (Low Life)", poe2.StarterPrompt, StringComparison.Ordinal);

        IReadOnlyList<BuildStage> stages = BuildStageParser.Parse(poe2.StarterPrompt);
        Assert.Equal(
            ["Act 1", "Act 2", "Act 3", "Act 4 to Endgame", "Early Endgame", "Endgame (Low Life)"],
            stages.Select(stage => stage.Title).ToArray());
        Assert.All(stages, stage => Assert.NotEmpty(stage.Id));

        var matcher = new BuildStageMatcher();
        ActiveBuildStageInfo? info = matcher.Match(
            poe2.StarterPrompt,
            new Backseat.Core.Contracts.ClientLogState
            {
                Connected = true,
                AreaLevel = 21,
                Zone = "Traitor's Passage",
            });
        Assert.NotNull(info);
        Assert.Equal("Act 2", info.StageTitle);
        Assert.Equal("Act 3", info.NextMilestone);
    }

    [Fact]
    public void Generic_starter_and_other_templates_include_voice_and_notes_sections()
    {
        foreach (string id in new[] { "general", "souls", "crpg", "coop" })
        {
            var template = ProfileTemplateCatalog.Find(id);
            Assert.NotNull(template);
            Assert.Contains("## Voice & Response Style", template.StarterPrompt, StringComparison.Ordinal);
            Assert.Contains("## Gameplay & Lookup Rules", template.StarterPrompt, StringComparison.Ordinal);
            Assert.Contains("## Current Game Notes", template.StarterPrompt, StringComparison.Ordinal);
            Assert.DoesNotContain("## Act 1", template.StarterPrompt, StringComparison.Ordinal);
        }
    }
}
