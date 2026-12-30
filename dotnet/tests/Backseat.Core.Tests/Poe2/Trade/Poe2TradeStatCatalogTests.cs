using Backseat.Core.Poe2.Trade;
using Xunit;

namespace Backseat.Core.Tests.Poe2.Trade;

public sealed class Poe2TradeStatCatalogTests
{
    private static readonly HashSet<string> VerifiedOfficialStatIds = new(StringComparer.Ordinal)
    {
        "pseudo.pseudo_total_life",
        "pseudo.pseudo_total_mana",
        "pseudo.pseudo_total_energy_shield",
        "pseudo.pseudo_increased_energy_shield",
        "pseudo.pseudo_total_fire_resistance",
        "pseudo.pseudo_total_cold_resistance",
        "pseudo.pseudo_total_lightning_resistance",
        "pseudo.pseudo_total_chaos_resistance",
        "pseudo.pseudo_total_elemental_resistance",
        "pseudo.pseudo_total_strength",
        "pseudo.pseudo_total_dexterity",
        "pseudo.pseudo_total_intelligence",
        "pseudo.pseudo_total_all_attributes",
        "explicit.stat_3299347043",
        "explicit.stat_1050105434",
        "explicit.stat_3981240776",
        "explicit.stat_3489782002",
        "explicit.stat_4052037485",
        "explicit.stat_4015621042",
        "explicit.stat_809229260",
        "explicit.stat_3484657501",
        "explicit.stat_2866361420",
        "explicit.stat_1062208444",
        "explicit.stat_2144192055",
        "explicit.stat_53045048",
        "explicit.stat_2106365538",
        "explicit.stat_124859000",
        "explicit.stat_3372524247",
        "explicit.stat_4220027924",
        "explicit.stat_1671376347",
        "explicit.stat_2923486259",
        "explicit.stat_2901986750",
        "explicit.stat_4080418644",
        "explicit.stat_3261801346",
        "explicit.stat_328541901",
        "explicit.stat_1379411836",
        "explicit.stat_2250533757",
        "explicit.stat_681332047",
        "explicit.stat_210067635",
        "explicit.stat_2891184298",
        "explicit.stat_587431675",
        "explicit.stat_737908626",
        "explicit.stat_2694482655",
        "explicit.stat_2974417149",
        "explicit.stat_1509134228",
        "explicit.stat_387439868",
        "explicit.stat_9187492",
        "explicit.stat_124131830",
        "explicit.stat_1202301673",
        "explicit.stat_2162097452",
        "explicit.stat_599749213",
        "explicit.stat_1078455967",
        "explicit.stat_1147690586",
        "explicit.stat_67169579",
        "explicit.stat_591105508",
        "explicit.stat_2254480358",
        "explicit.stat_1545858329",
        "explicit.stat_4226189338",
        "explicit.stat_3917489142",
        "explicit.stat_3325883026",
        "explicit.stat_44972811",
        "explicit.stat_789117908",
        "explicit.stat_803737631",
        "explicit.stat_2557965901",
        "explicit.stat_707457662",
    };

    [Theory]
    [InlineData("helmet", "armour.helmet", "Helmet")]
    [InlineData("Helm", "armour.helmet", "Helmet")]
    [InlineData("HELMETS", "armour.helmet", "Helmet")]
    [InlineData("body armour", "armour.chest", "Body Armour")]
    [InlineData("body armor", "armour.chest", "Body Armour")]
    [InlineData("chestpiece", "armour.chest", "Body Armour")]
    [InlineData("chest piece", "armour.chest", "Body Armour")]
    [InlineData("gloves", "armour.gloves", "Gloves")]
    [InlineData("boots", "armour.boots", "Boots")]
    [InlineData("shield", "armour.shield", "Shield")]
    [InlineData("focus", "armour.focus", "Focus")]
    [InlineData("spirit shield", "armour.focus", "Focus")]
    [InlineData("quiver", "armour.quiver", "Quiver")]
    [InlineData("buckler", "armour.buckler", "Buckler")]
    [InlineData("ring", "accessory.ring", "Ring")]
    [InlineData("rings", "accessory.ring", "Ring")]
    [InlineData("amulet", "accessory.amulet", "Amulet")]
    [InlineData("necklace", "accessory.amulet", "Amulet")]
    [InlineData("belt", "accessory.belt", "Belt")]
    [InlineData("bow", "weapon.bow", "Bow")]
    [InlineData("crossbow", "weapon.crossbow", "Crossbow")]
    [InlineData("xbow", "weapon.crossbow", "Crossbow")]
    [InlineData("staff", "weapon.staff", "Staff")]
    [InlineData("wand", "weapon.wand", "Wand")]
    [InlineData("quarterstaff", "weapon.warstaff", "Quarterstaff")]
    [InlineData("warstaff", "weapon.warstaff", "Quarterstaff")]
    [InlineData("sceptre", "weapon.sceptre", "Sceptre")]
    [InlineData("scepter", "weapon.sceptre", "Sceptre")]
    [InlineData("mace", "weapon.onemace", "One Handed Mace")]
    [InlineData("one handed mace", "weapon.onemace", "One Handed Mace")]
    [InlineData("two handed mace", "weapon.twomace", "Two Handed Mace")]
    [InlineData("2h mace", "weapon.twomace", "Two Handed Mace")]
    [InlineData("spear", "weapon.spear", "Spear")]
    [InlineData("one handed weapon", "weapon.onemelee", "One Handed Melee")]
    [InlineData("1h weapon", "weapon.onemelee", "One Handed Melee")]
    [InlineData("one handed melee", "weapon.onemelee", "One Handed Melee")]
    [InlineData("two handed weapon", "weapon.twomelee", "Two Handed Melee")]
    [InlineData("2h weapon", "weapon.twomelee", "Two Handed Melee")]
    [InlineData("two handed melee", "weapon.twomelee", "Two Handed Melee")]
    [InlineData("sword", "weapon.onesword", "One Handed Sword")]
    [InlineData("one handed sword", "weapon.onesword", "One Handed Sword")]
    [InlineData("longsword", "weapon.twosword", "Two Handed Sword")]
    [InlineData("two handed sword", "weapon.twosword", "Two Handed Sword")]
    [InlineData("axe", "weapon.oneaxe", "One Handed Axe")]
    [InlineData("waraxe", "weapon.twoaxe", "Two Handed Axe")]
    [InlineData("two handed axe", "weapon.twoaxe", "Two Handed Axe")]
    [InlineData("flail", "weapon.flail", "Flail")]
    [InlineData("claw", "weapon.claw", "Claw")]
    [InlineData("dagger", "weapon.dagger", "Dagger")]
    [InlineData("jewel", "jewel", "Jewel")]
    [InlineData("flask", "flask", "Flask")]
    [InlineData("potion", "flask", "Flask")]
    [InlineData("charm", "flask.charm", "Charm")]
    [InlineData("waystone", "map.waystone", "Waystone")]
    [InlineData("armour.helmet", "armour.helmet", "Helmet")]
    [InlineData("weapon.warstaff", "weapon.warstaff", "Quarterstaff")]
    public void TryResolveCategory_resolves_aliases_and_canonical_options(
        string input,
        string expectedOption,
        string expectedLabel)
    {
        Assert.True(Poe2TradeStatCatalog.TryResolveCategory(input, out Poe2TradeCategoryDefinition? category));
        Assert.NotNull(category);
        Assert.Equal(expectedOption, category!.Option);
        Assert.Equal(expectedLabel, category.Label);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("banana")]
    [InlineData("armour.unknown")]
    [InlineData("weapon.quarterstaff")]
    [InlineData("weapon.one")]
    [InlineData("weapon.two")]
    public void TryResolveCategory_rejects_unknown_removed_or_empty_input(string? input)
    {
        Assert.False(Poe2TradeStatCatalog.TryResolveCategory(input, out Poe2TradeCategoryDefinition? category));
        Assert.Null(category);
    }

    [Fact]
    public void AllCategories_exposes_only_official_options_with_unique_ids_and_resolvable_aliases()
    {
        string[] expected =
        [
            "armour.helmet",
            "armour.chest",
            "armour.gloves",
            "armour.boots",
            "armour.shield",
            "armour.focus",
            "armour.quiver",
            "armour.buckler",
            "accessory.ring",
            "accessory.amulet",
            "accessory.belt",
            "weapon.bow",
            "weapon.crossbow",
            "weapon.staff",
            "weapon.wand",
            "weapon.warstaff",
            "weapon.sceptre",
            "weapon.onemace",
            "weapon.twomace",
            "weapon.spear",
            "weapon.onemelee",
            "weapon.twomelee",
            "weapon.onesword",
            "weapon.twosword",
            "weapon.oneaxe",
            "weapon.twoaxe",
            "weapon.flail",
            "weapon.claw",
            "weapon.dagger",
            "jewel",
            "flask",
            "flask.charm",
            "map.waystone",
        ];

        Assert.Equal(expected.Length, Poe2TradeStatCatalog.AllCategories.Count);
        Assert.Equal(expected, Poe2TradeStatCatalog.AllCategories.Select(category => category.Option).ToArray());
        Assert.Equal(
            Poe2TradeStatCatalog.AllCategories.Count,
            Poe2TradeStatCatalog.AllCategories.Select(category => category.Option).Distinct(StringComparer.Ordinal).Count());

        foreach (Poe2TradeCategoryDefinition category in Poe2TradeStatCatalog.AllCategories)
        {
            Assert.False(string.IsNullOrWhiteSpace(category.Label));
            Assert.NotEmpty(category.Aliases);
            Assert.DoesNotContain('\u2014', category.Label);
            Assert.True(Poe2TradeStatCatalog.TryResolveCategory(category.Option, out Poe2TradeCategoryDefinition? byOption));
            Assert.Equal(category.Option, byOption!.Option);
            foreach (string alias in category.Aliases)
            {
                Assert.True(Poe2TradeStatCatalog.TryResolveCategory(alias, out Poe2TradeCategoryDefinition? byAlias));
                Assert.Equal(category.Option, byAlias!.Option);
            }
        }
    }

    [Theory]
    [InlineData("ex", "exalted")]
    [InlineData("exalt", "exalted")]
    [InlineData("exalts", "exalted")]
    [InlineData("exalted", "exalted")]
    [InlineData("exalted orb", "exalted")]
    [InlineData("EX", "exalted")]
    [InlineData("div", "divine")]
    [InlineData("divs", "divine")]
    [InlineData("divine", "divine")]
    [InlineData("divines", "divine")]
    [InlineData("divine orb", "divine")]
    [InlineData("c", "chaos")]
    [InlineData("chaos", "chaos")]
    [InlineData("chaos orb", "chaos")]
    [InlineData("alch", "alch")]
    [InlineData("alchemy", "alch")]
    [InlineData("regal", "regal")]
    [InlineData("vaal", "vaal")]
    [InlineData("aug", "aug")]
    [InlineData("augmentation", "aug")]
    [InlineData("transmute", "transmute")]
    [InlineData("transmutation", "transmute")]
    [InlineData("transmutation orb", "transmute")]
    [InlineData("annul", "annul")]
    [InlineData("annulment", "annul")]
    [InlineData("annulment orb", "annul")]
    [InlineData("mirror", "mirror")]
    [InlineData("mirror of kalandra", "mirror")]
    public void TryResolveCurrency_resolves_voice_aliases(string input, string expected)
    {
        Assert.True(Poe2TradeStatCatalog.TryResolveCurrency(input, out string currency));
        Assert.Equal(expected, currency);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("gold")]
    [InlineData("currency")]
    [InlineData("exalted dust")]
    public void TryResolveCurrency_rejects_unknown_or_empty_input(string? input)
    {
        Assert.False(Poe2TradeStatCatalog.TryResolveCurrency(input, out string currency));
        Assert.Equal(string.Empty, currency);
    }

    [Theory]
    [InlineData("unique", "unique")]
    [InlineData("uniques", "unique")]
    [InlineData("rare", "rare")]
    [InlineData("rares", "rare")]
    [InlineData("magic", "magic")]
    [InlineData("normal", "normal")]
    [InlineData("white", "normal")]
    [InlineData("nonunique", "nonunique")]
    [InlineData("non-unique", "nonunique")]
    [InlineData("non unique", "nonunique")]
    [InlineData("not unique", "nonunique")]
    public void TryResolveRarity_resolves_aliases(string input, string expected)
    {
        Assert.True(Poe2TradeStatCatalog.TryResolveRarity(input, out string rarity));
        Assert.Equal(expected, rarity);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("legendary")]
    [InlineData("epic")]
    public void TryResolveRarity_rejects_unknown_or_empty_input(string? input)
    {
        Assert.False(Poe2TradeStatCatalog.TryResolveRarity(input, out string rarity));
        Assert.Equal(string.Empty, rarity);
    }

    [Theory]
    [InlineData("life", "explicit.stat_3299347043", "Life")]
    [InlineData("hp", "explicit.stat_3299347043", "Life")]
    [InlineData("max life", "explicit.stat_3299347043", "Life")]
    [InlineData("mana", "explicit.stat_1050105434", "Mana")]
    [InlineData("spirit", "explicit.stat_3981240776", "Spirit")]
    [InlineData("energy shield", "explicit.stat_3489782002", "Energy Shield")]
    [InlineData("maximum energy shield", "explicit.stat_3489782002", "Energy Shield")]
    [InlineData("es", "explicit.stat_3489782002", "Energy Shield")]
    [InlineData("increased energy shield", "explicit.stat_4015621042", "Energy Shield %")]
    [InlineData("local energy shield", "explicit.stat_4052037485", "Energy Shield (Local)")]
    [InlineData("armour", "explicit.stat_809229260", "Armour")]
    [InlineData("armor", "explicit.stat_809229260", "Armour")]
    [InlineData("increased armour", "explicit.stat_2866361420", "Armour %")]
    [InlineData("local armour", "explicit.stat_3484657501", "Armour (Local)")]
    [InlineData("local increased armour", "explicit.stat_1062208444", "Armour % (Local)")]
    [InlineData("evasion", "explicit.stat_2144192055", "Evasion")]
    [InlineData("increased evasion", "explicit.stat_2106365538", "Evasion %")]
    [InlineData("local evasion", "explicit.stat_53045048", "Evasion (Local)")]
    [InlineData("local increased evasion", "explicit.stat_124859000", "Evasion % (Local)")]
    [InlineData("fire res", "explicit.stat_3372524247", "Fire Resistance")]
    [InlineData("fire resistance", "explicit.stat_3372524247", "Fire Resistance")]
    [InlineData("cold res", "explicit.stat_4220027924", "Cold Resistance")]
    [InlineData("lightning res", "explicit.stat_1671376347", "Lightning Resistance")]
    [InlineData("chaos res", "explicit.stat_2923486259", "Chaos Resistance")]
    [InlineData("all elemental res", "explicit.stat_2901986750", "All Elemental Res")]
    [InlineData("all res", "explicit.stat_2901986750", "All Elemental Res")]
    [InlineData("strength", "explicit.stat_4080418644", "Strength")]
    [InlineData("str", "explicit.stat_4080418644", "Strength")]
    [InlineData("dexterity", "explicit.stat_3261801346", "Dexterity")]
    [InlineData("dex", "explicit.stat_3261801346", "Dexterity")]
    [InlineData("intelligence", "explicit.stat_328541901", "Intelligence")]
    [InlineData("int", "explicit.stat_328541901", "Intelligence")]
    [InlineData("all attributes", "explicit.stat_1379411836", "All Attributes")]
    [InlineData("all stats", "explicit.stat_1379411836", "All Attributes")]
    [InlineData("movement speed", "explicit.stat_2250533757", "Movement Speed")]
    [InlineData("ms", "explicit.stat_2250533757", "Movement Speed")]
    [InlineData("move speed", "explicit.stat_2250533757", "Movement Speed")]
    [InlineData("attack speed", "explicit.stat_681332047", "Attack Speed")]
    [InlineData("ias", "explicit.stat_681332047", "Attack Speed")]
    [InlineData("local attack speed", "explicit.stat_210067635", "Attack Speed (Local)")]
    [InlineData("cast speed", "explicit.stat_2891184298", "Cast Speed")]
    [InlineData("crit chance", "explicit.stat_587431675", "Critical Hit Chance")]
    [InlineData("critical hit chance", "explicit.stat_587431675", "Critical Hit Chance")]
    [InlineData("spell crit chance", "explicit.stat_737908626", "Spell Crit Chance")]
    [InlineData("crit bonus", "explicit.stat_2694482655", "Crit Bonus")]
    [InlineData("crit damage", "explicit.stat_2694482655", "Crit Bonus")]
    [InlineData("spell damage", "explicit.stat_2974417149", "Spell Damage")]
    [InlineData("physical damage", "explicit.stat_1509134228", "Physical Damage")]
    [InlineData("phys", "explicit.stat_1509134228", "Physical Damage")]
    [InlineData("elemental damage", "explicit.stat_387439868", "Elemental Damage")]
    [InlineData("elemental damage with attacks", "explicit.stat_387439868", "Elemental Damage")]
    [InlineData("item rarity", "explicit.stat_3917489142", "Item Rarity")]
    [InlineData("iir", "explicit.stat_3917489142", "Item Rarity")]
    [InlineData("life regen", "explicit.stat_44972811", "Life Regen")]
    [InlineData("life regeneration", "explicit.stat_44972811", "Life Regen")]
    [InlineData("life regeneration per second", "explicit.stat_3325883026", "Life Regen per Second")]
    [InlineData("flat life regen", "explicit.stat_3325883026", "Life Regen per Second")]
    [InlineData("mana regen", "explicit.stat_789117908", "Mana Regen")]
    [InlineData("accuracy", "explicit.stat_803737631", "Accuracy")]
    [InlineData("life leech", "explicit.stat_2557965901", "Life Leech")]
    [InlineData("mana leech", "explicit.stat_707457662", "Mana Leech")]
    [InlineData("melee skills", "explicit.stat_9187492", "Melee Skills")]
    [InlineData("all melee skills", "explicit.stat_9187492", "Melee Skills")]
    [InlineData("spell skills", "explicit.stat_124131830", "Spell Skills")]
    [InlineData("to level of all spell skills", "explicit.stat_124131830", "Spell Skills")]
    [InlineData("projectile skills", "explicit.stat_1202301673", "Projectile Skills")]
    [InlineData("minion skills", "explicit.stat_2162097452", "Minion Skills")]
    [InlineData("fire skills", "explicit.stat_599749213", "Fire Skills")]
    [InlineData("cold skills", "explicit.stat_1078455967", "Cold Skills")]
    [InlineData("lightning skills", "explicit.stat_1147690586", "Lightning Skills")]
    [InlineData("chaos skills", "explicit.stat_67169579", "Chaos Skills")]
    [InlineData("fire spell skills", "explicit.stat_591105508", "Fire Spell Skills")]
    [InlineData("cold spell skills", "explicit.stat_2254480358", "Cold Spell Skills")]
    [InlineData("lightning spell skills", "explicit.stat_1545858329", "Lightning Spell Skills")]
    [InlineData("chaos spell skills", "explicit.stat_4226189338", "Chaos Spell Skills")]
    [InlineData("explicit.stat_3299347043", "explicit.stat_3299347043", "Life")]
    public void TryResolveStat_resolves_aliases_and_stat_ids(
        string input,
        string expectedStatId,
        string expectedPillLabel)
    {
        Assert.True(Poe2TradeStatCatalog.TryResolveStat(input, out Poe2TradeStatDefinition? stat));
        Assert.NotNull(stat);
        Assert.Equal(expectedStatId, stat!.StatId);
        Assert.Equal(expectedPillLabel, stat.PillLabel);
        Assert.False(string.IsNullOrWhiteSpace(stat.DisplayLabel));
        Assert.DoesNotContain('\u2014', stat.DisplayLabel);
        Assert.DoesNotContain('\u2014', stat.PillLabel);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("pizza")]
    [InlineData("explicit.stat_does_not_exist")]
    [InlineData("explicit.stat_915135581")]
    [InlineData("explicit.stat_3556824919")]
    public void TryResolveStat_rejects_unknown_removed_or_empty_input(string? input)
    {
        Assert.False(Poe2TradeStatCatalog.TryResolveStat(input, out Poe2TradeStatDefinition? stat));
        Assert.Null(stat);
    }

    [Fact]
    public void AllStats_matches_canonical_id_format_with_unique_ids_labels_and_no_em_dashes()
    {
        Assert.True(Poe2TradeStatCatalog.AllStats.Count >= 50);
        Assert.Equal(
            Poe2TradeStatCatalog.AllStats.Count,
            Poe2TradeStatCatalog.AllStats.Select(stat => stat.StatId).Distinct(StringComparer.Ordinal).Count());

        foreach (Poe2TradeStatDefinition stat in Poe2TradeStatCatalog.AllStats)
        {
            Assert.Matches(@"\A(?:explicit\.stat_[0-9]+|pseudo\.pseudo_[a-z0-9_]+)\z", stat.StatId);
            Assert.False(string.IsNullOrWhiteSpace(stat.DisplayLabel));
            Assert.False(string.IsNullOrWhiteSpace(stat.PillLabel));
            Assert.NotEmpty(stat.Aliases);
            Assert.DoesNotContain('\u2014', stat.DisplayLabel);
            Assert.DoesNotContain('\u2014', stat.PillLabel);
            Assert.All(stat.Aliases, alias => Assert.DoesNotContain('\u2014', alias));
            Assert.True(Poe2TradeStatCatalog.TryResolveStat(stat.StatId, out Poe2TradeStatDefinition? byId));
            Assert.Equal(stat.StatId, byId!.StatId);
            foreach (string alias in stat.Aliases)
            {
                Assert.True(Poe2TradeStatCatalog.TryResolveStat(alias, out Poe2TradeStatDefinition? byAlias));
                Assert.Equal(stat.StatId, byAlias!.StatId);
            }
        }
    }

    [Fact]
    public void AllStats_uses_only_verified_official_snapshot_ids()
    {
        foreach (Poe2TradeStatDefinition stat in Poe2TradeStatCatalog.AllStats)
        {
            Assert.Contains(stat.StatId, VerifiedOfficialStatIds);
        }

        string[] required =
        [
            "explicit.stat_3299347043",
            "explicit.stat_1050105434",
            "explicit.stat_3981240776",
            "explicit.stat_3489782002",
            "explicit.stat_4015621042",
            "explicit.stat_809229260",
            "explicit.stat_2866361420",
            "explicit.stat_2144192055",
            "explicit.stat_2106365538",
            "explicit.stat_3372524247",
            "explicit.stat_4220027924",
            "explicit.stat_1671376347",
            "explicit.stat_2923486259",
            "explicit.stat_2901986750",
            "explicit.stat_4080418644",
            "explicit.stat_3261801346",
            "explicit.stat_328541901",
            "explicit.stat_1379411836",
            "explicit.stat_2250533757",
            "explicit.stat_681332047",
            "explicit.stat_210067635",
            "explicit.stat_2891184298",
            "explicit.stat_587431675",
            "explicit.stat_737908626",
            "explicit.stat_2694482655",
            "explicit.stat_2974417149",
            "explicit.stat_1509134228",
            "explicit.stat_387439868",
            "explicit.stat_9187492",
            "explicit.stat_124131830",
            "explicit.stat_1202301673",
            "explicit.stat_2162097452",
            "explicit.stat_599749213",
            "explicit.stat_1078455967",
            "explicit.stat_1147690586",
            "explicit.stat_67169579",
            "explicit.stat_591105508",
            "explicit.stat_2254480358",
            "explicit.stat_1545858329",
            "explicit.stat_4226189338",
            "explicit.stat_3917489142",
            "explicit.stat_3325883026",
            "explicit.stat_44972811",
            "explicit.stat_789117908",
            "explicit.stat_803737631",
            "explicit.stat_2557965901",
            "explicit.stat_707457662",
        ];
        foreach (string statId in required)
        {
            Assert.Contains(Poe2TradeStatCatalog.AllStats, stat => string.Equals(stat.StatId, statId, StringComparison.Ordinal));
        }
    }

    [Fact]
    public void Currencies_and_rarities_expose_expected_allowlists()
    {
        Assert.Equal(
            ["exalted", "divine", "chaos", "alch", "regal", "vaal", "aug", "transmute", "annul", "mirror"],
            Poe2TradeStatCatalog.AllCurrencies.ToArray());
        Assert.Equal(
            ["unique", "rare", "magic", "normal", "nonunique"],
            Poe2TradeStatCatalog.AllRarities.ToArray());
    }

    [Fact]
    public void Leagues_expose_locked_seasonal_default_and_presets()
    {
        Assert.Equal("Conquerors of Wraeclast", Poe2TradeLeagues.DefaultSeasonalLeague);
        Assert.Equal("Standard", Poe2TradeLeagues.Standard);
        Assert.Equal("Hardcore", Poe2TradeLeagues.Hardcore);
        Assert.Equal(
            [
                "Conquerors of Wraeclast",
                "HC Conquerors of Wraeclast",
                "SSF Conquerors of Wraeclast",
                "Standard",
                "Hardcore",
                "SSF Standard",
            ],
            Poe2TradeLeagues.Presets.ToArray());

        foreach (string preset in Poe2TradeLeagues.Presets)
        {
            Assert.True(Poe2TradeLeagues.TryNormalizeLeague(preset, out string normalized));
            Assert.Equal(preset, normalized);
        }
    }

    [Theory]
    [InlineData("Standard", "Standard")]
    [InlineData("  Standard  ", "Standard")]
    [InlineData("O'Brien's League", "O'Brien's League")]
    [InlineData("O'Brien's-League", "O'Brien's-League")]
    [InlineData("Hardcore-Test", "Hardcore-Test")]
    [InlineData("Conquerors   of   Wraeclast", "Conquerors of Wraeclast")]
    [InlineData("HC Conquerors of Wraeclast", "HC Conquerors of Wraeclast")]
    [InlineData("SSF Standard", "SSF Standard")]
    [InlineData("12345", "12345")]
    [InlineData("A1", "A1")]
    public void TryNormalizeLeague_normalizes_safe_leagues(string input, string expected)
    {
        Assert.True(Poe2TradeLeagues.TryNormalizeLeague(input, out string normalized));
        Assert.Equal(expected, normalized);
    }

    [Fact]
    public void TryNormalizeLeague_accepts_64_chars_and_rejects_65_chars()
    {
        string sixtyFour = new('A', 64);
        string sixtyFive = new('A', 65);

        Assert.True(Poe2TradeLeagues.TryNormalizeLeague(sixtyFour, out string normalized));
        Assert.Equal(sixtyFour, normalized);
        Assert.False(Poe2TradeLeagues.TryNormalizeLeague(sixtyFive, out string rejected));
        Assert.Equal(string.Empty, rejected);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("'")]
    [InlineData("-")]
    [InlineData("'''")]
    [InlineData("---")]
    [InlineData(" - ")]
    [InlineData("'Standard")]
    [InlineData("Standard'")]
    [InlineData("-Standard")]
    [InlineData("Standard-")]
    [InlineData("' Standard")]
    [InlineData("Standard -")]
    [InlineData("Standard/../Other")]
    [InlineData("..")]
    [InlineData("Conquerors\\of\\Wraeclast")]
    [InlineData("Standard?x=1")]
    [InlineData("Standard#frag")]
    [InlineData("Standard%20League")]
    [InlineData("Standard;drop")]
    [InlineData("Standard_League")]
    [InlineData("Standard.League")]
    [InlineData("Standard\u0000")]
    [InlineData("Standard\u0007")]
    [InlineData("Standard\tLeague")]
    [InlineData("Standard\nLeague")]
    [InlineData("Standard\u200BLeague")]
    [InlineData("Standard\u202ELeague")]
    [InlineData("Standard\u2028League")]
    [InlineData("Standard\u2029League")]
    [InlineData("Standard\u061CLeague")]
    [InlineData("Standard\U000E0001League")]
    [InlineData("Standard\U000E007FLeague")]
    [InlineData("Conquerors of Wraeclast\u00AD")]
    [InlineData("Légue")]
    [InlineData("League😀")]
    public void TryNormalizeLeague_rejects_unsafe_hidden_or_punctuation_only_input(string? input)
    {
        Assert.False(Poe2TradeLeagues.TryNormalizeLeague(input, out string normalized));
        Assert.Equal(string.Empty, normalized);
    }

    [Fact]
    public void TryNormalizeLeague_rejects_unpaired_surrogates()
    {
        Assert.False(Poe2TradeLeagues.TryNormalizeLeague("Standard\uD800", out string normalized));
        Assert.Equal(string.Empty, normalized);
    }
}
