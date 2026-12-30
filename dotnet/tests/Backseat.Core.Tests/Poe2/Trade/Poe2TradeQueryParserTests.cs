using Backseat.Core.Poe2.Trade;
using Xunit;

namespace Backseat.Core.Tests.Poe2.Trade;

public sealed class Poe2TradeQueryParserTests
{
    private static readonly Poe2TradeQueryParser Parser = new();

    [Theory]
    [InlineData("find me a helmet with 80+ life and 30 fire res under 20 exalts")]
    [InlineData("search trade2 for boots with 30 movement speed max 2 div")]
    [InlineData("buy a rare ring with chaos res")]
    [InlineData("price check this helmet")]
    [InlineData("show me boots with 30 movement speed")]
    [InlineData("looking for a wand with spell damage under 5 div")]
    [InlineData("Can you find me a unique Headhunter on trade?")]
    public void LooksLikeTradeSearchRequest_accepts_clear_trade_requests(string query)
    {
        Assert.True(Parser.LooksLikeTradeSearchRequest(query));
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("how do I beat Xesht?")]
    [InlineData("should I take Eldritch Battery?")]
    [InlineData("what does my helmet have?")]
    [InlineData("how much fire res do I need in Act 3?")]
    [InlineData("how does trade work in poe2?")]
    [InlineData("what is the best build for a sorceress?")]
    [InlineData("find rare monsters in the map")]
    [InlineData("what is a rare item?")]
    public void LooksLikeTradeSearchRequest_rejects_coaching_boss_and_lore_questions(string? query)
    {
        Assert.False(Parser.LooksLikeTradeSearchRequest(query));
    }

    [Theory]
    [InlineData("find a passive node with 80 life")]
    [InlineData("find a passive node with 80 life and 30 fire res")]
    [InlineData("best passive nodes for act 3")]
    [InlineData("find a helmet for act 3")]
    [InlineData("find me a leveling guide for act 2")]
    [InlineData("what is the best act 2 guide?")]
    [InlineData("show me a build guide for act 4")]
    public void LooksLikeTradeSearchRequest_excludes_guides_passive_nodes_and_act_progression(string query)
    {
        Assert.False(Parser.LooksLikeTradeSearchRequest(query));
    }

    [Fact]
    public void LooksLikeTradeSearchRequest_rejects_input_longer_than_500_chars()
    {
        string query = "find me a helmet with 80+ life" + new string(' ', 500);

        Assert.True(query.Length > 500);
        Assert.False(Parser.LooksLikeTradeSearchRequest(query));
    }

    [Fact]
    public void TryParse_extracts_category_stats_and_price_from_realistic_voice_query()
    {
        Poe2TradeQuerySpec spec = ParseOk("find me a helmet with 80+ life and 30 fire res under 20 exalts");

        Assert.Equal(Poe2TradeLeagues.DefaultSeasonalLeague, spec.League);
        Assert.Null(spec.ItemName);
        Assert.Null(spec.ItemType);
        Assert.Equal("armour.helmet", spec.Category);
        Assert.Equal("Helmet", spec.CategoryLabel);
        Assert.Null(spec.Rarity);
        Assert.Null(spec.Corrupted);
        Assert.Null(spec.MinItemLevel);
        Assert.Null(spec.MaxItemLevel);
        Assert.Null(spec.MinQuality);
        Assert.Null(spec.MinSockets);
        Assert.Equal(20d, spec.MaxPrice);
        Assert.Equal("exalted", spec.PriceCurrency);
        Assert.Equal("online", spec.StatusOption);
        Assert.Empty(spec.UnrecognizedTerms);

        Assert.Equal(2, spec.StatFilters.Count);
        Poe2TradeStatFilter life = spec.StatFilters[0];
        Assert.Equal("explicit.stat_3299347043", life.StatId);
        Assert.Equal("# to maximum Life", life.DisplayLabel);
        Assert.Equal(80d, life.Min);
        Assert.Null(life.Max);
        Assert.False(life.Disabled);

        Poe2TradeStatFilter fire = spec.StatFilters[1];
        Assert.Equal("explicit.stat_3372524247", fire.StatId);
        Assert.Equal("#% to Fire Resistance", fire.DisplayLabel);
        Assert.Equal(30d, fire.Min);
        Assert.Null(fire.Max);

        Assert.Equal(
            ["Helmet", "80+ Life", "30%+ Fire Resistance", "Under 20 Exalted"],
            spec.SummaryPills.ToArray());
        AssertAllPillsClean(spec);
    }

    [Fact]
    public void TryParse_extracts_boots_movement_speed_and_divine_cap()
    {
        Poe2TradeQuerySpec spec = ParseOk("search trade2 for boots with 30 movement speed max 2 div");

        Assert.Equal("armour.boots", spec.Category);
        Assert.Equal("Boots", spec.CategoryLabel);
        Assert.Equal(2d, spec.MaxPrice);
        Assert.Equal("divine", spec.PriceCurrency);
        Poe2TradeStatFilter movement = Assert.Single(spec.StatFilters);
        Assert.Equal("explicit.stat_2250533757", movement.StatId);
        Assert.Equal(30d, movement.Min);
        Assert.Null(movement.Max);
        Assert.Equal(
            ["Boots", "30%+ Movement Speed", "Under 2 Divine"],
            spec.SummaryPills.ToArray());
    }

    [Fact]
    public void TryParse_handles_presence_only_stat_and_rare_rarity()
    {
        Poe2TradeQuerySpec spec = ParseOk("buy a rare ring with chaos res");

        Assert.Equal("accessory.ring", spec.Category);
        Assert.Equal("Ring", spec.CategoryLabel);
        Assert.Equal("rare", spec.Rarity);
        Assert.Null(spec.MaxPrice);
        Assert.Null(spec.PriceCurrency);
        Poe2TradeStatFilter chaos = Assert.Single(spec.StatFilters);
        Assert.Equal("explicit.stat_2923486259", chaos.StatId);
        Assert.Null(chaos.Min);
        Assert.Null(chaos.Max);
        Assert.Equal(["Rare", "Ring", "Chaos Resistance"], spec.SummaryPills.ToArray());
    }

    [Theory]
    [InlineData("find a helmet with 80 life in Standard", "Hardcore", "Standard")]
    [InlineData("find boots with 30 movement speed in Hardcore", "Standard", "Hardcore")]
    [InlineData("find a ring with 20 life in SSF", "Standard", "SSF Conquerors of Wraeclast")]
    [InlineData("find a ring with 20 life in SSF Standard", "Hardcore", "SSF Standard")]
    [InlineData("find a ring with 20 life in HC Conquerors of Wraeclast", "Standard", "HC Conquerors of Wraeclast")]
    [InlineData("find a ring with 20 life in Conquerors of Wraeclast", "Standard", "Conquerors of Wraeclast")]
    [InlineData("find a ring with 20 life in the Standard", "Hardcore", "Standard")]
    public void TryParse_resolves_explicit_known_league_overrides(
        string query,
        string defaultLeague,
        string expectedLeague)
    {
        Poe2TradeQuerySpec spec = ParseOk(query, defaultLeague);

        Assert.Equal(expectedLeague, spec.League);
    }

    [Fact]
    public void TryParse_uses_valid_default_league_and_falls_back_on_invalid_default()
    {
        Poe2TradeQuerySpec hardcore = ParseOk("find a helmet with 80 life", "Hardcore");
        Assert.Equal("Hardcore", hardcore.League);

        Poe2TradeQuerySpec custom = ParseOk("find a helmet with 80 life", "Necropolis");
        Assert.Equal("Necropolis", custom.League);

        Poe2TradeQuerySpec? fallback = Parser.TryParse(
            "find a helmet with 80 life",
            "Bad/League",
            out IReadOnlyList<string> warnings,
            out string? error);
        Assert.NotNull(fallback);
        Assert.Null(error);
        Assert.Equal(Poe2TradeLeagues.DefaultSeasonalLeague, fallback!.League);
        Assert.Contains(warnings, warning => warning.Contains("default league", StringComparison.OrdinalIgnoreCase));
        Assert.Equal(
            ["Helmet", "80+ Life"],
            fallback.SummaryPills.ToArray());
    }

    [Fact]
    public void TryParse_does_not_invent_bogus_leagues_or_item_names()
    {
        Poe2TradeQuerySpec? badLeague = Parser.TryParse(
            "find a helmet with 80 life in Bad League",
            null,
            out IReadOnlyList<string> badWarnings,
            out string? badError);
        Assert.NotNull(badLeague);
        Assert.Null(badError);
        Assert.Equal(Poe2TradeLeagues.DefaultSeasonalLeague, badLeague!.League);
        Assert.Equal("armour.helmet", badLeague.Category);
        Assert.Null(badLeague.ItemName);
        Assert.Empty(badLeague.UnrecognizedTerms);
        Assert.Contains(badWarnings, warning => warning.Contains("unrecognized league", StringComparison.OrdinalIgnoreCase));

        Poe2TradeQuerySpec? dark = Parser.TryParse(
            "find a helmet with 80 life in the Dark",
            null,
            out IReadOnlyList<string> darkWarnings,
            out string? darkError);
        Assert.NotNull(dark);
        Assert.Null(darkError);
        Assert.Equal(Poe2TradeLeagues.DefaultSeasonalLeague, dark!.League);
        Assert.Equal("armour.helmet", dark.Category);
        Assert.Null(dark.ItemName);
        Assert.Empty(dark.UnrecognizedTerms);
        Assert.Contains(darkWarnings, warning => warning.Contains("unrecognized league", StringComparison.OrdinalIgnoreCase));

        Poe2TradeQuerySpec? act = Parser.TryParse(
            "find a helmet with 80 life in Act 3",
            null,
            out IReadOnlyList<string> actWarnings,
            out string? actError);
        Assert.NotNull(act);
        Assert.Null(actError);
        Assert.Equal(Poe2TradeLeagues.DefaultSeasonalLeague, act!.League);
        Assert.Equal("armour.helmet", act.Category);
        Assert.Null(act.ItemName);
        Assert.Empty(act.UnrecognizedTerms);
        Assert.Empty(actWarnings);
    }

    [Theory]
    [InlineData("find me a helmet with 100 energy shield", "armour.helmet", "Helmet", 100d)]
    [InlineData("boots with 120 maximum energy shield", "armour.boots", "Boots", 120d)]
    [InlineData("focus with 200 energy shield", "armour.focus", "Focus", 200d)]
    [InlineData("body armour with 300 es", "armour.chest", "Body Armour", 300d)]
    [InlineData("shield with 150 energy shield", "armour.shield", "Shield", 150d)]
    [InlineData("ring with 100 energy shield", "accessory.ring", "Ring", 100d)]
    public void TryParse_separates_energy_shield_stat_from_shield_category(
        string query,
        string expectedCategory,
        string expectedCategoryLabel,
        double expectedEnergyShield)
    {
        Poe2TradeQuerySpec spec = ParseOk(query);

        Assert.Equal(expectedCategory, spec.Category);
        Assert.Equal(expectedCategoryLabel, spec.CategoryLabel);
        Poe2TradeStatFilter energyShield = Assert.Single(spec.StatFilters);
        Assert.Equal("explicit.stat_3489782002", energyShield.StatId);
        Assert.Equal("# to maximum Energy Shield", energyShield.DisplayLabel);
        Assert.Equal(expectedEnergyShield, energyShield.Min);
        Assert.Null(energyShield.Max);
        Assert.Equal(
            [expectedCategoryLabel, $"{expectedEnergyShield:0.##}+ Energy Shield"],
            spec.SummaryPills.ToArray());
    }

    [Fact]
    public void TryParse_handles_spirit_shield_without_dropping_spirit_or_energy_shield_stats()
    {
        Poe2TradeQuerySpec spiritShield = ParseOk("find a spirit shield with 40 spirit");
        Assert.Equal("armour.focus", spiritShield.Category);
        Assert.Equal("Focus", spiritShield.CategoryLabel);
        Poe2TradeStatFilter spirit = Assert.Single(spiritShield.StatFilters);
        Assert.Equal("explicit.stat_3981240776", spirit.StatId);
        Assert.Equal(40d, spirit.Min);
        Assert.Equal(["Focus", "40+ Spirit"], spiritShield.SummaryPills.ToArray());

        Poe2TradeQuerySpec focus = ParseOk("focus with 40 spirit and 200 energy shield");
        Assert.Equal("armour.focus", focus.Category);
        Assert.Equal(2, focus.StatFilters.Count);
        Assert.Equal("explicit.stat_3981240776", focus.StatFilters[0].StatId);
        Assert.Equal(40d, focus.StatFilters[0].Min);
        Assert.Equal("explicit.stat_3489782002", focus.StatFilters[1].StatId);
        Assert.Equal(200d, focus.StatFilters[1].Min);
        Assert.Equal(["Focus", "40+ Spirit", "200+ Energy Shield"], focus.SummaryPills.ToArray());
    }

    [Fact]
    public void TryParse_extracts_rarity_item_level_quality_sockets_corruption_and_ranges()
    {
        Poe2TradeQuerySpec spec = ParseOk(
            "find a rare body armour ilvl 80+ with 100+ life, 30-50 dex, 40 spirit, 20%+ quality, 3+ sockets, not corrupted and 30% fire res under 15 chaos");

        Assert.Equal("rare", spec.Rarity);
        Assert.Equal("armour.chest", spec.Category);
        Assert.Equal("Body Armour", spec.CategoryLabel);
        Assert.Equal(80, spec.MinItemLevel);
        Assert.Null(spec.MaxItemLevel);
        Assert.Equal(20, spec.MinQuality);
        Assert.Equal(3, spec.MinSockets);
        Assert.False(spec.Corrupted);
        Assert.Equal(15d, spec.MaxPrice);
        Assert.Equal("chaos", spec.PriceCurrency);
        Assert.Empty(spec.UnrecognizedTerms);

        Assert.Equal(4, spec.StatFilters.Count);
        Assert.Equal(100d, spec.StatFilters[0].Min);
        Assert.Null(spec.StatFilters[0].Max);
        Assert.Equal(30d, spec.StatFilters[1].Min);
        Assert.Equal(50d, spec.StatFilters[1].Max);
        Assert.Equal(40d, spec.StatFilters[2].Min);
        Assert.Equal(30d, spec.StatFilters[3].Min);

        Assert.Equal(
            [
                "Rare",
                "Body Armour",
                "100+ Life",
                "30-50 Dexterity",
                "40+ Spirit",
                "30%+ Fire Resistance",
                "ilvl 80+",
                "3+ Sockets",
                "20%+ Quality",
                "Uncorrupted",
                "Under 15 Chaos",
            ],
            spec.SummaryPills.ToArray());
        AssertAllPillsClean(spec);
    }

    [Fact]
    public void TryParse_extracts_skill_level_stats_and_cast_speed()
    {
        Poe2TradeQuerySpec spec = ParseOk(
            "search trade2 for a wand with +2 to melee skills and +3 to spell skills and 25 cast speed under 5 ex");

        Assert.Equal("weapon.wand", spec.Category);
        Assert.Equal("Wand", spec.CategoryLabel);
        Assert.Equal(5d, spec.MaxPrice);
        Assert.Equal("exalted", spec.PriceCurrency);
        Assert.Equal(3, spec.StatFilters.Count);
        Assert.Equal("explicit.stat_9187492", spec.StatFilters[0].StatId);
        Assert.Equal(2d, spec.StatFilters[0].Min);
        Assert.Equal("explicit.stat_124131830", spec.StatFilters[1].StatId);
        Assert.Equal(3d, spec.StatFilters[1].Min);
        Assert.Equal("explicit.stat_2891184298", spec.StatFilters[2].StatId);
        Assert.Equal(25d, spec.StatFilters[2].Min);
        Assert.Equal(
            ["Wand", "+2 Melee Skills", "+3 Spell Skills", "25%+ Cast Speed", "Under 5 Exalted"],
            spec.SummaryPills.ToArray());
    }

    [Fact]
    public void TryParse_binds_plus_n_to_all_skill_aliases_without_dropping_thresholds()
    {
        Poe2TradeQuerySpec spell = ParseOk("find me a helmet with +2 to all spell skills");
        Assert.Equal("armour.helmet", spell.Category);
        Poe2TradeStatFilter spellFilter = Assert.Single(spell.StatFilters);
        Assert.Equal("explicit.stat_124131830", spellFilter.StatId);
        Assert.Equal(2d, spellFilter.Min);
        Assert.Null(spellFilter.Max);

        Poe2TradeQuerySpec lightning = ParseOk("staff with +5 to all lightning skills");
        Assert.Equal("weapon.staff", lightning.Category);
        Poe2TradeStatFilter lightningFilter = Assert.Single(lightning.StatFilters);
        Assert.Equal("explicit.stat_1147690586", lightningFilter.StatId);
        Assert.Equal(5d, lightningFilter.Min);

        Poe2TradeQuerySpec priced = ParseOk("wand with +2 to all spell skills under 20 ex");
        Assert.Equal("weapon.wand", priced.Category);
        Assert.Equal(20d, priced.MaxPrice);
        Assert.Equal("exalted", priced.PriceCurrency);
        Poe2TradeStatFilter pricedFilter = Assert.Single(priced.StatFilters);
        Assert.Equal("explicit.stat_124131830", pricedFilter.StatId);
        Assert.Equal(2d, pricedFilter.Min);

        Poe2TradeQuerySpec melee = ParseOk("gloves with +2 to all melee skills");
        Assert.Equal("armour.gloves", melee.Category);
        Poe2TradeStatFilter meleeFilter = Assert.Single(melee.StatFilters);
        Assert.Equal("explicit.stat_9187492", meleeFilter.StatId);
        Assert.Equal(2d, meleeFilter.Min);

        Poe2TradeQuerySpec levelForm = ParseOk("helm with +2 to level of all spell skills");
        Assert.Equal("armour.helmet", levelForm.Category);
        Poe2TradeStatFilter levelFilter = Assert.Single(levelForm.StatFilters);
        Assert.Equal("explicit.stat_124131830", levelFilter.StatId);
        Assert.Equal(2d, levelFilter.Min);
    }

    [Theory]
    [InlineData("find a helmet with at least 30% fire res", "explicit.stat_3372524247", 30d, null)]
    [InlineData("find a helmet with 30 ms", "explicit.stat_2250533757", 30d, null)]
    [InlineData("find a helmet with 30-50 dex", "explicit.stat_3261801346", 30d, 50d)]
    [InlineData("find a helmet with 40 spirit", "explicit.stat_3981240776", 40d, null)]
    [InlineData("find a helmet with max 20 chaos res", "explicit.stat_2923486259", null, 20d)]
    [InlineData("find a helmet with life 80+", "explicit.stat_3299347043", 80d, null)]
    [InlineData("find a helmet with 80 increased maximum life", "explicit.stat_3299347043", 80d, null)]
    public void TryParse_extracts_stat_threshold_forms(
        string query,
        string expectedStatId,
        double? expectedMin,
        double? expectedMax)
    {
        Poe2TradeQuerySpec spec = ParseOk(query);

        Poe2TradeStatFilter filter = Assert.Single(spec.StatFilters);
        Assert.Equal(expectedStatId, filter.StatId);
        Assert.Equal(expectedMin, filter.Min);
        Assert.Equal(expectedMax, filter.Max);
    }

    [Fact]
    public void TryParse_deduplicates_repeated_stats_with_tighter_bounds()
    {
        Poe2TradeQuerySpec tighterMin = ParseOk("find a helmet with 80 life and 90+ life");
        Poe2TradeStatFilter minLife = Assert.Single(tighterMin.StatFilters);
        Assert.Equal("explicit.stat_3299347043", minLife.StatId);
        Assert.Equal(90d, minLife.Min);
        Assert.Null(minLife.Max);

        Poe2TradeQuerySpec combinedRange = ParseOk("find a helmet with 50-80 life and 60+ life");
        Poe2TradeStatFilter rangeLife = Assert.Single(combinedRange.StatFilters);
        Assert.Equal(60d, rangeLife.Min);
        Assert.Equal(80d, rangeLife.Max);

        Poe2TradeQuerySpec? mergedMax = Parser.TryParse(
            "find a helmet with 90 life and max 70 life",
            null,
            out IReadOnlyList<string> mergedWarnings,
            out string? mergedError);
        Assert.NotNull(mergedMax);
        Assert.Null(mergedError);
        Assert.Contains(mergedWarnings, warning => warning.Contains("Conflicting bounds", StringComparison.Ordinal));
        Poe2TradeStatFilter maxLife = Assert.Single(mergedMax!.StatFilters);
        Assert.Equal(90d, maxLife.Min);
        Assert.Null(maxLife.Max);
    }

    [Fact]
    public void TryParse_extracts_item_names_from_unique_named_and_quoted_phrases()
    {
        Poe2TradeQuerySpec unique = ParseOk("find me a unique Ghostwrithe under 10 div");
        Assert.Equal("Ghostwrithe", unique.ItemName);
        Assert.Equal("unique", unique.Rarity);
        Assert.Equal(10d, unique.MaxPrice);
        Assert.Equal("divine", unique.PriceCurrency);
        Assert.Equal(["Ghostwrithe", "Unique", "Under 10 Divine"], unique.SummaryPills.ToArray());

        Poe2TradeQuerySpec named = ParseOk("find a ring named The Taming under 5 div");
        Assert.Equal("The Taming", named.ItemName);
        Assert.Equal("accessory.ring", named.Category);
        Assert.Equal(["The Taming", "Ring", "Under 5 Divine"], named.SummaryPills.ToArray());

        Poe2TradeQuerySpec quoted = ParseOk("find me a \"Headhunter\" under 100 div");
        Assert.Equal("Headhunter", quoted.ItemName);
        Assert.Equal(100d, quoted.MaxPrice);
        Assert.Equal(["Headhunter", "Under 100 Divine"], quoted.SummaryPills.ToArray());
    }

    [Fact]
    public void TryParse_strips_hidden_and_control_runes_before_parsing()
    {
        string hidden = "fi\u200Bnd me a hel\u200Dmet with 80\u202E+ life\nand\t30 fire res\r\nunder 20 ex\u00ADalts";

        Poe2TradeQuerySpec spec = ParseOk(hidden);

        Assert.Equal("armour.helmet", spec.Category);
        Assert.Equal(20d, spec.MaxPrice);
        Assert.Equal("exalted", spec.PriceCurrency);
        Assert.Equal(2, spec.StatFilters.Count);
        Assert.Equal(["Helmet", "80+ Life", "30%+ Fire Resistance", "Under 20 Exalted"], spec.SummaryPills.ToArray());
    }

    [Fact]
    public void TryParse_strips_unicode_tag_chars_line_separators_and_al_mark()
    {
        string tagged = "find me a hel\U000E0001\U000E0041met with 80\U000E007F+ life and 30 fire res under 20 exalts";
        Poe2TradeQuerySpec tagSpec = ParseOk(tagged);
        Assert.Equal("armour.helmet", tagSpec.Category);
        Assert.Equal(20d, tagSpec.MaxPrice);
        Assert.Equal(2, tagSpec.StatFilters.Count);
        Assert.Equal(["Helmet", "80+ Life", "30%+ Fire Resistance", "Under 20 Exalted"], tagSpec.SummaryPills.ToArray());

        string separators = "find me a helmet\u2028with 80+ life\u2029and 30 fire res under 20 exalts";
        Poe2TradeQuerySpec separatorSpec = ParseOk(separators);
        Assert.Equal("armour.helmet", separatorSpec.Category);
        Assert.Equal(20d, separatorSpec.MaxPrice);
        Assert.Equal(2, separatorSpec.StatFilters.Count);

        string alMark = "fi\u061Cnd me a hel\u061Cmet with 80+ li\u061Cfe and 30 fire res under 20 exalts";
        Poe2TradeQuerySpec alMarkSpec = ParseOk(alMark);
        Assert.Equal("armour.helmet", alMarkSpec.Category);
        Assert.Equal(20d, alMarkSpec.MaxPrice);
        Assert.Equal(2, alMarkSpec.StatFilters.Count);
    }

    [Fact]
    public void TryParse_ignores_unpaired_surrogates_without_crashing()
    {
        Poe2TradeQuerySpec surrogateInWord = ParseOk("find me a he\uD800lmet with 80 life");
        Assert.Equal("armour.helmet", surrogateInWord.Category);

        Poe2TradeQuerySpec? trailing = Parser.TryParse(
            "find me a helmet with 80 life\uD800",
            null,
            out IReadOnlyList<string> warnings,
            out string? error);
        Assert.NotNull(trailing);
        Assert.Null(error);
        Assert.Empty(warnings);
    }

    [Fact]
    public void TryParse_does_not_strip_negative_signs_into_positive_thresholds()
    {
        Poe2TradeQuerySpec? negativeOnly = Parser.TryParse(
            "-20 fire res",
            null,
            out IReadOnlyList<string> negativeWarnings,
            out string? negativeError);
        Assert.Null(negativeOnly);
        Assert.NotNull(negativeError);
        Assert.Contains(negativeWarnings, warning => warning.Contains("negative", StringComparison.OrdinalIgnoreCase));

        Poe2TradeQuerySpec? withCategory = Parser.TryParse(
            "find a helmet with -20 fire res",
            null,
            out IReadOnlyList<string> categoryWarnings,
            out string? categoryError);
        Assert.NotNull(withCategory);
        Assert.Null(categoryError);
        Assert.Equal("armour.helmet", withCategory!.Category);
        Assert.Empty(withCategory.StatFilters);
        Assert.Contains(categoryWarnings, warning => warning.Contains("negative", StringComparison.OrdinalIgnoreCase));

        Poe2TradeQuerySpec? mixed = Parser.TryParse(
            "find a helmet with 30% fire res and -10% cold res",
            null,
            out IReadOnlyList<string> mixedWarnings,
            out string? mixedError);
        Assert.NotNull(mixed);
        Assert.Null(mixedError);
        Poe2TradeStatFilter fire = Assert.Single(mixed!.StatFilters);
        Assert.Equal("explicit.stat_3372524247", fire.StatId);
        Assert.Equal(30d, fire.Min);
        Assert.DoesNotContain(mixed.StatFilters, filter => string.Equals(filter.StatId, "explicit.stat_4220027924", StringComparison.Ordinal));
        Assert.Contains(mixedWarnings, warning => warning.Contains("negative", StringComparison.OrdinalIgnoreCase));
        Assert.Contains(mixedWarnings, warning => warning.Contains("Cold Resistance", StringComparison.Ordinal));
    }

    [Fact]
    public void TryParse_rejects_scientific_notation_thresholds()
    {
        Poe2TradeQuerySpec? prefix = Parser.TryParse(
            "find a helmet with 1e5 life",
            null,
            out IReadOnlyList<string> prefixWarnings,
            out string? prefixError);
        Assert.NotNull(prefix);
        Assert.Null(prefixError);
        Assert.Equal("armour.helmet", prefix!.Category);
        Assert.Empty(prefix.StatFilters);
        Assert.Empty(prefix.UnrecognizedTerms);
        Assert.Contains(prefixWarnings, warning => warning.Contains("scientific", StringComparison.OrdinalIgnoreCase));

        Poe2TradeQuerySpec? suffix = Parser.TryParse(
            "find a helmet with life 1e5 and 30 fire res",
            null,
            out IReadOnlyList<string> suffixWarnings,
            out string? suffixError);
        Assert.NotNull(suffix);
        Assert.Null(suffixError);
        Poe2TradeStatFilter fire = Assert.Single(suffix!.StatFilters);
        Assert.Equal("explicit.stat_3372524247", fire.StatId);
        Assert.Equal(30d, fire.Min);
        Assert.Contains(suffixWarnings, warning => warning.Contains("scientific", StringComparison.OrdinalIgnoreCase));

        Poe2TradeQuerySpec? bare = Parser.TryParse(
            "1e5 life",
            null,
            out IReadOnlyList<string> bareWarnings,
            out string? bareError);
        Assert.Null(bare);
        Assert.NotNull(bareError);
        Assert.Contains(bareWarnings, warning => warning.Contains("scientific", StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public void TryParse_accepts_exactly_500_chars_and_rejects_501_chars()
    {
        string baseQuery = "find me a helmet with 80+ life";
        string atLimit = baseQuery + new string(' ', 500 - baseQuery.Length);
        string overLimit = baseQuery + new string(' ', 501 - baseQuery.Length);

        Assert.Equal(500, atLimit.Length);
        Assert.Equal(501, overLimit.Length);

        Poe2TradeQuerySpec? accepted = Parser.TryParse(
            atLimit,
            null,
            out IReadOnlyList<string> acceptedWarnings,
            out string? acceptedError);
        Assert.NotNull(accepted);
        Assert.Null(acceptedError);
        Assert.Empty(acceptedWarnings);

        Poe2TradeQuerySpec? rejected = Parser.TryParse(
            overLimit,
            null,
            out IReadOnlyList<string> rejectedWarnings,
            out string? rejectedError);
        Assert.Null(rejected);
        Assert.Empty(rejectedWarnings);
        Assert.NotNull(rejectedError);
        Assert.Contains("500", rejectedError, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("\u200B\u200D")]
    [InlineData("please help me with this")]
    [InlineData("what should I do now")]
    public void TryParse_rejects_empty_and_unparseable_queries(string? query)
    {
        Poe2TradeQuerySpec? spec = Parser.TryParse(query, null, out IReadOnlyList<string> warnings, out string? error);

        Assert.Null(spec);
        Assert.NotNull(error);
        Assert.NotEmpty(error);
        Assert.Empty(warnings);
    }

    [Fact]
    public void TryParse_collects_unrecognized_terms_and_warns_when_other_criteria_exist()
    {
        Poe2TradeQuerySpec? spec = Parser.TryParse(
            "find me a helmet with 80 life and pizza",
            null,
            out IReadOnlyList<string> warnings,
            out string? error);

        Assert.NotNull(spec);
        Assert.Null(error);
        Assert.Equal("armour.helmet", spec!.Category);
        Assert.Equal(["pizza"], spec.UnrecognizedTerms.ToArray());
        Assert.Contains(warnings, warning => warning.Contains("pizza", StringComparison.OrdinalIgnoreCase));
        Assert.Equal(["Helmet", "80+ Life"], spec.SummaryPills.ToArray());
    }

    [Fact]
    public void TryParse_supports_price_forms_in_fixture_set()
    {
        Poe2TradeQuerySpec a = ParseOk("find me a helmet with 80+ life and 30 fire res under 20 exalts");
        Assert.Equal(20d, a.MaxPrice);

        Poe2TradeQuerySpec b = ParseOk("find boots with 30 movement speed max 2 div");
        Assert.Equal(2d, b.MaxPrice);

        Poe2TradeQuerySpec c = ParseOk("find a ring with 30 chaos res below 15 chaos");
        Assert.Equal(15d, c.MaxPrice);
        Assert.Equal("chaos", c.PriceCurrency);
        Assert.Single(c.StatFilters);

        Poe2TradeQuerySpec d = ParseOk("find a ring with 30 chaos res <= 10 ex");
        Assert.Equal(10d, d.MaxPrice);
        Assert.Equal("exalted", d.PriceCurrency);
        Assert.Single(d.StatFilters);

        Poe2TradeQuerySpec mirror = ParseOk("find a ring with 30 chaos res under 2 mirror");
        Assert.Equal(2d, mirror.MaxPrice);
        Assert.Equal("mirror", mirror.PriceCurrency);
    }

    [Fact]
    public void TryParse_handles_multiple_categories_and_rarities_with_warnings()
    {
        Poe2TradeQuerySpec? spec = Parser.TryParse(
            "find a helmet and boots with 80 life",
            null,
            out IReadOnlyList<string> warnings,
            out string? error);

        Assert.NotNull(spec);
        Assert.Null(error);
        Assert.Equal("armour.helmet", spec!.Category);
        Assert.Contains(warnings, warning => warning.Contains("Multiple item categories", StringComparison.Ordinal));

        Poe2TradeQuerySpec? raritySpec = Parser.TryParse(
            "find a rare unique helmet with 80 life",
            null,
            out IReadOnlyList<string> rarityWarnings,
            out string? rarityError);

        Assert.NotNull(raritySpec);
        Assert.Null(rarityError);
        Assert.Equal("rare", raritySpec!.Rarity);
        Assert.Contains(rarityWarnings, warning => warning.Contains("Multiple rarities", StringComparison.Ordinal));
    }

    [Fact]
    public void TryParse_does_not_treat_chaos_resistance_as_a_chaos_price_cap()
    {
        Poe2TradeQuerySpec spec = ParseOk("find a helmet with max 20 chaos res");

        Assert.Null(spec.MaxPrice);
        Assert.Null(spec.PriceCurrency);
        Poe2TradeStatFilter chaos = Assert.Single(spec.StatFilters);
        Assert.Equal("explicit.stat_2923486259", chaos.StatId);
        Assert.Null(chaos.Min);
        Assert.Equal(20d, chaos.Max);
    }

    private static Poe2TradeQuerySpec ParseOk(string query, string? defaultLeague = null)
    {
        Poe2TradeQuerySpec? spec = Parser.TryParse(query, defaultLeague, out IReadOnlyList<string> warnings, out string? error);
        Assert.NotNull(spec);
        Assert.Null(error);
        Assert.Empty(warnings);
        return spec!;
    }

    private static void AssertAllPillsClean(Poe2TradeQuerySpec spec)
    {
        Assert.NotEmpty(spec.SummaryPills);
        foreach (string pill in spec.SummaryPills)
        {
            Assert.False(string.IsNullOrWhiteSpace(pill));
            Assert.DoesNotContain("explicit.stat_", pill, StringComparison.Ordinal);
            Assert.DoesNotContain("implicit.stat_", pill, StringComparison.Ordinal);
            Assert.DoesNotContain("pseudo.pseudo_", pill, StringComparison.Ordinal);
            Assert.DoesNotContain('\u2014', pill);
        }
    }
}
