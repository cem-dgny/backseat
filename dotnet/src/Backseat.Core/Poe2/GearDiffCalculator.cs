using System.Globalization;
using System.Text.RegularExpressions;
using Backseat.Core.Contracts;

namespace Backseat.Core.Poe2;

public sealed class GearDiffCalculator : IGearDiffCalculator
{
    public const int MaxInputChars = 16 * 1024;
    public const int MaxModsPerList = 3;
    public const int MaxModLength = 100;

    private const int ItemLevelRowIndex = 19;
    private const int QualityRowIndex = 20;

    private static readonly Regex WhitespaceRegex = new(@"\s+", RegexOptions.CultureInvariant);
    private static readonly Regex SeparatorRegex = new(@"^-{8,}$", RegexOptions.CultureInvariant);

    private static readonly StatRow[] StatRows =
    [
        new("Life", Pattern(@"^\+?(\d+) to maximum Life$"), false, StatAggregation.Sum),
        new("Life %", Pattern(@"^(\d+)% increased maximum Life$"), true, StatAggregation.Sum),
        new("Energy Shield", Pattern(@"^\+?(\d+) to maximum Energy Shield$"), false, StatAggregation.Sum),
        new("Energy Shield %", Pattern(@"^(\d+)% increased Energy Shield$"), true, StatAggregation.Sum),
        new("Armour", Pattern(@"^\+?(\d+) to Armour$"), false, StatAggregation.Sum),
        new("Armour %", Pattern(@"^(\d+)% increased Armour$"), true, StatAggregation.Sum),
        new("Evasion", Pattern(@"^\+?(\d+) to Evasion Rating$"), false, StatAggregation.Sum),
        new("Evasion %", Pattern(@"^(\d+)% increased Evasion Rating$"), true, StatAggregation.Sum),
        new("Fire Resistance", Pattern(@"^\+?(\d+)% to Fire Resistance$"), true, StatAggregation.Sum),
        new("Cold Resistance", Pattern(@"^\+?(\d+)% to Cold Resistance$"), true, StatAggregation.Sum),
        new("Lightning Resistance", Pattern(@"^\+?(\d+)% to Lightning Resistance$"), true, StatAggregation.Sum),
        new("Chaos Resistance", Pattern(@"^\+?(\d+)% to Chaos Resistance$"), true, StatAggregation.Sum),
        new("All Elemental Resistances", Pattern(@"^\+?(\d+)% to all Elemental Resistances$"), true, StatAggregation.Sum),
        new("Movement Speed", Pattern(@"^(\d+)% increased Movement Speed$"), true, StatAggregation.Sum),
        new("Skill Levels", Pattern(@"^\+(\d+) to Level of (?:all )?[A-Za-z ]+ Skills?$"), false, StatAggregation.Sum),
        new("Added Damage (avg)", Pattern(@"^Adds (\d+) to (\d+) [A-Za-z]+ Damage$"), false, StatAggregation.DamageAverage),
        new("Increased Damage %", Pattern(@"^(\d+)% increased (?:[A-Za-z]+ )*Damage$"), true, StatAggregation.Sum),
        new("Attack Speed", Pattern(@"^(\d+)% increased Attack Speed$"), true, StatAggregation.Sum),
        new("Cast Speed", Pattern(@"^(\d+)% increased Cast Speed$"), true, StatAggregation.Sum),
        new("Item Level", Pattern(@"^Item Level: (\d+)$"), false, StatAggregation.Single),
        new("Quality", Pattern(@"^Quality: \+(\d+)%$"), true, StatAggregation.Single),
    ];

    public GearComparisonResult? Compare(ParsedPoe2Item? candidate, IReadOnlyList<GearSlotInfo>? equippedSlots)
    {
        if (candidate is null)
        {
            return null;
        }

        string candidateSlot = (candidate.Slot ?? "").Trim();
        if (candidateSlot.Length == 0 || !TryGetCompareSlots(candidateSlot, out string[] compareSlots))
        {
            return null;
        }

        GearSlotInfo? equipped = FindEquippedBaseline(compareSlots, equippedSlots);
        ParsedTooltip candidateTooltip = ParseTooltip(candidate.RawText);

        string slot;
        string equippedSlot;
        string? equippedName = null;
        string? equippedBaseType = null;
        string? equippedRarity = null;
        var equippedTooltip = ParsedTooltip.Empty;

        if (equipped is not null)
        {
            slot = CleanText(equipped.Slot);
            equippedSlot = slot;

            string? rawParsedName = null;
            if (!string.IsNullOrWhiteSpace(equipped.RawText))
            {
                try
                {
                    ParsedPoe2Item parsedEquipped = ItemParser.Parse(equipped.RawText);
                    rawParsedName = NonBlank(parsedEquipped.Name);
                }
                catch (Exception ex) when (ex is FormatException or ArgumentException)
                {
                    rawParsedName = null;
                }
            }

            equippedName = NonBlank(equipped.Name) ?? rawParsedName ?? NonBlank(equipped.Slot) ?? "";
            equippedBaseType = CleanText(equipped.BaseType);
            equippedRarity = CleanText(equipped.Rarity);
            equippedTooltip = ParseTooltip(equipped.RawText);
        }
        else
        {
            slot = compareSlots[0];
            equippedSlot = "";
        }

        string candidateName = NonBlank(candidate.Name)
            ?? NonBlank(candidate.BaseType)
            ?? NonBlank(candidate.ItemClass)
            ?? "";
        string candidateBaseType = CleanText(candidate.BaseType);
        string candidateRarity = CleanText(candidate.Rarity);

        var statDeltas = new List<GearStatDelta>(StatRows.Length);
        for (int index = 0; index < StatRows.Length; index++)
        {
            StatRow row = StatRows[index];
            double equippedValue = equippedTooltip.Values[index];
            double candidateValue = candidateTooltip.Values[index];
            bool present = row.Aggregation == StatAggregation.Single
                ? equippedTooltip.Present[index] || candidateTooltip.Present[index]
                : !IsZero(equippedValue) || !IsZero(candidateValue);
            if (!present)
            {
                continue;
            }

            double diff = Round1(candidateValue - equippedValue);
            GearDiffDirection direction = diff > 0
                ? GearDiffDirection.Up
                : diff < 0
                    ? GearDiffDirection.Down
                    : GearDiffDirection.Neutral;
            statDeltas.Add(new GearStatDelta
            {
                Label = row.Label,
                EquippedValue = equippedValue,
                CandidateValue = candidateValue,
                EquippedText = FormatValue(equippedValue, row.Percent),
                CandidateText = FormatValue(candidateValue, row.Percent),
                DeltaText = FormatDelta(diff, row.Percent),
                Direction = direction,
            });
        }

        List<string> addedMods = DiffMods(candidateTooltip.Mods, equippedTooltip.Mods);
        List<string> removedMods = DiffMods(equippedTooltip.Mods, candidateTooltip.Mods);

        return new GearComparisonResult
        {
            Slot = slot,
            CandidateName = candidateName,
            CandidateBaseType = candidateBaseType,
            CandidateRarity = candidateRarity,
            EquippedName = equippedName,
            EquippedBaseType = equippedBaseType,
            EquippedRarity = equippedRarity,
            EquippedSlot = equippedSlot,
            CandidateItemLevel = candidateTooltip.ItemLevel,
            EquippedItemLevel = equippedTooltip.ItemLevel,
            StatDeltas = statDeltas,
            AddedMods = addedMods,
            RemovedMods = removedMods,
        };
    }

    private static Regex Pattern(string pattern)
    {
        return new Regex(
            pattern,
            RegexOptions.IgnoreCase | RegexOptions.CultureInvariant,
            TimeSpan.FromMilliseconds(100));
    }

    private static bool TryGetCompareSlots(string candidateSlot, out string[] slots)
    {
        switch (candidateSlot)
        {
            case "Weapon":
                slots = ["Weapon", "Weapon Swap"];
                return true;
            case "Offhand":
                slots = ["Offhand", "Offhand Swap"];
                return true;
            case "Ring":
                slots = ["Ring 1", "Ring 2"];
                return true;
            case "Charm":
                slots = ["Charm 1", "Charm 2", "Charm 3"];
                return true;
            case "Weapon Swap":
                slots = ["Weapon Swap"];
                return true;
            case "Offhand Swap":
                slots = ["Offhand Swap"];
                return true;
            case "Helm":
            case "Body Armour":
            case "Gloves":
            case "Boots":
            case "Amulet":
            case "Belt":
            case "Life Flask":
            case "Mana Flask":
                slots = [candidateSlot];
                return true;
            default:
                slots = [];
                return false;
        }
    }

    private static GearSlotInfo? FindEquippedBaseline(
        IReadOnlyList<string> compareSlots,
        IReadOnlyList<GearSlotInfo>? equippedSlots)
    {
        if (equippedSlots is null || equippedSlots.Count == 0)
        {
            return null;
        }

        foreach (string compareSlot in compareSlots)
        {
            foreach (GearSlotInfo? info in equippedSlots)
            {
                if (info is null || !info.Occupied)
                {
                    continue;
                }

                if (string.Equals(info.Slot, compareSlot, StringComparison.Ordinal))
                {
                    return info;
                }
            }
        }

        return null;
    }

    private static ParsedTooltip ParseTooltip(string? rawText)
    {
        var result = new ParsedTooltip();
        string raw = rawText ?? "";
        if (raw.Length > MaxInputChars)
        {
            raw = raw[..MaxInputChars];
        }

        if (raw.Length == 0)
        {
            return result;
        }

        raw = raw.Replace("\r\n", "\n", StringComparison.Ordinal).Replace('\r', '\n');
        string[] lines = raw.Split('\n');
        int sectionIndex = 0;
        bool inRequirements = false;
        var seenMods = new HashSet<string>(StringComparer.Ordinal);

        foreach (string rawLine in lines)
        {
            string trimmed = rawLine.Trim();
            if (SeparatorRegex.IsMatch(trimmed))
            {
                sectionIndex++;
                inRequirements = false;
                continue;
            }

            if (sectionIndex == 0 || trimmed.Length == 0 || inRequirements)
            {
                continue;
            }

            if (trimmed.StartsWith("Requirements:", StringComparison.OrdinalIgnoreCase))
            {
                inRequirements = true;
                continue;
            }

            if (IsIgnoredMetadata(trimmed))
            {
                continue;
            }

            string normalized = CollapseWhitespace(trimmed).Replace("\u2014", "-", StringComparison.Ordinal);
            if (normalized.Length == 0 || IsIgnoredMetadata(normalized))
            {
                continue;
            }

            if (TryConsumeStat(normalized, result))
            {
                continue;
            }

            if (seenMods.Add(normalized))
            {
                result.Mods.Add(normalized);
            }
        }

        return result;
    }

    private static bool IsIgnoredMetadata(string line)
    {
        if (line.StartsWith('('))
        {
            return true;
        }

        return line.StartsWith("Note:", StringComparison.OrdinalIgnoreCase)
            || line.StartsWith("Requirements:", StringComparison.OrdinalIgnoreCase)
            || line.StartsWith("Level:", StringComparison.OrdinalIgnoreCase)
            || line.StartsWith("Str:", StringComparison.OrdinalIgnoreCase)
            || line.StartsWith("Dex:", StringComparison.OrdinalIgnoreCase)
            || line.StartsWith("Int:", StringComparison.OrdinalIgnoreCase)
            || line.StartsWith("Sockets:", StringComparison.OrdinalIgnoreCase)
            || line.StartsWith("Alerts:", StringComparison.OrdinalIgnoreCase)
            || line.StartsWith("Soul Core:", StringComparison.OrdinalIgnoreCase);
    }

    private static bool TryConsumeStat(string line, ParsedTooltip result)
    {
        for (int index = 0; index < StatRows.Length; index++)
        {
            StatRow row = StatRows[index];
            Match match;
            try
            {
                match = row.Pattern.Match(line);
            }
            catch (RegexMatchTimeoutException)
            {
                return false;
            }

            if (!match.Success)
            {
                continue;
            }

            if (row.Aggregation == StatAggregation.DamageAverage)
            {
                if (!int.TryParse(match.Groups[1].Value, NumberStyles.None, CultureInfo.InvariantCulture, out int min)
                    || !int.TryParse(match.Groups[2].Value, NumberStyles.None, CultureInfo.InvariantCulture, out int max))
                {
                    return false;
                }

                result.Values[index] += (min + max) / 2.0;
                result.Present[index] = true;
                return true;
            }

            if (!int.TryParse(match.Groups[1].Value, NumberStyles.None, CultureInfo.InvariantCulture, out int value))
            {
                return false;
            }

            if (row.Aggregation == StatAggregation.Single)
            {
                result.Values[index] = value;
                if (index == ItemLevelRowIndex)
                {
                    result.ItemLevel = value;
                }
                else if (index == QualityRowIndex)
                {
                    result.Quality = value;
                }
            }
            else
            {
                result.Values[index] += value;
            }

            result.Present[index] = true;
            return true;
        }

        return false;
    }

    private static List<string> DiffMods(IReadOnlyList<string> source, IReadOnlyList<string> other)
    {
        var result = new List<string>(MaxModsPerList);
        if (source.Count == 0)
        {
            return result;
        }

        foreach (string mod in source)
        {
            if (ContainsOrdinal(other, mod))
            {
                continue;
            }

            string display = TruncateMod(mod);
            if (ContainsOrdinal(result, display))
            {
                continue;
            }

            result.Add(display);
            if (result.Count >= MaxModsPerList)
            {
                break;
            }
        }

        return result;
    }

    private static bool ContainsOrdinal(IReadOnlyList<string> values, string value)
    {
        for (int index = 0; index < values.Count; index++)
        {
            if (string.Equals(values[index], value, StringComparison.Ordinal))
            {
                return true;
            }
        }

        return false;
    }

    private static string TruncateMod(string mod)
    {
        if (mod.Length <= MaxModLength)
        {
            return mod;
        }

        return mod[..(MaxModLength - 3)] + "...";
    }

    private static string? NonBlank(string? value)
    {
        string cleaned = CleanText(value);
        return cleaned.Length == 0 ? null : cleaned;
    }

    private static string CleanText(string? value)
    {
        return (value ?? "").Trim().Replace("\u2014", "-", StringComparison.Ordinal);
    }

    private static string CollapseWhitespace(string value)
    {
        return WhitespaceRegex.Replace(value, " ").Trim();
    }

    private static bool IsZero(double value)
    {
        return Math.Abs(value) < 0.0000001;
    }

    private static double Round1(double value)
    {
        if (!double.IsFinite(value))
        {
            return 0.0;
        }

        return Math.Round(value, 1, MidpointRounding.AwayFromZero);
    }

    private static string FormatValue(double value, bool percent)
    {
        double rounded = Round1(value);
        double nearest = Math.Round(rounded, 0, MidpointRounding.AwayFromZero);
        string text;
        if (Math.Abs(rounded - nearest) <= 0.05)
        {
            long integer = (long)nearest;
            text = integer.ToString(CultureInfo.InvariantCulture);
        }
        else
        {
            text = rounded.ToString("0.#", CultureInfo.InvariantCulture);
        }

        return percent ? text + "%" : text;
    }

    private static string FormatDelta(double roundedDiff, bool percent)
    {
        if (roundedDiff > 0)
        {
            return "+" + FormatSignedAbs(roundedDiff, percent);
        }

        if (roundedDiff < 0)
        {
            return "-" + FormatSignedAbs(-roundedDiff, percent);
        }

        return percent ? "0%" : "0";
    }

    private static string FormatSignedAbs(double value, bool percent)
    {
        string text = value.ToString("0.#", CultureInfo.InvariantCulture);
        return percent ? text + "%" : text;
    }

    private enum StatAggregation
    {
        Sum,
        Single,
        DamageAverage,
    }

    private sealed record StatRow(string Label, Regex Pattern, bool Percent, StatAggregation Aggregation);

    private sealed class ParsedTooltip
    {
        public static readonly ParsedTooltip Empty = new();

        public double[] Values { get; } = new double[StatRows.Length];

        public bool[] Present { get; } = new bool[StatRows.Length];

        public List<string> Mods { get; } = [];

        public int? ItemLevel { get; set; }

        public int? Quality { get; set; }
    }
}
