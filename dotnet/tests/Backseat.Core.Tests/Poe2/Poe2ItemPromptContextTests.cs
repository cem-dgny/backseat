using Backseat.Core.Contracts;
using Backseat.Core.Poe2;
using Xunit;

namespace Backseat.Core.Tests.Poe2;

public sealed class Poe2ItemPromptContextTests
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

    private const string EquippedBody = """
        Item Class: Body Armours
        Rarity: Rare
        Eagle Shroud
        Votive Raiment
        --------
        Energy Shield: 79
        +60 to maximum Life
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

    private const string CandidateBody = """
        Item Class: Body Armours
        Rarity: Rare
        Storm Pelt
        Votive Raiment
        --------
        Energy Shield: 110
        """;

    private const string CandidateBroodGuardian = """
        Item Class: Helmets
        Rarity: Rare
        Brood Guardian
        Feathered Tiara
        --------
        Requires: Level 30, 15 (unmet) Str, 15 (unmet) Dex
        --------
        Energy Shield: 20
        """;

    private const string CandidateRaptureCrest = """
        Item Class: Helmets
        Rarity: Rare
        Rapture Crest
        Feathered Tiara
        --------
        +31 to maximum Life
        +16% to Lightning Resistance
        20% reduced Attribute Requirements
        """;

    private const string SupportGem = """
        Item Class: Support Gems
        Rarity: Currency
        Mobility
        --------
        Requires: Level 1, 15 Dex
        --------
        Supports skills that move you
        """;

    private static IReadOnlyList<GearSlotInfo> Equipped()
    {
        return
        [
            new GearSlotInfo
            {
                Slot = "Body Armour",
                Occupied = true,
                Name = "Eagle Shroud",
                RawText = EquippedBody,
            },
            new GearSlotInfo
            {
                Slot = "Helm",
                Occupied = true,
                Name = "Damnation Shelter",
                RawText = EquippedHelm,
            },
            new GearSlotInfo
            {
                Slot = "Boots",
                Occupied = true,
                Name = "Blood March",
                RawText = EquippedBoots,
            },
        ];
    }

    [Fact]
    public void Single_candidate_injects_slot_matched_equipped_item_and_rules()
    {
        string block = Poe2ItemPromptContext.Build([CandidateBoots], Equipped());

        Assert.Contains("[EQUIPPED ITEM COMPARISON: slot-matched gear from Character State]", block, StringComparison.Ordinal);
        Assert.Contains("Clipboard items: 1 candidate", block, StringComparison.Ordinal);
        Assert.Contains("Woe Sole (Boots): equipped Boots = Blood March", block, StringComparison.Ordinal);
        Assert.Contains("Equipped Boots (Blood March):", block, StringComparison.Ordinal);
        Assert.Contains("Energy Shield: 59", block, StringComparison.Ordinal);
        Assert.Contains("+28 to maximum Mana", block, StringComparison.Ordinal);
        Assert.DoesNotContain("Damnation Shelter", block, StringComparison.Ordinal);
        Assert.DoesNotContain("Eagle Shroud", block, StringComparison.Ordinal);

        Assert.Contains("Augment", block, StringComparison.Ordinal);
        Assert.Contains("Regal", block, StringComparison.Ordinal);
        Assert.Contains("Exalt", block, StringComparison.Ordinal);
        Assert.Contains("Artificer's Orb", block, StringComparison.Ordinal);
        Assert.Contains("runes", block, StringComparison.Ordinal);
        Assert.Contains("unmet Strength", block, StringComparison.Ordinal);
        Assert.Contains("Shock Duration", block, StringComparison.Ordinal);
        Assert.Contains("support gem", block, StringComparison.Ordinal);
        Assert.DoesNotContain("\u2014", block, StringComparison.Ordinal);
    }

    [Fact]
    public void Multiple_candidates_rank_all_items_and_flag_unmet_requirements()
    {
        string block = Poe2ItemPromptContext.Build(
            [CandidateBoots, CandidateBody, CandidateBroodGuardian, CandidateRaptureCrest],
            Equipped());

        Assert.Contains("Clipboard items: 4 candidates", block, StringComparison.Ordinal);
        Assert.Contains("Woe Sole (Boots): equipped Boots = Blood March", block, StringComparison.Ordinal);
        Assert.Contains("Storm Pelt (Body Armour): equipped Body Armour = Eagle Shroud", block, StringComparison.Ordinal);
        Assert.Contains("Brood Guardian (Helm): equipped Helm = Damnation Shelter", block, StringComparison.Ordinal);
        Assert.Contains("Rapture Crest (Helm): equipped Helm = Damnation Shelter", block, StringComparison.Ordinal);
        Assert.Contains("15 (unmet) Str", block, StringComparison.Ordinal);
        Assert.Contains("15 (unmet) Dex", block, StringComparison.Ordinal);
        Assert.Contains("rank every candidate in one compact line each", block, StringComparison.Ordinal);
        Assert.Equal(1, CountOccurrences(block, "Equipped Helm (Damnation Shelter):"));
        Assert.Equal(1, CountOccurrences(block, "Equipped Body Armour (Eagle Shroud):"));
        Assert.Equal(1, CountOccurrences(block, "Equipped Boots (Blood March):"));
    }

    [Fact]
    public void Support_gem_clipboard_gets_requirement_reminder_without_equipped_block()
    {
        string block = Poe2ItemPromptContext.Build([SupportGem], Equipped());

        Assert.Contains("Clipboard gem: before recommending a support gem", block, StringComparison.Ordinal);
        Assert.Contains("requirement-safe fallback", block, StringComparison.Ordinal);
        Assert.Contains("Rules:", block, StringComparison.Ordinal);
        Assert.DoesNotContain("Equipped Boots", block, StringComparison.Ordinal);
    }

    [Fact]
    public void Ring_candidate_matches_both_ring_slots()
    {
        IReadOnlyList<GearSlotInfo> slots =
        [
            new GearSlotInfo
            {
                Slot = "Ring 1",
                Occupied = true,
                Name = "Damnation Band",
                RawText = "Item Class: Rings\nRarity: Rare\nDamnation Band\nSapphire Ring",
            },
            new GearSlotInfo
            {
                Slot = "Ring 2",
                Occupied = true,
                Name = "Cracklecreep",
                RawText = "Item Class: Rings\nRarity: Rare\nCracklecreep\nRuby Ring",
            },
        ];
        string block = Poe2ItemPromptContext.Build(
            ["Item Class: Rings\nRarity: Rare\nTopaz Ring\nGold Ring\n--------\n+21% to Lightning Resistance"],
            slots);

        Assert.Contains("equipped Ring 1 = Damnation Band / Ring 2 = Cracklecreep", block, StringComparison.Ordinal);
        Assert.Contains("Equipped Ring 1 (Damnation Band):", block, StringComparison.Ordinal);
        Assert.Contains("Equipped Ring 2 (Cracklecreep):", block, StringComparison.Ordinal);
    }

    [Fact]
    public void Non_equippable_or_non_item_clipboard_returns_empty()
    {
        Assert.Equal("", Poe2ItemPromptContext.Build(["plain clipboard text"], Equipped()));
        Assert.Equal(
            "",
            Poe2ItemPromptContext.Build(
                ["Item Class: Stackable Currency\nRarity: Currency\nScroll of Wisdom"],
                Equipped()));
        Assert.Equal("", Poe2ItemPromptContext.Build([], Equipped()));
        Assert.Equal("", Poe2ItemPromptContext.Build(null, Equipped()));
    }

    [Fact]
    public void Long_equipped_reference_text_is_bounded()
    {
        string huge = "Item Class: Boots\nRarity: Rare\nHuge Boots\nSilk Slippers\n--------\n"
            + new string('z', 6000);
        IReadOnlyList<GearSlotInfo> slots =
        [
            new GearSlotInfo
            {
                Slot = "Boots",
                Occupied = true,
                Name = "Huge Boots",
                RawText = huge,
            },
        ];

        string block = Poe2ItemPromptContext.Build([CandidateBoots], slots);

        Assert.Contains("Equipped Boots (Huge Boots):", block, StringComparison.Ordinal);
        Assert.True(
            block.Length < 4_000,
            $"Expected bounded equipped reference block, got {block.Length} chars.");
    }

    private static int CountOccurrences(string text, string value)
    {
        int count = 0;
        int cursor = 0;
        while ((cursor = text.IndexOf(value, cursor, StringComparison.Ordinal)) >= 0)
        {
            count++;
            cursor += value.Length;
        }

        return count;
    }
}
