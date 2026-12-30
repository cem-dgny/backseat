using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;
using Backseat.Core.Imaging;
using Backseat.Core.Memory;

namespace Backseat.Core.Poe2;

/// <summary>Structured Path of Exile 2 clipboard item parsed from tooltip text.</summary>
public sealed record ParsedPoe2Item(
    string ItemClass,
    string Slot,
    string Name,
    string Rarity,
    string RawText,
    string BaseType = "");

/// <summary>Transcribed item payload rendered into clipboard-compatible text.</summary>
public sealed record TranscribedItem
{
    public string ItemClass { get; init; } = "";

    public string Rarity { get; init; } = "";

    public string Name { get; init; } = "";

    public string Base { get; init; } = "";

    public int? ItemLevel { get; init; }

    public int? Quality { get; init; }

    public IReadOnlyList<string>? Implicits { get; init; }

    public IReadOnlyList<string>? Mods { get; init; }
}

/// <summary>
/// Parses Path of Exile 2 clipboard tooltips and renders transcribed items.
/// Mirrors Python game_copilot.poe2.gear_locker item parsing helpers.
/// </summary>
public static partial class ItemParser
{
    public const string MissingItemMessage = "Clipboard does not contain a Path of Exile 2 item";

    public const string TranscribedScreenshotNote =
        "Note: Transcribed by Backseat from a screenshot. Values may be approximate.";

    public const string TranscribedVoiceNote =
        "Note: Transcribed by Backseat from voice or chat. Values may be approximate.";

    private static readonly HashSet<string> NonEquippableClasses = new(
        new[]
        {
            "Currency",
            "Stackable Currency",
            "Waystones",
            "Skill Gems",
            "Support Gems",
            "Uncut Skill Gems",
            "Uncut Support Gems",
            "Uncut Spirit Gems",
            "Quest Items",
            "Map Fragments",
            "Tablets",
            "Inscribed Ultimatum",
            "Trial Coins",
            "Omens",
            "Runes",
            "Soul Cores",
            "Expedition Logbooks",
            "Relics",
        }.Select(Fold),
        StringComparer.Ordinal);

    private static readonly Dictionary<string, string> ItemClassToSlot = BuildItemClassToSlot();

    private static readonly Dictionary<string, string> ItemClassAliases = BuildItemClassAliases();

    public static readonly string[] SlotOrder =
    [
        "Weapon",
        "Weapon Swap",
        "Offhand",
        "Offhand Swap",
        "Helm",
        "Body Armour",
        "Gloves",
        "Boots",
        "Amulet",
        "Belt",
        "Ring 1",
        "Ring 2",
        "Life Flask",
        "Mana Flask",
        "Charm 1",
        "Charm 2",
        "Charm 3",
    ];

    private static readonly Dictionary<string, string[]> SlotFamilies = new(StringComparer.Ordinal)
    {
        ["Ring"] = ["Ring 1", "Ring 2"],
        ["Charm"] = ["Charm 1", "Charm 2", "Charm 3"],
    };

    private static readonly Dictionary<string, string[]> SlotAccepts = BuildSlotAccepts();

    [GeneratedRegex(@"^item class:[ \t]*(.*)$", RegexOptions.Multiline | RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex ItemClassRegex();

    [GeneratedRegex(@"^rarity:\s*(.*)$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex RarityRegex();

    [GeneratedRegex(@"^-{8,}$", RegexOptions.CultureInvariant)]
    private static partial Regex SeparatorRegex();

    [GeneratedRegex(@"\[/?[A-Z][A-Z0-9 _-]{2,}\]", RegexOptions.CultureInvariant)]
    private static partial Regex PromptMarkerRegex();

    [GeneratedRegex(@"^item class:[ \t]*\S+", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex Poe2ItemClassPrefixRegex();

    [GeneratedRegex(
        @"^rarity:[ \t]*(Normal|Magic|Rare|Unique|Currency|Gem|Quest|Divination Card|Relic)\b",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex Poe2RarityLineRegex();

    /// <summary>Parse Path of Exile 2 item clipboard text into a structured item.</summary>
    public static ParsedPoe2Item Parse(string? text)
    {
        string normalized = NormalizeLineEndings(text ?? "").Trim();

        Match classMatch = ItemClassRegex().Match(normalized);
        if (!classMatch.Success || string.IsNullOrWhiteSpace(classMatch.Groups[1].Value))
        {
            throw new FormatException(MissingItemMessage);
        }

        string itemClass = classMatch.Groups[1].Value.Trim();
        string folded = Fold(itemClass);
        if (NonEquippableClasses.Contains(folded))
        {
            throw new FormatException($"Item class '{itemClass}' is not an equippable gear slot");
        }

        if (!ItemClassToSlot.TryGetValue(folded, out string? slot))
        {
            throw new FormatException($"Unsupported PoE2 item class: '{itemClass}'");
        }

        string[] lines = normalized.Split('\n');
        string rarity = "Unknown";
        string name = "";
        string baseType = "";
        int rarityIndex = -1;

        for (int idx = 0; idx < lines.Length; idx++)
        {
            Match match = RarityRegex().Match(lines[idx].Trim());
            if (match.Success)
            {
                rarity = match.Groups[1].Value.Trim();
                if (rarity.Length == 0)
                {
                    rarity = "Unknown";
                }

                rarityIndex = idx;
                break;
            }
        }

        if (rarityIndex >= 0)
        {
            var headerLines = new List<string>();
            for (int idx = rarityIndex + 1; idx < lines.Length; idx++)
            {
                string stripped = lines[idx].Trim();
                if (SeparatorRegex().IsMatch(stripped))
                {
                    break;
                }

                if (stripped.Length > 0)
                {
                    headerLines.Add(stripped);
                }
            }

            if (headerLines.Count > 0)
            {
                name = headerLines[0];
                if (headerLines.Count > 1)
                {
                    baseType = string.Join(" ", headerLines.Skip(1));
                }
            }
        }

        return new ParsedPoe2Item(
            ItemClass: itemClass,
            Slot: slot,
            Name: name,
            Rarity: rarity,
            RawText: normalized,
            BaseType: baseType);
    }

    /// <summary>
    /// Strict PoE2 clipboard tooltip filter for passive auto-staging. Accepts both equippable
    /// and non-equippable PoE2 item classes while rejecting arbitrary clipboard text and any
    /// text containing reserved Backseat prompt markers.
    /// </summary>
    public static bool IsPoe2ItemText(string? text)
    {
        if (string.IsNullOrWhiteSpace(text))
        {
            return false;
        }

        if (Encoding.UTF8.GetByteCount(text) > StagingManager.MaxItemTextBytes)
        {
            return false;
        }

        string normalized = NormalizeLineEndings(text).Trim();
        if (normalized.Length == 0 || HasReservedPromptMarkers(normalized))
        {
            return false;
        }

        string[] lines = normalized.Split('\n');
        var header = new List<string>(12);
        for (int idx = 0; idx < lines.Length && header.Count < 12; idx++)
        {
            string trimmedLine = lines[idx].Trim();
            if (SeparatorRegex().IsMatch(trimmedLine))
            {
                break;
            }

            header.Add(trimmedLine);
        }

        if (header.Count == 0 || !Poe2ItemClassPrefixRegex().IsMatch(header[0]))
        {
            return false;
        }

        for (int idx = 0; idx < header.Count; idx++)
        {
            if (Poe2RarityLineRegex().IsMatch(header[idx]))
            {
                return true;
            }
        }

        return false;
    }

    /// <summary>Map common singular or shorthand item class names to PoE2 display names.</summary>
    public static string NormalizeItemClass(string? value)
    {
        string cleaned = CollapseWhitespace(value ?? "");
        if (cleaned.Length == 0)
        {
            return "";
        }

        return ItemClassAliases.TryGetValue(Fold(cleaned), out string? canonical) ? canonical : cleaned;
    }

    /// <summary>Return explicit slots that accept an item, keyed by its class default slot.</summary>
    public static IReadOnlyList<string> AllowedSlotsForItem(ParsedPoe2Item item)
    {
        ArgumentNullException.ThrowIfNull(item);
        return SlotAccepts.TryGetValue(item.Slot, out string[]? allowed) ? allowed : [item.Slot];
    }

    /// <summary>Validate an explicit target slot against the item class, returning it trimmed.</summary>
    public static string ValidateExplicitSlot(ParsedPoe2Item item, string? slot)
    {
        ArgumentNullException.ThrowIfNull(item);
        string cleaned = (slot ?? "").Trim();
        IReadOnlyList<string> allowed = AllowedSlotsForItem(item);
        if (!allowed.Contains(cleaned, StringComparer.Ordinal))
        {
            throw new FormatException(
                $"Slot '{cleaned}' does not accept item class '{item.ItemClass}'; allowed slots: {string.Join(", ", allowed)}");
        }

        return cleaned;
    }

    /// <summary>
    /// Return true when text could forge Backseat prompt block markers or
    /// contains a prompt-injection lure (including marker-free override lures).
    /// </summary>
    public static bool HasReservedPromptMarkers(string? value)
    {
        if (string.IsNullOrEmpty(value))
        {
            return false;
        }

        return PromptMarkerRegex().IsMatch(value)
            || value.Contains("```", StringComparison.Ordinal)
            || MemoryDefenseFilter.ContainsInjection(value);
    }

    /// <summary>Render a transcribed item as PoE2 clipboard-compatible text.</summary>
    public static string RenderTranscribedItem(TranscribedItem item, bool fromScreenshot = true)
    {
        ArgumentNullException.ThrowIfNull(item);

        string itemClass = NormalizeItemClass(item.ItemClass);
        string rarity = (item.Rarity ?? "").Trim();
        if (rarity.Length == 0)
        {
            rarity = "Normal";
        }

        string name = CollapseWhitespace(item.Name ?? "");
        string baseType = CollapseWhitespace(item.Base ?? "");

        var sections = new List<List<string>>();
        var header = new List<string>
        {
            $"Item Class: {itemClass}",
            $"Rarity: {rarity}",
        };
        if (name.Length > 0)
        {
            header.Add(name);
        }

        if (baseType.Length > 0)
        {
            header.Add(baseType);
        }

        sections.Add(header);

        var info = new List<string>();
        if (item.ItemLevel.HasValue)
        {
            info.Add($"Item Level: {item.ItemLevel.Value.ToString(CultureInfo.InvariantCulture)}");
        }

        if (item.Quality.HasValue)
        {
            info.Add($"Quality: +{item.Quality.Value.ToString(CultureInfo.InvariantCulture)}%");
        }

        if (info.Count > 0)
        {
            sections.Add(info);
        }

        List<string> implicits = CleanLines(item.Implicits);
        if (implicits.Count > 0)
        {
            sections.Add(implicits);
        }

        List<string> mods = CleanLines(item.Mods);
        if (mods.Count > 0)
        {
            sections.Add(mods);
        }

        string body = string.Join(
            "\n--------\n",
            sections.Select(section => string.Join("\n", section)));
        string provenance = fromScreenshot ? TranscribedScreenshotNote : TranscribedVoiceNote;
        return $"{body}\n--------\n{provenance}";
    }

    internal static string NormalizeLineEndings(string text)
    {
        return text.Replace("\r\n", "\n", StringComparison.Ordinal)
            .Replace('\r', '\n');
    }

    private static string Fold(string value)
    {
        return value.ToLowerInvariant();
    }

    private static string CollapseWhitespace(string value)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            return "";
        }

        string[] parts = value.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
        return parts.Length == 1 ? parts[0] : string.Join(" ", parts);
    }

    private static List<string> CleanLines(IReadOnlyList<string>? lines)
    {
        var cleaned = new List<string>();
        if (lines is null)
        {
            return cleaned;
        }

        foreach (string line in lines)
        {
            string stripped = (line ?? "").Trim();
            if (stripped.Length > 0)
            {
                cleaned.Add(stripped);
            }
        }

        return cleaned;
    }

    private static Dictionary<string, string> BuildItemClassToSlot()
    {
        var map = new Dictionary<string, string>(StringComparer.Ordinal);
        AddClasses(map, "Weapon",
            "wands", "staves", "sceptres", "bows", "crossbows", "quarterstaves", "spears",
            "flails", "one hand swords", "two hand swords", "one hand axes", "two hand axes",
            "one hand maces", "two hand maces", "daggers", "claws", "traps", "warstaves",
            "fishing rods");
        AddClasses(map, "Offhand", "focus", "foci", "shields", "quivers", "bucklers");
        AddClasses(map, "Helm", "helmets");
        AddClasses(map, "Body Armour", "body armours");
        AddClasses(map, "Gloves", "gloves");
        AddClasses(map, "Boots", "boots");
        AddClasses(map, "Amulet", "amulets");
        AddClasses(map, "Belt", "belts");
        AddClasses(map, "Ring", "rings");
        AddClasses(map, "Life Flask", "life flasks");
        AddClasses(map, "Mana Flask", "mana flasks");
        AddClasses(map, "Charm", "charms");
        return map;

        static void AddClasses(Dictionary<string, string> target, string slot, params string[] classes)
        {
            foreach (string cls in classes)
            {
                target[cls] = slot;
            }
        }
    }

    private static Dictionary<string, string> BuildItemClassAliases()
    {
        var aliases = new Dictionary<string, string>(StringComparer.Ordinal)
        {
            ["wand"] = "Wands",
            ["staff"] = "Staves",
            ["sceptre"] = "Sceptres",
            ["scepter"] = "Sceptres",
            ["bow"] = "Bows",
            ["crossbow"] = "Crossbows",
            ["quarterstaff"] = "Quarterstaves",
            ["spear"] = "Spears",
            ["flail"] = "Flails",
            ["dagger"] = "Daggers",
            ["claw"] = "Claws",
            ["trap"] = "Traps",
            ["warstaff"] = "Warstaves",
            ["fishing rod"] = "Fishing Rods",
            ["one hand sword"] = "One Hand Swords",
            ["two hand sword"] = "Two Hand Swords",
            ["one hand axe"] = "One Hand Axes",
            ["two hand axe"] = "Two Hand Axes",
            ["one hand mace"] = "One Hand Maces",
            ["two hand mace"] = "Two Hand Maces",
            ["focus"] = "Focus",
            ["foci"] = "Foci",
            ["shield"] = "Shields",
            ["quiver"] = "Quivers",
            ["buckler"] = "Bucklers",
            ["helmet"] = "Helmets",
            ["body armour"] = "Body Armours",
            ["body armor"] = "Body Armours",
            ["glove"] = "Gloves",
            ["boot"] = "Boots",
            ["amulet"] = "Amulets",
            ["belt"] = "Belts",
            ["ring"] = "Rings",
            ["life flask"] = "Life Flasks",
            ["mana flask"] = "Mana Flasks",
            ["charm"] = "Charms",
        };

        string[] canonicalNames =
        [
            "Wands", "Staves", "Sceptres", "Bows", "Crossbows", "Quarterstaves", "Spears",
            "Flails", "One Hand Swords", "Two Hand Swords", "One Hand Axes", "Two Hand Axes",
            "One Hand Maces", "Two Hand Maces", "Daggers", "Claws", "Traps", "Warstaves",
            "Fishing Rods", "Focus", "Foci", "Shields", "Quivers", "Bucklers", "Helmets",
            "Body Armours", "Gloves", "Boots", "Amulets", "Belts", "Rings", "Life Flasks",
            "Mana Flasks", "Charms",
        ];
        foreach (string canonical in canonicalNames)
        {
            aliases[Fold(canonical)] = canonical;
        }

        return aliases;
    }

    private static Dictionary<string, string[]> BuildSlotAccepts()
    {
        var accepts = new Dictionary<string, string[]>(StringComparer.Ordinal)
        {
            ["Weapon"] = ["Weapon", "Weapon Swap"],
            ["Offhand"] = ["Offhand", "Offhand Swap"],
        };
        foreach ((string family, string[] slots) in SlotFamilies)
        {
            accepts[family] = slots;
        }

        return accepts;
    }
}

/// <summary>Non-throwing parse surface used for gear save validation.</summary>
public static class PoE2ItemParser
{
    public static bool TryParse(string? text, out ParsedPoe2Item? item)
    {
        return TryParse(text, out item, out _);
    }

    public static bool TryParse(string? text, out ParsedPoe2Item? item, out string error)
    {
        try
        {
            item = ItemParser.Parse(text);
            error = "";
            return true;
        }
        catch (FormatException ex)
        {
            item = null;
            error = ex.Message;
            return false;
        }
    }
}
