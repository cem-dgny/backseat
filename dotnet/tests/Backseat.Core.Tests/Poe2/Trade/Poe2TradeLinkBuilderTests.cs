using System.Text.Json;
using Backseat.Core.Poe2.Trade;
using Xunit;

namespace Backseat.Core.Tests.Poe2.Trade;

public sealed class Poe2TradeLinkBuilderTests
{
    private const string StandardQueryJson = "{\"query\":{}}";

    private const string ValidUrlPrefix = "https://www.pathofexile.com/trade2/search/poe2/Standard?q=";

    private static readonly Poe2TradeLinkBuilder Builder = new();

    private static readonly string EncodedStandardQuery = Uri.EscapeDataString(StandardQueryJson);

    [Fact]
    public void BuildFromNaturalLanguage_builds_validated_one_click_link_and_summary()
    {
        Poe2TradeLinkResult result = Builder.BuildFromNaturalLanguage(
            "find me a helmet with 80+ life and 30 fire res under 20 exalts");

        Assert.True(result.Success);
        Assert.Null(result.Error);
        Assert.NotNull(result.SearchUri);
        Assert.NotNull(result.RawQueryJson);
        Assert.NotNull(result.Spec);
        Assert.NotNull(result.Summary);
        Assert.Empty(result.Warnings);

        Uri uri = result.SearchUri!;
        Assert.Equal("https", uri.Scheme);
        Assert.Equal("www.pathofexile.com", uri.Host);
        Assert.True(uri.IsDefaultPort);
        Assert.Equal(string.Empty, uri.UserInfo);
        Assert.Equal(string.Empty, uri.Fragment);
        Assert.StartsWith(
            "https://www.pathofexile.com/trade2/search/poe2/Conquerors%20of%20Wraeclast?q=",
            uri.OriginalString,
            StringComparison.Ordinal);
        Assert.DoesNotContain("Conquerors of Wraeclast", uri.OriginalString, StringComparison.Ordinal);
        Assert.True(Poe2TradeLinkBuilder.IsAllowedTrade2Uri(uri));

        Assert.Equal(
            "Search Conquerors of Wraeclast trade for Helmet, 80+ Life, 30%+ Fire Resistance, Under 20 Exalted.",
            result.Summary);
        Assert.Equal(
            ["Helmet", "80+ Life", "30%+ Fire Resistance", "Under 20 Exalted"],
            result.Spec!.SummaryPills.ToArray());

        string decodedJson = DecodeQ(uri);
        Assert.Equal(result.RawQueryJson, decodedJson);
        using JsonDocument document = JsonDocument.Parse(decodedJson);
        JsonElement root = document.RootElement;
        Assert.Equal(JsonValueKind.Object, root.ValueKind);

        JsonElement query = root.GetProperty("query");
        Assert.Equal("online", query.GetProperty("status").GetProperty("option").GetString());
        Assert.False(query.TryGetProperty("name", out _));
        Assert.False(query.TryGetProperty("type", out _));

        JsonElement statGroup = Assert.Single(query.GetProperty("stats").EnumerateArray());
        Assert.Equal("and", statGroup.GetProperty("type").GetString());
        JsonElement[] statFilters = statGroup.GetProperty("filters").EnumerateArray().ToArray();
        Assert.Equal(2, statFilters.Length);
        Assert.Equal("explicit.stat_3299347043", statFilters[0].GetProperty("id").GetString());
        Assert.Equal(80d, statFilters[0].GetProperty("value").GetProperty("min").GetDouble());
        Assert.False(statFilters[0].TryGetProperty("disabled", out _));
        Assert.Equal("explicit.stat_3372524247", statFilters[1].GetProperty("id").GetString());
        Assert.Equal(30d, statFilters[1].GetProperty("value").GetProperty("min").GetDouble());

        JsonElement filters = query.GetProperty("filters");
        JsonElement typeFilters = filters.GetProperty("type_filters").GetProperty("filters");
        JsonElement category = typeFilters.GetProperty("category");
        Assert.Equal("armour.helmet", category.GetProperty("option").GetString());
        Assert.False(typeFilters.TryGetProperty("rarity", out _));
        Assert.False(typeFilters.TryGetProperty("ilvl", out _));
        Assert.False(typeFilters.TryGetProperty("quality", out _));
        Assert.False(filters.TryGetProperty("equipment_filters", out _));
        Assert.False(filters.TryGetProperty("misc_filters", out _));
        JsonElement price = filters.GetProperty("trade_filters").GetProperty("filters").GetProperty("price");
        Assert.Equal(20d, price.GetProperty("max").GetDouble());
        Assert.Equal("exalted", price.GetProperty("option").GetString());

        Assert.Equal("asc", root.GetProperty("sort").GetProperty("price").GetString());
    }

    [Fact]
    public void BuildLink_produces_canonical_json_with_official_filter_groups()
    {
        var spec = new Poe2TradeQuerySpec(
            League: "Conquerors of Wraeclast",
            Category: "armour.helmet",
            CategoryLabel: "Helmet",
            Rarity: "rare",
            MinItemLevel: 80,
            MinQuality: 20,
            MinSockets: 3,
            Corrupted: false,
            MaxPrice: 20,
            PriceCurrency: "exalted",
            StatFilters:
            [
                new Poe2TradeStatFilter("explicit.stat_3299347043", "# to maximum Life", 80, null),
            ]);

        const string expectedJson =
            "{\"query\":{\"status\":{\"option\":\"online\"},\"stats\":[{\"type\":\"and\",\"filters\":[{\"id\":\"explicit.stat_3299347043\",\"value\":{\"min\":80}}]}],\"filters\":{\"type_filters\":{\"filters\":{\"category\":{\"option\":\"armour.helmet\"},\"rarity\":{\"option\":\"rare\"},\"ilvl\":{\"min\":80},\"quality\":{\"min\":20}}},\"equipment_filters\":{\"filters\":{\"rune_sockets\":{\"min\":3}}},\"misc_filters\":{\"filters\":{\"corrupted\":{\"option\":\"false\"}}},\"trade_filters\":{\"filters\":{\"price\":{\"max\":20,\"option\":\"exalted\"}}}}},\"sort\":{\"price\":\"asc\"}}";

        Poe2TradeLinkResult result = Builder.BuildLink(spec);

        Assert.True(result.Success);
        Assert.Null(result.Error);
        Assert.Equal(expectedJson, result.RawQueryJson);
        Assert.NotNull(result.SearchUri);
        Assert.True(Poe2TradeLinkBuilder.IsAllowedTrade2Uri(result.SearchUri));
        Assert.Equal(expectedJson, DecodeQ(result.SearchUri!));
        Assert.Contains(
            "/trade2/search/poe2/Conquerors%20of%20Wraeclast?q=",
            result.SearchUri!.OriginalString,
            StringComparison.Ordinal);
        Assert.Equal(
            ["Rare", "Helmet", "80+ Life", "ilvl 80+", "3+ Sockets", "20%+ Quality", "Uncorrupted", "Under 20 Exalted"],
            result.Spec!.SummaryPills.ToArray());
    }

    [Fact]
    public void BuildLink_omits_empty_optional_filter_sections()
    {
        var categoryOnly = new Poe2TradeQuerySpec(
            League: "Standard",
            Category: "armour.boots",
            CategoryLabel: "Boots");
        Poe2TradeLinkResult categoryResult = Builder.BuildLink(categoryOnly);
        Assert.True(categoryResult.Success);
        using (JsonDocument document = JsonDocument.Parse(categoryResult.RawQueryJson!))
        {
            JsonElement query = document.RootElement.GetProperty("query");
            Assert.False(query.TryGetProperty("stats", out _));
            JsonElement filters = query.GetProperty("filters");
            Assert.True(filters.TryGetProperty("type_filters", out _));
            Assert.False(filters.TryGetProperty("equipment_filters", out _));
            Assert.False(filters.TryGetProperty("misc_filters", out _));
            Assert.False(filters.TryGetProperty("trade_filters", out _));
            JsonElement typeFilters = filters.GetProperty("type_filters").GetProperty("filters");
            Assert.True(typeFilters.TryGetProperty("category", out _));
            Assert.False(typeFilters.TryGetProperty("rarity", out _));
            Assert.False(typeFilters.TryGetProperty("ilvl", out _));
            Assert.False(typeFilters.TryGetProperty("quality", out _));
        }

        var priceOnly = new Poe2TradeQuerySpec(
            League: "Standard",
            MaxPrice: 2,
            PriceCurrency: "divine");
        Poe2TradeLinkResult priceResult = Builder.BuildLink(priceOnly);
        Assert.True(priceResult.Success);
        using (JsonDocument document = JsonDocument.Parse(priceResult.RawQueryJson!))
        {
            JsonElement query = document.RootElement.GetProperty("query");
            Assert.False(query.TryGetProperty("stats", out _));
            JsonElement filters = query.GetProperty("filters");
            Assert.False(filters.TryGetProperty("type_filters", out _));
            Assert.False(filters.TryGetProperty("equipment_filters", out _));
            Assert.False(filters.TryGetProperty("misc_filters", out _));
            Assert.True(filters.TryGetProperty("trade_filters", out _));
        }

        var ilvlOnly = new Poe2TradeQuerySpec(
            League: "Standard",
            MinItemLevel: 80,
            MaxItemLevel: 85,
            MinQuality: 15);
        Poe2TradeLinkResult ilvlResult = Builder.BuildLink(ilvlOnly);
        Assert.True(ilvlResult.Success);
        using (JsonDocument document = JsonDocument.Parse(ilvlResult.RawQueryJson!))
        {
            JsonElement filters = document.RootElement.GetProperty("query").GetProperty("filters");
            Assert.True(filters.TryGetProperty("type_filters", out JsonElement typeFilters));
            JsonElement inner = typeFilters.GetProperty("filters");
            Assert.Equal(80, inner.GetProperty("ilvl").GetProperty("min").GetInt32());
            Assert.Equal(85, inner.GetProperty("ilvl").GetProperty("max").GetInt32());
            Assert.Equal(15, inner.GetProperty("quality").GetProperty("min").GetInt32());
            Assert.False(inner.TryGetProperty("category", out _));
            Assert.False(inner.TryGetProperty("rarity", out _));
            Assert.False(filters.TryGetProperty("equipment_filters", out _));
            Assert.False(filters.TryGetProperty("misc_filters", out _));
            Assert.False(filters.TryGetProperty("trade_filters", out _));
        }

        var socketsOnly = new Poe2TradeQuerySpec(League: "Standard", MinSockets: 2);
        Poe2TradeLinkResult socketsResult = Builder.BuildLink(socketsOnly);
        Assert.True(socketsResult.Success);
        using (JsonDocument document = JsonDocument.Parse(socketsResult.RawQueryJson!))
        {
            JsonElement filters = document.RootElement.GetProperty("query").GetProperty("filters");
            Assert.False(filters.TryGetProperty("type_filters", out _));
            Assert.True(filters.TryGetProperty("equipment_filters", out JsonElement equipmentFilters));
            Assert.Equal(
                2,
                equipmentFilters.GetProperty("filters").GetProperty("rune_sockets").GetProperty("min").GetInt32());
            Assert.False(filters.TryGetProperty("misc_filters", out _));
            Assert.False(filters.TryGetProperty("trade_filters", out _));
        }

        var corruptedOnly = new Poe2TradeQuerySpec(League: "Standard", Corrupted: true);
        Poe2TradeLinkResult corruptedResult = Builder.BuildLink(corruptedOnly);
        Assert.True(corruptedResult.Success);
        using (JsonDocument document = JsonDocument.Parse(corruptedResult.RawQueryJson!))
        {
            JsonElement filters = document.RootElement.GetProperty("query").GetProperty("filters");
            Assert.False(filters.TryGetProperty("type_filters", out _));
            Assert.False(filters.TryGetProperty("equipment_filters", out _));
            Assert.True(filters.TryGetProperty("misc_filters", out JsonElement miscFilters));
            Assert.Equal(
                "true",
                miscFilters.GetProperty("filters").GetProperty("corrupted").GetProperty("option").GetString());
            Assert.False(filters.TryGetProperty("trade_filters", out _));
        }

        var statOnly = new Poe2TradeQuerySpec(
            League: "Standard",
            StatFilters:
            [
                new Poe2TradeStatFilter("explicit.stat_3299347043", "# to maximum Life", null, null),
            ]);
        Poe2TradeLinkResult statResult = Builder.BuildLink(statOnly);
        Assert.True(statResult.Success);
        using (JsonDocument document = JsonDocument.Parse(statResult.RawQueryJson!))
        {
            JsonElement query = document.RootElement.GetProperty("query");
            Assert.False(query.TryGetProperty("filters", out _));
            JsonElement stat = Assert.Single(query.GetProperty("stats").EnumerateArray())
                .GetProperty("filters")
                .EnumerateArray()
                .Single();
            Assert.Equal("explicit.stat_3299347043", stat.GetProperty("id").GetString());
            Assert.False(stat.TryGetProperty("value", out _));
            Assert.False(stat.TryGetProperty("disabled", out _));
        }

        var empty = new Poe2TradeQuerySpec(League: "Standard");
        Poe2TradeLinkResult emptyResult = Builder.BuildLink(empty);
        Assert.True(emptyResult.Success);
        using (JsonDocument document = JsonDocument.Parse(emptyResult.RawQueryJson!))
        {
            JsonElement query = document.RootElement.GetProperty("query");
            Assert.False(query.TryGetProperty("stats", out _));
            Assert.False(query.TryGetProperty("filters", out _));
            Assert.False(query.TryGetProperty("name", out _));
            Assert.False(query.TryGetProperty("type", out _));
            Assert.Equal("asc", document.RootElement.GetProperty("sort").GetProperty("price").GetString());
        }

        Assert.Equal("Search Standard trade.", emptyResult.Summary);
    }

    [Fact]
    public void BuildLink_writes_ranges_presence_disabled_filters_item_name_and_type()
    {
        var spec = new Poe2TradeQuerySpec(
            League: "Standard",
            ItemName: "Headhunter",
            ItemType: "Leather Belt",
            StatusOption: " Any ",
            MinItemLevel: 70,
            MaxItemLevel: 85,
            MinQuality: 15,
            MinSockets: 2,
            Corrupted: true,
            StatFilters:
            [
                new Poe2TradeStatFilter("explicit.stat_3261801346", "# to Dexterity", 30, 50),
                new Poe2TradeStatFilter("explicit.stat_2923486259", "#% to Chaos Resistance", null, null),
                new Poe2TradeStatFilter("explicit.stat_3299347043", "# to maximum Life", 80, null, Disabled: true),
            ]);

        Poe2TradeLinkResult result = Builder.BuildLink(spec);

        Assert.True(result.Success);
        using JsonDocument document = JsonDocument.Parse(result.RawQueryJson!);
        JsonElement query = document.RootElement.GetProperty("query");
        Assert.Equal("any", query.GetProperty("status").GetProperty("option").GetString());
        Assert.Equal("Headhunter", query.GetProperty("name").GetString());
        Assert.Equal("Leather Belt", query.GetProperty("type").GetString());

        JsonElement[] statFilters = query.GetProperty("stats")[0].GetProperty("filters").EnumerateArray().ToArray();
        Assert.Equal(3, statFilters.Length);
        Assert.Equal(30d, statFilters[0].GetProperty("value").GetProperty("min").GetDouble());
        Assert.Equal(50d, statFilters[0].GetProperty("value").GetProperty("max").GetDouble());
        Assert.False(statFilters[1].TryGetProperty("value", out _));
        Assert.True(statFilters[2].GetProperty("disabled").GetBoolean());

        JsonElement filters = query.GetProperty("filters");
        JsonElement typeFilters = filters.GetProperty("type_filters").GetProperty("filters");
        Assert.Equal(70, typeFilters.GetProperty("ilvl").GetProperty("min").GetInt32());
        Assert.Equal(85, typeFilters.GetProperty("ilvl").GetProperty("max").GetInt32());
        Assert.Equal(15, typeFilters.GetProperty("quality").GetProperty("min").GetInt32());
        JsonElement equipmentFilters = filters.GetProperty("equipment_filters").GetProperty("filters");
        Assert.Equal(2, equipmentFilters.GetProperty("rune_sockets").GetProperty("min").GetInt32());
        JsonElement miscFilters = filters.GetProperty("misc_filters").GetProperty("filters");
        Assert.Equal("true", miscFilters.GetProperty("corrupted").GetProperty("option").GetString());
        Assert.False(filters.TryGetProperty("trade_filters", out _));

        Assert.Equal(
            ["Headhunter", "30-50 Dexterity", "Chaos Resistance", "ilvl 70-85", "2+ Sockets", "15%+ Quality", "Corrupted"],
            result.Spec!.SummaryPills.ToArray());
    }

    [Fact]
    public void BuildLink_normalizes_aliases_and_encodes_league_segment_safely()
    {
        var spec = new Poe2TradeQuerySpec(
            League: "  O'Brien's   League  ",
            Category: "helmet",
            Rarity: "RARe",
            MaxPrice: 5,
            PriceCurrency: "div");

        Poe2TradeLinkResult result = Builder.BuildLink(spec);

        Assert.True(result.Success);
        Assert.Null(result.Error);
        Uri uri = result.SearchUri!;
        Assert.True(Poe2TradeLinkBuilder.IsAllowedTrade2Uri(uri));
        int pathStart = uri.OriginalString.IndexOf("/trade2/search/poe2/", StringComparison.Ordinal)
            + "/trade2/search/poe2/".Length;
        int queryStart = uri.OriginalString.IndexOf('?');
        string rawSegment = uri.OriginalString[pathStart..queryStart];
        Assert.Equal("O'Brien's League", Uri.UnescapeDataString(rawSegment));
        Assert.Equal("armour.helmet", result.Spec!.Category);
        Assert.Equal("Helmet", result.Spec.CategoryLabel);
        Assert.Equal("rare", result.Spec.Rarity);
        Assert.Equal("divine", result.Spec.PriceCurrency);
        Assert.Equal("online", result.Spec.StatusOption);

        using JsonDocument document = JsonDocument.Parse(result.RawQueryJson!);
        JsonElement filters = document.RootElement.GetProperty("query").GetProperty("filters");
        Assert.Equal(
            "armour.helmet",
            filters.GetProperty("type_filters").GetProperty("filters").GetProperty("category").GetProperty("option").GetString());
        Assert.Equal(
            "rare",
            filters.GetProperty("type_filters").GetProperty("filters").GetProperty("rarity").GetProperty("option").GetString());
        Assert.Equal(
            "divine",
            filters.GetProperty("trade_filters").GetProperty("filters").GetProperty("price").GetProperty("option").GetString());
        Assert.Equal(["Rare", "Helmet", "Under 5 Divine"], result.Spec!.SummaryPills.ToArray());
    }

    [Theory]
    [InlineData("online", "online")]
    [InlineData("any", "any")]
    [InlineData("securable", "securable")]
    [InlineData(" Online ", "online")]
    public void BuildLink_accepts_allowlisted_status_options(string status, string expected)
    {
        var spec = new Poe2TradeQuerySpec(League: "Standard", StatusOption: status);

        Poe2TradeLinkResult result = Builder.BuildLink(spec);

        Assert.True(result.Success);
        using JsonDocument document = JsonDocument.Parse(result.RawQueryJson!);
        Assert.Equal(expected, document.RootElement.GetProperty("query").GetProperty("status").GetProperty("option").GetString());
    }

    [Theory]
    [InlineData("exalted", "Exalted")]
    [InlineData("divine", "Divine")]
    [InlineData("chaos", "Chaos")]
    [InlineData("alch", "Alchemy")]
    [InlineData("regal", "Regal")]
    [InlineData("vaal", "Vaal")]
    [InlineData("aug", "Augment")]
    [InlineData("transmute", "Transmutation")]
    [InlineData("annul", "Annulment")]
    [InlineData("mirror", "Mirror")]
    public void BuildLink_accepts_all_official_price_currencies(string currency, string expectedLabel)
    {
        var spec = new Poe2TradeQuerySpec(
            League: "Standard",
            MaxPrice: 3,
            PriceCurrency: currency);

        Poe2TradeLinkResult result = Builder.BuildLink(spec);

        Assert.True(result.Success);
        using JsonDocument document = JsonDocument.Parse(result.RawQueryJson!);
        JsonElement price = document.RootElement
            .GetProperty("query")
            .GetProperty("filters")
            .GetProperty("trade_filters")
            .GetProperty("filters")
            .GetProperty("price");
        Assert.Equal(3d, price.GetProperty("max").GetDouble());
        Assert.Equal(currency, price.GetProperty("option").GetString());
        Assert.Equal(["Under 3 " + expectedLabel], result.Spec!.SummaryPills.ToArray());
    }

    [Fact]
    public void BuildFromNaturalLanguage_rejects_ordinary_gameplay_questions_and_non_trade_prompts()
    {
        foreach (string query in new[]
        {
            "how do I beat Xesht?",
            "should I take Eldritch Battery?",
            "what does my helmet have?",
            "how much fire res do I need in Act 3?",
            "find a passive node with 80 life",
            "find a helmet for act 3",
        })
        {
            Poe2TradeLinkResult result = Builder.BuildFromNaturalLanguage(query);

            Assert.False(result.Success);
            Assert.Null(result.SearchUri);
            Assert.Null(result.RawQueryJson);
            Assert.Null(result.Spec);
            Assert.Null(result.Summary);
            Assert.NotNull(result.Error);
            Assert.NotEmpty(result.Error);
            Assert.Empty(result.Warnings);
        }
    }

    [Fact]
    public void BuildFromNaturalLanguage_surfaces_parser_warnings_and_errors()
    {
        Poe2TradeLinkResult warned = Builder.BuildFromNaturalLanguage(
            "find me a helmet with 80 life and pizza",
            "Bad/League");

        Assert.True(warned.Success);
        Assert.Contains(warned.Warnings, warning => warning.Contains("default league", StringComparison.OrdinalIgnoreCase));
        Assert.Contains(warned.Warnings, warning => warning.Contains("pizza", StringComparison.OrdinalIgnoreCase));

        Poe2TradeLinkResult empty = Builder.BuildFromNaturalLanguage("   ");
        Assert.False(empty.Success);
        Assert.NotNull(empty.Error);
        Assert.Empty(empty.Warnings);

        Poe2TradeLinkResult tooLong = Builder.BuildFromNaturalLanguage(
            "find me a helmet with 80+ life" + new string(' ', 500));
        Assert.False(tooLong.Success);
        Assert.NotNull(tooLong.Error);
    }

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("'")]
    [InlineData("-")]
    [InlineData("'''")]
    [InlineData("---")]
    [InlineData(" - ")]
    [InlineData("'Standard")]
    [InlineData("-Standard")]
    [InlineData("Standard-")]
    [InlineData("Bad/League")]
    [InlineData("../etc")]
    [InlineData("Bad?League")]
    [InlineData("Bad#League")]
    [InlineData("Bad%League")]
    [InlineData("Bad\\League")]
    [InlineData("Bad.League")]
    [InlineData("Bad_League")]
    [InlineData("Bad\u2014League")]
    public void BuildLink_rejects_invalid_leagues(string league)
    {
        Poe2TradeLinkResult result = Builder.BuildLink(new Poe2TradeQuerySpec(League: league));

        AssertFailed(result);
    }

    [Fact]
    public void BuildLink_rejects_overlong_league()
    {
        AssertFailed(Builder.BuildLink(new Poe2TradeQuerySpec(League: new string('A', 65))));
    }

    [Fact]
    public void BuildLink_rejects_null_spec_or_invalid_status_category_rarity_currency()
    {
        AssertFailed(Builder.BuildLink(null!));
        AssertFailed(Builder.BuildLink(new Poe2TradeQuerySpec(League: "Standard", StatusOption: "offline")));
        AssertFailed(Builder.BuildLink(new Poe2TradeQuerySpec(League: "Standard", Category: "armour.unknown")));
        AssertFailed(Builder.BuildLink(new Poe2TradeQuerySpec(League: "Standard", Category: "weapon.quarterstaff")));
        AssertFailed(Builder.BuildLink(new Poe2TradeQuerySpec(League: "Standard", Rarity: "legendary")));
        AssertFailed(Builder.BuildLink(new Poe2TradeQuerySpec(League: "Standard", PriceCurrency: "gold")));
        AssertFailed(Builder.BuildLink(new Poe2TradeQuerySpec(League: "Standard", MaxPrice: 5, PriceCurrency: "gold")));
        AssertFailed(Builder.BuildLink(new Poe2TradeQuerySpec(League: "Standard", MaxPrice: 5)));
    }

    [Theory]
    [InlineData(0d)]
    [InlineData(-1d)]
    [InlineData(double.NaN)]
    [InlineData(double.PositiveInfinity)]
    public void BuildLink_rejects_invalid_price_values(double maxPrice)
    {
        Poe2TradeLinkResult result = Builder.BuildLink(new Poe2TradeQuerySpec(
            League: "Standard",
            MaxPrice: maxPrice,
            PriceCurrency: "exalted"));

        AssertFailed(result);
    }

    [Fact]
    public void BuildLink_rejects_out_of_range_and_conflicting_numeric_filters()
    {
        AssertFailed(Builder.BuildLink(new Poe2TradeQuerySpec(League: "Standard", MinItemLevel: 0)));
        AssertFailed(Builder.BuildLink(new Poe2TradeQuerySpec(League: "Standard", MinItemLevel: 101)));
        AssertFailed(Builder.BuildLink(new Poe2TradeQuerySpec(League: "Standard", MaxItemLevel: 101)));
        AssertFailed(Builder.BuildLink(new Poe2TradeQuerySpec(League: "Standard", MinItemLevel: 85, MaxItemLevel: 80)));
        AssertFailed(Builder.BuildLink(new Poe2TradeQuerySpec(League: "Standard", MinQuality: 0)));
        AssertFailed(Builder.BuildLink(new Poe2TradeQuerySpec(League: "Standard", MinQuality: -1)));
        AssertFailed(Builder.BuildLink(new Poe2TradeQuerySpec(League: "Standard", MinQuality: 101)));
        AssertFailed(Builder.BuildLink(new Poe2TradeQuerySpec(League: "Standard", MinSockets: 0)));
        AssertFailed(Builder.BuildLink(new Poe2TradeQuerySpec(League: "Standard", MinSockets: 7)));
    }

    [Theory]
    [InlineData("explicit.stat_1;drop")]
    [InlineData("explicit.stat_1 <script>")]
    [InlineData("nodot")]
    [InlineData(".leading")]
    [InlineData("trailing.")]
    [InlineData("double..dot")]
    [InlineData("")]
    public void BuildLink_rejects_unsafe_stat_ids(string statId)
    {
        var spec = new Poe2TradeQuerySpec(
            League: "Standard",
            StatFilters: [new Poe2TradeStatFilter(statId, "Life", 80, null)]);

        AssertFailed(Builder.BuildLink(spec));
    }

    [Fact]
    public void BuildLink_rejects_invalid_item_names_invalid_stat_bounds_duplicates_and_labels()
    {
        AssertFailed(Builder.BuildLink(new Poe2TradeQuerySpec(League: "Standard", ItemName: "Head\u0000hunter")));
        AssertFailed(Builder.BuildLink(new Poe2TradeQuerySpec(League: "Standard", ItemName: "Headhunter;drop")));
        AssertFailed(Builder.BuildLink(new Poe2TradeQuerySpec(League: "Standard", ItemName: "Bad/Name")));
        AssertFailed(Builder.BuildLink(new Poe2TradeQuerySpec(League: "Standard", ItemName: new string('A', 65))));
        AssertFailed(Builder.BuildLink(new Poe2TradeQuerySpec(League: "Standard", ItemType: "Bad\u200BType")));
        AssertFailed(Builder.BuildLink(new Poe2TradeQuerySpec(
            League: "Standard",
            StatFilters: [new Poe2TradeStatFilter("explicit.stat_3299347043", "Life", 90, 80)])));
        AssertFailed(Builder.BuildLink(new Poe2TradeQuerySpec(
            League: "Standard",
            StatFilters: [new Poe2TradeStatFilter("explicit.stat_3299347043", "Life", double.NaN, null)])));
        AssertFailed(Builder.BuildLink(new Poe2TradeQuerySpec(
            League: "Standard",
            StatFilters: [new Poe2TradeStatFilter("explicit.stat_3299347043", "Life", null, double.PositiveInfinity)])));
        AssertFailed(Builder.BuildLink(new Poe2TradeQuerySpec(
            League: "Standard",
            StatFilters: [null!])));

        AssertFailed(Builder.BuildLink(new Poe2TradeQuerySpec(
            League: "Standard",
            StatFilters: [new Poe2TradeStatFilter("explicit.stat_3299347043", "Life", -1, null)])));
        AssertFailed(Builder.BuildLink(new Poe2TradeQuerySpec(
            League: "Standard",
            StatFilters: [new Poe2TradeStatFilter("explicit.stat_3299347043", "Life", null, -5)])));
        AssertFailed(Builder.BuildLink(new Poe2TradeQuerySpec(
            League: "Standard",
            StatFilters: [new Poe2TradeStatFilter("explicit.stat_3299347043", "Life", 1_000_000_001, null)])));
        AssertFailed(Builder.BuildLink(new Poe2TradeQuerySpec(
            League: "Standard",
            StatFilters: [new Poe2TradeStatFilter("explicit.stat_3299347043", "Life", null, 1_000_000_001)])));
        AssertFailed(Builder.BuildLink(new Poe2TradeQuerySpec(
            League: "Standard",
            StatFilters:
            [
                new Poe2TradeStatFilter("explicit.stat_3299347043", "Life", 80, null),
                new Poe2TradeStatFilter("explicit.stat_3299347043", "Life", 90, null),
            ])));
        AssertFailed(Builder.BuildLink(new Poe2TradeQuerySpec(
            League: "Standard",
            StatFilters: [new Poe2TradeStatFilter("explicit.stat_3299347043", "Life \u2014 bad", 80, null)])));
        AssertFailed(Builder.BuildLink(new Poe2TradeQuerySpec(
            League: "Standard",
            StatFilters: [new Poe2TradeStatFilter("explicit.stat_3299347043", "Life\nbad", 80, null)])));
        AssertFailed(Builder.BuildLink(new Poe2TradeQuerySpec(
            League: "Standard",
            StatFilters: [new Poe2TradeStatFilter("explicit.stat_3299347043", "Life\u0007bad", 80, null)])));
        AssertFailed(Builder.BuildLink(new Poe2TradeQuerySpec(
            League: "Standard",
            StatFilters: [new Poe2TradeStatFilter("explicit.stat_3299347043", "Life\u2028bad", 80, null)])));
    }

    [Fact]
    public void BuildLink_accepts_verified_pseudo_and_custom_clean_display_labels()
    {
        var spec = new Poe2TradeQuerySpec(
            League: "Standard",
            StatFilters:
            [
                new Poe2TradeStatFilter("pseudo.pseudo_total_life", "Total Life", 80, null),
                new Poe2TradeStatFilter("explicit.stat_999999999", "Custom Clean Label", 90, null),
            ]);

        Poe2TradeLinkResult result = Builder.BuildLink(spec);

        Assert.True(result.Success);
        Assert.True(Poe2TradeLinkBuilder.IsAllowedTrade2Uri(result.SearchUri));
        Assert.Equal(
            ["80+ Total Life", "90+ Custom Clean Label"],
            result.Spec!.SummaryPills.ToArray());
    }

    [Fact]
    public void BuildLink_enforces_4096_character_max_url_length()
    {
        Poe2TradeStatFilter[] manyFilters = Enumerable.Range(0, 80)
            .Select(index => new Poe2TradeStatFilter(
                $"explicit.stat_{100000 + index}",
                "# to maximum Life",
                80,
                null))
            .ToArray();
        var spec = new Poe2TradeQuerySpec(
            League: "Standard",
            StatFilters: manyFilters);

        Poe2TradeLinkResult result = Builder.BuildLink(spec);

        AssertFailed(result);
        Assert.Contains("4096", result.Error, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("http://www.pathofexile.com/trade2/search/poe2/Standard?q=")]
    [InlineData("https://evil.com/trade2/search/poe2/Standard?q=")]
    [InlineData("https://pathofexile.com/trade2/search/poe2/Standard?q=")]
    [InlineData("https://www.pathofexile.com.evil.com/trade2/search/poe2/Standard?q=")]
    [InlineData("https://pathofexile.com.evil.com/trade2/search/poe2/Standard?q=")]
    [InlineData("https://www.pathofexile.com@evil.com/trade2/search/poe2/Standard?q=")]
    [InlineData("https://evil.com@www.pathofexile.com/trade2/search/poe2/Standard?q=")]
    [InlineData("https://user@www.pathofexile.com/trade2/search/poe2/Standard?q=")]
    [InlineData("https://www.pathofexile.com:8443/trade2/search/poe2/Standard?q=")]
    [InlineData("https://www.pathofexile.com:443/trade2/search/poe2/Standard?q=")]
    [InlineData("ftp://www.pathofexile.com/trade2/search/poe2/Standard?q=")]
    [InlineData("https://www.pathofexile.com/api/trade2/search/poe2/Standard?q=")]
    [InlineData("https://www.pathofexile.com/Trade2/search/poe2/Standard?q=")]
    [InlineData("https://www.pathofexile.com/trade2/search/poe2/Standard/extra?q=")]
    [InlineData("https://www.pathofexile.com/trade2/search/poe2/?q=")]
    [InlineData("https://www.pathofexile.com/trade2/search/poe2/../Standard?q=")]
    [InlineData("https://www.pathofexile.com/trade2/search/poe2/..%2fStandard?q=")]
    [InlineData("https://www.pathofexile.com/trade2/search/poe2/%2e%2e/Standard?q=")]
    [InlineData("https://www.pathofexile.com/trade2/search/poe2/%2e%2e?q=")]
    [InlineData("https://www.pathofexile.com/trade2/search/poe2/Standard%2f..?q=")]
    [InlineData("https://www.pathofexile.com/trade2/search/poe2/Standard%5c..?q=")]
    [InlineData("https://www.pathofexile.com/trade2/search/poe2/Standard%252e%252e?q=")]
    [InlineData("https://www.pathofexile.com/trade2/search/poe2/Standard%252f?q=")]
    [InlineData("https://www.pathofexile.com/trade2/search/poe2//Standard?q=")]
    [InlineData("https://www.pathofexile.com/trade2/search/poe2/Standard\\..?q=")]
    [InlineData("https://www.pathofexile.com/trade2/search/poe2/Conquerors of Wraeclast?q=")]
    [InlineData("https://www.pathofexile.com/trade2/search/poe2/%20Standard%20?q=")]
    [InlineData("https://www.pathofexile.com/trade2/search/poe2/Conquerors%20%20of%20Wraeclast?q=")]
    [InlineData("https://www.pathofexile.com/trade2/search/poe2/Conquerors%20of%20Wraeclast%20?q=")]
    [InlineData("https://www.pathofexile.com/trade2/search/poe2/O%27Brien%27s-League?q=")]
    [InlineData("https://www.pathofexile.com/trade2/search/poe2/'?q=")]
    [InlineData("https://www.pathofexile.com/trade2/search/poe2/--?q=")]
    [InlineData("https://www.pathofexile.com/trade2/search/poe2/-Standard?q=")]
    [InlineData("https://www.pathofexile.com/trade2/search/poe2/Standard-?q=")]
    [InlineData("https://www.pathofexile.com/trade2/search/poe2/Standard")]
    [InlineData("https://www.pathofexile.com/trade2/search/poe2/Standard?foo=bar")]
    [InlineData("https://www.pathofexile.com/trade2/search/poe2/Standard?q=not-json")]
    [InlineData("https://www.pathofexile.com/trade2/search/poe2/Standard?q=%7B")]
    [InlineData("https://www.pathofexile.com/trade2/search/poe2/Standard?q=%5B%5D")]
    [InlineData("https://www.pathofexile.com/trade2/search/poe2/Standard?q=%7B%22foo%22%3A%7B%7D%7D")]
    [InlineData("https://www.pathofexile.com/trade2/search/poe2/Standard?q=%7B%22query%22%3Anull%7D")]
    [InlineData("https://www.pathofexile.com/trade2/search/poe2/Standard?q=%7B%22query%22%3A%5B%5D%7D")]
    [InlineData("https://www.pathofexile.com/trade2/search/poe2/Standard?q=%7B%22query%22%3A%22x%22%7D")]
    [InlineData("https://www.pathofexile.com/trade2/search/poe2/Standard%00?q=")]
    [InlineData("https://www.pathofexile.com/trade2/search/poe2/Bad_League?q=")]
    [InlineData("https://www.pathofexile.com/trade2/search/poe2/Standard%2?q=")]
    [InlineData("https://www.pathofexile.com/trade2/search/poe2/Standard%zz?q=")]
    [InlineData("https://www.pathofexile.com/trade2/search/poe2/Standard%2520?q=")]
    public void IsAllowedTrade2Uri_rejects_disallowed_and_malicious_urls(string prefix)
    {
        string url = prefix.EndsWith('=') && prefix.EndsWith("q=", StringComparison.Ordinal)
            ? prefix + EncodedStandardQuery
            : prefix;

        Assert.False(IsAllowedFromString(url));
    }

    [Fact]
    public void IsAllowedTrade2Uri_rejects_fragment_extra_params_and_unencoded_query_chars()
    {
        string valid = ValidUrlPrefix + EncodedStandardQuery;

        Assert.True(IsAllowedFromString(valid));
        Assert.False(IsAllowedFromString(valid + "#fragment"));
        Assert.False(IsAllowedFromString(valid + "&x=1"));
        Assert.False(IsAllowedFromString(ValidUrlPrefix));
        Assert.False(IsAllowedFromString(ValidUrlPrefix + "&x=1"));
        Assert.False(IsAllowedFromString(ValidUrlPrefix + "{\"query\":{}}"));
        Assert.False(IsAllowedFromString(ValidUrlPrefix + "{\"query\":{}}&x=1"));
        Assert.False(IsAllowedFromString(ValidUrlPrefix + "\"query\""));
        Assert.False(IsAllowedFromString(ValidUrlPrefix + "<query>"));
        Assert.False(IsAllowedFromString(ValidUrlPrefix + " {\"query\":{}}"));
    }

    [Theory]
    [InlineData("https://www.pathofexile.com/trade2/search/poe2/Conquerors%20of%20Wraeclast?q=")]
    [InlineData("HTTPS://WWW.PATHOFEXILE.COM/trade2/search/poe2/Standard?q=")]
    [InlineData("https://www.pathofexile.com/trade2/search/poe2/O'Brien's-League?q=")]
    [InlineData("https://www.pathofexile.com/trade2/search/poe2/SSF%20Standard?q=")]
    public void IsAllowedTrade2Uri_accepts_valid_canonical_urls(string prefix)
    {
        string url = prefix + EncodedStandardQuery;

        Assert.True(IsAllowedFromString(url));
    }

    [Fact]
    public void IsAllowedTrade2Uri_rejects_null_relative_and_hidden_unicode_urls()
    {
        Assert.False(Poe2TradeLinkBuilder.IsAllowedTrade2Uri(null));
        var relative = new Uri("/trade2/search/poe2/Standard?q=" + EncodedStandardQuery, UriKind.Relative);
        Assert.False(Poe2TradeLinkBuilder.IsAllowedTrade2Uri(relative));

        string valid = ValidUrlPrefix + EncodedStandardQuery;
        Assert.False(IsAllowedFromString(valid + "\U000E0001"));
        Assert.False(IsAllowedFromString(valid + "\U000E007F"));
        Assert.False(IsAllowedFromString(valid + "\u2028"));
        Assert.False(IsAllowedFromString(valid + "\u2029"));
        Assert.False(IsAllowedFromString(valid + "\u061C"));
        Assert.False(IsAllowedFromString("https://www.pathofexile.com/trade2/search/poe2/Stand\U000E0001ard?q=" + EncodedStandardQuery));
        Assert.False(IsAllowedFromString("https://www.pathofexile.com/trade2/search/poe2/Stand\u2028ard?q=" + EncodedStandardQuery));
        Assert.False(IsAllowedFromString("https://www.pathofexile.com/trade2/search/poe2/Stand\u061Card?q=" + EncodedStandardQuery));

        string encodedTagJson = "{\"query\":{},\"x\":\"\U000E0001\"}";
        Assert.False(IsAllowedFromString(ValidUrlPrefix + Uri.EscapeDataString(encodedTagJson)));
        string encodedLineSeparatorJson = "{\"query\":{},\"x\":\"\u2028\"}";
        Assert.False(IsAllowedFromString(ValidUrlPrefix + Uri.EscapeDataString(encodedLineSeparatorJson)));
        string encodedAlMarkJson = "{\"query\":{},\"x\":\"\u061C\"}";
        Assert.False(IsAllowedFromString(ValidUrlPrefix + Uri.EscapeDataString(encodedAlMarkJson)));
    }

    [Fact]
    public void IsAllowedTrade2Uri_rejects_json_nesting_deeper_than_32()
    {
        string tooDeepJson = "{\"query\":{},\"a\":" + new string('[', 33) + new string(']', 33) + "}";
        string tooDeepUrl = ValidUrlPrefix + Uri.EscapeDataString(tooDeepJson);
        Assert.False(IsAllowedFromString(tooDeepUrl));

        string withinLimitJson = "{\"query\":{},\"a\":" + new string('[', 30) + new string(']', 30) + "}";
        string withinLimitUrl = ValidUrlPrefix + Uri.EscapeDataString(withinLimitJson);
        Assert.True(IsAllowedFromString(withinLimitUrl));
    }

    [Fact]
    public void IsAllowedTrade2Uri_enforces_exact_4096_character_boundary()
    {
        string BuildPaddedUrl(int padding)
        {
            string json = "{\"query\":{},\"p\":\"" + new string('a', padding) + "\"}";
            return ValidUrlPrefix + Uri.EscapeDataString(json);
        }

        int baseLength = BuildPaddedUrl(0).Length;
        int paddingAtLimit = 4096 - baseLength;
        string atLimit = BuildPaddedUrl(paddingAtLimit);
        string overLimit = BuildPaddedUrl(paddingAtLimit + 1);

        Assert.Equal(4096, atLimit.Length);
        Assert.Equal(4097, overLimit.Length);
        Assert.True(IsAllowedFromString(atLimit));
        Assert.False(IsAllowedFromString(overLimit));
    }

    private static string DecodeQ(Uri uri)
    {
        string text = uri.OriginalString;
        int index = text.IndexOf("?q=", StringComparison.Ordinal);
        Assert.True(index >= 0);
        return Uri.UnescapeDataString(text[(index + 3)..]);
    }

    private static bool IsAllowedFromString(string? url)
    {
        return Uri.TryCreate(url, UriKind.Absolute, out Uri? uri)
            && Poe2TradeLinkBuilder.IsAllowedTrade2Uri(uri);
    }

    private static void AssertFailed(Poe2TradeLinkResult result)
    {
        Assert.False(result.Success);
        Assert.Null(result.SearchUri);
        Assert.Null(result.RawQueryJson);
        Assert.Null(result.Summary);
        Assert.NotNull(result.Error);
        Assert.NotEmpty(result.Error);
        Assert.Empty(result.Warnings);
    }
}
