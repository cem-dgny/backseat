using System.Text;
using Backseat.Core.Contracts;
using Backseat.Core.Memory;

namespace Backseat.Core.Poe2;

/// <summary>
/// Builds the compact per-turn PoE2 clipboard context: slot-matched equipped
/// items from Character State, unmet requirement markers, and the comparison
/// and crafting-rule reminder for the current item turn.
/// </summary>
public static class Poe2ItemPromptContext
{
    public const int MaxEquippedReferenceChars = 1800;
    public const int MaxNameChars = 80;
    public const int MaxRequirementChars = 160;

    public const string ComparisonRules =
        "Rules: compare each candidate with its equipped slot and the current stage target mods. "
        + "Before a vendor or keep verdict, evaluate crafting and currency upside: open affixes "
        + "(Augment, Regal, Exalt, Essences), item level and base, quality, and Artificer's Orb "
        + "sockets with runes; say what upgrades would make it beat the equipped item and whether "
        + "that is worth the currency. When several items are pasted, rank every candidate in one "
        + "compact line each (upgrade, sidegrade, or cannot equip) and check unmet Strength, "
        + "Dexterity, or Intelligence requirement markers before dismissing any of them. On jewels "
        + "and uniques, call out high-value secondary mods such as Shock Duration, projectile "
        + "damage, and regeneration-burst or recoup conversions. Before recommending a support gem, check "
        + "its Strength, Dexterity, or Intelligence requirement against the player's stats and "
        + "offer a requirement-safe fallback when blocked.";

    public sealed record Candidate(
        ParsedPoe2Item Item,
        string RawText,
        IReadOnlyList<string> AllowedSlots,
        string RequirementNote);

    public static string Build(
        IReadOnlyList<string>? clipboardItems,
        IReadOnlyList<GearSlotInfo>? equippedSlots)
    {
        if (clipboardItems is null || clipboardItems.Count == 0)
        {
            return "";
        }

        var candidates = new List<Candidate>();
        bool hasGem = false;
        foreach (string clip in clipboardItems)
        {
            if (string.IsNullOrWhiteSpace(clip))
            {
                continue;
            }

            if (PoE2ItemParser.TryParse(clip, out ParsedPoe2Item? item) && item is not null)
            {
                candidates.Add(new Candidate(
                    item,
                    clip,
                    ItemParser.AllowedSlotsForItem(item),
                    ExtractUnmetRequirement(clip)));
            }
            else if (LooksLikeGemItem(clip))
            {
                hasGem = true;
            }
        }

        if (candidates.Count == 0 && !hasGem)
        {
            return "";
        }

        var slotMatches = new Dictionary<string, GearSlotInfo>(StringComparer.Ordinal);
        var lines = new List<string>();
        foreach (Candidate candidate in candidates)
        {
            List<GearSlotInfo> matched = FindEquippedForSlots(equippedSlots, candidate.AllowedSlots);
            foreach (GearSlotInfo slot in matched)
            {
                slotMatches[slot.Slot] = slot;
            }

            var line = new StringBuilder();
            line.Append("- ")
                .Append(SanitizeInline(candidate.Item.Name, MaxNameChars))
                .Append(" (")
                .Append(candidate.AllowedSlots.Count > 1
                    ? string.Join(" / ", candidate.AllowedSlots)
                    : candidate.Item.Slot)
                .Append("): ");
            if (matched.Count > 0)
            {
                line.Append("equipped ")
                    .Append(string.Join(" / ", matched.Select(slot =>
                        $"{slot.Slot} = {SanitizeInline(slot.Name.Length > 0 ? slot.Name : slot.Slot, MaxNameChars)}")));
            }
            else
            {
                line.Append("no equipped item recorded for ")
                    .Append(candidate.AllowedSlots.Count > 1
                        ? string.Join(" or ", candidate.AllowedSlots)
                        : candidate.Item.Slot);
            }

            if (candidate.RequirementNote.Length > 0)
            {
                line.Append(" [")
                    .Append(candidate.RequirementNote)
                    .Append(']');
            }

            lines.Add(line.ToString());
        }

        var builder = new StringBuilder();
        builder.AppendLine("[EQUIPPED ITEM COMPARISON: slot-matched gear from Character State]");
        builder.Append("Clipboard items: ")
            .Append(candidates.Count.ToString(System.Globalization.CultureInfo.InvariantCulture))
            .AppendLine(candidates.Count == 1 ? " candidate" : " candidates");
        foreach (string line in lines)
        {
            builder.AppendLine(line);
        }

        if (hasGem)
        {
            builder.AppendLine(
                "Clipboard gem: before recommending a support gem, check its Strength, Dexterity, "
                + "or Intelligence requirement against the player's stats and offer a "
                + "requirement-safe fallback when blocked.");
        }

        foreach (GearSlotInfo slot in OrderSlots(slotMatches.Values))
        {
            string label = SanitizeInline(slot.Name.Length > 0 ? slot.Name : slot.Slot, MaxNameChars);
            string raw = MemoryDefenseFilter.Shared.SanitizeForPromptBlock(
                slot.RawText,
                MaxEquippedReferenceChars);
            if (raw.Length == 0)
            {
                continue;
            }

            builder.Append("Equipped ")
                .Append(slot.Slot)
                .Append(" (")
                .Append(label)
                .AppendLine("):");
            builder.AppendLine("<<<");
            builder.AppendLine(raw);
            builder.AppendLine(">>>");
        }

        builder.AppendLine(ComparisonRules);
        builder.Append("[/EQUIPPED ITEM COMPARISON]");
        return builder.ToString();
    }

    private static List<GearSlotInfo> FindEquippedForSlots(
        IReadOnlyList<GearSlotInfo>? equippedSlots,
        IReadOnlyList<string> allowedSlots)
    {
        var result = new List<GearSlotInfo>();
        if (equippedSlots is null || equippedSlots.Count == 0)
        {
            return result;
        }

        foreach (string allowed in allowedSlots)
        {
            foreach (GearSlotInfo slot in equippedSlots)
            {
                if (slot.Occupied
                    && !string.IsNullOrWhiteSpace(slot.RawText)
                    && string.Equals(slot.Slot, allowed, StringComparison.Ordinal))
                {
                    result.Add(slot);
                    break;
                }
            }
        }

        return result;
    }

    private static IEnumerable<GearSlotInfo> OrderSlots(IEnumerable<GearSlotInfo> slots)
    {
        var bySlot = new Dictionary<string, GearSlotInfo>(StringComparer.Ordinal);
        foreach (GearSlotInfo slot in slots)
        {
            bySlot.TryAdd(slot.Slot, slot);
        }

        foreach (string ordered in ItemParser.SlotOrder)
        {
            if (bySlot.Remove(ordered, out GearSlotInfo? slot))
            {
                yield return slot;
            }
        }

        foreach (GearSlotInfo remaining in bySlot.Values.OrderBy(slot => slot.Slot, StringComparer.Ordinal))
        {
            yield return remaining;
        }
    }

    private static string ExtractUnmetRequirement(string rawText)
    {
        var parts = new List<string>();
        foreach (string rawLine in rawText.Replace("\r\n", "\n", StringComparison.Ordinal).Split('\n'))
        {
            string trimmed = rawLine.Trim();
            if (trimmed.Contains("unmet", StringComparison.OrdinalIgnoreCase))
            {
                string safe = SanitizeInline(trimmed, MaxRequirementChars);
                if (safe.Length > 0)
                {
                    parts.Add(safe);
                }
            }
        }

        return string.Join(", ", parts);
    }

    private static bool LooksLikeGemItem(string clip)
    {
        foreach (string rawLine in clip.Replace("\r\n", "\n", StringComparison.Ordinal).Split('\n'))
        {
            string trimmed = rawLine.Trim();
            if (!trimmed.StartsWith("Item Class:", StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            string itemClass = trimmed["Item Class:".Length..].Trim();
            return itemClass.Contains("Support Gem", StringComparison.OrdinalIgnoreCase)
                || itemClass.Contains("Skill Gem", StringComparison.OrdinalIgnoreCase)
                || itemClass.Contains("Spirit Gem", StringComparison.OrdinalIgnoreCase);
        }

        return false;
    }

    private static string SanitizeInline(string? text, int maxChars)
    {
        if (string.IsNullOrWhiteSpace(text))
        {
            return "";
        }

        string safe = MemoryDefenseFilter.Shared.SanitizeForPromptBlock(text, maxChars);
        if (safe.Length == 0)
        {
            return "";
        }

        return string.Join(
            ' ',
            safe.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));
    }
}
