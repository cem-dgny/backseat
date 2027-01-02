using System.Diagnostics;
using Backseat.Core.Contracts;
using Backseat.Core.Poe2;
using Xunit;

namespace Backseat.Core.Tests.Poe2;

public sealed class GearDiffCalculatorTests
{
    private static ParsedPoe2Item Item(
        string slot,
        string name,
        string rawText,
        string rarity = "Rare",
        string baseType = "Test Base",
        string itemClass = "Test Class")
    {
        return new ParsedPoe2Item(
            ItemClass: itemClass,
            Slot: slot,
            Name: name,
            Rarity: rarity,
            RawText: rawText,
            BaseType: baseType);
    }

    private static GearSlotInfo Slot(string slot, string rawText = "", string name = "", string rarity = "Rare", bool occupied = true, string baseType = "")
    {
        return new GearSlotInfo
        {
            Slot = slot,
            Occupied = occupied,
            Name = name,
            BaseType = baseType,
            Rarity = rarity,
            RawText = rawText,
        };
    }

    private static string Tooltip(string name, string body, string itemClass = "Helmets", string baseType = "Expert Hood")
    {
        return $"Item Class: {itemClass}\nRarity: Rare\n{name}\n{baseType}\n--------\n{body}";
    }

    [Fact]
    public void Null_candidate_blank_or_unknown_slot_returns_null()
    {
        var calc = new GearDiffCalculator();

        Assert.Null(calc.Compare(null, []));
        Assert.Null(calc.Compare(Item("", "No Slot", "Item Class: Helmets"), []));
        Assert.Null(calc.Compare(Item("   ", "No Slot", "Item Class: Helmets"), []));
        Assert.Null(calc.Compare(Item("Unsupported Slot", "No Slot", "Item Class: Helmets"), []));
    }

    [Theory]
    [InlineData("Helm", "Helm")]
    [InlineData("Ring", "Ring 1")]
    [InlineData("Charm", "Charm 1")]
    [InlineData("Weapon", "Weapon")]
    [InlineData("Offhand", "Offhand")]
    [InlineData("Life Flask", "Life Flask")]
    public void Empty_equipped_slots_resolve_primary_slot_and_report_candidate_rows_as_up(
        string candidateSlot,
        string expectedSlot)
    {
        var calc = new GearDiffCalculator();
        ParsedPoe2Item candidate = Item(
            candidateSlot,
            "Fresh Item",
            Tooltip("Fresh Item", "+80 to maximum Life"));

        GearComparisonResult? result = calc.Compare(candidate, []);

        Assert.NotNull(result);
        Assert.Equal(expectedSlot, result.Slot);
        Assert.Equal("", result.EquippedSlot);
        Assert.Null(result.EquippedName);
        Assert.Null(result.EquippedBaseType);
        Assert.Null(result.EquippedRarity);
        Assert.False(result.HasEquipped);
        Assert.Empty(result.RemovedMods);
        Assert.Equal("Fresh Item", result.CandidateName);
        Assert.Equal("Test Base", result.CandidateBaseType);
        Assert.Equal("Rare", result.CandidateRarity);
        Assert.Null(result.EquippedItemLevel);

        GearStatDelta life = Assert.Single(result.StatDeltas);
        Assert.Equal("Life", life.Label);
        Assert.Equal(0.0, life.EquippedValue);
        Assert.Equal(80.0, life.CandidateValue);
        Assert.Equal("0", life.EquippedText);
        Assert.Equal("80", life.CandidateText);
        Assert.Equal("+80", life.DeltaText);
        Assert.Equal(GearDiffDirection.Up, life.Direction);
        Assert.Equal(1, result.UpgradeCount);
        Assert.Equal(0, result.DowngradeCount);
    }

    [Fact]
    public void Empty_ring_charm_and_swap_slots_resolve_primary_compare_slot()
    {
        var calc = new GearDiffCalculator();

        GearComparisonResult? ring = calc.Compare(Item("Ring", "Loop", "Item Class: Rings"), []);
        Assert.NotNull(ring);
        Assert.Equal("Ring 1", ring.Slot);
        Assert.Equal("", ring.EquippedSlot);

        GearComparisonResult? charm = calc.Compare(Item("Charm", "Thaw", "Item Class: Charms"), []);
        Assert.NotNull(charm);
        Assert.Equal("Charm 1", charm.Slot);

        GearComparisonResult? swap = calc.Compare(Item("Weapon Swap", "Wand", "Item Class: Wands"), []);
        Assert.NotNull(swap);
        Assert.Equal("Weapon Swap", swap.Slot);
        Assert.Equal("", swap.EquippedSlot);
    }

    [Fact]
    public void Same_slot_helm_produces_exact_stat_rows_texts_deltas_and_directions()
    {
        string candidateRaw = Tooltip(
            "Storm Crown",
            """
            Item Level: 42
            Quality: +20%
            --------
            +80 to maximum Life
            +25 to maximum Energy Shield
            +30% to Fire Resistance
            +15% to all Elemental Resistances
            10% increased Movement Speed
            +2 to Level of all Spell Skills
            Adds 12 to 18 Fire Damage
            20% increased Spell Damage
            12% increased Attack Speed
            8% increased Cast Speed
            --------
            25% increased Critical Strike Chance
            Corrupted
            """,
            baseType: "Expert Hood");
        string equippedRaw = Tooltip(
            "Old Hood",
            """
            Item Level: 80
            Quality: +10%
            --------
            +50 to maximum Life
            +25 to maximum Energy Shield
            +30% to Fire Resistance
            +15% to all Elemental Resistances
            5% increased Movement Speed
            Adds 5 to 9 Physical Damage
            10% increased Spell Damage
            12% increased Attack Speed
            8% increased Cast Speed
            --------
            10% increased Item Rarity
            """,
            baseType: "Gale Hood");

        var calc = new GearDiffCalculator();
        GearComparisonResult? result = calc.Compare(
            Item("Helm", "Storm Crown", candidateRaw, baseType: "Expert Hood"),
            [Slot("Helm", equippedRaw, "Old Hood", "Rare", baseType: "Gale Hood")]);

        Assert.NotNull(result);
        Assert.Equal("Helm", result.Slot);
        Assert.Equal("Helm", result.EquippedSlot);
        Assert.True(result.HasEquipped);
        Assert.Equal("Storm Crown", result.CandidateName);
        Assert.Equal("Expert Hood", result.CandidateBaseType);
        Assert.Equal("Rare", result.CandidateRarity);
        Assert.Equal("Old Hood", result.EquippedName);
        Assert.Equal("Gale Hood", result.EquippedBaseType);
        Assert.Equal("Rare", result.EquippedRarity);
        Assert.Equal(42, result.CandidateItemLevel);
        Assert.Equal(80, result.EquippedItemLevel);

        Dictionary<string, GearStatDelta> deltas = result.StatDeltas.ToDictionary(d => d.Label, StringComparer.Ordinal);
        Assert.Equal(
            [
                "Life",
                "Energy Shield",
                "Fire Resistance",
                "All Elemental Resistances",
                "Movement Speed",
                "Skill Levels",
                "Added Damage (avg)",
                "Increased Damage %",
                "Attack Speed",
                "Cast Speed",
                "Item Level",
                "Quality",
            ],
            result.StatDeltas.Select(d => d.Label).ToArray());

        AssertDelta(deltas["Life"], 50, 80, "50", "80", "+30", GearDiffDirection.Up);
        AssertDelta(deltas["Energy Shield"], 25, 25, "25", "25", "0", GearDiffDirection.Neutral);
        AssertDelta(deltas["Fire Resistance"], 30, 30, "30%", "30%", "0%", GearDiffDirection.Neutral);
        AssertDelta(deltas["All Elemental Resistances"], 15, 15, "15%", "15%", "0%", GearDiffDirection.Neutral);
        AssertDelta(deltas["Movement Speed"], 5, 10, "5%", "10%", "+5%", GearDiffDirection.Up);
        AssertDelta(deltas["Skill Levels"], 0, 2, "0", "2", "+2", GearDiffDirection.Up);
        AssertDelta(deltas["Added Damage (avg)"], 7, 15, "7", "15", "+8", GearDiffDirection.Up);
        AssertDelta(deltas["Increased Damage %"], 10, 20, "10%", "20%", "+10%", GearDiffDirection.Up);
        AssertDelta(deltas["Attack Speed"], 12, 12, "12%", "12%", "0%", GearDiffDirection.Neutral);
        AssertDelta(deltas["Cast Speed"], 8, 8, "8%", "8%", "0%", GearDiffDirection.Neutral);
        AssertDelta(deltas["Item Level"], 80, 42, "80", "42", "-38", GearDiffDirection.Down);
        AssertDelta(deltas["Quality"], 10, 20, "10%", "20%", "+10%", GearDiffDirection.Up);

        Assert.Equal(["25% increased Critical Strike Chance", "Corrupted"], result.AddedMods);
        Assert.Equal(["10% increased Item Rarity"], result.RemovedMods);
        Assert.DoesNotContain(result.AddedMods, mod => mod.Contains("Life", StringComparison.Ordinal));
        Assert.DoesNotContain(result.AddedMods, mod => mod.Contains("Fire Damage", StringComparison.Ordinal));
        Assert.Equal(6, result.UpgradeCount);
        Assert.Equal(1, result.DowngradeCount);
    }

    private static void AssertDelta(
        GearStatDelta delta,
        double equippedValue,
        double candidateValue,
        string equippedText,
        string candidateText,
        string deltaText,
        GearDiffDirection direction)
    {
        Assert.Equal(equippedValue, delta.EquippedValue, precision: 6);
        Assert.Equal(candidateValue, delta.CandidateValue, precision: 6);
        Assert.Equal(equippedText, delta.EquippedText);
        Assert.Equal(candidateText, delta.CandidateText);
        Assert.Equal(deltaText, delta.DeltaText);
        Assert.Equal(direction, delta.Direction);
    }

    [Fact]
    public void Ring_compares_first_occupied_slot_in_canonical_order()
    {
        var calc = new GearDiffCalculator();
        ParsedPoe2Item ring = Item("Ring", "New Ring", Tooltip("New Ring", "+10 to maximum Life", itemClass: "Rings", baseType: "Sapphire Ring"));

        GearComparisonResult? both = calc.Compare(
            ring,
            [
                Slot("Ring 2", Tooltip("Second", "+20 to maximum Life", itemClass: "Rings"), "Second"),
                Slot("Ring 1", Tooltip("First", "+30 to maximum Life", itemClass: "Rings"), "First"),
            ]);
        Assert.NotNull(both);
        Assert.Equal("Ring 1", both.Slot);
        Assert.Equal("Ring 1", both.EquippedSlot);
        Assert.Equal("First", both.EquippedName);
        Assert.Equal("-20", Assert.Single(both.StatDeltas).DeltaText);

        GearComparisonResult? onlySecond = calc.Compare(
            ring,
            [
                Slot("Ring 1", "", "", "", occupied: false),
                Slot("Ring 2", Tooltip("Second", "+20 to maximum Life", itemClass: "Rings"), "Second"),
            ]);
        Assert.NotNull(onlySecond);
        Assert.Equal("Ring 2", onlySecond.Slot);
        Assert.Equal("Ring 2", onlySecond.EquippedSlot);
        Assert.Equal("Second", onlySecond.EquippedName);
        Assert.Equal("-10", Assert.Single(onlySecond.StatDeltas).DeltaText);

        GearComparisonResult? empty = calc.Compare(ring, [Slot("Ring 1", "", "", "", occupied: false), Slot("Ring 2", "", "", "", occupied: false)]);
        Assert.NotNull(empty);
        Assert.Equal("Ring 1", empty.Slot);
        Assert.Equal("", empty.EquippedSlot);
        Assert.Null(empty.EquippedName);
        Assert.Equal("+10", Assert.Single(empty.StatDeltas).DeltaText);
    }

    [Fact]
    public void Charm_compares_first_occupied_charm_slot()
    {
        var calc = new GearDiffCalculator();
        ParsedPoe2Item charm = Item("Charm", "New Charm", Tooltip("New Charm", "+5 to maximum Life", itemClass: "Charms"));

        GearComparisonResult? result = calc.Compare(
            charm,
            [
                Slot("Charm 1", "", "", "", occupied: false),
                Slot("Charm 2", Tooltip("Old Charm", "+2 to maximum Life", itemClass: "Charms"), "Old Charm"),
                Slot("Charm 3", Tooltip("Other Charm", "+9 to maximum Life", itemClass: "Charms"), "Other Charm"),
            ]);

        Assert.NotNull(result);
        Assert.Equal("Charm 2", result.Slot);
        Assert.Equal("Charm 2", result.EquippedSlot);
        Assert.Equal("Old Charm", result.EquippedName);
        Assert.Equal("+3", Assert.Single(result.StatDeltas).DeltaText);
    }

    [Fact]
    public void Weapon_prefers_primary_slot_and_explicit_swap_candidate_compares_only_swap_slot()
    {
        var calc = new GearDiffCalculator();
        ParsedPoe2Item weapon = Item("Weapon", "Wand", Tooltip("Wand", "+12 to maximum Life", itemClass: "Wands"));
        ParsedPoe2Item swap = Item("Weapon Swap", "Swap Wand", Tooltip("Swap Wand", "+7 to maximum Life", itemClass: "Wands"));

        GearComparisonResult? preferred = calc.Compare(
            weapon,
            [
                Slot("Weapon Swap", Tooltip("Swap", "+20 to maximum Life", itemClass: "Wands"), "Swap"),
                Slot("Weapon", Tooltip("Main", "+30 to maximum Life", itemClass: "Wands"), "Main"),
            ]);
        Assert.NotNull(preferred);
        Assert.Equal("Weapon", preferred.Slot);
        Assert.Equal("Main", preferred.EquippedName);
        Assert.Equal("-18", Assert.Single(preferred.StatDeltas).DeltaText);

        GearComparisonResult? onlySwap = calc.Compare(
            weapon,
            [
                Slot("Weapon", "", "", "", occupied: false),
                Slot("Weapon Swap", Tooltip("Swap", "+20 to maximum Life", itemClass: "Wands"), "Swap"),
            ]);
        Assert.NotNull(onlySwap);
        Assert.Equal("Weapon Swap", onlySwap.Slot);
        Assert.Equal("Swap", onlySwap.EquippedName);
        Assert.Equal("-8", Assert.Single(onlySwap.StatDeltas).DeltaText);

        GearComparisonResult? explicitSwap = calc.Compare(
            swap,
            [
                Slot("Weapon", Tooltip("Main", "+30 to maximum Life", itemClass: "Wands"), "Main"),
                Slot("Weapon Swap", Tooltip("Swap", "+20 to maximum Life", itemClass: "Wands"), "Swap"),
            ]);
        Assert.NotNull(explicitSwap);
        Assert.Equal("Weapon Swap", explicitSwap.Slot);
        Assert.Equal("Swap", explicitSwap.EquippedName);
        Assert.Equal("-13", Assert.Single(explicitSwap.StatDeltas).DeltaText);

        GearComparisonResult? swapEmpty = calc.Compare(
            swap,
            [Slot("Weapon", Tooltip("Main", "+30 to maximum Life", itemClass: "Wands"), "Main")]);
        Assert.NotNull(swapEmpty);
        Assert.Equal("Weapon Swap", swapEmpty.Slot);
        Assert.Equal("", swapEmpty.EquippedSlot);
        Assert.Null(swapEmpty.EquippedName);
    }

    [Fact]
    public void Offhand_prefers_offhand_slot_and_supports_offhand_swap()
    {
        var calc = new GearDiffCalculator();
        ParsedPoe2Item offhand = Item("Offhand", "Focus", Tooltip("Focus", "+10 to maximum Energy Shield", itemClass: "Foci"));
        ParsedPoe2Item swap = Item("Offhand Swap", "Swap Focus", Tooltip("Swap Focus", "+5 to maximum Energy Shield", itemClass: "Foci"));

        GearComparisonResult? preferred = calc.Compare(
            offhand,
            [
                Slot("Offhand Swap", Tooltip("Swap", "+20 to maximum Energy Shield", itemClass: "Foci"), "Swap"),
                Slot("Offhand", Tooltip("Main", "+30 to maximum Energy Shield", itemClass: "Foci"), "Main"),
            ]);
        Assert.NotNull(preferred);
        Assert.Equal("Offhand", preferred.Slot);
        Assert.Equal("-20", Assert.Single(preferred.StatDeltas).DeltaText);

        GearComparisonResult? onlySwap = calc.Compare(
            offhand,
            [Slot("Offhand Swap", Tooltip("Swap", "+20 to maximum Energy Shield", itemClass: "Foci"), "Swap")]);
        Assert.NotNull(onlySwap);
        Assert.Equal("Offhand Swap", onlySwap.Slot);
        Assert.Equal("-10", Assert.Single(onlySwap.StatDeltas).DeltaText);

        GearComparisonResult? explicitSwap = calc.Compare(
            swap,
            [
                Slot("Offhand", Tooltip("Main", "+30 to maximum Energy Shield", itemClass: "Foci"), "Main"),
                Slot("Offhand Swap", Tooltip("Swap", "+20 to maximum Energy Shield", itemClass: "Foci"), "Swap"),
            ]);
        Assert.NotNull(explicitSwap);
        Assert.Equal("Offhand Swap", explicitSwap.Slot);
        Assert.Equal("-15", Assert.Single(explicitSwap.StatDeltas).DeltaText);
    }

    [Fact]
    public void Mod_diff_dedupes_caps_at_three_truncates_and_normalizes_whitespace()
    {
        string longMod = new('x', 150);
        string candidateRaw = $"""
            Item Class: Helmets
            Rarity: Rare
            New Helm
            Base
            --------
            Mod   One
            Mod One
            Mod Two
            Mod Three
            Mod Four
            {longMod}
            """;
        string equippedRaw = """
            Item Class: Helmets
            Rarity: Rare
            Old Helm
            Base
            --------
            Mod One
            Old Mod A
            Old Mod B
            Old Mod C
            Old Mod D
            """;
        var calc = new GearDiffCalculator();

        GearComparisonResult? result = calc.Compare(
            Item("Helm", "New Helm", candidateRaw),
            [Slot("Helm", equippedRaw, "Old Helm")]);

        Assert.NotNull(result);
        Assert.Equal(
            [
                "Mod Two",
                "Mod Three",
                "Mod Four",
            ],
            result.AddedMods);
        Assert.Equal(["Old Mod A", "Old Mod B", "Old Mod C"], result.RemovedMods);
        Assert.Equal(3, result.AddedMods.Count);
        Assert.Equal(3, result.RemovedMods.Count);

        string longCandidateRaw = $"Item Class: Helmets\nRarity: Rare\nNew Helm\nBase\n--------\n{longMod}\nShort\n";
        GearComparisonResult? truncated = calc.Compare(Item("Helm", "New Helm", longCandidateRaw), []);
        Assert.NotNull(truncated);
        Assert.Equal([longMod[..(GearDiffCalculator.MaxModLength - 3)] + "...", "Short"], truncated.AddedMods);
        Assert.Equal(GearDiffCalculator.MaxModLength, truncated.AddedMods[0].Length);
        Assert.Empty(truncated.RemovedMods);
    }

    [Fact]
    public void All_elemental_resistances_and_individual_resistances_map_to_separate_rows()
    {
        const string body = """
            +10% to Fire Resistance
            +20% to Cold Resistance
            +30% to Lightning Resistance
            +40% to Chaos Resistance
            +50% to all Elemental Resistances
            """;
        var calc = new GearDiffCalculator();

        GearComparisonResult? result = calc.Compare(Item("Helm", "Resist Helm", Tooltip("Resist Helm", body)), []);

        Assert.NotNull(result);
        Dictionary<string, GearStatDelta> deltas = result.StatDeltas.ToDictionary(d => d.Label, StringComparer.Ordinal);
        Assert.Equal("10%", deltas["Fire Resistance"].CandidateText);
        Assert.Equal("20%", deltas["Cold Resistance"].CandidateText);
        Assert.Equal("30%", deltas["Lightning Resistance"].CandidateText);
        Assert.Equal("40%", deltas["Chaos Resistance"].CandidateText);
        Assert.Equal("50%", deltas["All Elemental Resistances"].CandidateText);
        Assert.Equal(
            [
                "Fire Resistance",
                "Cold Resistance",
                "Lightning Resistance",
                "Chaos Resistance",
                "All Elemental Resistances",
            ],
            result.StatDeltas.Select(d => d.Label).ToArray());
    }

    [Fact]
    public void Added_damage_sums_averages_across_lines_and_formats_half_deltas()
    {
        const string candidateBody = """
            Adds 5 to 9 Physical Damage
            Adds 10 to 16 Fire Damage
            """;
        const string equippedBody = "Adds 1 to 4 Physical Damage";
        var calc = new GearDiffCalculator();

        GearComparisonResult? result = calc.Compare(
            Item("Gloves", "New Gloves", Tooltip("New Gloves", candidateBody, itemClass: "Gloves")),
            [Slot("Gloves", Tooltip("Old Gloves", equippedBody, itemClass: "Gloves"), "Old Gloves")]);

        Assert.NotNull(result);
        GearStatDelta delta = Assert.Single(result.StatDeltas);
        Assert.Equal("Added Damage (avg)", delta.Label);
        Assert.Equal(2.5, delta.EquippedValue, precision: 6);
        Assert.Equal(20.0, delta.CandidateValue, precision: 6);
        Assert.Equal("2.5", delta.EquippedText);
        Assert.Equal("20", delta.CandidateText);
        Assert.Equal("+17.5", delta.DeltaText);
        Assert.Equal(GearDiffDirection.Up, delta.Direction);
    }

    [Fact]
    public void Skill_level_lines_sum_multiple_matches()
    {
        const string candidateBody = """
            +1 to Level of all Spell Skills
            +2 to Level of all Chaos Spell Skills
            """;
        const string equippedBody = "+1 to Level of all Minion Skills";
        var calc = new GearDiffCalculator();

        GearComparisonResult? result = calc.Compare(
            Item("Amulet", "Amulet", Tooltip("Amulet", candidateBody, itemClass: "Amulets")),
            [Slot("Amulet", Tooltip("Old Amulet", equippedBody, itemClass: "Amulets"), "Old Amulet")]);

        Assert.NotNull(result);
        GearStatDelta delta = Assert.Single(result.StatDeltas);
        Assert.Equal("Skill Levels", delta.Label);
        Assert.Equal(1.0, delta.EquippedValue);
        Assert.Equal(3.0, delta.CandidateValue);
        Assert.Equal("+2", delta.DeltaText);
        Assert.Equal("1", delta.EquippedText);
        Assert.Equal("3", delta.CandidateText);
    }

    [Fact]
    public void Empty_or_metadata_only_equipped_raw_text_yields_header_without_equipped_stats()
    {
        const string candidateBody = "+10 to maximum Life";
        var calc = new GearDiffCalculator();

        GearComparisonResult? emptyRaw = calc.Compare(
            Item("Boots", "New Boots", Tooltip("New Boots", candidateBody, itemClass: "Boots")),
            [Slot("Boots", "", "Old Boots", "Magic", baseType: "Silk Slippers")]);
        Assert.NotNull(emptyRaw);
        Assert.Equal("Old Boots", emptyRaw.EquippedName);
        Assert.Equal("Silk Slippers", emptyRaw.EquippedBaseType);
        Assert.Equal("Magic", emptyRaw.EquippedRarity);
        Assert.Equal("+10", Assert.Single(emptyRaw.StatDeltas).DeltaText);
        Assert.Empty(emptyRaw.RemovedMods);

        const string metadataOnly = """
            Item Class: Boots
            Rarity: Rare
            Old Boots
            Silk Slippers
            --------
            Requirements:
            Level: 65
            Str: 100
            Dex: 90
            --------
            (Requires level 65)
            Note: Transcribed by Backseat
            Sockets: S S
            Alerts: Something
            Soul Core: None
            Item Level: 70
            Quality: +20%
            """;
        GearComparisonResult? metadata = calc.Compare(
            Item("Boots", "New Boots", Tooltip("New Boots", candidateBody, itemClass: "Boots")),
            [Slot("Boots", metadataOnly, "Old Boots")]);
        Assert.NotNull(metadata);
        Assert.Equal("Old Boots", metadata.EquippedName);
        Assert.Equal(70, metadata.EquippedItemLevel);
        Assert.Empty(metadata.RemovedMods);
        GearStatDelta life = metadata.StatDeltas.Single(d => d.Label == "Life");
        Assert.Equal(0.0, life.EquippedValue);
        Assert.Equal("0", life.EquippedText);
        Assert.Equal("+10", life.DeltaText);
        GearStatDelta quality = metadata.StatDeltas.Single(d => d.Label == "Quality");
        Assert.Equal("20%", quality.EquippedText);
        Assert.Equal("0%", quality.CandidateText);
        Assert.Equal("-20%", quality.DeltaText);
    }

    [Fact]
    public void Equipped_name_falls_back_to_parsed_raw_text_name_then_slot()
    {
        var calc = new GearDiffCalculator();
        ParsedPoe2Item candidate = Item("Helm", "New Helm", Tooltip("New Helm", "+1 to maximum Life"));

        GearComparisonResult? parsedFallback = calc.Compare(
            candidate,
            [Slot("Helm", Tooltip("Parsed Name", "+2 to maximum Life"), name: "   ", rarity: "Magic")]);
        Assert.NotNull(parsedFallback);
        Assert.Equal("Parsed Name", parsedFallback.EquippedName);
        Assert.Equal("Magic", parsedFallback.EquippedRarity);

        GearComparisonResult? slotFallback = calc.Compare(
            candidate,
            [Slot("Helm", "not parseable", name: "")]);
        Assert.NotNull(slotFallback);
        Assert.Equal("Helm", slotFallback.EquippedName);
        Assert.Equal("", slotFallback.EquippedBaseType);
    }

    [Fact]
    public void Candidate_header_falls_back_through_name_base_type_and_class()
    {
        var calc = new GearDiffCalculator();

        GearComparisonResult? baseType = calc.Compare(
            Item("Helm", "", "Item Class: Helmets", baseType: " Expert Hood "),
            []);
        Assert.NotNull(baseType);
        Assert.Equal("Expert Hood", baseType.CandidateName);
        Assert.Equal("Expert Hood", baseType.CandidateBaseType);

        GearComparisonResult? itemClass = calc.Compare(
            Item("Helm", "", "Item Class: Helmets", baseType: ""),
            []);
        Assert.NotNull(itemClass);
        Assert.Equal("Test Class", itemClass.CandidateName);
        Assert.Equal("", itemClass.CandidateBaseType);
    }

    [Fact]
    public void Output_strings_never_contain_em_dash_even_when_input_does()
    {
        string raw = Tooltip(
            "Gale \u2014 Crown",
            "+10 to maximum Life\nCustom \u2014 Mod",
            baseType: "Expert \u2014 Hood");
        var calc = new GearDiffCalculator();

        GearComparisonResult? result = calc.Compare(
            Item("Helm", "Storm \u2014 Crown", raw, rarity: "Rare", baseType: "Expert \u2014 Hood"),
            [Slot("Helm", Tooltip("Old \u2014 Hood", "+5 to maximum Life\nOld \u2014 Mod"), "Old \u2014 Hood", baseType: "Old \u2014 Hood")]);

        Assert.NotNull(result);
        string joined = string.Join(
            "|",
            result.Slot,
            result.CandidateName,
            result.CandidateBaseType,
            result.CandidateRarity,
            result.EquippedName ?? "",
            result.EquippedBaseType ?? "",
            result.EquippedRarity ?? "",
            result.EquippedSlot,
            string.Join("|", result.AddedMods),
            string.Join("|", result.RemovedMods),
            string.Join("|", result.StatDeltas.Select(d => $"{d.Label}:{d.EquippedText}:{d.CandidateText}:{d.DeltaText}")));
        Assert.DoesNotContain("\u2014", joined, StringComparison.Ordinal);
        Assert.Equal("Storm - Crown", result.CandidateName);
        Assert.Equal("Expert - Hood", result.CandidateBaseType);
        Assert.Equal("Old - Hood", result.EquippedName);
        Assert.Equal("Old - Hood", result.EquippedBaseType);
        Assert.Equal(["Custom - Mod"], result.AddedMods);
        Assert.Equal(["Old - Mod"], result.RemovedMods);
    }

    [Fact]
    public void Malformed_and_oversized_input_never_throws_and_is_bounded_and_fast()
    {
        var calc = new GearDiffCalculator();
        // Warm up static regex initialization before measuring.
        _ = calc.Compare(Item("Helm", "Warmup", Tooltip("Warmup", "+1 to maximum Life")), []);

        string junkLine = new string('-', 64) + "\n";
        string repeatedSeparators = string.Concat(Enumerable.Repeat("--------\n", 2000));
        string notes = string.Concat(Enumerable.Repeat("Note: something\nRequirements:\nLevel: 1\n", 200));
        string hugeMods = string.Concat(Enumerable.Range(0, 2000).Select(i => $"Custom mod number {i} with some text\n"));
        string giant = "Item Class: Helmets\nRarity: Rare\nGiant\nBase\n" + repeatedSeparators + notes + hugeMods + junkLine;
        Assert.True(giant.Length > GearDiffCalculator.MaxInputChars);

        ParsedPoe2Item candidate = Item("Helm", "Giant", giant);
        GearComparisonResult? first = calc.Compare(candidate, []);
        GearComparisonResult? second = calc.Compare(candidate, []);
        Assert.NotNull(first);
        Assert.NotNull(second);
        Assert.Equal(first.StatDeltas.Count, second.StatDeltas.Count);
        Assert.Equal(first.AddedMods, second.AddedMods);

        string hugeEquipped = "Item Class: Helmets\n--------\n" + new string('a', GearDiffCalculator.MaxInputChars);
        GearComparisonResult? withHugeEquipped = calc.Compare(
            Item("Helm", "Giant", giant),
            [Slot("Helm", hugeEquipped, "Huge")]);
        Assert.NotNull(withHugeEquipped);

        string worstCase = "Item Class: Helmets\nRarity: Rare\nWorst\nBase\n--------\n"
            + string.Concat(Enumerable.Range(0, 900).Select(i => $"{new string('z', 16)}{i}\n"));
        Assert.True(worstCase.Length >= GearDiffCalculator.MaxInputChars - 64);
        ParsedPoe2Item worst = Item("Helm", "Worst", worstCase);
        var stopwatch = Stopwatch.StartNew();
        GearComparisonResult? timed = calc.Compare(worst, []);
        stopwatch.Stop();
        Assert.NotNull(timed);
        Assert.True(
            stopwatch.Elapsed < TimeSpan.FromSeconds(10),
            $"16 KiB comparison took {stopwatch.Elapsed.TotalMilliseconds:0.0} ms, exceeding the 10 s runaway guard");
        Assert.All(timed.AddedMods, mod => Assert.True(mod.Length <= GearDiffCalculator.MaxModLength));
    }

    [Fact]
    public void Null_entries_and_extra_unrelated_slots_are_ignored()
    {
        var calc = new GearDiffCalculator();
        ParsedPoe2Item candidate = Item("Helm", "New Helm", Tooltip("New Helm", "+10 to maximum Life"));

        GearComparisonResult? result = calc.Compare(
            candidate,
            [
                null!,
                new GearSlotInfo { Slot = "Helm", Occupied = false, Name = "Empty" },
                Slot("Weapon", Tooltip("Main", "+100 to maximum Life", itemClass: "Wands"), "Main"),
                Slot("Helm", Tooltip("Equipped Helm", "+20 to maximum Life"), "Equipped Helm"),
            ]);

        Assert.NotNull(result);
        Assert.Equal("Helm", result.Slot);
        Assert.Equal("Equipped Helm", result.EquippedName);
        Assert.Equal("-10", Assert.Single(result.StatDeltas).DeltaText);
    }
}
