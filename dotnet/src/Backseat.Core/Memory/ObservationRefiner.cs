using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;
using Backseat.Core.Contracts;

namespace Backseat.Core.Memory;

/// <summary>
/// Stable change-kind labels recorded by <see cref="ObservationRefiner"/>.
/// </summary>
public static class RefinementChangeKinds
{
    public const string DuplicateRemoved = "duplicate_removed";

    public const string NearDuplicateMerged = "near_duplicate_merged";

    public const string Superseded = "superseded";

    public const string Archived = "archived";
}

/// <summary>
/// One auditable mutation performed (or planned) by a refinement pass.
/// </summary>
public sealed record RefinementChange(
    string Kind,
    MemoryFactLine? Before,
    MemoryFactLine? After,
    string Reason,
    string? ArchivePath = null);

/// <summary>
/// Summary returned by <see cref="ObservationRefiner.Preview"/> and
/// <see cref="ObservationRefiner.Refine(MemoryFileStore, HistoryStore, int?, DateOnly?, string?, string)"/>.
/// </summary>
public sealed record MemoryRefinementReport(
    int OriginalCount,
    int KeptCount,
    int MergedDuplicateCount,
    int SupersededCount,
    int ArchivedCount,
    IReadOnlyList<RefinementChange> Changes,
    bool Applied);

/// <summary>
/// Deterministic plan including the kept facts and archive payload that would
/// be written by a refinement pass.
/// </summary>
public sealed record MemoryRefinementPlan(
    MemoryRefinementReport Report,
    IReadOnlyList<MemoryFactLine> KeptFacts,
    IReadOnlyList<MemoryFactLine> ArchivedFacts,
    string SerializedFacts);

/// <summary>
/// Deterministic, zero-LLM observation deduplicator and staleness pruner for
/// per-game memory facts. Preview performs a dry run with zero disk writes;
/// Refine commits the pruned facts and any archived journal lines through
/// <see cref="HistoryStore"/> so the player can inspect or undo the pass.
/// </summary>
public sealed class ObservationRefiner
{
    public const int DefaultMaxActiveFacts = 60;
    public const double NearDuplicateJaccardThreshold = 0.80;
    public const string PinnedPrefix = "[PIN]";

    private static readonly TimeSpan RegexTimeout = TimeSpan.FromMilliseconds(250);

    private static readonly Regex LeadingDateRegex = new(
        @"\A[ \t]*(?:[-*][ \t]+)?(?:\[[ \t]*\d{4}-\d{2}-\d{2}[ \t]*\]|\d{4}-\d{2}-\d{2})[ \t]*[:.\-]?[ \t]*",
        RegexOptions.Compiled | RegexOptions.CultureInvariant,
        RegexTimeout);

    private static readonly Regex LeadingBulletRegex = new(
        @"\A[ \t]*[-*][ \t]+",
        RegexOptions.Compiled | RegexOptions.CultureInvariant,
        RegexTimeout);

    private static readonly Regex KeyedPrefixRegex = new(
        @"\A(?<key>current[ \t]+build|zone|resistances?|(?:act[ \t]+\d+[ \t]+)?resistances?|(?:act[ \t]+\d+[ \t]+)?rings?|ring[ \t]+[12])[ \t]*:[ \t]*(?<value>.+)\z",
        RegexOptions.Compiled | RegexOptions.CultureInvariant | RegexOptions.IgnoreCase,
        RegexTimeout);

    private static readonly Regex BossTargetPrefixRegex = new(
        @"\A(?:(?:current|active|next|target|main|primary)[ \t]+boss(?:[ \t]+target)?|boss[ \t]+target)[ \t]*[:=\-][ \t]*(?<value>.+)\z",
        RegexOptions.Compiled | RegexOptions.CultureInvariant | RegexOptions.IgnoreCase,
        RegexTimeout);

    private static readonly Regex BossTargetIsRegex = new(
        @"\A(?:(?:current|active|next|target|main|primary)[ \t]+boss(?:[ \t]+target)?|boss[ \t]+target)[ \t]+is[ \t]+(?<value>.+)\z",
        RegexOptions.Compiled | RegexOptions.CultureInvariant | RegexOptions.IgnoreCase,
        RegexTimeout);

    private static readonly Regex BossColonCueRegex = new(
        @"\A(?:act[ \t]+\d+[ \t]+)?boss(?:[ \t]+target)?[ \t]*[:=\-][ \t]*(?<value>.+)\z",
        RegexOptions.Compiled | RegexOptions.CultureInvariant | RegexOptions.IgnoreCase,
        RegexTimeout);

    private static readonly Regex BossActIsRegex = new(
        @"\Aact[ \t]+\d+[ \t]+boss(?:[ \t]+target)?[ \t]+is[ \t]+(?<value>.+)\z",
        RegexOptions.Compiled | RegexOptions.CultureInvariant | RegexOptions.IgnoreCase,
        RegexTimeout);

    private static readonly Regex BossTargetingNextRegex = new(
        @"\A(?:currently[ \t]+|now[ \t]+)?targeting[ \t]+(?<value>.+?)[ \t]+next\b[.!?]*\z",
        RegexOptions.Compiled | RegexOptions.CultureInvariant | RegexOptions.IgnoreCase,
        RegexTimeout);

    private static readonly Regex BossTargetGoalRegex = new(
        @"\A(?:(?:my|our|the|current|active|new|next|main|primary|long[ \t-]?term)[ \t]+)*goal[ \t]*(?:[:=\-][ \t]*|\bis[ \t]+(?:now[ \t]+)?(?:to[ \t]+)?)(?:beat|beating|defeat|defeating|kill|killing|fight|fighting)[ \t]+(?<value>.+)\z",
        RegexOptions.Compiled | RegexOptions.CultureInvariant | RegexOptions.IgnoreCase,
        RegexTimeout);

    private static readonly Regex BossTargetProgressRegex = new(
        @"\A(?:(?:currently|now|still)[ \t]+)?(?:(?:working|stuck)[ \t]+on|moving[ \t]+on[ \t]+to)[ \t]+(?<value>.+)\z",
        RegexOptions.Compiled | RegexOptions.CultureInvariant | RegexOptions.IgnoreCase,
        RegexTimeout);

    private static readonly Regex ProgressTargetLeadVerbRegex = new(
        @"\A(?:(?:beat|beating|defeat|defeating|kill|killing|fight|fighting)[ \t]+)?(?<target>.+)\z",
        RegexOptions.Compiled | RegexOptions.CultureInvariant | RegexOptions.IgnoreCase,
        RegexTimeout);

    private static readonly Regex ProgressTargetDeterminerRegex = new(
        @"\A(?:(?:the|a|an|my|our|this|that)[ \t]+)+",
        RegexOptions.Compiled | RegexOptions.CultureInvariant | RegexOptions.IgnoreCase,
        RegexTimeout);

    private static readonly Regex NonBossObjectiveHeadRegex = new(
        @"\A(?:(?:the|a|an|my|our|his|her|their|this|that|next|current|new|all|any|some)[ \t]+)*(?:trials?|maps?|atlas|campaigns?|quests?|objectives?|monoliths?|echoes?|timelines?|dungeons?|delves?|raids?|waves?|floors?|rounds?|acts?|zones?|areas?|rooms?|waypoints?|currency|gear|builds?|levels?|ascendanc(?:y|ies)|crafting|farming|farms?|trading|saving|getting|gearing|leveling|levelling|unlocking|clearing|completing|capping|fixing|building|improving|reaching|doing|handling|mechanics?|monsters?|mobs?|enemies?|dps|defen[cs]es?|resistances?|skills?|spells?|passives?|auras?|items?|loot|game|endgame)\b",
        RegexOptions.Compiled | RegexOptions.CultureInvariant | RegexOptions.IgnoreCase,
        RegexTimeout);

    private static readonly Regex NonBossProgressDetailRegex = new(
        @"\b(?:builds?|gears?|trees?|skills?|spells?|passives?|defen[cs]es?|resistances?|dps|class(?:es)?|master(?:y|ies)|ascendanc(?:y|ies)|levels?|loot|items?|flasks?|gems?|supports?|auras?|crafting|farming|currency|maps?|trials?|campaigns?|monsters?|mobs?|enemies?|mechanics?)\b",
        RegexOptions.Compiled | RegexOptions.CultureInvariant | RegexOptions.IgnoreCase,
        RegexTimeout);

    private static readonly Regex BossWordRegex = new(
        @"\bboss(?:es)?\b",
        RegexOptions.Compiled | RegexOptions.CultureInvariant | RegexOptions.IgnoreCase,
        RegexTimeout);

    private static readonly Regex LevelPrefixRegex = new(
        @"\A(?:currently\s+(?:at|in)\s+|now\s+(?:at\s+)?)?(?:player\s+|character\s+|char\s+)?(?:level|lvl)\s*[:=#\-]?\s*(?<value>\d{1,3})\b",
        RegexOptions.Compiled | RegexOptions.CultureInvariant | RegexOptions.IgnoreCase,
        RegexTimeout);

    private static readonly Regex ActPrefixRegex = new(
        @"\A(?:currently\s+(?:at|in)\s+|now\s+in\s+|reached\s+)?act\s*(?<value>\d{1,2}|(?:i{1,3}|iv|v|vi{0,3}|ix|x))\b",
        RegexOptions.Compiled | RegexOptions.CultureInvariant | RegexOptions.IgnoreCase,
        RegexTimeout);

    private static readonly Regex LeadingPinTagRegex = new(
        @"\A(?:\[(?:pin|pinned)\]|pin:)\s*",
        RegexOptions.Compiled | RegexOptions.CultureInvariant | RegexOptions.IgnoreCase,
        RegexTimeout);

    private static readonly Regex NumberKeyRegex = new(
        @"(?<!\d)[+-]?\d+(?:\.\d+)?%?",
        RegexOptions.Compiled | RegexOptions.CultureInvariant,
        RegexTimeout);

    private static readonly Regex PunctuationRegex = new(
        @"[^\p{L}\p{Nd}]+",
        RegexOptions.Compiled | RegexOptions.CultureInvariant,
        RegexTimeout);

    private static readonly Regex TrailingPunctuationRegex = new(
        @"[.,;:!?]+\z",
        RegexOptions.Compiled | RegexOptions.CultureInvariant,
        RegexTimeout);

    private static readonly Regex MultiWhitespaceRegex = new(
        @"\s+",
        RegexOptions.Compiled | RegexOptions.CultureInvariant,
        RegexTimeout);

    private static readonly (string Name, Dictionary<string, string> Map)[] DiscriminatorGroups =
    [
        (
            "element",
            new Dictionary<string, string>(StringComparer.Ordinal)
            {
                ["fire"] = "fire",
                ["cold"] = "cold",
                ["lightning"] = "lightning",
                ["chaos"] = "chaos",
                ["physical"] = "physical",
                ["phys"] = "physical",
            }
        ),
        (
            "attribute",
            new Dictionary<string, string>(StringComparer.Ordinal)
            {
                ["strength"] = "strength",
                ["str"] = "strength",
                ["dexterity"] = "dexterity",
                ["dex"] = "dexterity",
                ["intelligence"] = "intelligence",
                ["int"] = "intelligence",
            }
        ),
        (
            "defense",
            new Dictionary<string, string>(StringComparer.Ordinal)
            {
                ["life"] = "life",
                ["health"] = "life",
                ["mana"] = "mana",
                ["spirit"] = "spirit",
                ["armour"] = "armour",
                ["armor"] = "armour",
                ["armours"] = "armour",
                ["armors"] = "armour",
                ["evasion"] = "evasion",
                ["energy"] = "energy_shield",
                ["es"] = "energy_shield",
            }
        ),
        (
            "slot",
            new Dictionary<string, string>(StringComparer.Ordinal)
            {
                ["helmet"] = "helmet",
                ["helm"] = "helmet",
                ["helmets"] = "helmet",
                ["body"] = "body_armour",
                ["chest"] = "body_armour",
                ["chests"] = "body_armour",
                ["gloves"] = "gloves",
                ["glove"] = "gloves",
                ["boots"] = "boots",
                ["boot"] = "boots",
                ["belt"] = "belt",
                ["belts"] = "belt",
                ["amulet"] = "amulet",
                ["amulets"] = "amulet",
                ["ring"] = "ring",
                ["rings"] = "ring",
                ["weapon"] = "weapon",
                ["weapons"] = "weapon",
                ["wand"] = "wand",
                ["wands"] = "wand",
                ["staff"] = "staff",
                ["staves"] = "staff",
                ["bow"] = "bow",
                ["bows"] = "bow",
                ["shield"] = "shield",
                ["shields"] = "shield",
                ["quiver"] = "quiver",
                ["quivers"] = "quiver",
                ["flask"] = "flask",
                ["flasks"] = "flask",
            }
        ),
        (
            "damage",
            new Dictionary<string, string>(StringComparer.Ordinal)
            {
                ["dot"] = "dot",
                ["dots"] = "dot",
                ["hit"] = "hit",
                ["hits"] = "hit",
                ["poison"] = "poison",
                ["poisons"] = "poison",
                ["bleed"] = "bleed",
                ["bleeds"] = "bleed",
                ["ignite"] = "ignite",
                ["ignites"] = "ignite",
                ["freeze"] = "freeze",
                ["freezes"] = "freeze",
                ["shock"] = "shock",
                ["shocks"] = "shock",
            }
        ),
    ];

    private static readonly HashSet<string> StopWords = new(StringComparer.Ordinal)
    {
        "a", "an", "the", "and", "or", "but", "of", "to", "in", "on", "at", "for",
        "with", "is", "are", "was", "were", "be", "been", "being", "it", "its",
        "this", "that", "these", "those", "as", "by", "from", "into", "over",
        "under", "about", "i", "we", "you", "they", "he", "she", "his", "her",
        "their", "our", "my", "me", "them", "us", "do", "does", "did", "have",
        "has", "had", "will", "would", "can", "could", "should", "may", "might",
        "just", "very", "so", "than", "then", "there", "here", "when", "where",
        "which", "who", "whom", "whose", "not", "no", "yes",
    };

    private readonly Func<DateTimeOffset> _utcNow;
    private readonly int _defaultMaxActiveFacts;

    public ObservationRefiner(
        Func<DateTimeOffset>? utcNow = null,
        int maxActiveFacts = DefaultMaxActiveFacts)
    {
        if (maxActiveFacts < 0)
        {
            throw new ArgumentOutOfRangeException(nameof(maxActiveFacts), "Active fact cap must not be negative.");
        }

        _utcNow = utcNow ?? (() => DateTimeOffset.UtcNow);
        _defaultMaxActiveFacts = maxActiveFacts;
    }

    /// <summary>
    /// Builds the deterministic refinement plan without touching disk.
    /// </summary>
    public MemoryRefinementPlan BuildPlan(
        IReadOnlyList<MemoryFactLine> facts,
        int? maxActiveFacts = null,
        DateOnly? today = null)
    {
        ArgumentNullException.ThrowIfNull(facts);
        int cap = maxActiveFacts ?? _defaultMaxActiveFacts;
        if (cap < 0)
        {
            throw new ArgumentOutOfRangeException(nameof(maxActiveFacts), "Active fact cap must not be negative.");
        }

        DateOnly effectiveToday = today ?? DateOnly.FromDateTime(_utcNow().UtcDateTime);
        List<FactItem> items = CreateFactItems(facts);

        var changes = new List<RefinementChange>();
        int originalCount = items.Count;
        int mergedDuplicateCount = 0;
        int supersededCount = 0;
        int archivedCount = 0;

        var active = new List<FactItem>(items);

        // 1. Exact and normalized duplicate removal (keeps newest occurrence).
        RemoveExactDuplicates(active, changes, ref mergedDuplicateCount);

        // 2. Keyed state prefixes superseded by the latest dated entry per key.
        SupersedeKeyedPrefixes(active, changes, ref supersededCount);

        // 3. Active boss-target updates superseded by the latest dated target.
        SupersedeBossTargets(active, changes, ref supersededCount);

        // 4. Monotonic level and act progression supersession.
        SupersedeMonotonic(active, changes, ref supersededCount);

        // 5. Near-duplicate token Jaccard merging.
        List<FactItem> kept = MergeNearDuplicates(active, changes, ref mergedDuplicateCount);

        // 6. Active-fact budget cap with archive of the oldest non-pinned lines.
        List<FactItem> ordered = kept
            .OrderByDescending(item => item.Fact.Date, StringComparer.Ordinal)
            .ThenBy(item => item.Index)
            .ToList();
        var archivedItems = new List<FactItem>();
        string archivePath = $"journal/{effectiveToday.ToString("yyyy-MM", CultureInfo.InvariantCulture)}.md";
        while (ordered.Count > cap)
        {
            int archiveIndex = -1;
            for (int index = ordered.Count - 1; index >= 0; index--)
            {
                if (!ordered[index].IsPinned)
                {
                    archiveIndex = index;
                    break;
                }
            }

            if (archiveIndex < 0)
            {
                break;
            }

            FactItem overflow = ordered[archiveIndex];
            ordered.RemoveAt(archiveIndex);
            archivedItems.Add(overflow);
            archivedCount++;
            changes.Add(new RefinementChange(
                RefinementChangeKinds.Archived,
                overflow.Fact,
                null,
                $"Archived to journal note for {effectiveToday.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture)} because the active fact budget is {cap.ToString(CultureInfo.InvariantCulture)}.",
                archivePath));
        }

        List<MemoryFactLine> keptFacts = ordered.Select(item => item.Fact).ToList();
        List<MemoryFactLine> archivedFacts = archivedItems.Select(item => item.Fact).ToList();
        string serialized = MemoryFileStore.SerializeFacts(keptFacts);
        var report = new MemoryRefinementReport(
            originalCount,
            keptFacts.Count,
            mergedDuplicateCount,
            supersededCount,
            archivedCount,
            changes,
            Applied: false);
        return new MemoryRefinementPlan(report, keptFacts, archivedFacts, serialized);
    }

    /// <summary>
    /// Builds the lightweight in-place cleanup plan used when storing a new
    /// durable memory line: exact and near-duplicate merging plus keyed-prefix
    /// supersession (for example Act resistance or ring notes), without
    /// touching monotonic progression or boss targets owned by session refine.
    /// </summary>
    public MemoryRefinementPlan BuildAddPlan(IReadOnlyList<MemoryFactLine> facts)
    {
        ArgumentNullException.ThrowIfNull(facts);
        List<FactItem> items = CreateFactItems(facts);
        var changes = new List<RefinementChange>();
        int mergedDuplicateCount = 0;
        int supersededCount = 0;
        var active = new List<FactItem>(items);

        RemoveExactDuplicates(active, changes, ref mergedDuplicateCount);
        SupersedeKeyedPrefixes(active, changes, ref supersededCount);
        List<FactItem> kept = MergeNearDuplicates(active, changes, ref mergedDuplicateCount);

        List<MemoryFactLine> keptFacts = kept.Select(item => item.Fact).ToList();
        string serialized = MemoryFileStore.SerializeFacts(keptFacts);
        var report = new MemoryRefinementReport(
            items.Count,
            keptFacts.Count,
            mergedDuplicateCount,
            supersededCount,
            ArchivedCount: 0,
            changes,
            Applied: false);
        return new MemoryRefinementPlan(report, keptFacts, [], serialized);
    }

    private static List<FactItem> CreateFactItems(IReadOnlyList<MemoryFactLine> facts)
    {
        var items = new List<FactItem>(facts.Count);
        for (int index = 0; index < facts.Count; index++)
        {
            MemoryFactLine fact = facts[index];
            if (fact is null || string.IsNullOrWhiteSpace(fact.Text))
            {
                continue;
            }

            items.Add(FactItem.Create(fact, index));
        }

        return items;
    }

    private static void RemoveExactDuplicates(
        List<FactItem> active,
        List<RefinementChange> changes,
        ref int mergedDuplicateCount)
    {
        var groups = new Dictionary<string, List<FactItem>>(StringComparer.Ordinal);
        foreach (FactItem item in active)
        {
            if (!groups.TryGetValue(item.ExactKey, out List<FactItem>? group))
            {
                group = [];
                groups[item.ExactKey] = group;
            }

            group.Add(item);
        }

        var removed = new HashSet<FactItem>();
        foreach (List<FactItem> group in groups.Values)
        {
            if (group.Count < 2)
            {
                continue;
            }

            List<FactItem> pinned = group.Where(item => item.IsPinned).ToList();
            if (pinned.Count > 0)
            {
                FactItem anchor = PickNewest(pinned);
                foreach (FactItem loser in group)
                {
                    if (loser.IsPinned)
                    {
                        continue;
                    }

                    removed.Add(loser);
                    mergedDuplicateCount++;
                    changes.Add(new RefinementChange(
                        RefinementChangeKinds.DuplicateRemoved,
                        loser.Fact,
                        anchor.Fact,
                        "Exact normalized duplicate of a pinned memory line removed."));
                }

                continue;
            }

            FactItem winner = PickNewest(group);
            foreach (FactItem loser in group)
            {
                if (ReferenceEquals(loser, winner))
                {
                    continue;
                }

                removed.Add(loser);
                mergedDuplicateCount++;
                changes.Add(new RefinementChange(
                    RefinementChangeKinds.DuplicateRemoved,
                    loser.Fact,
                    winner.Fact,
                    "Exact normalized duplicate removed in favor of the newest occurrence."));
            }
        }

        active.RemoveAll(removed.Contains);
    }

    /// <summary>
    /// Dry-run refinement over raw facts. Performs no disk writes.
    /// </summary>
    public MemoryRefinementReport Preview(
        IReadOnlyList<MemoryFactLine> facts,
        int? maxActiveFacts = null,
        DateOnly? today = null) =>
        BuildPlan(facts, maxActiveFacts, today).Report;

    /// <summary>
    /// Dry-run refinement reading the profile's current MEMORY.md. Performs no
    /// disk writes.
    /// </summary>
    public MemoryRefinementReport Preview(
        MemoryFileStore store,
        int? maxActiveFacts = null,
        DateOnly? today = null)
    {
        ArgumentNullException.ThrowIfNull(store);
        return Preview(store.ReadFacts(), maxActiveFacts, today);
    }

    /// <summary>
    /// Dry-run refinement over an <see cref="IMemoryService"/> profile without
    /// writing to disk.
    /// </summary>
    public MemoryRefinementReport Preview(
        IMemoryService memory,
        string profileKey,
        int? maxActiveFacts = null,
        DateOnly? today = null)
    {
        ArgumentNullException.ThrowIfNull(memory);
        return Preview(memory.GetMemoryFacts(profileKey), maxActiveFacts, today);
    }

    /// <summary>
    /// Applies deterministic active-state supersession to facts before they are
    /// injected into a prompt or brief, without modifying durable storage. This
    /// keeps stale active targets (for example an older boss goal) out of the
    /// model context even when both old and replacement lines exist on disk.
    /// </summary>
    public static IReadOnlyList<MemoryFactLine> RefineForPrompt(IReadOnlyList<MemoryFactLine>? facts)
    {
        if (facts is null || facts.Count == 0)
        {
            return [];
        }

        try
        {
            return new ObservationRefiner().BuildPlan(facts, int.MaxValue).KeptFacts;
        }
        catch (RegexMatchTimeoutException)
        {
            return facts;
        }
    }

    /// <summary>
    /// Applies the deterministic refinement atomically through
    /// <paramref name="history"/> (which writes via <see cref="Backseat.Core.Storage.AtomicFileStore"/>)
    /// and records a reversible history entry. Any archived overflow lines are
    /// appended to the dated monthly journal file in the same history commit.
    /// The supplied history must have a configured "memory" role.
    /// </summary>
    public MemoryRefinementReport Refine(
        MemoryFileStore store,
        HistoryStore history,
        int? maxActiveFacts = null,
        DateOnly? today = null,
        string? reason = null,
        string origin = "agent")
    {
        ArgumentNullException.ThrowIfNull(store);
        ArgumentNullException.ThrowIfNull(history);
        DateOnly effectiveToday = today ?? DateOnly.FromDateTime(_utcNow().UtcDateTime);
        MemoryRefinementPlan plan = BuildPlan(store.ReadFacts(), maxActiveFacts, effectiveToday);
        if (plan.Report.Changes.Count == 0)
        {
            return plan.Report;
        }

        var updates = new Dictionary<string, string?>(StringComparer.Ordinal)
        {
            ["memory"] = plan.SerializedFacts,
        };
        var kinds = new List<string> { "memory" };

        if (plan.ArchivedFacts.Count > 0)
        {
            string month = effectiveToday.ToString("yyyy-MM", CultureInfo.InvariantCulture);
            string role = "memory_journal:" + month;
            string archiveLinePrefix = $"- {effectiveToday.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture)} Archived memory";
            string existing = store.ReadJournalRaw(month) ?? "";
            var builder = new StringBuilder(existing);
            foreach (MemoryFactLine archived in plan.ArchivedFacts)
            {
                if (builder.Length > 0 && builder[^1] != '\n')
                {
                    builder.Append('\n');
                }

                MemoryDefenseResult defense = MemoryDefenseFilter.Shared.SanitizeFact(archived.Text);
                string archivedText = defense.Accepted
                    ? defense.SanitizedText
                    : "[blocked by memory defense filter]";
                builder.Append(archiveLinePrefix)
                    .Append(" (")
                    .Append(archived.Date)
                    .Append("): ")
                    .Append(archivedText)
                    .Append('\n');
            }

            string updatedJournal = builder.ToString();
            ValidateJournalArchiveCaps(updatedJournal, month);
            history.RegisterFileAdapter(role, new MemoryJournalHistoryFileAdapter(store, month));
            updates[role] = updatedJournal;
            kinds.Add("memory_journal");
        }

        string summary =
            $"Refined memory: kept {plan.Report.KeptCount.ToString(CultureInfo.InvariantCulture)} of {plan.Report.OriginalCount.ToString(CultureInfo.InvariantCulture)}, "
            + $"merged {plan.Report.MergedDuplicateCount.ToString(CultureInfo.InvariantCulture)} duplicate(s), "
            + $"superseded {plan.Report.SupersededCount.ToString(CultureInfo.InvariantCulture)}, "
            + $"archived {plan.Report.ArchivedCount.ToString(CultureInfo.InvariantCulture)}";
        history.Commit(
            updates,
            new HistoryCommitMeta
            {
                Origin = origin,
                Kinds = kinds,
                Summary = summary,
                Reason = reason ?? "observation refinement",
                Ops = [],
            });
        return plan.Report with { Applied = true };
    }

    /// <summary>
    /// Applies refinement for a profile owned by <see cref="MemoryService"/>,
    /// committing through the profile's history store.
    /// </summary>
    public MemoryRefinementReport Refine(
        MemoryService service,
        string profileKey,
        int? maxActiveFacts = null,
        DateOnly? today = null,
        string? reason = null)
    {
        ArgumentNullException.ThrowIfNull(service);
        return service.RefineMemory(profileKey, maxActiveFacts, today, reason);
    }

    /// <summary>
    /// Normalized comparison key: strips leading ISO date stamps, bullets,
    /// whitespace, case, and trailing sentence punctuation.
    /// </summary>
    public static string NormalizeFactKey(string? text)
    {
        if (string.IsNullOrWhiteSpace(text))
        {
            return "";
        }

        try
        {
            string display = Normalization.NormalizeText(text);
            while (true)
            {
                string stripped = LeadingDateRegex.Replace(display, "", 1).Trim();
                if (stripped.Length == display.Length)
                {
                    break;
                }

                display = stripped;
            }

            display = LeadingBulletRegex.Replace(display, "", 1).Trim();
            for (int pass = 0; pass < 4; pass++)
            {
                string strippedPin = LeadingPinTagRegex.Replace(display, "", 1).TrimStart();
                if (strippedPin.Length == display.Length)
                {
                    break;
                }

                display = strippedPin;
            }

            string key = Normalization.CaseFold(display);
            key = MultiWhitespaceRegex.Replace(key, " ");
            key = TrailingPunctuationRegex.Replace(key, "");
            return key.Trim();
        }
        catch (RegexMatchTimeoutException)
        {
            return Normalization.CaseFold(Normalization.NormalizeText(text)).Trim();
        }
    }

    internal static string StripLeadingDate(string text)
    {
        try
        {
            string display = Normalization.NormalizeText(text);
            while (true)
            {
                string stripped = LeadingDateRegex.Replace(display, "", 1).Trim();
                if (stripped.Length == display.Length)
                {
                    display = stripped;
                    break;
                }

                display = stripped;
            }

            for (int pass = 0; pass < 4; pass++)
            {
                string strippedPin = LeadingPinTagRegex.Replace(display, "", 1).TrimStart();
                if (strippedPin.Length == display.Length)
                {
                    break;
                }

                display = strippedPin;
            }

            return display;
        }
        catch (RegexMatchTimeoutException)
        {
            return Normalization.NormalizeText(text);
        }
    }

    internal static string StripLeadingStateTag(string text)
    {
        string display = StripLeadingDate(text);
        try
        {
            for (int pass = 0; pass < 4; pass++)
            {
                string stripped = LeadingPinTagRegex.Replace(display, "", 1).TrimStart();
                if (stripped.Length == display.Length)
                {
                    break;
                }

                display = stripped;
            }
        }
        catch (RegexMatchTimeoutException)
        {
            return display;
        }

        return display;
    }

    internal static IReadOnlyList<string> Tokenize(string normalizedKey)
    {
        string withoutPunctuation = PunctuationRegex.Replace(normalizedKey, " ");
        string[] rawTokens = withoutPunctuation.Split(
            (char[]?)null,
            StringSplitOptions.RemoveEmptyEntries);
        var tokens = new List<string>(rawTokens.Length);
        foreach (string token in rawTokens)
        {
            if (!StopWords.Contains(token))
            {
                tokens.Add(token);
            }
        }

        if (tokens.Count == 0)
        {
            tokens.AddRange(rawTokens);
        }

        return tokens;
    }

    internal static bool IsPinned(string text)
    {
        if (string.IsNullOrWhiteSpace(text))
        {
            return false;
        }

        string trimmed;
        try
        {
            string display = Normalization.NormalizeText(text);
            while (true)
            {
                string stripped = LeadingDateRegex.Replace(display, "", 1).TrimStart();
                if (stripped.Length == display.Length)
                {
                    break;
                }

                display = stripped;
            }

            trimmed = LeadingBulletRegex.Replace(display, "", 1).TrimStart();
        }
        catch (RegexMatchTimeoutException)
        {
            trimmed = text.TrimStart();
        }

        return trimmed.StartsWith("[PIN]", StringComparison.OrdinalIgnoreCase)
            || trimmed.StartsWith("[PINNED]", StringComparison.OrdinalIgnoreCase)
            || trimmed.StartsWith("PIN:", StringComparison.OrdinalIgnoreCase);
    }

    private static void SupersedeKeyedPrefixes(
        List<FactItem> active,
        List<RefinementChange> changes,
        ref int supersededCount)
    {
        var groups = new Dictionary<string, List<(FactItem Item, string Key)>>(StringComparer.OrdinalIgnoreCase);
        foreach (FactItem item in active)
        {
            string display;
            Match match;
            try
            {
                display = StripLeadingDate(item.Fact.Text);
                match = KeyedPrefixRegex.Match(display);
            }
            catch (RegexMatchTimeoutException)
            {
                continue;
            }

            if (!match.Success)
            {
                continue;
            }

            string key = match.Groups["key"].Value;
            try
            {
                key = MultiWhitespaceRegex.Replace(key.Trim(), " ").ToLowerInvariant();
            }
            catch (RegexMatchTimeoutException)
            {
                continue;
            }

            if (!groups.TryGetValue(key, out List<(FactItem Item, string Key)>? group))
            {
                group = [];
                groups[key] = group;
            }

            group.Add((item, display));
        }

        var removed = new HashSet<FactItem>();
        foreach (KeyValuePair<string, List<(FactItem Item, string Key)>> pair in groups)
        {
            if (pair.Value.Count < 2)
            {
                continue;
            }

            FactItem winner = PickLatest(pair.Value.Select(entry => entry.Item));
            foreach ((FactItem item, _) in pair.Value)
            {
                if (ReferenceEquals(item, winner) || item.IsPinned)
                {
                    continue;
                }

                removed.Add(item);
                supersededCount++;
                changes.Add(new RefinementChange(
                    RefinementChangeKinds.Superseded,
                    item.Fact,
                    winner.Fact,
                    $"Superseded by the latest dated '{pair.Key}' entry."));
            }
        }

        active.RemoveAll(removed.Contains);
    }

    private static void SupersedeBossTargets(
        List<FactItem> active,
        List<RefinementChange> changes,
        ref int supersededCount)
    {
        var targets = new List<FactItem>();
        foreach (FactItem item in active)
        {
            if (item.IsPinned)
            {
                continue;
            }

            bool isTarget;
            try
            {
                string display = LeadingBulletRegex.Replace(StripLeadingDate(item.Fact.Text), "", 1).Trim();
                isTarget = TryMatchBossTarget(display);
            }
            catch (RegexMatchTimeoutException)
            {
                continue;
            }

            if (isTarget)
            {
                targets.Add(item);
            }
        }

        if (targets.Count < 2)
        {
            return;
        }

        FactItem winner = PickLatest(targets);
        var removed = new HashSet<FactItem>();
        foreach (FactItem item in targets)
        {
            if (ReferenceEquals(item, winner) || item.IsPinned)
            {
                continue;
            }

            removed.Add(item);
            supersededCount++;
            changes.Add(new RefinementChange(
                RefinementChangeKinds.Superseded,
                item.Fact,
                winner.Fact,
                "Superseded by the latest boss target entry."));
        }

        active.RemoveAll(removed.Contains);
    }

    private static bool TryMatchBossTarget(string display)
    {
        try
        {
            if (TryMatchBossTargetRegex(BossTargetPrefixRegex, display, out _)
                || TryMatchBossTargetRegex(BossColonCueRegex, display, out _))
            {
                return true;
            }

            if (TryMatchBossTargetRegex(BossTargetingNextRegex, display, out string nextValue))
            {
                return !IsNonBossObjective(nextValue);
            }

            if (TryMatchBossTargetRegex(BossTargetIsRegex, display, out string isValue))
            {
                return !IsNonBossObjective(isValue) && LooksLikeNamedTarget(isValue);
            }

            if (TryMatchBossTargetRegex(BossActIsRegex, display, out string actIsValue))
            {
                return !IsNonBossObjective(actIsValue) && LooksLikeNamedTarget(actIsValue);
            }

            if (TryMatchBossTargetRegex(BossTargetGoalRegex, display, out string goalValue))
            {
                return !IsNonBossObjective(goalValue);
            }

            if (TryMatchBossTargetRegex(BossTargetProgressRegex, display, out string progressValue))
            {
                if (BossWordRegex.IsMatch(progressValue))
                {
                    return true;
                }

                if (IsNonBossObjective(progressValue))
                {
                    return false;
                }

                return LooksLikeCapitalizedProgressTarget(progressValue);
            }

            return false;
        }
        catch (RegexMatchTimeoutException)
        {
            return false;
        }
    }

    private static bool TryMatchBossTargetRegex(Regex regex, string display, out string value)
    {
        Match match = regex.Match(display);
        value = match.Success && match.Groups["value"].Success
            ? match.Groups["value"].Value
            : "";
        return match.Success;
    }

    private static bool LooksLikeNamedTarget(string value)
    {
        string candidate = value.Trim();
        if (candidate.Length == 0)
        {
            return false;
        }

        Match verb = ProgressTargetLeadVerbRegex.Match(candidate);
        if (verb.Success)
        {
            candidate = verb.Groups["target"].Value.Trim();
        }

        string stripped = ProgressTargetDeterminerRegex.Replace(candidate, "", 1).TrimStart();
        if (stripped.Length > 0)
        {
            candidate = stripped;
        }

        if (IsNonBossObjective(candidate))
        {
            return false;
        }

        return IsCapitalizedToken(candidate);
    }

    private static bool LooksLikeCapitalizedProgressTarget(string value)
    {
        string candidate = value.Trim();
        if (candidate.Length == 0)
        {
            return false;
        }

        Match verb = ProgressTargetLeadVerbRegex.Match(candidate);
        if (verb.Success)
        {
            candidate = verb.Groups["target"].Value.Trim();
        }

        if (candidate.Length == 0
            || NonBossProgressDetailRegex.IsMatch(candidate)
            || IsNonBossObjective(candidate)
            || !char.IsUpper(candidate[0]))
        {
            return false;
        }

        return IsCapitalizedToken(candidate);
    }

    private static bool IsCapitalizedToken(string candidate)
    {
        if (candidate.Length == 0 || !char.IsUpper(candidate[0]))
        {
            return false;
        }

        int length = 0;
        while (length < candidate.Length)
        {
            char current = candidate[length];
            if (char.IsLetter(current) || char.IsDigit(current) || current is '\'' or '-')
            {
                length++;
                continue;
            }

            break;
        }

        if (length == 0)
        {
            return false;
        }

        string firstToken = candidate[..length];
        if (firstToken.Length > 1 && !firstToken.Any(char.IsLower))
        {
            return false;
        }

        return true;
    }

    private static bool IsNonBossObjective(string value)
    {
        try
        {
            if (!NonBossObjectiveHeadRegex.IsMatch(value))
            {
                return false;
            }

            // Goals that explicitly mention a boss (for example "Act 2 boss")
            // remain active boss targets even when they start with a location.
            return !BossWordRegex.IsMatch(value);
        }
        catch (RegexMatchTimeoutException)
        {
            return true;
        }
    }

    private static void SupersedeMonotonic(
        List<FactItem> active,
        List<RefinementChange> changes,
        ref int supersededCount)
    {
        SupersedeStatePrefix(
            active,
            changes,
            ref supersededCount,
            LevelPrefixRegex,
            "level",
            static match => int.TryParse(
                match.Groups["value"].Value,
                NumberStyles.None,
                CultureInfo.InvariantCulture,
                out int value)
                ? value
                : (int?)null);

        SupersedeStatePrefix(
            active,
            changes,
            ref supersededCount,
            ActPrefixRegex,
            "act",
            static match => ParseActValue(match.Groups["value"].Value));
    }

    private static void SupersedeStatePrefix(
        List<FactItem> active,
        List<RefinementChange> changes,
        ref int supersededCount,
        Regex regex,
        string label,
        Func<Match, int?> parse)
    {
        var states = new List<(FactItem Item, int Value, string Shape)>();
        foreach (FactItem item in active)
        {
            string display;
            Match match;
            try
            {
                display = StripLeadingStateTag(item.Fact.Text);
                match = regex.Match(display);
            }
            catch (RegexMatchTimeoutException)
            {
                continue;
            }

            if (!match.Success)
            {
                continue;
            }

            int? value = parse(match);
            if (value is null)
            {
                continue;
            }

            try
            {
                string suffix = display[match.Length..];
                string shape = MultiWhitespaceRegex.Replace(
                    NormalizeFactKey(label + " #" + suffix),
                    " ");
                states.Add((item, value.Value, shape));
            }
            catch (RegexMatchTimeoutException)
            {
                // Fail safe: do not supersede when regex evaluation times out.
            }
        }

        var groups = new Dictionary<string, List<(FactItem Item, int Value)>>(StringComparer.Ordinal);
        foreach ((FactItem item, int value, string shape) in states)
        {
            if (!groups.TryGetValue(shape, out List<(FactItem Item, int Value)>? group))
            {
                group = [];
                groups[shape] = group;
            }

            group.Add((item, value));
        }

        var removed = new HashSet<FactItem>();
        foreach (List<(FactItem Item, int Value)> group in groups.Values)
        {
            if (group.Count < 2)
            {
                continue;
            }

            int maxValue = group.Max(entry => entry.Value);
            FactItem winner = PickLatest(group.Where(entry => entry.Value == maxValue).Select(entry => entry.Item));
            foreach ((FactItem item, int value) in group)
            {
                if (ReferenceEquals(item, winner) || value >= maxValue || item.IsPinned)
                {
                    continue;
                }

                removed.Add(item);
                supersededCount++;
                changes.Add(new RefinementChange(
                    RefinementChangeKinds.Superseded,
                    item.Fact,
                    winner.Fact,
                    $"Superseded by higher {label} progress ({maxValue.ToString(CultureInfo.InvariantCulture)})."));
            }
        }

        active.RemoveAll(removed.Contains);
    }

    private static List<FactItem> MergeNearDuplicates(
        List<FactItem> active,
        List<RefinementChange> changes,
        ref int mergedDuplicateCount)
    {
        List<FactItem> ordered = active
            .OrderByDescending(item => item.Fact.Date, StringComparer.Ordinal)
            .ThenByDescending(item => item.Index)
            .ToList();
        var kept = new List<FactItem>(ordered.Count);
        foreach (FactItem candidate in ordered)
        {
            int duplicateIndex = -1;
            double bestSimilarity = 0;
            for (int index = 0; index < kept.Count; index++)
            {
                if (candidate.IsPinned
                    || kept[index].IsPinned
                    || HasConflictingDiscriminators(candidate, kept[index]))
                {
                    continue;
                }

                double similarity = JaccardSimilarity(candidate.TokenSet, kept[index].TokenSet);
                if (similarity >= NearDuplicateJaccardThreshold
                    && SharesKeyTerm(candidate.TokenSet, kept[index].TokenSet)
                    && similarity > bestSimilarity)
                {
                    bestSimilarity = similarity;
                    duplicateIndex = index;
                }
            }

            if (duplicateIndex < 0)
            {
                kept.Add(candidate);
                continue;
            }

            FactItem existing = kept[duplicateIndex];
            FactItem winner;
            FactItem loser;
            if (candidate.Fact.Date.CompareTo(existing.Fact.Date) > 0)
            {
                winner = candidate;
                loser = existing;
                kept[duplicateIndex] = candidate;
            }
            else if (string.Equals(candidate.Fact.Date, existing.Fact.Date, StringComparison.Ordinal)
                     && IsRicher(candidate, existing))
            {
                winner = candidate;
                loser = existing;
                kept[duplicateIndex] = candidate;
            }
            else
            {
                winner = existing;
                loser = candidate;
            }

            mergedDuplicateCount++;
            changes.Add(new RefinementChange(
                RefinementChangeKinds.NearDuplicateMerged,
                loser.Fact,
                winner.Fact,
                $"Near-duplicate (Jaccard {bestSimilarity.ToString("0.00", CultureInfo.InvariantCulture)}) merged into the richer/newer line."));
        }

        return kept;
    }

    private static bool IsRicher(FactItem left, FactItem right)
    {
        if (left.TokenSet.Count != right.TokenSet.Count)
        {
            return left.TokenSet.Count > right.TokenSet.Count;
        }

        if (left.Fact.Text.Length != right.Fact.Text.Length)
        {
            return left.Fact.Text.Length > right.Fact.Text.Length;
        }

        return left.Index > right.Index;
    }

    private static double JaccardSimilarity(HashSet<string> left, HashSet<string> right)
    {
        if (left.Count == 0 || right.Count == 0)
        {
            return 0;
        }

        int intersection = 0;
        foreach (string token in left)
        {
            if (right.Contains(token))
            {
                intersection++;
            }
        }

        int union = left.Count + right.Count - intersection;
        return union == 0 ? 0 : (double)intersection / union;
    }

    private static bool SharesKeyTerm(HashSet<string> left, HashSet<string> right)
    {
        foreach (string token in left)
        {
            if (right.Contains(token) && token.Length >= 3)
            {
                return true;
            }
        }

        return false;
    }

    private static bool HasConflictingDiscriminators(FactItem left, FactItem right)
    {
        if (!left.NumberKeys.SequenceEqual(right.NumberKeys, StringComparer.Ordinal))
        {
            return true;
        }

        for (int index = 0; index < DiscriminatorGroups.Length; index++)
        {
            if (!left.DiscriminatorKeys[index].SequenceEqual(
                    right.DiscriminatorKeys[index],
                    StringComparer.Ordinal))
            {
                return true;
            }
        }

        return false;
    }

    private static FactItem PickNewest(IReadOnlyList<FactItem> items)
    {
        FactItem winner = items[0];
        for (int index = 1; index < items.Count; index++)
        {
            FactItem candidate = items[index];
            int dateCompare = string.CompareOrdinal(candidate.Fact.Date, winner.Fact.Date);
            if (dateCompare > 0 || (dateCompare == 0 && candidate.Index > winner.Index))
            {
                winner = candidate;
            }
        }

        return winner;
    }

    private static FactItem PickLatest(IEnumerable<FactItem> items)
    {
        FactItem? winner = null;
        foreach (FactItem candidate in items)
        {
            if (winner is null)
            {
                winner = candidate;
                continue;
            }

            int dateCompare = string.CompareOrdinal(candidate.Fact.Date, winner.Fact.Date);
            if (dateCompare > 0 || (dateCompare == 0 && candidate.Index > winner.Index))
            {
                winner = candidate;
            }
        }

        return winner!;
    }

    private static int? ParseActValue(string raw)
    {
        if (int.TryParse(raw, NumberStyles.None, CultureInfo.InvariantCulture, out int numeric))
        {
            return numeric > 0 ? numeric : null;
        }

        string upper = raw.ToUpperInvariant();
        int total = 0;
        int previous = 0;
        foreach (char ch in upper.Reverse())
        {
            int value = ch switch
            {
                'I' => 1,
                'V' => 5,
                'X' => 10,
                _ => 0,
            };
            if (value == 0)
            {
                return null;
            }

            if (value < previous)
            {
                total -= value;
            }
            else
            {
                total += value;
                previous = value;
            }
        }

        if (total <= 0 || total > 10)
        {
            return null;
        }

        string canonical = total switch
        {
            1 => "I",
            2 => "II",
            3 => "III",
            4 => "IV",
            5 => "V",
            6 => "VI",
            7 => "VII",
            8 => "VIII",
            9 => "IX",
            10 => "X",
            _ => "",
        };
        return string.Equals(canonical, upper, StringComparison.Ordinal) ? total : null;
    }

    private static void ValidateJournalArchiveCaps(string content, string month)
    {
        string[] lines = content
            .Split('\n')
            .Select(line => line.Trim())
            .Where(line => line.Length > 0)
            .ToArray();
        if (lines.Length > MemoryGuardrails.MaxJournalEntriesPerMonth)
        {
            throw new MemoryOpError(
                MemoryErrorCodes.ValidationError,
                $"Journal {month} would exceed {MemoryGuardrails.MaxJournalEntriesPerMonth} entries during archive.",
                hint: "Trim older journal notes before refining memory.");
        }

        if (Encoding.UTF8.GetByteCount(content) > MemoryGuardrails.MaxJournalBytes)
        {
            throw new MemoryOpError(
                MemoryErrorCodes.ValidationError,
                $"Journal {month} would exceed the {MemoryGuardrails.MaxJournalBytes} byte limit during archive.",
                hint: "Trim older journal notes before refining memory.");
        }
    }

    internal sealed class MemoryJournalHistoryFileAdapter : IHistoryFileAdapter
    {
        private readonly MemoryFileStore _store;
        private readonly string _month;

        public MemoryJournalHistoryFileAdapter(MemoryFileStore store, string month)
        {
            _store = store;
            _month = month;
        }

        public string SnapshotFileName => $"mem-journal-{_month}.md";

        public string? ReadFile() => _store.ReadJournalRaw(_month);

        public void WriteFile(string? content) => _store.WriteJournalRaw(_month, content);
    }

    private sealed class FactItem
    {
        private FactItem(
            MemoryFactLine fact,
            int index,
            string exactKey,
            HashSet<string> tokenSet,
            bool isPinned,
            string[] numberKeys,
            string[][] discriminatorKeys)
        {
            Fact = fact;
            Index = index;
            ExactKey = exactKey;
            TokenSet = tokenSet;
            IsPinned = isPinned;
            NumberKeys = numberKeys;
            DiscriminatorKeys = discriminatorKeys;
        }

        public MemoryFactLine Fact { get; }

        public int Index { get; }

        public string ExactKey { get; }

        public HashSet<string> TokenSet { get; }

        public bool IsPinned { get; }

        public string[] NumberKeys { get; }

        public string[][] DiscriminatorKeys { get; }

        public static FactItem Create(MemoryFactLine fact, int index)
        {
            string key = NormalizeFactKey(fact.Text);
            var tokens = new HashSet<string>(
                Tokenize(key),
                StringComparer.Ordinal);
            string[] numberKeys = ExtractNumberKeys(key);
            var discriminatorKeys = new string[DiscriminatorGroups.Length][];
            for (int groupIndex = 0; groupIndex < DiscriminatorGroups.Length; groupIndex++)
            {
                Dictionary<string, string> map = DiscriminatorGroups[groupIndex].Map;
                var values = new HashSet<string>(StringComparer.Ordinal);
                foreach (string token in tokens)
                {
                    if (map.TryGetValue(token, out string? canonical))
                    {
                        values.Add(canonical);
                    }
                }

                discriminatorKeys[groupIndex] = values
                    .OrderBy(value => value, StringComparer.Ordinal)
                    .ToArray();
            }

            string text = fact.Text.Trim();
            var copy = new MemoryFactLine
            {
                Date = fact.Date,
                Text = text,
            };
            return new FactItem(
                copy,
                index,
                key,
                tokens,
                IsPinned(text),
                numberKeys,
                discriminatorKeys);
        }

        private static string[] ExtractNumberKeys(string normalizedKey)
        {
            try
            {
                return NumberKeyRegex.Matches(normalizedKey)
                    .Select(match => match.Value)
                    .OrderBy(value => value, StringComparer.Ordinal)
                    .ToArray();
            }
            catch (RegexMatchTimeoutException)
            {
                // Fail safe: use an unstable sentinel so near-duplicate merging
                // is blocked rather than risking a destructive numeric merge.
                return [$"__timeout__:{Guid.NewGuid():N}"];
            }
        }
    }
}
