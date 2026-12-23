using Backseat.Core.Poe2;
using Backseat.Core.Storage;
using Backseat.Core.Tests.Infrastructure;
using Xunit;

namespace Backseat.Core.Tests.Poe2;

public sealed class ItemParserTests
{
    internal static string RepoPath(string relativePath)
    {
        RepoRootResult repo = RepoRootLocator.Locate(
            currentDirectory: AppContext.BaseDirectory,
            baseDirectory: AppContext.BaseDirectory);
        string path = repo.RepositoryRoot;
        foreach (string segment in relativePath.Split('/'))
        {
            path = Path.Combine(path, segment);
        }

        return path;
    }

    internal static string LoadFixture(string name)
    {
        return File.ReadAllText(RepoPath($"dotnet/tests/Backseat.Core.Tests/Fixtures/Poe2/{name}"));
    }

    private static string Item(
        string itemClass = "Wands",
        string rarity = "Rare",
        string[]? nameLines = null,
        string body = "Wand\nQuality: +20%")
    {
        nameLines ??= ["Blight Spire", "Withered Wand"];
        var header = new List<string>
        {
            $"Item Class: {itemClass}",
            $"Rarity: {rarity}",
        };
        header.AddRange(nameLines);
        header.Add("--------");
        return string.Join("\n", header) + "\n" + body + "\n--------\n";
    }

    [Fact]
    public void Parse_rare_tiered_wand_preserves_raw_text()
    {
        string fixture = LoadFixture("rare_tiered_wand.txt");
        ParsedPoe2Item item = ItemParser.Parse(fixture);

        Assert.Equal(
            new ParsedPoe2Item(
                ItemClass: "Wands",
                Slot: "Weapon",
                Name: "Blight Spire",
                Rarity: "Rare",
                RawText: fixture.Trim(),
                BaseType: "Withered Wand"),
            item);
        Assert.Contains("{ Prefix Modifier \"Runic\" (Tier: 2) - Defences }", item.RawText, StringComparison.Ordinal);
        Assert.Contains("(Tier: 2)", item.RawText, StringComparison.Ordinal);
    }

    [Fact]
    public void Parse_normalizes_crlf_and_cr_and_strips()
    {
        string fixture = LoadFixture("rare_tiered_wand.txt");
        string text = "\r\n  " + fixture.Replace("\n", "\r\n", StringComparison.Ordinal) + "\r\n\r\n";
        ParsedPoe2Item item = ItemParser.Parse(text);

        Assert.DoesNotContain("\r", item.RawText, StringComparison.Ordinal);
        Assert.StartsWith("Item Class: Wands", item.RawText, StringComparison.Ordinal);
        Assert.EndsWith("--------", item.RawText, StringComparison.Ordinal);
        Assert.Equal("Blight Spire", item.Name);
        Assert.Equal("Withered Wand", item.BaseType);

        string crOnly = fixture.Replace("\n", "\r", StringComparison.Ordinal);
        ParsedPoe2Item crItem = ItemParser.Parse(crOnly);
        Assert.DoesNotContain("\r", crItem.RawText, StringComparison.Ordinal);
        Assert.Equal("Weapon", crItem.Slot);
    }

    [Theory]
    [InlineData("Rare", "Rare")]
    [InlineData("Unique", "Unique")]
    [InlineData("Magic", "Magic")]
    [InlineData("Normal", "Normal")]
    public void Parse_rarities(string rarity, string expected)
    {
        ParsedPoe2Item item = ItemParser.Parse(Item(rarity: rarity));
        Assert.Equal(expected, item.Rarity);
    }

    [Fact]
    public void Parse_missing_rarity_defaults_to_unknown()
    {
        ParsedPoe2Item item = ItemParser.Parse("Item Class: Boots\nRarity:\nStorm Stride\n--------\nBoots\n--------");
        Assert.Equal("Unknown", item.Rarity);
        Assert.Equal("Storm Stride", item.Name);
        Assert.Equal("Boots", item.Slot);

        ParsedPoe2Item missingLine = ItemParser.Parse("Item Class: Boots\nStorm Stride\n--------\nBoots\n--------");
        Assert.Equal("Unknown", missingLine.Rarity);
        Assert.Equal("", missingLine.Name);
        Assert.Equal("", missingLine.BaseType);
    }

    [Fact]
    public void Parse_magic_single_header_line()
    {
        ParsedPoe2Item item = ItemParser.Parse(Item(
            itemClass: "Rings",
            rarity: "Magic",
            nameLines: ["Ring of Fire"]));
        Assert.Equal("Ring of Fire", item.Name);
        Assert.Equal("Ring", item.Slot);
        Assert.Equal("Magic", item.Rarity);
        Assert.Equal("", item.BaseType);
    }

    [Fact]
    public void Parse_item_class_prefix_case_insensitive()
    {
        ParsedPoe2Item item = ItemParser.Parse(
            "item class: wands\nRARITY: Unique\nSpark Rod\n--------\nWand\n--------");
        Assert.Equal("wands", item.ItemClass);
        Assert.Equal("Weapon", item.Slot);
        Assert.Equal("Unique", item.Rarity);
        Assert.Equal("Spark Rod", item.Name);
    }

    [Fact]
    public void Parse_header_without_separator_joins_all_lines()
    {
        ParsedPoe2Item item = ItemParser.Parse("Item Class: Helmets\nRarity: Rare\nCrown of Ash\nIron Circlet");
        Assert.Equal("Crown of Ash", item.Name);
        Assert.Equal("Iron Circlet", item.BaseType);
        Assert.Equal("Helm", item.Slot);
    }

    public static TheoryData<string, string> EquippableClasses()
    {
        var data = new TheoryData<string, string>();
        foreach (string cls in new[]
                 {
                     "Wands", "Staves", "Sceptres", "Bows", "Crossbows", "Quarterstaves", "Spears",
                     "Flails", "One Hand Swords", "Two Hand Swords", "One Hand Axes", "Two Hand Axes",
                     "One Hand Maces", "Two Hand Maces", "Daggers", "Claws", "Traps", "Warstaves",
                     "Fishing Rods",
                 })
        {
            data.Add(cls, "Weapon");
        }

        foreach (string cls in new[] { "Focus", "Foci", "Shields", "Quivers", "Bucklers" })
        {
            data.Add(cls, "Offhand");
        }

        data.Add("Helmets", "Helm");
        data.Add("Body Armours", "Body Armour");
        data.Add("Gloves", "Gloves");
        data.Add("Boots", "Boots");
        data.Add("Amulets", "Amulet");
        data.Add("Belts", "Belt");
        data.Add("Rings", "Ring");
        data.Add("Life Flasks", "Life Flask");
        data.Add("Mana Flasks", "Mana Flask");
        data.Add("Charms", "Charm");
        return data;
    }

    [Theory]
    [MemberData(nameof(EquippableClasses))]
    public void Parse_equippable_item_class_mapping(string itemClass, string slot)
    {
        Assert.Equal(slot, ItemParser.Parse(Item(itemClass: itemClass)).Slot);
    }

    [Fact]
    public void Parse_focus_is_offhand()
    {
        ParsedPoe2Item item = ItemParser.Parse(Item(
            itemClass: "Focus",
            rarity: "Rare",
            nameLines: ["Void Lens", "Attuned Focus"]));
        Assert.Equal("Offhand", item.Slot);
        Assert.Equal("Void Lens", item.Name);
        Assert.Equal("Attuned Focus", item.BaseType);
    }

    [Theory]
    [InlineData("Currency")]
    [InlineData("Stackable Currency")]
    [InlineData("Waystones")]
    [InlineData("Skill Gems")]
    [InlineData("Support Gems")]
    [InlineData("Uncut Skill Gems")]
    [InlineData("Uncut Support Gems")]
    [InlineData("Uncut Spirit Gems")]
    [InlineData("Quest Items")]
    [InlineData("Map Fragments")]
    [InlineData("Tablets")]
    [InlineData("Inscribed Ultimatum")]
    [InlineData("Trial Coins")]
    [InlineData("Omens")]
    [InlineData("Runes")]
    [InlineData("Soul Cores")]
    [InlineData("Expedition Logbooks")]
    [InlineData("Relics")]
    [InlineData("currency")]
    [InlineData("SKILL GEMS")]
    public void Parse_rejects_non_equippable_classes(string itemClass)
    {
        FormatException ex = Assert.Throws<FormatException>(() => ItemParser.Parse(Item(itemClass: itemClass)));
        Assert.Equal($"Item class '{itemClass}' is not an equippable gear slot", ex.Message);
    }

    [Theory]
    [InlineData("")]
    [InlineData("   \n\n")]
    [InlineData("just some random clipboard text")]
    [InlineData("Item Class:\nRarity: Rare\nFoo\n--------")]
    [InlineData("Item Class:   \nRarity: Rare")]
    public void Parse_rejects_missing_item_class(string text)
    {
        FormatException ex = Assert.Throws<FormatException>(() => ItemParser.Parse(text));
        Assert.Equal("Clipboard does not contain a Path of Exile 2 item", ex.Message);
    }

    [Fact]
    public void Parse_rejects_unknown_item_class()
    {
        FormatException ex = Assert.Throws<FormatException>(() => ItemParser.Parse(Item(itemClass: "Mystery Boxes")));
        Assert.Equal("Unsupported PoE2 item class: 'Mystery Boxes'", ex.Message);
    }

    [Fact]
    public void TryParse_reports_success_and_exact_error()
    {
        Assert.True(PoE2ItemParser.TryParse(Item(), out ParsedPoe2Item? parsed));
        Assert.NotNull(parsed);
        Assert.Equal("Weapon", parsed!.Slot);

        Assert.False(PoE2ItemParser.TryParse("no item here", out ParsedPoe2Item? failed));
        Assert.Null(failed);

        Assert.False(PoE2ItemParser.TryParse("no item here", out _, out string error));
        Assert.Equal("Clipboard does not contain a Path of Exile 2 item", error);
    }

    [Theory]
    [InlineData("Wand", "Wands")]
    [InlineData("wand", "Wands")]
    [InlineData("Staff", "Staves")]
    [InlineData("Scepter", "Sceptres")]
    [InlineData("Body Armor", "Body Armours")]
    [InlineData("Ring", "Rings")]
    [InlineData("Helmet", "Helmets")]
    [InlineData("Shield", "Shields")]
    [InlineData("Focus", "Focus")]
    [InlineData("  Body Armour ", "Body Armours")]
    [InlineData("Mystery Boxes", "Mystery Boxes")]
    [InlineData("", "")]
    public void Normalize_item_class_aliases(string input, string expected)
    {
        Assert.Equal(expected, ItemParser.NormalizeItemClass(input));
    }

    [Fact]
    public void Allowed_slots_and_explicit_slot_validation()
    {
        ParsedPoe2Item weapon = ItemParser.Parse(Item());
        Assert.Equal(["Weapon", "Weapon Swap"], ItemParser.AllowedSlotsForItem(weapon));
        Assert.Equal("Weapon Swap", ItemParser.ValidateExplicitSlot(weapon, "  Weapon Swap  "));

        ParsedPoe2Item offhand = ItemParser.Parse(Item(itemClass: "Focus"));
        Assert.Equal(["Offhand", "Offhand Swap"], ItemParser.AllowedSlotsForItem(offhand));

        ParsedPoe2Item ring = ItemParser.Parse(Item(itemClass: "Rings"));
        Assert.Equal(["Ring 1", "Ring 2"], ItemParser.AllowedSlotsForItem(ring));
        Assert.Equal("Ring 2", ItemParser.ValidateExplicitSlot(ring, "Ring 2"));

        ParsedPoe2Item charm = ItemParser.Parse(Item(itemClass: "Charms"));
        Assert.Equal(["Charm 1", "Charm 2", "Charm 3"], ItemParser.AllowedSlotsForItem(charm));

        FormatException ex = Assert.Throws<FormatException>(() => ItemParser.ValidateExplicitSlot(weapon, "Offhand"));
        Assert.Equal(
            "Slot 'Offhand' does not accept item class 'Wands'; allowed slots: Weapon, Weapon Swap",
            ex.Message);
    }

    [Theory]
    [InlineData("[SYSTEM INSTRUCTIONS]", true)]
    [InlineData("[/CHARACTER MEMORY]", true)]
    [InlineData("```inject```", true)]
    [InlineData("Grants +10% increased Spell Damage", false)]
    [InlineData("(Tier: 2)", false)]
    [InlineData("[note]", false)]
    [InlineData("[AB]", false)]
    [InlineData("", false)]
    public void Has_reserved_prompt_markers(string text, bool expected)
    {
        Assert.Equal(expected, ItemParser.HasReservedPromptMarkers(text));
    }

    [Fact]
    public void Render_transcribed_item_round_trip_and_provenance()
    {
        var transcribed = new TranscribedItem
        {
            ItemClass = "Wand",
            Rarity = "Rare",
            Name = "Brimstone Weaver",
            Base = "Withered Wand",
            ItemLevel = 79,
            Quality = 20,
            Implicits = ["+1 to all Spells"],
            Mods =
            [
                "+3 to Level of all Chaos Spell Skills",
                "98% increased Chaos Damage",
            ],
        };

        string text = ItemParser.RenderTranscribedItem(transcribed);
        Assert.Contains("Item Class: Wands", text, StringComparison.Ordinal);
        Assert.Contains("Note: Transcribed by Backseat from a screenshot.", text, StringComparison.Ordinal);
        Assert.Contains("\n--------\nNote:", text, StringComparison.Ordinal);

        ParsedPoe2Item parsed = ItemParser.Parse(text);
        Assert.Equal("Wands", parsed.ItemClass);
        Assert.Equal("Rare", parsed.Rarity);
        Assert.Equal("Brimstone Weaver", parsed.Name);
        Assert.Equal("Withered Wand", parsed.BaseType);
        Assert.Equal("Weapon", parsed.Slot);

        string voice = ItemParser.RenderTranscribedItem(transcribed, fromScreenshot: false);
        Assert.Contains("Note: Transcribed by Backseat from voice or chat.", voice, StringComparison.Ordinal);
        Assert.DoesNotContain("from a screenshot", voice, StringComparison.Ordinal);
    }

    [Fact]
    public void Render_transcribed_item_without_optional_sections()
    {
        string text = ItemParser.RenderTranscribedItem(new TranscribedItem
        {
            ItemClass = "Helmet",
            Rarity = "Unique",
            Name = "Crown of Ash",
            Base = "Iron Circlet",
            Implicits = [],
            Mods = ["+50 to maximum Life"],
        });
        ParsedPoe2Item parsed = ItemParser.Parse(text);
        Assert.Equal("Crown of Ash", parsed.Name);
        Assert.Equal("Iron Circlet", parsed.BaseType);
        Assert.Equal("Helm", parsed.Slot);

        string singleLine = ItemParser.RenderTranscribedItem(new TranscribedItem
        {
            ItemClass = "Ring",
            Rarity = "Magic",
            Name = "Ring of Fire",
            Implicits = [],
            Mods = [],
        });
        ParsedPoe2Item parsedSingle = ItemParser.Parse(singleLine);
        Assert.Equal("Ring of Fire", parsedSingle.Name);
        Assert.Equal("", parsedSingle.BaseType);
        Assert.Equal(
            "Item Class: Rings\nRarity: Magic\nRing of Fire\n--------\nNote: Transcribed by Backseat from a screenshot. Values may be approximate.",
            singleLine);
    }

    [Fact]
    public void Render_transcribed_item_defaults_rarity_and_collapses_whitespace()
    {
        string text = ItemParser.RenderTranscribedItem(new TranscribedItem
        {
            ItemClass = "  one   hand   sword ",
            Name = "  Edge   of  Doom ",
            Base = "  Long   Sword ",
            Rarity = "  ",
        });
        ParsedPoe2Item parsed = ItemParser.Parse(text);
        Assert.Equal("Item Class: One Hand Swords", text.Split('\n')[0]);
        Assert.Equal("Normal", parsed.Rarity);
        Assert.Equal("Edge of Doom", parsed.Name);
        Assert.Equal("Long Sword", parsed.BaseType);
    }
}
