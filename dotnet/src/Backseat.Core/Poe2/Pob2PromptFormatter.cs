using System.Globalization;
using System.Text.RegularExpressions;
using Backseat.Core.Memory;

namespace Backseat.Core.Poe2;

/// <summary>
/// Compact, deterministic prompt formatter for synced PoB2 build snapshots.
/// Always capped at <see cref="Pob2Limits.MaxPromptChars"/> characters.
/// </summary>
public static class Pob2PromptFormatter
{
    private const string ClearedNotice =
        "[POB2 BUILD SNAPSHOT CLEARED]\n"
        + "The user removed the synced Path of Building 2 snapshot. Do not assume prior PoB2 stats or gear.";

    private static readonly Regex PromptMarkerRegex = new(
        @"\[(/?[A-Z][A-Z0-9 _-]*)\]",
        RegexOptions.Compiled | RegexOptions.CultureInvariant);

    public static string FormatClearedNotice() => ClearedNotice;

    public static string Format(
        Pob2BuildSnapshot snapshot,
        DateTimeOffset? nowUtc = null,
        BuildSnapshotStaleness? staleness = null)
    {
        ArgumentNullException.ThrowIfNull(snapshot);
        DateTimeOffset now = nowUtc ?? DateTimeOffset.UtcNow;
        DateTimeOffset synced = snapshot.SyncedAtUtc == default ? now : snapshot.SyncedAtUtc;
        TimeSpan age = now - synced;
        if (age < TimeSpan.Zero)
        {
            age = TimeSpan.Zero;
        }

        bool stale = age > TimeSpan.FromHours(24);
        int totalGear = snapshot.Items?.Equipped?.Count ?? 0;
        int activeSkills = CountOrderedSkillGroups(snapshot).Count;
        int maxSkills = Math.Min(Pob2Limits.MaxSkillsInPrompt, activeSkills);
        int maxGear = totalGear;
        int modsCap = Pob2Limits.MaxModsPerItemInSnapshot;

        string rendered = Render(snapshot, now, age, stale, modsCap, maxGear, maxSkills, staleness);
        while (rendered.Length > Pob2Limits.MaxPromptChars)
        {
            if (modsCap > 0)
            {
                modsCap--;
            }
            else if (maxGear > 1)
            {
                maxGear--;
            }
            else if (maxSkills > 0)
            {
                maxSkills--;
            }
            else if (maxGear > 0)
            {
                maxGear--;
            }
            else
            {
                break;
            }

            rendered = Render(snapshot, now, age, stale, modsCap, maxGear, maxSkills, staleness);
        }

        if (rendered.Length > Pob2Limits.MaxPromptChars)
        {
            rendered = rendered[..Pob2Limits.MaxPromptChars];
        }

        return rendered;
    }

    private static string Render(
        Pob2BuildSnapshot snapshot,
        DateTimeOffset now,
        TimeSpan age,
        bool stale,
        int modsCap,
        int maxGear,
        int maxSkills,
        BuildSnapshotStaleness? staleness)
    {
        var lines = new List<string>
        {
            "[POB2 BUILD SNAPSHOT]",
        };

        string sourceLabel = SanitizeOrFallback(snapshot.SourceLabel, SafeFileName(snapshot.SourcePath), "PoB2");
        sourceLabel = Truncate(sourceLabel, 80);
        string syncedText = snapshot.SyncedAtUtc == default
            ? now.ToUniversalTime().ToString("yyyy-MM-dd HH:mm", CultureInfo.InvariantCulture) + " UTC"
            : snapshot.SyncedAtUtc.ToUniversalTime().ToString("yyyy-MM-dd HH:mm", CultureInfo.InvariantCulture) + " UTC";
        string sourceLine = $"Source: {sourceLabel} | Synced: {syncedText} ({FormatAge(age)})";
        if (stale)
        {
            int days = Math.Max(1, (int)Math.Floor(age.TotalDays));
            sourceLine += $" (stale: {days}d ago; ask user to re-sync if gear changed)";
        }

        lines.Add(sourceLine);
        if (staleness is { IsStale: true })
        {
            string marker = string.IsNullOrWhiteSpace(staleness.Marker)
                ? $"Stale - PoB2 Lv {staleness.Pob2Level?.ToString(CultureInfo.InvariantCulture) ?? "?"} vs Live Lv {staleness.LiveLevel?.ToString(CultureInfo.InvariantCulture) ?? "?"}"
                : staleness.Marker;
            lines.Add(
                $"Staleness: [{marker}] PoB2 snapshot is behind the live Client.txt level; treat it as Unsure and ask one short clarifying question before assuming a gem or passive changed.");
        }

        Pob2BuildInfo build = snapshot.Build ?? new Pob2BuildInfo();
        string ascend = Sanitize(build.AscendClassName, 60);
        string className = Sanitize(build.ClassName, 60);
        string displayClass = ascend.Length > 0
            ? ascend
            : className.Length > 0 ? className : "Unknown";
        lines.Add($"Class: {displayClass} (Lv {build.Level})");

        Pob2BuildStats stats = build.Stats ?? new Pob2BuildStats();
        var statParts = new List<string>();
        AddStat(statParts, "Life", stats.Life);
        AddStat(statParts, "ES", stats.EnergyShield);
        AddStat(statParts, "Mana", stats.Mana);
        AddStat(statParts, "Spirit", stats.Spirit);
        AddStat(statParts, "Armour", stats.Armour);
        AddStat(statParts, "Evasion", stats.Evasion);
        lines.Add("Stats: " + (statParts.Count > 0 ? string.Join(" | ", statParts) : "unknown"));

        var resistParts = new List<string>();
        AddPercent(resistParts, "Fire", stats.FireResist);
        AddPercent(resistParts, "Cold", stats.ColdResist);
        AddPercent(resistParts, "Light", stats.LightningResist);
        AddPercent(resistParts, "Chaos", stats.ChaosResist);
        if (stats.BlockChance is double block && block > 0)
        {
            resistParts.Add($"Block {FormatNumber(block)}%");
        }

        double? dps = stats.CombinedDps ?? stats.TotalDps ?? stats.FullDps;
        if (dps.HasValue)
        {
            resistParts.Add($"DPS: {FormatDps(dps.Value)}");
        }

        var attrParts = new List<string>();
        AddAttr(attrParts, "Str", stats.Str);
        AddAttr(attrParts, "Dex", stats.Dex);
        AddAttr(attrParts, "Int", stats.Int);
        if (attrParts.Count > 0)
        {
            resistParts.Add("Attrs: " + string.Join(" ", attrParts));
        }

        lines.Add("Resists: " + (resistParts.Count > 0 ? string.Join(" | ", resistParts) : "unknown"));

        List<Pob2SkillGroup> skillGroups = CountOrderedSkillGroups(snapshot);
        int activeSkillCount = Pob2ModelHelpers.CountEnabledSkillGroups(snapshot.Skills);
        lines.Add($"Skills ({activeSkillCount} active):");
        int renderedSkills = 0;
        foreach (Pob2SkillGroup group in skillGroups)
        {
            if (renderedSkills >= maxSkills)
            {
                break;
            }

            string? skillLine = RenderSkillGroup(group, build.MainSocketGroup);
            if (skillLine is null)
            {
                continue;
            }

            lines.Add(skillLine);
            renderedSkills++;
        }

        if (renderedSkills == 0)
        {
            lines.Add("- none");
        }

        IReadOnlyList<Pob2EquippedItem> equipped = snapshot.Items?.Equipped ?? [];
        lines.Add($"Equipped Gear ({equipped.Count} slots):");
        int renderedGear = 0;
        foreach (Pob2EquippedItem item in equipped)
        {
            if (renderedGear >= maxGear)
            {
                break;
            }

            lines.Add(RenderGearLine(item, modsCap));
            renderedGear++;
        }

        if (renderedGear == 0)
        {
            lines.Add("- none");
        }

        Pob2TreeSection tree = snapshot.Tree ?? new Pob2TreeSection();
        int allocated = tree.AllocatedNodeCount > 0
            ? tree.AllocatedNodeCount
            : tree.AllocatedNodeIds?.Count ?? 0;
        string treeVersion = Sanitize(tree.TreeVersion, 24);
        if (treeVersion.Length == 0)
        {
            treeVersion = "unknown";
        }

        string specTitle = Sanitize(tree.ActiveSpecTitle, 60);
        if (specTitle.Length == 0)
        {
            specTitle = "default";
        }

        int jewels = tree.JewelSocketCount;
        string jewelWord = jewels == 1 ? "jewel" : "jewels";
        lines.Add(
            $"Passives: {allocated} allocated (tree {treeVersion}, spec \"{specTitle}\", {jewels} {jewelWord}; node IDs only, do not invent keystone names)");

        string notes = Sanitize(snapshot.NotesExcerpt, 300);
        if (notes.Length > 0)
        {
            lines.Add($"Notes: {notes}");
        }

        lines.Add("Authority: Live Ctrl+C items and Client.txt zone/level override this snapshot if newer.");
        return string.Join("\n", lines);
    }

    private static string? RenderSkillGroup(Pob2SkillGroup group, int mainSocketGroup)
    {
        if (group is null || !group.Enabled)
        {
            return null;
        }

        Pob2GemInfo? primary = null;
        foreach (Pob2GemInfo gem in group.ActiveGems ?? [])
        {
            if (gem is not null && gem.Enabled)
            {
                primary = gem;
                break;
            }
        }

        if (primary is null)
        {
            return null;
        }

        string name = Sanitize(primary.Name, 80);
        if (name.Length == 0)
        {
            name = Sanitize(group.Label, 80);
        }

        if (name.Length == 0)
        {
            return null;
        }

        var builder = new System.Text.StringBuilder();
        builder.Append("- ");
        if (group.Index == mainSocketGroup)
        {
            builder.Append("[Main] ");
        }

        builder.Append(name);
        if (primary.Level > 0)
        {
            builder.Append(" Lv").Append(primary.Level.ToString(CultureInfo.InvariantCulture));
            if (primary.Quality > 0)
            {
                builder.Append('/').Append(primary.Quality.ToString(CultureInfo.InvariantCulture)).Append('q');
            }
        }
        else if (primary.Quality > 0)
        {
            builder.Append(' ').Append(primary.Quality.ToString(CultureInfo.InvariantCulture)).Append('q');
        }

        string slot = Sanitize(group.Slot, 32);
        if (slot.Length > 0)
        {
            builder.Append(" (").Append(slot).Append(')');
        }

        var supports = new List<string>();
        foreach (Pob2GemInfo support in group.SupportGems ?? [])
        {
            if (support is null || !support.Enabled)
            {
                continue;
            }

            string supportName = Sanitize(support.Name, 60);
            if (supportName.Length > 0 && !supports.Contains(supportName, StringComparer.Ordinal))
            {
                supports.Add(supportName);
            }
        }

        if (supports.Count > 0)
        {
            builder.Append(": ").Append(string.Join(", ", supports));
        }

        return builder.ToString();
    }

    private static string RenderGearLine(Pob2EquippedItem item, int modsCap)
    {
        string slot = Sanitize(item.Slot, 32);
        if (slot.Length == 0)
        {
            slot = "Slot";
        }

        string rarity = Sanitize(item.Rarity, 20);
        string name = Sanitize(item.Name, 80);
        string baseType = Sanitize(item.BaseType, 60);
        string title = name.Length > 0 ? name : baseType.Length > 0 ? baseType : Sanitize(item.ItemClass, 40);
        if (title.Length == 0)
        {
            title = "Item";
        }

        string inner;
        if (rarity.Length > 0 && baseType.Length > 0 && !string.Equals(rarity, baseType, StringComparison.Ordinal))
        {
            inner = $"{rarity} {baseType}";
        }
        else if (rarity.Length > 0)
        {
            inner = rarity;
        }
        else
        {
            inner = baseType;
        }

        var builder = new System.Text.StringBuilder();
        builder.Append("- ").Append(slot).Append(": ").Append(title);
        if (inner.Length > 0)
        {
            builder.Append(" (").Append(inner).Append(')');
        }

        if (modsCap > 0 && item.KeyMods is not null && item.KeyMods.Count > 0)
        {
            var mods = new List<string>();
            foreach (string mod in item.KeyMods)
            {
                if (mods.Count >= modsCap)
                {
                    break;
                }

                string cleaned = Sanitize(mod, 120);
                if (cleaned.Length > 0)
                {
                    mods.Add(cleaned);
                }
            }

            if (mods.Count > 0)
            {
                builder.Append(" [").Append(string.Join(", ", mods)).Append(']');
            }
        }

        return builder.ToString();
    }

    private static List<Pob2SkillGroup> CountOrderedSkillGroups(Pob2BuildSnapshot snapshot)
    {
        var ordered = new List<Pob2SkillGroup>();
        if (snapshot.Skills?.Groups is null)
        {
            return ordered;
        }

        int mainGroup = snapshot.Build?.MainSocketGroup ?? 1;
        Pob2SkillGroup? main = null;
        foreach (Pob2SkillGroup group in snapshot.Skills.Groups)
        {
            if (group is null || !group.Enabled)
            {
                continue;
            }

            if (group.Index == mainGroup)
            {
                main = group;
                continue;
            }

            ordered.Add(group);
        }

        if (main is not null)
        {
            ordered.Insert(0, main);
        }

        return ordered;
    }

    private static void AddStat(List<string> parts, string label, double? value)
    {
        if (value.HasValue)
        {
            parts.Add($"{label} {FormatNumber(value.Value)}");
        }
    }

    private static void AddPercent(List<string> parts, string label, double? value)
    {
        if (value.HasValue)
        {
            parts.Add($"{label} {FormatNumber(value.Value)}%");
        }
    }

    private static void AddAttr(List<string> parts, string label, double? value)
    {
        if (value.HasValue)
        {
            parts.Add($"{label} {FormatNumber(value.Value)}");
        }
    }

    private static string FormatNumber(double value)
    {
        double rounded = Math.Round(value);
        if (Math.Abs(value - rounded) < 0.05)
        {
            return ((long)Math.Round(rounded)).ToString(CultureInfo.InvariantCulture);
        }

        return value.ToString("0.#", CultureInfo.InvariantCulture);
    }

    private static string FormatDps(double value)
    {
        if (Math.Abs(value) >= 1000)
        {
            return (value / 1000.0).ToString("0.#", CultureInfo.InvariantCulture) + "k";
        }

        return FormatNumber(value);
    }

    private static string FormatAge(TimeSpan age)
    {
        if (age.TotalMinutes < 1)
        {
            return "just now";
        }

        if (age.TotalHours < 1)
        {
            return $"{(int)Math.Floor(age.TotalMinutes)}m ago";
        }

        if (age.TotalDays < 1)
        {
            return $"{(int)Math.Floor(age.TotalHours)}h ago";
        }

        return $"{(int)Math.Floor(age.TotalDays)}d ago";
    }

    private static string SanitizeOrFallback(string? value, string fallback, string defaultFallback)
    {
        string cleaned = Sanitize(value, 200);
        if (cleaned.Length > 0)
        {
            return cleaned;
        }

        cleaned = Sanitize(fallback, 200);
        return cleaned.Length > 0 ? cleaned : defaultFallback;
    }

    private static string SafeFileName(string? path)
    {
        if (string.IsNullOrWhiteSpace(path))
        {
            return "";
        }

        try
        {
            return Path.GetFileName(path) ?? "";
        }
        catch (ArgumentException)
        {
            return "";
        }
    }

    private static string Sanitize(string? value, int maxLength)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            return "";
        }

        string text = ItemParser.NormalizeLineEndings(value)
            .Replace("```", "'''", StringComparison.Ordinal);
        text = PromptMarkerRegex.Replace(text, "($1)");
        text = text.Replace('\n', ' ').Replace('\r', ' ').Replace('\t', ' ');
        text = string.Join(" ", text.Split(' ', StringSplitOptions.RemoveEmptyEntries));
        return Truncate(text, maxLength);
    }

    private static string Truncate(string value, int maxLength)
    {
        if (maxLength <= 0 || value.Length <= maxLength)
        {
            return value;
        }

        if (maxLength <= 3)
        {
            return value[..maxLength];
        }

        return value[..(maxLength - 3)].TrimEnd() + "...";
    }
}
