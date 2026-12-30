using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using Backseat.Core.Contracts;
using Backseat.Core.Storage;

namespace Backseat.Core.Memory;

/// <summary>
/// Optional async seam for polishing the deterministic playthrough brief with
/// an LLM. Implementations must never throw for recoverable failures; callers
/// still guard against exceptions, timeouts, and unsafe or over-budget output.
/// </summary>
public interface IPlaythroughBriefPolisher
{
    Task<string?> PolishAsync(string deterministicBrief, CancellationToken ct = default);
}

/// <summary>
/// Optional structured character and build inputs for the playthrough brief.
/// </summary>
public sealed record PlaythroughSnapshot
{
    public string? CharacterName { get; init; }

    public string? CharacterClass { get; init; }

    public int? Level { get; init; }

    public string? Zone { get; init; }

    public string? Act { get; init; }

    public string? BuildSummary { get; init; }

    public IReadOnlyList<string> ActiveGoals { get; init; } = [];
}

/// <summary>
/// Compiled playthrough brief output with provenance metadata used for display,
/// prompt injection, caching, and fallback diagnostics.
/// </summary>
public sealed record PlaythroughBriefResult
{
    public string Text { get; init; } = "";

    public string Brief => Text;

    public string SourceHash { get; init; } = "";

    public string GeneratedAt { get; init; } = "";

    public bool UsedPolisher { get; init; }

    public bool UsedFallback { get; init; }

    public bool HasPolisher { get; init; }

    public string? FallbackReason { get; init; }

    public int CharacterCount { get; init; }

    public bool CacheHit { get; init; }
}

/// <summary>
/// Hybrid playthrough brief compiler: a deterministic, token-bounded C# core
/// brief is always produced first, with an optional async LLM polish seam that
/// fails safe to the deterministic brief on any error, timeout, cancellation,
/// defense rejection, or budget overflow.
/// </summary>
public sealed class PlaythroughBriefCompiler
{
    public const int DefaultMaxChars = 1600;
    public const int RecentJournalDays = 3;
    public const int MaxRecentJournalEntries = 8;
    public const string BriefFileName = "brief.md";

    public const string CharacterSection = "Character & Progress";
    public const string BuildSection = "Active Build & Gear";
    public const string GoalsSection = "Current Goals";
    public const string RecentSection = "Recent Highlights";
    public const string NotesSection = "Important Notes";

    public static readonly TimeSpan DefaultPolisherTimeout = TimeSpan.FromSeconds(8);

    private const string BriefHeaderPrefix = "<!-- backseat:playthrough-brief ";
    private const string BriefHeaderSuffix = " -->";

    private static readonly JsonSerializerOptions BriefJsonOptions = new()
    {
        WriteIndented = false,
        Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
    };

    private static readonly Regex JournalLineRegex = new(
        @"\A- (\d{4}-\d{2}-\d{2}) (.+)\z",
        RegexOptions.Compiled | RegexOptions.CultureInvariant);

    private static readonly string[] GoalWords =
    [
        "goal", "goals", "want", "wants", "plan", "plans", "aim", "aims", "aiming",
        "need", "needs", "target", "targets", "upgrade", "upgrades",
    ];

    private static readonly string[] HighlightWords =
    [
        "defeated", "killed", "beat", "cleared", "completed", "unlocked", "found",
        "dropped", "obtained", "won", "finished", "downed", "discovered",
    ];

    private static readonly string[] BuildWords =
    [
        "build", "gear", "weapon", "weapons", "armor", "armour", "helmet", "gloves",
        "boots", "ring", "rings", "amulet", "belt", "wand", "wands", "staff",
        "bow", "quiver", "focus", "shield", "resistance", "resistances", "skill",
        "skills", "spell", "spells", "gem", "gems", "aura", "auras", "passive",
        "passives", "support", "supports", "unique", "uniques", "socket", "sockets",
        "rune", "runes", "craft", "crafting", "item", "items", "equipment", "flask",
        "flasks", "charm", "charms",
    ];

    private static readonly string[] ProgressWords =
    [
        "level", "levels", "lvl", "act", "character", "class", "ascendancy",
        "campaign", "progress", "waypoint", "zone", "reached", "leveling",
    ];

    private readonly MemoryDefenseFilter _defense;
    private readonly Func<DateTimeOffset> _utcNow;
    private readonly TimeSpan _polisherTimeout;
    private readonly IAtomicFileStore _fileStore;

    public PlaythroughBriefCompiler(
        MemoryDefenseFilter? defenseFilter = null,
        Func<DateTimeOffset>? utcNow = null,
        TimeSpan? polisherTimeout = null,
        IAtomicFileStore? fileStore = null)
    {
        _defense = defenseFilter ?? MemoryDefenseFilter.Shared;
        _utcNow = utcNow ?? (() => DateTimeOffset.UtcNow);
        TimeSpan timeout = polisherTimeout ?? DefaultPolisherTimeout;
        _polisherTimeout = timeout > TimeSpan.Zero ? timeout : DefaultPolisherTimeout;
        _fileStore = fileStore ?? new AtomicFileStore();
    }

    public TimeSpan PolisherTimeout => _polisherTimeout;

    /// <summary>
    /// Compiles the deterministic sectioned brief from already-loaded facts,
    /// optional recent journal entries, and optional structured snapshot data.
    /// Enforces the strict character budget at line boundaries.
    /// </summary>
    public string CompileDeterministic(
        IReadOnlyList<MemoryFactLine> facts,
        IReadOnlyList<MemoryFactLine>? recentJournalEntries = null,
        PlaythroughSnapshot? snapshot = null,
        int maxChars = DefaultMaxChars)
    {
        ArgumentNullException.ThrowIfNull(facts);
        ValidateMaxChars(maxChars);
        return CompileCore(facts, recentJournalEntries ?? [], snapshot, maxChars);
    }

    /// <summary>
    /// Reads the profile's MEMORY.md and recent journal entries (last 3 days
    /// bounded) and compiles the deterministic sectioned brief.
    /// </summary>
    public PlaythroughBriefResult CompileDeterministic(
        MemoryFileStore store,
        PlaythroughSnapshot? snapshot = null,
        DateOnly? today = null,
        int maxChars = DefaultMaxChars)
    {
        ArgumentNullException.ThrowIfNull(store);
        ValidateMaxChars(maxChars);
        DateOnly effectiveToday = today ?? CurrentDate();
        IReadOnlyList<MemoryFactLine> facts = store.ReadFacts();
        IReadOnlyList<MemoryFactLine> recent = ReadRecentJournalEntries(store, effectiveToday);
        string text = CompileCore(facts, recent, snapshot, maxChars);
        return new PlaythroughBriefResult
        {
            Text = text,
            SourceHash = ComputeSourceHashCore(facts, recent, snapshot, maxChars, hasPolisher: false),
            GeneratedAt = FormatNow(),
            CharacterCount = text.Length,
            HasPolisher = false,
        };
    }

    /// <summary>
    /// Hybrid compile from loaded facts: deterministic core first, then optional
    /// LLM polish with fail-safe fallback to the deterministic brief.
    /// </summary>
    public async Task<PlaythroughBriefResult> CompileAsync(
        IReadOnlyList<MemoryFactLine> facts,
        IReadOnlyList<MemoryFactLine>? recentJournalEntries = null,
        PlaythroughSnapshot? snapshot = null,
        IPlaythroughBriefPolisher? polisher = null,
        CancellationToken ct = default,
        int maxChars = DefaultMaxChars,
        TimeSpan? polisherTimeout = null)
    {
        ArgumentNullException.ThrowIfNull(facts);
        ValidateMaxChars(maxChars);
        IReadOnlyList<MemoryFactLine> recent = recentJournalEntries ?? [];
        string deterministic = CompileCore(facts, recent, snapshot, maxChars);
        bool hasPolisher = polisher is not null;
        string hash = ComputeSourceHashCore(facts, recent, snapshot, maxChars, hasPolisher);
        return await ApplyPolishAsync(
            deterministic,
            hash,
            polisher,
            ct,
            maxChars,
            polisherTimeout,
            hasPolisher).ConfigureAwait(false);
    }

    /// <summary>
    /// Hybrid compile reading the profile's MEMORY.md and recent journal entries.
    /// </summary>
    public async Task<PlaythroughBriefResult> CompileAsync(
        MemoryFileStore store,
        PlaythroughSnapshot? snapshot = null,
        IPlaythroughBriefPolisher? polisher = null,
        CancellationToken ct = default,
        DateOnly? today = null,
        int maxChars = DefaultMaxChars,
        TimeSpan? polisherTimeout = null)
    {
        ArgumentNullException.ThrowIfNull(store);
        ValidateMaxChars(maxChars);
        DateOnly effectiveToday = today ?? CurrentDate();
        IReadOnlyList<MemoryFactLine> facts = store.ReadFacts();
        IReadOnlyList<MemoryFactLine> recent = ReadRecentJournalEntries(store, effectiveToday);
        string deterministic = CompileCore(facts, recent, snapshot, maxChars);
        bool hasPolisher = polisher is not null;
        string hash = ComputeSourceHashCore(facts, recent, snapshot, maxChars, hasPolisher);
        return await ApplyPolishAsync(
            deterministic,
            hash,
            polisher,
            ct,
            maxChars,
            polisherTimeout,
            hasPolisher).ConfigureAwait(false);
    }

    /// <summary>
    /// Cache-aware hybrid compile: returns the stored brief when the source hash
    /// matches unchanged memory and snapshot inputs; otherwise compiles,
    /// saves, and returns a fresh brief.
    /// </summary>
    public async Task<PlaythroughBriefResult> CompileCachedAsync(
        MemoryFileStore store,
        PlaythroughSnapshot? snapshot = null,
        IPlaythroughBriefPolisher? polisher = null,
        CancellationToken ct = default,
        DateOnly? today = null,
        int maxChars = DefaultMaxChars,
        TimeSpan? polisherTimeout = null)
    {
        ArgumentNullException.ThrowIfNull(store);
        ValidateMaxChars(maxChars);
        DateOnly effectiveToday = today ?? CurrentDate();
        IReadOnlyList<MemoryFactLine> facts = store.ReadFacts();
        IReadOnlyList<MemoryFactLine> recent = ReadRecentJournalEntries(store, effectiveToday);
        bool hasPolisher = polisher is not null;
        string hash = ComputeSourceHashCore(facts, recent, snapshot, maxChars, hasPolisher);
        PlaythroughBriefResult? cached = LoadBrief(store);
        if (IsFreshBrief(cached, hash, maxChars))
        {
            return cached! with { CacheHit = true, CharacterCount = cached!.Text.Length };
        }

        string deterministic = CompileCore(facts, recent, snapshot, maxChars);
        PlaythroughBriefResult result = await ApplyPolishAsync(
            deterministic,
            hash,
            polisher,
            ct,
            maxChars,
            polisherTimeout,
            hasPolisher).ConfigureAwait(false);
        if (!result.UsedFallback)
        {
            SaveBrief(store, result);
        }

        return result with { CacheHit = false };
    }

    /// <summary>
    /// Loads the stored brief only when its source hash matches the current
    /// memory and snapshot inputs and the content is safe and within budget.
    /// </summary>
    public PlaythroughBriefResult? LoadCachedBrief(
        MemoryFileStore store,
        PlaythroughSnapshot? snapshot = null,
        DateOnly? today = null,
        int maxChars = DefaultMaxChars,
        bool hasPolisher = false)
    {
        ArgumentNullException.ThrowIfNull(store);
        ValidateMaxChars(maxChars);
        PlaythroughBriefResult? cached = LoadBrief(store);
        if (cached is null)
        {
            return null;
        }

        string hash = ComputeSourceHash(store, snapshot, today, maxChars, hasPolisher);
        return IsFreshBrief(cached, hash, maxChars)
            ? cached with { CacheHit = true, CharacterCount = cached.Text.Length }
            : null;
    }

    /// <summary>
    /// Loads facts, recent journal entries, and any cached brief once; returns
    /// the cached brief when fresh (preferring polished over deterministic) or
    /// compiles the deterministic brief immediately from the same snapshot.
    /// </summary>
    public PlaythroughBriefResult LoadCachedOrCompileDeterministic(
        MemoryFileStore store,
        PlaythroughSnapshot? snapshot = null,
        DateOnly? today = null,
        int maxChars = DefaultMaxChars)
    {
        ArgumentNullException.ThrowIfNull(store);
        ValidateMaxChars(maxChars);
        DateOnly effectiveToday = today ?? CurrentDate();
        IReadOnlyList<MemoryFactLine> facts = store.ReadFacts();
        IReadOnlyList<MemoryFactLine> recent = ReadRecentJournalEntries(store, effectiveToday);
        string deterministicHash = ComputeSourceHashCore(facts, recent, snapshot, maxChars, hasPolisher: false);
        PlaythroughBriefResult? cached = null;
        try
        {
            cached = LoadBrief(store);
        }
        catch (MemoryOpError)
        {
            // Fall through to deterministic compilation below.
        }

        if (cached is not null)
        {
            string polishedHash = ComputeSourceHashCore(facts, recent, snapshot, maxChars, hasPolisher: true);
            if (IsFreshBrief(cached, polishedHash, maxChars)
                || IsFreshBrief(cached, deterministicHash, maxChars))
            {
                return cached with { CacheHit = true, CharacterCount = cached.Text.Length };
            }
        }

        string text = CompileCore(facts, recent, snapshot, maxChars);
        return new PlaythroughBriefResult
        {
            Text = text,
            SourceHash = deterministicHash,
            GeneratedAt = FormatNow(),
            CharacterCount = text.Length,
            HasPolisher = false,
        };
    }

    /// <summary>
    /// True when a stored brief matches the current source hash, fits the
    /// budget, and passes basic injection screening.
    /// </summary>
    public bool IsBriefFresh(
        MemoryFileStore store,
        PlaythroughBriefResult? brief,
        PlaythroughSnapshot? snapshot = null,
        DateOnly? today = null,
        int maxChars = DefaultMaxChars,
        bool hasPolisher = false)
    {
        ArgumentNullException.ThrowIfNull(store);
        ValidateMaxChars(maxChars);
        if (brief is null)
        {
            return false;
        }

        string hash = ComputeSourceHash(store, snapshot, today, maxChars, hasPolisher);
        return IsFreshBrief(brief, hash, maxChars);
    }

    private static bool IsFreshBrief(
        PlaythroughBriefResult? brief,
        string currentHash,
        int maxChars)
    {
        if (brief is null || string.IsNullOrEmpty(brief.SourceHash))
        {
            return false;
        }

        return !brief.UsedFallback
            && string.Equals(brief.SourceHash, currentHash, StringComparison.Ordinal)
            && brief.Text.Length <= maxChars
            && !MemoryDefenseFilter.ContainsInjection(brief.Text);
    }

    /// <summary>
    /// Computes the stable SHA-256 source hash used for brief cache hits.
    /// </summary>
    public string ComputeSourceHash(
        MemoryFileStore store,
        PlaythroughSnapshot? snapshot = null,
        DateOnly? today = null,
        int maxChars = DefaultMaxChars,
        bool hasPolisher = false)
    {
        ArgumentNullException.ThrowIfNull(store);
        ValidateMaxChars(maxChars);
        DateOnly effectiveToday = today ?? CurrentDate();
        IReadOnlyList<MemoryFactLine> facts = store.ReadFacts();
        IReadOnlyList<MemoryFactLine> recent = ReadRecentJournalEntries(store, effectiveToday);
        return ComputeSourceHashCore(facts, recent, snapshot, maxChars, hasPolisher);
    }

    /// <summary>
    /// Resolves the confined brief.md path inside the profile memory directory.
    /// Rejects traversal and reparse-point escapes.
    /// </summary>
    public static string ResolveBriefPath(MemoryFileStore store)
    {
        ArgumentNullException.ThrowIfNull(store);
        string profileDirectory = Path.GetFullPath(store.ProfileDirectory)
            .TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
        string candidate = Path.GetFullPath(Path.Combine(profileDirectory, BriefFileName));
        string prefix = profileDirectory + Path.DirectorySeparatorChar;
        StringComparison comparison = OperatingSystem.IsWindows()
            ? StringComparison.OrdinalIgnoreCase
            : StringComparison.Ordinal;
        if (!candidate.StartsWith(prefix, comparison)
            || !string.Equals(Path.GetFileName(candidate), BriefFileName, StringComparison.Ordinal))
        {
            throw Normalization.ValidationError("brief", "must be confined to the profile memory directory");
        }

        EnsureNoReparsePointOnPath(profileDirectory);
        EnsureNoReparsePoint(candidate);
        return candidate;
    }

    /// <summary>
    /// Saves the brief and metadata atomically to memory/brief.md inside the
    /// profile's memory directory.
    /// </summary>
    public void SaveBrief(MemoryFileStore store, PlaythroughBriefResult brief)
    {
        ArgumentNullException.ThrowIfNull(store);
        ArgumentNullException.ThrowIfNull(brief);
        if (brief.Text.Length > MemoryDefenseFilter.MaxBriefChars)
        {
            throw Normalization.ValidationError(
                "brief",
                $"must be at most {MemoryDefenseFilter.MaxBriefChars} characters");
        }

        string path = ResolveBriefPath(store);
        string text = brief.Text;
        if (text.Length > 0)
        {
            MemoryDefenseResult defense = _defense.SanitizeText(
                text,
                maxChars: MemoryDefenseFilter.MaxBriefChars,
                allowNewlines: true);
            if (!defense.Accepted)
            {
                throw Normalization.ValidationError(
                    "brief",
                    defense.RejectionReason ?? "brief failed memory defense filtering");
            }

            text = defense.SanitizedText;
        }

        var metadata = new JsonObject
        {
            ["source_hash"] = brief.SourceHash,
            ["generated_at"] = string.IsNullOrEmpty(brief.GeneratedAt) ? FormatNow() : brief.GeneratedAt,
            ["used_polisher"] = brief.UsedPolisher,
            ["used_fallback"] = brief.UsedFallback,
            ["has_polisher"] = brief.HasPolisher,
            ["fallback_reason"] = brief.FallbackReason,
            ["character_count"] = text.Length,
        };
        string payload = BriefHeaderPrefix
            + metadata.ToJsonString(BriefJsonOptions)
            + BriefHeaderSuffix
            + "\n"
            + text;
        try
        {
            _fileStore.WriteText(path, payload);
        }
        catch (Exception ex) when (IsFileAccessException(ex))
        {
            throw new MemoryOpError(
                MemoryErrorCodes.IoError,
                $"Could not write playthrough brief: {ex.Message}");
        }
    }

    /// <summary>
    /// Loads the saved brief and metadata, or null when no valid brief exists.
    /// </summary>
    public PlaythroughBriefResult? LoadBrief(MemoryFileStore store)
    {
        ArgumentNullException.ThrowIfNull(store);
        string path = ResolveBriefPath(store);
        if (!File.Exists(path))
        {
            return null;
        }

        string raw;
        try
        {
            raw = File.ReadAllText(path, new UTF8Encoding(encoderShouldEmitUTF8Identifier: false));
        }
        catch (Exception ex) when (IsFileAccessException(ex))
        {
            throw new MemoryOpError(
                MemoryErrorCodes.IoError,
                $"Could not read playthrough brief: {ex.Message}");
        }

        PlaythroughBriefResult? parsed = ParseStoredBrief(raw);
        if (parsed is null)
        {
            return null;
        }

        if (parsed.Text.Length == 0)
        {
            return parsed;
        }

        MemoryDefenseResult defense = _defense.SanitizeText(
            parsed.Text,
            maxChars: MemoryDefenseFilter.MaxBriefChars,
            allowNewlines: true);
        if (!defense.Accepted)
        {
            return null;
        }

        string sanitized = defense.SanitizedText;
        return parsed with
        {
            Text = sanitized,
            CharacterCount = sanitized.Length,
        };
    }

    private async Task<PlaythroughBriefResult> ApplyPolishAsync(
        string deterministic,
        string sourceHash,
        IPlaythroughBriefPolisher? polisher,
        CancellationToken ct,
        int maxChars,
        TimeSpan? polisherTimeout,
        bool hasPolisher)
    {
        string generatedAt = FormatNow();
        if (polisher is null)
        {
            return new PlaythroughBriefResult
            {
                Text = deterministic,
                SourceHash = sourceHash,
                GeneratedAt = generatedAt,
                CharacterCount = deterministic.Length,
                HasPolisher = false,
            };
        }

        ct.ThrowIfCancellationRequested();
        TimeSpan timeout = polisherTimeout is { } requested && requested > TimeSpan.Zero
            ? requested
            : _polisherTimeout;
        string? fallbackReason = null;
        string? polishedText = null;
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(ct);
        linked.CancelAfter(timeout);
        try
        {
            Task<string?> task = polisher.PolishAsync(deterministic, linked.Token);
            _ = task.ContinueWith(
                static t => _ = t.Exception,
                TaskContinuationOptions.OnlyOnFaulted | TaskContinuationOptions.ExecuteSynchronously);
            string? raw = await task.WaitAsync(timeout, ct).ConfigureAwait(false);
            if (ct.IsCancellationRequested)
            {
                ct.ThrowIfCancellationRequested();
            }

            if (string.IsNullOrWhiteSpace(raw))
            {
                fallbackReason = "polisher returned empty output";
            }
            else
            {
                MemoryDefenseResult defense = _defense.SanitizeText(
                    raw,
                    maxChars: MemoryDefenseFilter.MaxBriefChars,
                    allowNewlines: true);
                if (!defense.Accepted)
                {
                    fallbackReason = defense.RejectionReason ?? "polisher output failed defense filtering";
                }
                else
                {
                    string candidate = defense.SanitizedText.Trim();
                    if (string.IsNullOrWhiteSpace(candidate))
                    {
                        fallbackReason = "polisher returned empty output";
                    }
                    else if (Normalization.RuneLength(candidate) > maxChars || candidate.Length > maxChars)
                    {
                        fallbackReason = $"polisher output exceeded the {maxChars.ToString(CultureInfo.InvariantCulture)} character brief budget";
                    }
                    else
                    {
                        polishedText = candidate;
                    }
                }
            }
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch (OperationCanceledException)
        {
            fallbackReason = $"polisher timed out after {timeout.TotalMilliseconds.ToString("0", CultureInfo.InvariantCulture)} ms";
        }
        catch (TimeoutException)
        {
            fallbackReason = $"polisher timed out after {timeout.TotalMilliseconds.ToString("0", CultureInfo.InvariantCulture)} ms";
        }
        catch (Exception ex)
        {
            fallbackReason = $"polisher failed: {ex.Message}";
        }

        if (polishedText is not null)
        {
            return new PlaythroughBriefResult
            {
                Text = polishedText,
                SourceHash = sourceHash,
                GeneratedAt = generatedAt,
                UsedPolisher = true,
                UsedFallback = false,
                HasPolisher = hasPolisher,
                CharacterCount = polishedText.Length,
            };
        }

        return new PlaythroughBriefResult
        {
            Text = deterministic,
            SourceHash = sourceHash,
            GeneratedAt = generatedAt,
            UsedPolisher = false,
            UsedFallback = true,
            HasPolisher = hasPolisher,
            FallbackReason = fallbackReason,
            CharacterCount = deterministic.Length,
        };
    }

    private string CompileCore(
        IReadOnlyList<MemoryFactLine> facts,
        IReadOnlyList<MemoryFactLine> journalEntries,
        PlaythroughSnapshot? snapshot,
        int maxChars)
    {
        var sections = new Dictionary<string, List<string>>(StringComparer.Ordinal)
        {
            [CharacterSection] = [],
            [BuildSection] = [],
            [GoalsSection] = [],
            [RecentSection] = [],
            [NotesSection] = [],
        };
        var seenKeys = new HashSet<string>(StringComparer.Ordinal);

        bool TryAddLine(string section, string text, bool deduplicate)
        {
            string trimmed = text.Trim();
            if (trimmed.Length == 0)
            {
                return false;
            }

            if (deduplicate)
            {
                string key = ObservationRefiner.NormalizeFactKey(trimmed);
                if (key.Length == 0 || !seenKeys.Add(key))
                {
                    return false;
                }
            }

            sections[section].Add(trimmed);
            return true;
        }

        if (snapshot is not null)
        {
            string? name = SanitizeSingleLine(snapshot.CharacterName, 120);
            string? characterClass = SanitizeSingleLine(snapshot.CharacterClass, 80);
            string? zone = SanitizeSingleLine(snapshot.Zone, 120);
            string? act = SanitizeSingleLine(snapshot.Act, 40);
            var parts = new List<string>();
            if (name is not null && characterClass is not null)
            {
                parts.Add($"{name} ({characterClass})");
            }
            else if (name is not null)
            {
                parts.Add(name);
            }
            else if (characterClass is not null)
            {
                parts.Add(characterClass);
            }

            if (snapshot.Level is > 0)
            {
                parts.Add($"Level {snapshot.Level.Value.ToString(CultureInfo.InvariantCulture)}");
            }

            if (act is not null)
            {
                parts.Add(act.StartsWith("Act", StringComparison.OrdinalIgnoreCase) ? act : $"Act {act}");
            }

            if (zone is not null)
            {
                parts.Add(zone.StartsWith("Zone:", StringComparison.OrdinalIgnoreCase) ? zone : $"Zone: {zone}");
            }

            if (parts.Count > 0)
            {
                TryAddLine(CharacterSection, "Character: " + string.Join(", ", parts), deduplicate: true);
            }

            string? build = SanitizeSingleLine(snapshot.BuildSummary, 240);
            if (build is not null)
            {
                string line = build.StartsWith("Build:", StringComparison.OrdinalIgnoreCase)
                    || build.StartsWith("Current build:", StringComparison.OrdinalIgnoreCase)
                    ? build
                    : $"Build: {build}";
                TryAddLine(BuildSection, line, deduplicate: true);
            }

            if (snapshot.ActiveGoals.Count > 0)
            {
                int goalCount = 0;
                foreach (string rawGoal in snapshot.ActiveGoals)
                {
                    if (goalCount >= 6)
                    {
                        break;
                    }

                    string? goal = SanitizeSingleLine(rawGoal, 160);
                    if (goal is not null && TryAddLine(GoalsSection, goal, deduplicate: true))
                    {
                        goalCount++;
                    }
                }
            }
        }

        var sanitizedFacts = new List<MemoryFactLine>(facts.Count);
        foreach (MemoryFactLine fact in facts)
        {
            if (fact is null)
            {
                continue;
            }

            MemoryDefenseResult result = _defense.SanitizeFact(fact.Text);
            if (!result.Accepted)
            {
                continue;
            }

            sanitizedFacts.Add(new MemoryFactLine
            {
                Date = fact.Date,
                Text = result.SanitizedText,
            });
        }

        MemoryRefinementPlan refined = new ObservationRefiner().BuildPlan(
            sanitizedFacts,
            maxActiveFacts: int.MaxValue);
        foreach (MemoryFactLine fact in refined.KeptFacts)
        {
            string section = ClassifyFact(fact.Text);
            TryAddLine(section, fact.Text, deduplicate: true);
        }

        foreach (MemoryFactLine entry in journalEntries)
        {
            if (entry is null)
            {
                continue;
            }

            MemoryDefenseResult result = _defense.SanitizeFact(entry.Text);
            if (!result.Accepted)
            {
                continue;
            }

            string line = string.IsNullOrEmpty(entry.Date)
                ? result.SanitizedText
                : $"{entry.Date} {result.SanitizedText}";
            TryAddLine(RecentSection, line, deduplicate: true);
        }

        var orderedSections = new (string Header, IReadOnlyList<string> Lines)[]
        {
            (CharacterSection, sections[CharacterSection]),
            (BuildSection, sections[BuildSection]),
            (GoalsSection, sections[GoalsSection]),
            (RecentSection, sections[RecentSection]),
            (NotesSection, sections[NotesSection]),
        };
        return RenderBounded(orderedSections, maxChars);
    }

    private static string RenderBounded(
        IReadOnlyList<(string Header, IReadOnlyList<string> Lines)> sections,
        int maxChars)
    {
        var builder = new StringBuilder(Math.Min(maxChars, 2048));
        foreach ((string header, IReadOnlyList<string> lines) in sections)
        {
            bool sectionStarted = false;
            foreach (string line in lines)
            {
                string bullet = "- " + line;
                string candidatePrefix;
                if (!sectionStarted)
                {
                    candidatePrefix = (builder.Length == 0 ? "" : "\n\n")
                        + "## "
                        + header
                        + "\n"
                        + bullet;
                }
                else
                {
                    candidatePrefix = "\n" + bullet;
                }

                if (builder.Length + candidatePrefix.Length > maxChars)
                {
                    continue;
                }

                builder.Append(candidatePrefix);
                sectionStarted = true;
            }
        }

        string result = builder.ToString();
        if (result.Length > maxChars)
        {
            int lastBreak = result.LastIndexOf('\n', Math.Min(maxChars, result.Length) - 1);
            result = lastBreak > 0 ? result[..lastBreak] : TruncateUtf16Boundary(result, maxChars);
        }

        return result;
    }

    private static string TruncateUtf16Boundary(string text, int maxChars)
    {
        var builder = new StringBuilder(Math.Min(maxChars, text.Length));
        foreach (Rune rune in text.EnumerateRunes())
        {
            if (builder.Length + rune.Utf16SequenceLength > maxChars)
            {
                break;
            }

            builder.Append(rune.ToString());
        }

        return builder.ToString();
    }

    private static string ClassifyFact(string text)
    {
        string lower = ObservationRefiner.StripLeadingDate(text).ToLowerInvariant();
        if (lower.StartsWith("goal", StringComparison.Ordinal)
            || lower.StartsWith("current goals", StringComparison.Ordinal)
            || ContainsAnyWord(lower, GoalWords)
            || lower.Contains("looking for", StringComparison.Ordinal)
            || lower.Contains("save for", StringComparison.Ordinal)
            || lower.Contains("next up", StringComparison.Ordinal)
            || lower.Contains("working toward", StringComparison.Ordinal))
        {
            return GoalsSection;
        }

        if (ContainsAnyWord(lower, HighlightWords)
            || lower.Contains("first time", StringComparison.Ordinal))
        {
            return RecentSection;
        }

        if (lower.StartsWith("current build", StringComparison.Ordinal)
            || lower.StartsWith("resistances", StringComparison.Ordinal)
            || ContainsAnyWord(lower, BuildWords))
        {
            return BuildSection;
        }

        if (lower.StartsWith("zone", StringComparison.Ordinal)
            || ContainsAnyWord(lower, ProgressWords))
        {
            return CharacterSection;
        }

        return NotesSection;
    }

    private static bool ContainsAnyWord(string text, string[] words)
    {
        foreach (string word in words)
        {
            if (ContainsWord(text, word))
            {
                return true;
            }
        }

        return false;
    }

    private static bool ContainsWord(string text, string word)
    {
        int start = 0;
        while (start < text.Length)
        {
            int found = text.IndexOf(word, start, StringComparison.Ordinal);
            if (found < 0)
            {
                return false;
            }

            bool before = found == 0 || !char.IsLetterOrDigit(text[found - 1]);
            int end = found + word.Length;
            bool after = end >= text.Length || !char.IsLetterOrDigit(text[end]);
            if (before && after)
            {
                return true;
            }

            start = found + 1;
        }

        return false;
    }

    private string? SanitizeSingleLine(string? text, int maxChars)
    {
        if (string.IsNullOrWhiteSpace(text))
        {
            return null;
        }

        MemoryDefenseResult result = _defense.SanitizeText(text, maxChars, allowNewlines: false);
        return result.Accepted ? result.SanitizedText : null;
    }

    private IReadOnlyList<MemoryFactLine> ReadRecentJournalEntries(MemoryFileStore store, DateOnly today)
    {
        DateOnly oldest = today.AddDays(-(RecentJournalDays - 1));
        var rawByMonth = new Dictionary<string, string?>(StringComparer.Ordinal);
        var results = new List<MemoryFactLine>();
        for (DateOnly day = today; day >= oldest; day = day.AddDays(-1))
        {
            string month = day.ToString("yyyy-MM", CultureInfo.InvariantCulture);
            if (!rawByMonth.TryGetValue(month, out string? raw))
            {
                raw = store.ReadJournalRaw(month);
                rawByMonth[month] = raw;
            }

            if (string.IsNullOrEmpty(raw))
            {
                continue;
            }

            string targetDate = day.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
            string[] lines = raw.Split('\n');
            for (int index = lines.Length - 1; index >= 0; index--)
            {
                string line = lines[index].TrimEnd('\r').Trim();
                Match match = JournalLineRegex.Match(line);
                if (!match.Success
                    || !string.Equals(match.Groups[1].Value, targetDate, StringComparison.Ordinal))
                {
                    continue;
                }

                string text = match.Groups[2].Value.Trim();
                if (text.Length == 0)
                {
                    continue;
                }

                results.Add(new MemoryFactLine
                {
                    Date = targetDate,
                    Text = text,
                });
                if (results.Count >= MaxRecentJournalEntries)
                {
                    return results;
                }
            }
        }

        return results;
    }

    private static string ComputeSourceHashCore(
        IReadOnlyList<MemoryFactLine> facts,
        IReadOnlyList<MemoryFactLine> journalEntries,
        PlaythroughSnapshot? snapshot,
        int maxChars,
        bool hasPolisher)
    {
        var builder = new StringBuilder();
        builder.Append("playthrough-brief-v2\n");
        AppendHashField(builder, "max_chars", maxChars.ToString(CultureInfo.InvariantCulture));
        AppendHashField(builder, "has_polisher", hasPolisher ? "1" : "0");
        AppendHashField(builder, "fact_count", facts.Count.ToString(CultureInfo.InvariantCulture));
        foreach (MemoryFactLine fact in facts)
        {
            AppendHashField(builder, "fact_date", fact.Date);
            AppendHashField(builder, "fact_text", fact.Text);
        }

        AppendHashField(builder, "journal_count", journalEntries.Count.ToString(CultureInfo.InvariantCulture));
        foreach (MemoryFactLine entry in journalEntries)
        {
            AppendHashField(builder, "journal_date", entry.Date);
            AppendHashField(builder, "journal_text", entry.Text);
        }

        AppendHashField(builder, "has_snapshot", snapshot is null ? "0" : "1");
        if (snapshot is not null)
        {
            AppendHashField(builder, "char_name", snapshot.CharacterName);
            AppendHashField(builder, "char_class", snapshot.CharacterClass);
            AppendHashField(
                builder,
                "char_level",
                snapshot.Level?.ToString(CultureInfo.InvariantCulture));
            AppendHashField(builder, "zone", snapshot.Zone);
            AppendHashField(builder, "act", snapshot.Act);
            AppendHashField(builder, "build", snapshot.BuildSummary);
            AppendHashField(
                builder,
                "goal_count",
                snapshot.ActiveGoals.Count.ToString(CultureInfo.InvariantCulture));
            foreach (string goal in snapshot.ActiveGoals)
            {
                AppendHashField(builder, "goal", goal);
            }
        }

        byte[] hash = SHA256.HashData(Encoding.UTF8.GetBytes(builder.ToString()));
        return Convert.ToHexString(hash).ToLowerInvariant();
    }

    private static void AppendHashField(StringBuilder builder, string key, string? value)
    {
        builder.Append(key)
            .Append('=')
            .Append(value is null ? "-1" : value.Length.ToString(CultureInfo.InvariantCulture))
            .Append(':')
            .Append(value ?? "")
            .Append('\n');
    }

    private static PlaythroughBriefResult? ParseStoredBrief(string raw)
    {
        string text = raw.Length > 0 && raw[0] == '\uFEFF' ? raw[1..] : raw;
        if (!text.StartsWith(BriefHeaderPrefix, StringComparison.Ordinal))
        {
            return null;
        }

        int newline = text.IndexOf('\n');
        string headerLine = newline >= 0 ? text[..newline].TrimEnd('\r') : text;
        if (!headerLine.EndsWith(BriefHeaderSuffix, StringComparison.Ordinal))
        {
            return null;
        }

        string json = headerLine[BriefHeaderPrefix.Length..^BriefHeaderSuffix.Length];
        JsonObject? metadata;
        try
        {
            metadata = JsonNode.Parse(json) as JsonObject;
        }
        catch (JsonException)
        {
            return null;
        }

        if (metadata is null)
        {
            return null;
        }

        string body = newline >= 0 ? text[(newline + 1)..] : "";
        return new PlaythroughBriefResult
        {
            Text = body,
            SourceHash = ReadString(metadata, "source_hash"),
            GeneratedAt = ReadString(metadata, "generated_at"),
            UsedPolisher = ReadBool(metadata, "used_polisher"),
            UsedFallback = ReadBool(metadata, "used_fallback"),
            HasPolisher = ReadBool(metadata, "has_polisher"),
            FallbackReason = ReadNullableString(metadata, "fallback_reason"),
            CharacterCount = body.Length,
        };
    }

    private static string ReadString(JsonObject metadata, string key)
    {
        JsonNode? node = metadata[key];
        if (node is JsonValue value && value.TryGetValue<string>(out string? text) && text is not null)
        {
            return text;
        }

        return "";
    }

    private static string? ReadNullableString(JsonObject metadata, string key)
    {
        JsonNode? node = metadata[key];
        if (node is JsonValue value && value.TryGetValue<string>(out string? text))
        {
            return text;
        }

        return null;
    }

    private static bool ReadBool(JsonObject metadata, string key)
    {
        JsonNode? node = metadata[key];
        if (node is JsonValue value && value.TryGetValue<bool>(out bool flag))
        {
            return flag;
        }

        return false;
    }

    private DateOnly CurrentDate() => DateOnly.FromDateTime(_utcNow().UtcDateTime);

    private string FormatNow() =>
        _utcNow().UtcDateTime.ToString("yyyy-MM-dd'T'HH:mm:ss.fff'Z'", CultureInfo.InvariantCulture);

    private static void ValidateMaxChars(int maxChars)
    {
        if (maxChars < 1 || maxChars > MemoryDefenseFilter.MaxBriefChars)
        {
            throw new ArgumentOutOfRangeException(
                nameof(maxChars),
                $"Brief character budget must be between 1 and {MemoryDefenseFilter.MaxBriefChars}.");
        }
    }

    private static void EnsureNoReparsePoint(string path)
    {
        FileAttributes attributes;
        try
        {
            attributes = File.GetAttributes(path);
        }
        catch (Exception ex) when (ex is FileNotFoundException or DirectoryNotFoundException)
        {
            return;
        }
        catch (Exception ex) when (IsFileAccessException(ex))
        {
            throw Normalization.ValidationError("brief", $"could not verify brief path is not a reparse point: {path}");
        }

        if ((attributes & FileAttributes.ReparsePoint) != 0)
        {
            throw Normalization.ValidationError(
                "brief",
                "memory path must not traverse symlinks or reparse points");
        }
    }

    private static void EnsureNoReparsePointOnPath(string path)
    {
        string? current = Path.GetFullPath(path);
        while (!string.IsNullOrEmpty(current))
        {
            EnsureNoReparsePoint(current);
            string? parent = Path.GetDirectoryName(current);
            if (string.IsNullOrEmpty(parent)
                || string.Equals(parent, current, StringComparison.Ordinal))
            {
                break;
            }

            current = parent;
        }
    }

    private static bool IsFileAccessException(Exception ex)
    {
        return ex is IOException
            or UnauthorizedAccessException
            or NotSupportedException
            or ArgumentException
            or System.Security.SecurityException;
    }
}
