using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Backseat.Core.Contracts;
using Backseat.Core.Guides;
using Backseat.Core.Poe2;
using Backseat.Core.Storage;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;

namespace Backseat.Core.Memory;

/// <summary>
/// Single-writer MemoryService coordinating gear, character memory, and handoff.
/// Mirrors Python memory/service.py::MemoryService.
/// </summary>
public sealed class MemoryService : IMemoryService
{
    private const int MaxSessionBindings = 16;

    private static readonly MemoryDefenseFilter DefenseFilter = MemoryDefenseFilter.Shared;

    private static readonly UTF8Encoding StrictUtf8 =
        new(encoderShouldEmitUTF8Identifier: false, throwOnInvalidBytes: true);

    private readonly AppConfig _cfg;
    private readonly object _lock = new();
    private readonly ILogger _logger;
    private readonly Func<DateTimeOffset> _utcNow;
    private readonly string? _workspaceRoot;
    private readonly string? _profilesDirectoryOverride;
    private readonly List<Action<MemoryEvent>> _listeners = [];
    private readonly Dictionary<string, string> _sessions = new(StringComparer.Ordinal);
    private readonly List<string> _sessionOrder = [];
    private readonly Dictionary<string, TurnContext> _latestTurn = new(StringComparer.Ordinal);
    private readonly Dictionary<string, ProfileState> _profiles = new(StringComparer.Ordinal);
    private OwnerLock? _ownerLock;
    private bool _closed;

    public MemoryService(
        AppConfig cfg,
        bool acquireLock = true,
        bool strictLock = false,
        ILogger? logger = null,
        Func<DateTimeOffset>? utcNow = null,
        string? workspaceRoot = null,
        string? profilesDirectory = null)
    {
        ArgumentNullException.ThrowIfNull(cfg);
        _cfg = cfg;
        _logger = logger ?? NullLogger.Instance;
        _utcNow = utcNow ?? (() => DateTimeOffset.UtcNow);
        _workspaceRoot = string.IsNullOrWhiteSpace(workspaceRoot)
            ? null
            : Path.TrimEndingDirectorySeparator(Path.GetFullPath(workspaceRoot));
        _profilesDirectoryOverride = string.IsNullOrWhiteSpace(profilesDirectory)
            ? null
            : Path.TrimEndingDirectorySeparator(Path.GetFullPath(profilesDirectory));

        string? lockPath = DeriveLockPath();
        if (acquireLock && lockPath is not null)
        {
            var owner = new OwnerLock(lockPath, _logger);
            if (owner.Acquire())
            {
                _ownerLock = owner;
            }
            else
            {
                if (strictLock)
                {
                    throw new MemoryOpError(
                        MemoryErrorCodes.OwnerLocked,
                        "Backseat is currently running; edit in My Build.");
                }

                _logger.LogWarning(
                    "Owner lock {Path} is held by another process; continuing without it",
                    lockPath);
            }
        }

        try
        {
            foreach (KeyValuePair<string, GameProfile> pair in _cfg.Profiles)
            {
                _profiles[pair.Key] = BuildProfileState(pair.Key, pair.Value);
            }
        }
        catch
        {
            _ownerLock?.Release();
            _ownerLock = null;
            throw;
        }
    }

    public MemoryView View(string profileKey)
    {
        MemoryEvent? reconcileEvent;
        MemoryView view;
        lock (_lock)
        {
            reconcileEvent = ReconcileLocked(profileKey);
            view = ViewLocked(profileKey);
        }

        if (reconcileEvent is not null)
        {
            FireEvents([reconcileEvent]);
        }

        return view;
    }

    public IReadOnlyList<GearSlotInfo> GearSlots(string profileKey)
    {
        lock (_lock)
        {
            ProfileState pstate = GetProfileState(profileKey);
            return pstate.Locker is null ? [] : pstate.Locker.ListSlotDetails();
        }
    }

    public IReadOnlyList<string> GetPlayerProfile(string profileKey)
    {
        lock (_lock)
        {
            ProfileState pstate = GetProfileState(profileKey);
            return pstate.PlayerProfileAdapter is null
                ? []
                : pstate.PlayerProfileAdapter.ReadBullets();
        }
    }

    public ApplyResult SetPlayerProfile(
        string profileKey,
        IReadOnlyList<string> bullets,
        MemoryOrigin origin = MemoryOrigin.Ui,
        string? sessionId = null)
    {
        ArgumentNullException.ThrowIfNull(bullets);
        var array = new JsonArray();
        foreach (string bullet in bullets)
        {
            array.Add(JsonValue.Create(bullet));
        }

        var op = new JsonObject
        {
            ["op"] = "player_profile.set",
            ["bullets"] = array,
        };
        return Apply(
            profileKey,
            new OpsRequest { Ops = [op] },
            origin,
            sessionId);
    }

    public IReadOnlyList<string> FindSkillsWithSupport(string profileKey, string supportGem)
    {
        if (string.IsNullOrWhiteSpace(supportGem))
        {
            return [];
        }

        MemoryView view = View(profileKey);
        return SkillSupportMutations.FindSkillsWithSupportInView(view.Skills, supportGem);
    }

    public SkillSupportMutationResult MutateSkillSupport(
        string profileKey,
        string? skillName,
        SkillSupportMutationKind kind,
        string supportGem,
        string? replacementGem = null,
        string? reason = null,
        FactConfidence confidence = FactConfidence.Confirmed,
        string source = "chat",
        IntentOrigin? reasonOrigin = null,
        MemoryOrigin origin = MemoryOrigin.Ui,
        string? sessionId = null,
        bool dryRun = false)
    {
        EnsureEnabled();
        if (string.IsNullOrWhiteSpace(supportGem))
        {
            throw new MemoryOpError(
                MemoryErrorCodes.ValidationError,
                "support must be a non-empty string");
        }

        var events = new List<MemoryEvent>();
        SkillSupportMutationResult outcome = new();
        try
        {
            lock (_lock)
            {
                MemoryEvent? reconcileEvent = ReconcileLocked(profileKey);
                if (reconcileEvent is not null)
                {
                    events.Add(reconcileEvent);
                }

                ProfileState pstate = GetProfileState(profileKey);
                string resolvedSkill = (skillName ?? "").Trim();
                bool ambiguous = false;
                if (resolvedSkill.Length == 0)
                {
                    if (kind == SkillSupportMutationKind.Add)
                    {
                        throw new MemoryOpError(
                            MemoryErrorCodes.ValidationError,
                            "skill is required when adding a support gem",
                            "Name the active skill that should receive the support gem.");
                    }

                    IReadOnlyList<string> matches = SkillSupportMutations.FindSkillsWithSupport(
                        pstate.State,
                        supportGem);
                    if (matches.Count == 0)
                    {
                        throw new MemoryOpError(
                            MemoryErrorCodes.ValidationError,
                            $"Support '{supportGem}' is not socketed on any skill",
                            "Read the current skills first, or ask the player which skill they mean.");
                    }

                    if (matches.Count > 1)
                    {
                        ambiguous = true;
                        outcome = new SkillSupportMutationResult
                        {
                            Succeeded = false,
                            Ambiguous = true,
                            AmbiguousSkillMatches = matches,
                            Kind = kind,
                            SupportGem = supportGem,
                            ReplacementGem = replacementGem ?? "",
                            Question = $"Which skill has {supportGem}: {string.Join(", ", matches)}?",
                            Apply = null,
                        };
                        resolvedSkill = "";
                    }
                    else
                    {
                        resolvedSkill = matches[0];
                    }
                }

                if (!ambiguous)
                {
                    var op = new JsonObject
                    {
                        ["op"] = SkillSupportMutations.OpName,
                        ["action"] = SkillSupportMutations.KindToWire(kind),
                        ["support"] = supportGem,
                    };
                    if (resolvedSkill.Length > 0)
                    {
                        op["skill"] = resolvedSkill;
                    }

                    if (!string.IsNullOrWhiteSpace(replacementGem))
                    {
                        op["replacement"] = replacementGem;
                    }

                    if (!string.IsNullOrWhiteSpace(reason))
                    {
                        op["reason"] = reason;
                    }

                    op["confidence"] = BuildProvenance.ToWire(confidence);
                    if (!string.IsNullOrWhiteSpace(source))
                    {
                        op["source"] = source;
                    }

                    IntentOrigin effectiveIntent = reasonOrigin.HasValue
                        ? reasonOrigin.Value
                        : BuildProvenance.ResolveIntentOrigin(
                            IntentOrigin.Unspecified,
                            reason,
                            confidence);
                    if (reasonOrigin.HasValue)
                    {
                        op["intent_origin"] = BuildProvenance.ToWire(reasonOrigin.Value);
                    }

                    (ApplyResult result, MemoryEvent? applyEvent) = ApplyLocked(
                        profileKey,
                        new OpsRequest
                        {
                            Ops = [op],
                            Reason = reason ?? "",
                            DryRun = dryRun,
                        },
                        origin,
                        sessionId);
                    if (applyEvent is not null)
                    {
                        events.Add(applyEvent);
                    }

                    outcome = new SkillSupportMutationResult
                    {
                        Succeeded = true,
                        Ambiguous = false,
                        NoOp = result.NoOp,
                        SkillName = resolvedSkill,
                        Kind = kind,
                        SupportGem = supportGem,
                        ReplacementGem = replacementGem ?? "",
                        DeviationReason = reason ?? "",
                        Confidence = confidence,
                        Source = source,
                        IntentOrigin = effectiveIntent,
                        Summary = result.Summary,
                        Apply = result,
                    };
                }
            }
        }
        catch
        {
            FireEvents(events);
            throw;
        }

        FireEvents(events);
        return outcome;
    }

    public Pob2SnapshotSyncResult SyncPob2Snapshot(
        string profileKey,
        Pob2BuildSnapshot snapshot,
        DateTimeOffset? snapshotTimestampUtc = null,
        MemoryOrigin origin = MemoryOrigin.Agent,
        string? sessionId = null)
    {
        ArgumentNullException.ThrowIfNull(snapshot);
        EnsureEnabled();
        var events = new List<MemoryEvent>();
        Pob2SnapshotSyncResult outcome;
        try
        {
            lock (_lock)
            {
                MemoryEvent? reconcileEvent = ReconcileLocked(profileKey);
                if (reconcileEvent is not null)
                {
                    events.Add(reconcileEvent);
                }

                ProfileState pstate = GetProfileState(profileKey);
                if (pstate.CharacterStore is null)
                {
                    throw new MemoryOpError(
                        MemoryErrorCodes.NotApplicable,
                        $"Character memory is disabled for profile '{profileKey}'");
                }

                if (pstate.CharacterStore.LoadError is not null)
                {
                    throw new MemoryOpError(
                        MemoryErrorCodes.HistoryConflict,
                        "Character memory could not be read and must be restored before syncing PoB2 data");
                }

                if (pstate.History is null)
                {
                    throw new MemoryOpError(
                        MemoryErrorCodes.IoError,
                        $"Memory storage is not configured for profile '{profileKey}'");
                }

                BuildSnapshotReconciliation reconciliation = BuildSnapshotReconciler.Reconcile(
                    pstate.State,
                    snapshot,
                    snapshotTimestampUtc);
                if (!reconciliation.Changed)
                {
                    string summary = reconciliation.Conflicts.Count > 0
                        ? $"PoB2 snapshot checked: preserved {reconciliation.Conflicts.Count.ToString(CultureInfo.InvariantCulture)} Confirmed conflict(s)"
                        : "No changes";
                    outcome = new Pob2SnapshotSyncResult
                    {
                        Changed = false,
                        Conflicts = reconciliation.Conflicts,
                        UpdatedSkills = reconciliation.UpdatedSkills,
                        AddedSkills = reconciliation.AddedSkills,
                        PreservedConfirmed = reconciliation.PreservedConfirmed,
                        Summary = summary,
                        Apply = null,
                    };
                }
                else
                {
                    JsonObject newState = reconciliation.State;
                    int rev = pstate.History.NextRev();
                    newState["rev"] = rev;
                    newState["updated_at"] = NowIso();
                    var kinds = new List<string>();
                    if (reconciliation.SkillsChanged)
                    {
                        kinds.Add("skills");
                    }

                    if (reconciliation.PassivesChanged)
                    {
                        kinds.Add("passives");
                    }

                    if (kinds.Count == 0)
                    {
                        kinds.Add("character");
                    }

                    var summaryParts = new List<string>();
                    if (reconciliation.UpdatedSkills.Count > 0)
                    {
                        summaryParts.Add(
                            $"{reconciliation.UpdatedSkills.Count.ToString(CultureInfo.InvariantCulture)} updated");
                    }

                    if (reconciliation.AddedSkills.Count > 0)
                    {
                        summaryParts.Add(
                            $"{reconciliation.AddedSkills.Count.ToString(CultureInfo.InvariantCulture)} added");
                    }

                    if (reconciliation.PreservedConfirmed.Count > 0)
                    {
                        summaryParts.Add(
                            $"{reconciliation.PreservedConfirmed.Count.ToString(CultureInfo.InvariantCulture)} Confirmed preserved");
                    }

                    if (reconciliation.Conflicts.Count > 0)
                    {
                        summaryParts.Add(
                            $"{reconciliation.Conflicts.Count.ToString(CultureInfo.InvariantCulture)} conflict(s)");
                    }

                    string summary = summaryParts.Count > 0
                        ? $"Synced PoB2 snapshot ({string.Join(", ", summaryParts)})"
                        : "Synced PoB2 snapshot";
                    string? turnId = LatestTurnId(profileKey);
                    HistoryEntry line = pstate.History.Commit(
                        new Dictionary<string, string?>(StringComparer.Ordinal)
                        {
                            ["character"] = pstate.CharacterStore.RenderBytes(newState),
                        },
                        new HistoryCommitMeta
                        {
                            Rev = rev,
                            Origin = origin.ToWire(),
                            SessionId = sessionId,
                            TurnId = turnId,
                            Kinds = kinds,
                            Summary = summary,
                            Reason = "",
                            Ops = [],
                            Undoes = null,
                        });
                    rev = line.Rev;
                    pstate.State = newState;
                    pstate.CharacterStore.SetData(newState);
                    pstate.CharacterStore.SyncStat();
                    List<ChangeSummary> changes = kinds
                        .Select(kind => new ChangeSummary
                        {
                            Kind = ContractEnumMaps.ParseChangeKind(kind),
                            Label = summary,
                            Rev = rev,
                            Origin = origin,
                            Undoable = true,
                        })
                        .ToList();
                    var memoryEvent = new MemoryEvent
                    {
                        ProfileKey = profileKey,
                        Rev = rev,
                        Origin = origin,
                        Changes = changes,
                        TurnId = turnId,
                        SessionId = sessionId,
                        FromCurrentSession = IsCurrentSession(sessionId),
                        Kinds = new HashSet<ChangeKind>(changes.Select(change => change.Kind)),
                    };
                    events.Add(memoryEvent);
                    outcome = new Pob2SnapshotSyncResult
                    {
                        Changed = true,
                        Conflicts = reconciliation.Conflicts,
                        UpdatedSkills = reconciliation.UpdatedSkills,
                        AddedSkills = reconciliation.AddedSkills,
                        PreservedConfirmed = reconciliation.PreservedConfirmed,
                        Summary = summary,
                        Apply = new ApplyResult
                        {
                            Rev = rev,
                            Summary = summary,
                            Changes = changes,
                            DryRun = false,
                            NoOp = false,
                        },
                    };
                }
            }
        }
        catch
        {
            FireEvents(events);
            throw;
        }

        FireEvents(events);
        return outcome;
    }

    public IReadOnlyList<MemoryFactLine> GetMemoryFacts(string profileKey)
    {
        lock (_lock)
        {
            return GetProfileState(profileKey).MemoryStore.ReadFacts();
        }
    }

    public IReadOnlyList<MemoryFileEntry> ListMemoryFiles(string profileKey)
    {
        lock (_lock)
        {
            return GetProfileState(profileKey).MemoryStore.ListFiles();
        }
    }

    public string ReadMemoryFile(string profileKey, string target)
    {
        lock (_lock)
        {
            return GetProfileState(profileKey).MemoryStore.ReadFile(target);
        }
    }

    public IReadOnlyList<MemorySearchHit> SearchMemory(
        string profileKey,
        string query,
        int limit = 20)
    {
        if (string.IsNullOrWhiteSpace(query))
        {
            throw Normalization.ValidationError("query", "must not be empty");
        }

        if (limit < 1)
        {
            throw Normalization.ValidationError("limit", "must be at least 1");
        }

        int clampedLimit = Math.Min(limit, MemoryGuardrails.MaxSearchLimit);
        lock (_lock)
        {
            if (_closed)
            {
                return [];
            }

            ProfileState pstate = GetProfileState(profileKey);
            var filter = new MemorySearchFilter(
                Scope: MemorySearchScope.All,
                MaxResults: clampedLimit);
            if (pstate.MemorySearchIndex.TrySearch(query, filter, out IReadOnlyList<MemorySearchHit> hits))
            {
                return hits;
            }

            return LinearFallbackSearch(pstate.MemoryStore, query, filter);
        }
    }

    public IReadOnlyList<MemorySearchHit> Search(
        string profileKey,
        string query,
        int maxResults = 20) =>
        SearchMemory(profileKey, query, maxResults);

    public IReadOnlyList<MemorySearchHit> Search(
        string profileKey,
        string query,
        MemorySearchFilter filter)
    {
        if (string.IsNullOrWhiteSpace(query))
        {
            return [];
        }

        filter ??= new MemorySearchFilter();
        int maxResults = Math.Clamp(filter.MaxResults, 1, MemoryGuardrails.MaxSearchLimit);
        filter = filter with { MaxResults = maxResults };
        if (filter.FromDate is not null
            && filter.ToDate is not null
            && filter.FromDate.Value > filter.ToDate.Value)
        {
            return [];
        }

        lock (_lock)
        {
            if (_closed)
            {
                return [];
            }

            ProfileState pstate = GetProfileState(profileKey);
            if (pstate.MemorySearchIndex.TrySearch(query, filter, out IReadOnlyList<MemorySearchHit> hits))
            {
                return hits;
            }

            return LinearFallbackSearch(pstate.MemoryStore, query, filter);
        }
    }

    private static IReadOnlyList<MemorySearchHit> LinearFallbackSearch(
        MemoryFileStore store,
        string query,
        MemorySearchFilter filter)
    {
        IReadOnlyList<MemorySearchHit> raw = store.Search(query, MemoryGuardrails.MaxSearchLimit);
        var filtered = new List<MemorySearchHit>();
        foreach (MemorySearchHit hit in raw)
        {
            bool isJournal = hit.RelativePath.StartsWith("journal/", StringComparison.OrdinalIgnoreCase);
            bool isMemory = string.Equals(hit.RelativePath, "MEMORY.md", StringComparison.OrdinalIgnoreCase);
            if (filter.Scope == MemorySearchScope.JournalsOnly && !isJournal)
            {
                continue;
            }

            if (filter.Scope == MemorySearchScope.NotesOnly && isJournal)
            {
                continue;
            }

            DateOnly? entryDate = ResolveFallbackHitDate(hit, isJournal);
            if (filter.FromDate is not null
                && (entryDate is null || entryDate.Value < filter.FromDate.Value))
            {
                continue;
            }

            if (filter.ToDate is not null
                && (entryDate is null || entryDate.Value > filter.ToDate.Value))
            {
                continue;
            }

            string sourceLabel;
            if (isMemory)
            {
                sourceLabel = "Saved Notes";
            }
            else if (isJournal)
            {
                if (entryDate is not null)
                {
                    sourceLabel = entryDate.Value.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture) + " Journal";
                }
                else
                {
                    string month = Path.GetFileNameWithoutExtension(hit.RelativePath);
                    sourceLabel = month.Length > 0 ? month + " Journal" : "Journal";
                }
            }
            else
            {
                string slug = Path.GetFileNameWithoutExtension(hit.RelativePath);
                string title = CultureInfo.InvariantCulture.TextInfo.ToTitleCase(
                    slug.Replace('-', ' ').Replace('_', ' '));
                sourceLabel = title.Length > 0 ? "Topic: " + title : "Topic";
            }

            filtered.Add(new MemorySearchHit
            {
                RelativePath = hit.RelativePath,
                LineNumber = hit.LineNumber,
                Snippet = hit.Snippet,
                SourceLabel = sourceLabel,
                EntryDate = entryDate,
                Score = hit.Score,
            });
            if (filtered.Count >= filter.MaxResults)
            {
                break;
            }
        }

        return filtered;
    }

    private static DateOnly? ResolveFallbackHitDate(MemorySearchHit hit, bool isJournal)
    {
        if (hit.EntryDate is not null)
        {
            return hit.EntryDate;
        }

        if (isJournal)
        {
            string stem = Path.GetFileNameWithoutExtension(hit.RelativePath);
            if (DateOnly.TryParseExact(
                    stem,
                    "yyyy-MM-dd",
                    CultureInfo.InvariantCulture,
                    DateTimeStyles.None,
                    out DateOnly fileDate))
            {
                return fileDate;
            }
        }

        string snippet = hit.Snippet.TrimStart();
        if (snippet.Length >= 2
            && (snippet[0] is '-' or '*' or '+')
            && char.IsWhiteSpace(snippet[1]))
        {
            snippet = snippet[2..].TrimStart();
        }

        string candidate = "";
        if (snippet.StartsWith("[", StringComparison.Ordinal)
            && snippet.Length >= 12
            && snippet[11] == ']')
        {
            candidate = snippet.Substring(1, 10);
        }
        else if (snippet.Length >= 10)
        {
            candidate = snippet[..10];
        }

        return DateOnly.TryParseExact(
            candidate,
            "yyyy-MM-dd",
            CultureInfo.InvariantCulture,
            DateTimeStyles.None,
            out DateOnly date)
            ? date
            : null;
    }

    public MemoryRecallResult RecallForPrompt(
        string profileKey,
        string userText,
        string? currentBriefText = null,
        int maxHits = 3,
        int maxChars = 700)
    {
        if (!_cfg.Memory.Enabled
            || string.IsNullOrWhiteSpace(userText)
            || maxHits <= 0
            || maxChars <= 0)
        {
            return new MemoryRecallResult([], "", false);
        }

        // Filter stopwords and empty chatter before touching SQLite.
        if (MemoryQuerySanitizer.ExtractRecallTokens(userText).Count == 0)
        {
            return new MemoryRecallResult([], "", false);
        }

        lock (_lock)
        {
            if (_closed || !_profiles.TryGetValue(profileKey, out ProfileState? pstate))
            {
                return new MemoryRecallResult([], "", false);
            }

            try
            {
                return pstate.MemorySearchIndex.Recall(
                    userText,
                    currentBriefText,
                    maxHits,
                    maxChars);
            }
            catch (Exception ex) when (ex is not OutOfMemoryException)
            {
                _logger.LogWarning(
                    ex,
                    "Recalled memory lookup failed for profile '{ProfileKey}'; continuing without it",
                    profileKey);
                return new MemoryRecallResult([], "", false);
            }
        }
    }

    public ApplyResult AddMemoryFact(
        string profileKey,
        string fact,
        string? date = null,
        MemoryOrigin origin = MemoryOrigin.Ui,
        string? sessionId = null)
    {
        var op = new JsonObject
        {
            ["op"] = "memory.add",
            ["fact"] = fact,
        };
        if (date is not null)
        {
            op["date"] = date;
        }

        return Apply(profileKey, new OpsRequest { Ops = [op] }, origin, sessionId);
    }

    public ApplyResult ForgetMemoryFact(
        string profileKey,
        string match,
        MemoryOrigin origin = MemoryOrigin.Ui,
        string? sessionId = null)
    {
        var op = new JsonObject
        {
            ["op"] = "memory.forget",
            ["match"] = match,
        };
        return Apply(profileKey, new OpsRequest { Ops = [op] }, origin, sessionId);
    }

    public ApplyResult ReplaceMemoryFact(
        string profileKey,
        string match,
        string fact,
        string? date = null,
        MemoryOrigin origin = MemoryOrigin.Ui,
        string? sessionId = null)
    {
        var op = new JsonObject
        {
            ["op"] = "memory.replace",
            ["match"] = match,
            ["fact"] = fact,
        };
        if (date is not null)
        {
            op["date"] = date;
        }

        return Apply(profileKey, new OpsRequest { Ops = [op] }, origin, sessionId);
    }

    public ApplyResult WriteMemoryTopic(
        string profileKey,
        string slug,
        string content,
        MemoryOrigin origin = MemoryOrigin.Ui,
        string? sessionId = null)
    {
        var op = new JsonObject
        {
            ["op"] = "memory.topic_write",
            ["slug"] = slug,
            ["content"] = content,
        };
        return Apply(profileKey, new OpsRequest { Ops = [op] }, origin, sessionId);
    }

    public ApplyResult RemoveMemoryTopic(
        string profileKey,
        string slug,
        MemoryOrigin origin = MemoryOrigin.Ui,
        string? sessionId = null)
    {
        var op = new JsonObject
        {
            ["op"] = "memory.topic_remove",
            ["slug"] = slug,
        };
        return Apply(profileKey, new OpsRequest { Ops = [op] }, origin, sessionId);
    }

    public ApplyResult AppendJournalEntry(
        string profileKey,
        string entry,
        string? date = null,
        MemoryOrigin origin = MemoryOrigin.Ui,
        string? sessionId = null)
    {
        var op = new JsonObject
        {
            ["op"] = "memory.journal_add",
            ["entry"] = entry,
        };
        if (date is not null)
        {
            op["date"] = date;
        }

        return Apply(profileKey, new OpsRequest { Ops = [op] }, origin, sessionId);
    }

    public PlaythroughBriefResult? GetPlaythroughBrief(
        string profileKey,
        PlaythroughSnapshot? snapshot = null)
    {
        if (!_cfg.Memory.Enabled || ProfilePolicies.IsStateless(profileKey))
        {
            return null;
        }

        lock (_lock)
        {
            if (_closed)
            {
                return null;
            }

            ProfileState pstate = GetProfileState(profileKey);
            DateOnly today = DateOnly.FromDateTime(_utcNow().UtcDateTime);
            var compiler = new PlaythroughBriefCompiler(DefenseFilter, _utcNow);
            return compiler.LoadCachedOrCompileDeterministic(
                pstate.MemoryStore,
                snapshot,
                today,
                PlaythroughBriefCompiler.DefaultMaxChars);
        }
    }

    public async Task<PlaythroughBriefResult?> CompilePlaythroughBriefAsync(
        string profileKey,
        PlaythroughSnapshot? snapshot = null,
        IPlaythroughBriefPolisher? polisher = null,
        CancellationToken ct = default)
    {
        if (!_cfg.Memory.Enabled || ProfilePolicies.IsStateless(profileKey))
        {
            return null;
        }

        MemoryFileStore store;
        DateOnly today;
        lock (_lock)
        {
            if (_closed)
            {
                return null;
            }

            store = GetProfileState(profileKey).MemoryStore;
            today = DateOnly.FromDateTime(_utcNow().UtcDateTime);
        }

        var compiler = new PlaythroughBriefCompiler(DefenseFilter, _utcNow);
        try
        {
            return await compiler.CompileCachedAsync(
                    store,
                    snapshot,
                    polisher,
                    ct,
                    today,
                    PlaythroughBriefCompiler.DefaultMaxChars)
                .ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            _logger.LogWarning(
                ex,
                "Playthrough brief compilation failed for '{Key}'; falling back to deterministic brief",
                profileKey);
            lock (_lock)
            {
                if (_closed)
                {
                    return null;
                }

                return compiler.CompileDeterministic(store, snapshot, today);
            }
        }
    }

    public MemoryRefinementReport PreviewRefinement(
        string profileKey,
        int? maxActiveFacts = null,
        DateOnly? today = null)
    {
        lock (_lock)
        {
            if (_closed)
            {
                return new MemoryRefinementReport(0, 0, 0, 0, 0, [], Applied: false);
            }

            ProfileState pstate = GetProfileState(profileKey);
            var refiner = new ObservationRefiner(
                _utcNow,
                maxActiveFacts ?? ObservationRefiner.DefaultMaxActiveFacts);
            return refiner.Preview(pstate.MemoryStore, maxActiveFacts, today);
        }
    }

    public MemoryRefinementReport RefineMemory(
        string profileKey,
        int? maxActiveFacts = null,
        DateOnly? today = null,
        string? reason = null)
    {
        EnsureEnabled();
        var events = new List<MemoryEvent>();
        MemoryRefinementReport report;
        try
        {
            lock (_lock)
            {
                if (_closed)
                {
                    return new MemoryRefinementReport(0, 0, 0, 0, 0, [], Applied: false);
                }

                MemoryEvent? reconcileEvent = ReconcileLocked(profileKey);
                if (reconcileEvent is not null)
                {
                    events.Add(reconcileEvent);
                }

                ProfileState pstate = GetProfileState(profileKey);
                if (pstate.History is null)
                {
                    throw new MemoryOpError(
                        MemoryErrorCodes.IoError,
                        $"Memory storage is not configured for profile '{profileKey}'");
                }

                var refiner = new ObservationRefiner(
                    _utcNow,
                    maxActiveFacts ?? ObservationRefiner.DefaultMaxActiveFacts);
                report = refiner.Refine(
                    pstate.MemoryStore,
                    pstate.History,
                    maxActiveFacts,
                    today,
                    reason,
                    MemoryOrigin.Agent.ToWire());

                if (report.Applied)
                {
                    int rev = pstate.History.LastRev();
                    var changes = new List<ChangeSummary>
                    {
                        new()
                        {
                            Kind = ChangeKind.Memory,
                            Label = "Refined memory",
                            Rev = rev,
                            Origin = MemoryOrigin.Agent,
                            Undoable = true,
                        },
                    };
                    if (report.ArchivedCount > 0)
                    {
                        changes.Add(new ChangeSummary
                        {
                            Kind = ChangeKind.MemoryJournal,
                            Label = "Archived refined memory",
                            Rev = rev,
                            Origin = MemoryOrigin.Agent,
                            Undoable = true,
                        });
                    }

                    events.Add(new MemoryEvent
                    {
                        ProfileKey = profileKey,
                        Rev = rev,
                        Origin = MemoryOrigin.Agent,
                        Changes = changes,
                        TurnId = null,
                        SessionId = null,
                        FromCurrentSession = false,
                        Kinds = new HashSet<ChangeKind>(changes.Select(change => change.Kind)),
                    });
                }
            }
        }
        catch
        {
            FireEvents(events);
            throw;
        }

        FireEvents(events);
        return report;
    }

    public GearLocker? GetGearLocker(string profileKey)
    {
        lock (_lock)
        {
            return _profiles.TryGetValue(profileKey, out ProfileState? pstate)
                ? pstate.Locker
                : null;
        }
    }

    public void RegisterProfile(GameProfile profile)
    {
        ArgumentNullException.ThrowIfNull(profile);
        lock (_lock)
        {
            if (_profiles.ContainsKey(profile.Key))
            {
                return;
            }

            _profiles[profile.Key] = BuildProfileState(profile.Key, profile);
        }
    }

    public void UnregisterProfile(string profileKey)
    {
        if (string.IsNullOrEmpty(profileKey))
        {
            return;
        }

        SqliteMemorySearchIndex? removedIndex = null;
        lock (_lock)
        {
            if (_profiles.Remove(profileKey, out ProfileState? removed))
            {
                removedIndex = removed.MemorySearchIndex;
            }
        }

        removedIndex?.Dispose();
    }

    public ApplyResult Apply(
        string profileKey,
        OpsRequest request,
        MemoryOrigin origin,
        string? sessionId = null)
    {
        EnsureEnabled();
        ArgumentNullException.ThrowIfNull(request);
        var events = new List<MemoryEvent>();
        (ApplyResult Result, MemoryEvent? Event) outcome;
        try
        {
            lock (_lock)
            {
                MemoryEvent? reconcileEvent = ReconcileLocked(profileKey);
                if (reconcileEvent is not null)
                {
                    events.Add(reconcileEvent);
                }

                outcome = ApplyLocked(profileKey, request, origin, sessionId);
                if (outcome.Event is not null)
                {
                    events.Add(outcome.Event);
                }
            }
        }
        catch
        {
            FireEvents(events);
            throw;
        }

        FireEvents(events);
        return outcome.Result;
    }

    public ApplyResult Undo(
        string profileKey,
        int? rev = null,
        MemoryOrigin origin = MemoryOrigin.Undo)
    {
        EnsureEnabled();
        var events = new List<MemoryEvent>();
        ApplyResult result;
        try
        {
            lock (_lock)
            {
                MemoryEvent? reconcileEvent = ReconcileLocked(profileKey);
                if (reconcileEvent is not null)
                {
                    events.Add(reconcileEvent);
                }

                ProfileState pstate = GetProfileState(profileKey);
                if (pstate.History is null)
                {
                    throw new MemoryOpError(
                        MemoryErrorCodes.HistoryConflict,
                        "History is not available for this profile");
                }

                if (rev is null
                    && pstate.CharacterStore is not null
                    && pstate.CharacterStore.LoadError is not null)
                {
                    (result, MemoryEvent restoreEvent) = RestoreCorruptCharacterLocked(pstate, profileKey);
                    events.Add(restoreEvent);
                }
                else
                {
                    HistoryUndoResult undoResult = pstate.History.Undo(
                        rev,
                        sessionId: null,
                        turnId: null,
                        origin: "undo");
                    ReloadAfterDiskChangeLocked(pstate, profileKey);
                    int? targetRev = undoResult.Line.Undoes;
                    int newRev = undoResult.Line.Rev;
                    string label = string.IsNullOrEmpty(undoResult.Line.Summary)
                        ? $"Undid rev {targetRev}"
                        : undoResult.Line.Summary;
                    IReadOnlyList<string> lineKinds = undoResult.Line.Kinds;
                    if (lineKinds.Count == 0)
                    {
                        lineKinds = ["character"];
                    }

                    List<ChangeSummary> changes = lineKinds
                        .Select(kind => new ChangeSummary
                        {
                            Kind = ContractEnumMaps.ParseChangeKind(kind),
                            Label = label,
                            Rev = newRev,
                            Origin = origin,
                            Undoable = true,
                            Undoes = targetRev,
                        })
                        .ToList();
                    var kinds = new HashSet<ChangeKind>(changes.Select(change => change.Kind));
                    var memoryEvent = new MemoryEvent
                    {
                        ProfileKey = profileKey,
                        Rev = newRev,
                        Origin = origin,
                        Changes = changes,
                        TurnId = null,
                        SessionId = null,
                        FromCurrentSession = false,
                        Kinds = kinds,
                    };
                    events.Add(memoryEvent);
                    result = new ApplyResult
                    {
                        Rev = newRev,
                        Summary = label,
                        Changes = changes,
                        DryRun = false,
                        NoOp = false,
                    };
                }
            }
        }
        catch
        {
            FireEvents(events);
            throw;
        }

        FireEvents(events);
        return result;
    }

    public IReadOnlyList<MemoryHistoryEntry> History(string profileKey, int limit = 20)
    {
        lock (_lock)
        {
            ProfileState pstate = GetProfileState(profileKey);
            if (pstate.History is null)
            {
                return [];
            }

            if (limit <= 0)
            {
                return [];
            }

            int clamped = Math.Min(limit, 100);
            IReadOnlyList<HistoryEntry> entries = pstate.History.Entries();
            List<HistoryEntry> visible = entries
                .Where(entry => entry.Origin != "baseline")
                .ToList();
            int start = Math.Max(0, visible.Count - clamped);
            var result = new List<MemoryHistoryEntry>();
            for (int index = visible.Count - 1; index >= start; index--)
            {
                HistoryEntry entry = visible[index];
                int rev = entry.Rev;
                bool undone = pstate.History.IsUndone(rev, entries);
                MemoryOrigin origin = ContractEnumMaps.TryParseMemoryOrigin(entry.Origin, out MemoryOrigin parsedOrigin)
                    ? parsedOrigin
                    : MemoryOrigin.Ui;
                var kinds = new List<ChangeKind>();
                foreach (string kind in entry.Kinds)
                {
                    if (ContractEnumMaps.TryParseChangeKind(kind, out ChangeKind parsedKind))
                    {
                        kinds.Add(parsedKind);
                    }
                }

                result.Add(new MemoryHistoryEntry
                {
                    Rev = rev,
                    Ts = entry.Ts,
                    Origin = origin,
                    Summary = entry.Summary,
                    Kinds = kinds,
                    Files = entry.Files,
                    Reason = entry.Reason,
                    Undoes = entry.Undoes,
                    Undone = undone,
                    Undoable = !undone,
                });
            }

            return result;
        }
    }

    public HandoffInfo? GetHandoff(string profileKey)
    {
        lock (_lock)
        {
            ProfileState pstate = GetProfileState(profileKey);
            if (pstate.Handoff is null)
            {
                return null;
            }

            bool stale = HandoffCodec.IsHandoffStale(
                pstate.Handoff,
                now: _utcNow(),
                maxAgeHours: _cfg.Memory.HandoffMaxAgeHours);
            return new HandoffInfo
            {
                Profile = pstate.Handoff.Profile,
                CreatedAt = pstate.Handoff.CreatedAt,
                TurnsSummarized = pstate.Handoff.TurnsSummarized,
                Reason = pstate.Handoff.Reason,
                CurrentGoal = pstate.Handoff.CurrentGoal,
                RecentDecisions = pstate.Handoff.RecentDecisions,
                OpenQuestions = pstate.Handoff.OpenQuestions,
                ActiveWarnings = pstate.Handoff.ActiveWarnings,
                Stale = stale,
            };
        }
    }

    public ApplyResult WriteHandoff(
        string profileKey,
        Handoff handoff,
        MemoryOrigin origin = MemoryOrigin.Compaction)
    {
        EnsureEnabled();
        ArgumentNullException.ThrowIfNull(handoff);
        var events = new List<MemoryEvent>();
        ApplyResult result;
        try
        {
            lock (_lock)
            {
                MemoryEvent? reconcileEvent = ReconcileLocked(profileKey);
                if (reconcileEvent is not null)
                {
                    events.Add(reconcileEvent);
                }

                ProfileState pstate = GetProfileState(profileKey);
                if (string.IsNullOrEmpty(pstate.Profile.HandoffFile))
                {
                    throw new MemoryOpError(
                        MemoryErrorCodes.NotApplicable,
                        $"Session handoff is disabled for profile '{profileKey}'");
                }

                Handoff normalized;
                try
                {
                    normalized = HandoffCodec.ValidateHandoff(handoff);
                }
                catch (HandoffRejected ex)
                {
                    throw new MemoryOpError(MemoryErrorCodes.ValidationError, ex.Reason);
                }

                if (!string.Equals(normalized.Profile, profileKey, StringComparison.Ordinal))
                {
                    throw new MemoryOpError(
                        MemoryErrorCodes.ValidationError,
                        $"Handoff profile '{normalized.Profile}' does not match '{profileKey}'");
                }

                string markdown = HandoffCodec.RenderHandoffMarkdown(normalized);
                int currentRev = CurrentRev(pstate);
                if (string.Equals(pstate.HandoffText, markdown, StringComparison.Ordinal)
                    && !pstate.HandoffInvalid)
                {
                    return new ApplyResult
                    {
                        Rev = currentRev,
                        Summary = "No changes",
                        Changes = [],
                        DryRun = false,
                        NoOp = true,
                    };
                }

                if (pstate.History is null)
                {
                    throw new MemoryOpError(
                        MemoryErrorCodes.IoError,
                        $"Memory storage is not configured for profile '{profileKey}'");
                }

                string? turnId = LatestTurnId(profileKey);
                int rev = pstate.History.NextRev();
                HistoryEntry line = pstate.History.Commit(
                    new Dictionary<string, string?>(StringComparer.Ordinal)
                    {
                        ["handoff"] = markdown,
                    },
                    new HistoryCommitMeta
                    {
                        Rev = rev,
                        Origin = origin.ToWire(),
                        SessionId = null,
                        TurnId = turnId,
                        Kinds = ["handoff"],
                        Summary = "Saved session handoff",
                        Reason = "",
                        Ops = [],
                        Undoes = null,
                    });
                rev = line.Rev;
                pstate.Handoff = normalized;
                pstate.HandoffText = markdown;
                pstate.HandoffInvalid = false;
                pstate.HandoffStat = FileStat(pstate.Profile.HandoffFile);
                var change = new ChangeSummary
                {
                    Kind = ChangeKind.Handoff,
                    Label = "Saved session handoff",
                    Rev = rev,
                    Origin = origin,
                    Undoable = true,
                };
                var memoryEvent = new MemoryEvent
                {
                    ProfileKey = profileKey,
                    Rev = rev,
                    Origin = origin,
                    Changes = [change],
                    TurnId = turnId,
                    SessionId = null,
                    FromCurrentSession = false,
                    Kinds = new HashSet<ChangeKind> { ChangeKind.Handoff },
                };
                events.Add(memoryEvent);
                result = new ApplyResult
                {
                    Rev = rev,
                    Summary = "Saved session handoff",
                    Changes = [change],
                    DryRun = false,
                    NoOp = false,
                };
            }
        }
        catch
        {
            FireEvents(events);
            throw;
        }

        FireEvents(events);
        return result;
    }

    public ApplyResult? ClearHandoff(string profileKey, MemoryOrigin origin)
    {
        EnsureEnabled();
        var events = new List<MemoryEvent>();
        ApplyResult? result;
        try
        {
            lock (_lock)
            {
                MemoryEvent? reconcileEvent = ReconcileLocked(profileKey);
                if (reconcileEvent is not null)
                {
                    events.Add(reconcileEvent);
                }

                ProfileState pstate = GetProfileState(profileKey);
                string handoffFile = pstate.Profile.HandoffFile ?? string.Empty;
                if (string.IsNullOrEmpty(handoffFile))
                {
                    result = null;
                }
                else if (pstate.HandoffText is null && !File.Exists(handoffFile))
                {
                    result = null;
                }
                else
                {
                    if (pstate.History is null)
                    {
                        throw new MemoryOpError(
                            MemoryErrorCodes.IoError,
                            $"Memory storage is not configured for profile '{profileKey}'");
                    }

                    int rev = pstate.History.NextRev();
                    HistoryEntry line = pstate.History.Commit(
                        new Dictionary<string, string?>(StringComparer.Ordinal)
                        {
                            ["handoff"] = null,
                        },
                        new HistoryCommitMeta
                        {
                            Rev = rev,
                            Origin = origin.ToWire(),
                            SessionId = null,
                            TurnId = null,
                            Kinds = ["handoff"],
                            Summary = "Cleared session handoff",
                            Reason = "",
                            Ops = [],
                            Undoes = null,
                        });
                    rev = line.Rev;
                    pstate.Handoff = null;
                    pstate.HandoffText = null;
                    pstate.HandoffInvalid = false;
                    pstate.HandoffStat = FileStat(handoffFile);
                    var change = new ChangeSummary
                    {
                        Kind = ChangeKind.Handoff,
                        Label = "Cleared session handoff",
                        Rev = rev,
                        Origin = origin,
                        Undoable = true,
                    };
                    var memoryEvent = new MemoryEvent
                    {
                        ProfileKey = profileKey,
                        Rev = rev,
                        Origin = origin,
                        Changes = [change],
                        TurnId = null,
                        SessionId = null,
                        FromCurrentSession = false,
                        Kinds = new HashSet<ChangeKind> { ChangeKind.Handoff },
                    };
                    events.Add(memoryEvent);
                    result = new ApplyResult
                    {
                        Rev = rev,
                        Summary = "Cleared session handoff",
                        Changes = [change],
                        DryRun = false,
                        NoOp = false,
                    };
                }
            }
        }
        catch
        {
            FireEvents(events);
            throw;
        }

        FireEvents(events);
        return result;
    }

    public IReadOnlyList<string> RenderPromptParts(string profileKey, string liveCharacter = "")
    {
        if (!_cfg.Memory.Enabled)
        {
            return [];
        }

        lock (_lock)
        {
            ProfileState pstate = GetProfileState(profileKey);
            var parts = new List<string>();
            string characterBlock = SanitizePromptPart(MemoryRender.RenderCharacterMemory(pstate.State));
            if (characterBlock.Length > 0)
            {
                parts.Add(characterBlock);
            }

            if (pstate.Handoff is not null && !string.IsNullOrEmpty(pstate.Profile.HandoffFile))
            {
                string seed = HandoffCodec.RenderHandoffSeed(
                    pstate.Handoff,
                    now: _utcNow(),
                    maxAgeHours: _cfg.Memory.HandoffMaxAgeHours,
                    liveCharacter: liveCharacter);
                seed = SanitizePromptPart(seed);
                if (seed.Length > 0)
                {
                    parts.Add(seed);
                }
            }

            return parts;
        }
    }

    public string RenderUpdateContext(string profileKey, IReadOnlySet<ChangeKind> kinds)
    {
        ArgumentNullException.ThrowIfNull(kinds);
        lock (_lock)
        {
            ProfileState pstate = GetProfileState(profileKey);
            int rev = CurrentRev(pstate);
            var nonGear = new HashSet<ChangeKind>(
                kinds.Where(kind => kind != ChangeKind.Gear
                    && kind != ChangeKind.PlayerProfile
                    && kind != ChangeKind.Memory
                    && kind != ChangeKind.MemoryTopic
                    && kind != ChangeKind.MemoryJournal));
            string selected = SanitizePromptPart(MemoryRender.RenderUpdateContext(pstate.State, nonGear, rev));
            string gearLine = "";
            if (kinds.Contains(ChangeKind.Gear) && pstate.Locker is not null)
            {
                var parts = new List<string>();
                foreach (GearSlotInfo detail in pstate.Locker.ListSlotDetails())
                {
                    if (detail.Occupied)
                    {
                        parts.Add($"{detail.Slot}: {detail.Name}");
                    }
                }

                if (parts.Count > 0)
                {
                    gearLine = MemoryDefenseFilter.Shared.SanitizeForPromptBlock(
                        $"Gear: {string.Join("; ", parts)}");
                }
            }

            string characterBlock;
            if (gearLine.Length == 0)
            {
                characterBlock = selected;
            }
            else if (selected.Length > 0)
            {
                var lines = new List<string>(selected.Split('\n'));
                lines.Insert(lines.Count - 1, gearLine);
                characterBlock = string.Join("\n", lines);
            }
            else
            {
                characterBlock = $"[CHARACTER MEMORY UPDATED rev {rev.ToString(CultureInfo.InvariantCulture)}]\n{gearLine}\n[/CHARACTER MEMORY]";
            }

            characterBlock = SanitizePromptPart(characterBlock);
            var blocks = new List<string>();
            if (characterBlock.Length > 0)
            {
                blocks.Add(characterBlock);
            }

            if (kinds.Contains(ChangeKind.PlayerProfile))
            {
                IReadOnlyList<string> bullets = ReadProfileBulletsSafe(pstate);
                var profileState = (JsonObject)pstate.State.DeepClone();
                profileState["player_profile"] = BulletArray(bullets);
                string profileBlock = MemoryRender.RenderUpdateContext(
                    profileState,
                    new HashSet<ChangeKind> { ChangeKind.PlayerProfile },
                    rev);
                profileBlock = SanitizePromptPart(profileBlock);
                if (profileBlock.Length > 0)
                {
                    blocks.Add(profileBlock);
                }
            }

            if (kinds.Contains(ChangeKind.Memory))
            {
                IReadOnlyList<MemoryFactLine> facts = ObservationRefiner.RefineForPrompt(
                    pstate.MemoryStore.ReadFacts());
                blocks.Add(SanitizePromptPart(MemoryRender.RenderDurableMemoryUpdateContext(facts, rev)));
            }

            if (kinds.Contains(ChangeKind.MemoryTopic) || kinds.Contains(ChangeKind.MemoryJournal))
            {
                blocks.Add(
                    $"[MEMORY FILES UPDATED rev {rev.ToString(CultureInfo.InvariantCulture)}: memory files changed; read on demand if needed]");
            }

            return string.Join("\n\n", blocks);
        }
    }

    private static string SanitizePromptPart(string block)
    {
        if (string.IsNullOrEmpty(block))
        {
            return block;
        }

        string normalized = block
            .Replace("\r\n", "\n", StringComparison.Ordinal)
            .Replace('\r', '\n');
        string[] lines = normalized.Split('\n');
        int leadingCount = 0;
        int trailingCount = 0;
        if (lines.Length < 2 || !TryMatchPromptEnvelope(lines, out leadingCount, out trailingCount))
        {
            leadingCount = 0;
            trailingCount = 0;
        }

        var envelopeLines = new List<string>(leadingCount + trailingCount);
        for (int index = 0; index < leadingCount; index++)
        {
            envelopeLines.Add(lines[index].Trim());
        }

        for (int index = lines.Length - trailingCount; index < lines.Length; index++)
        {
            envelopeLines.Add(lines[index].Trim());
        }

        int innerStart = leadingCount;
        int innerCount = lines.Length - leadingCount - trailingCount;
        string innerBlock = innerCount > 0
            ? string.Join("\n", lines, innerStart, innerCount)
            : "";
        string sanitizedInner = "";
        if (!string.IsNullOrWhiteSpace(innerBlock))
        {
            int innerCap = Math.Max(MemoryDefenseFilter.MaxBriefChars, innerBlock.Length);
            sanitizedInner = MemoryDefenseFilter.Shared.SanitizeForPromptBlock(
                innerBlock,
                maxChars: innerCap);
        }

        var result = new List<string>(envelopeLines.Count + 1);
        for (int index = 0; index < leadingCount; index++)
        {
            result.Add(envelopeLines[index]);
        }

        if (!string.IsNullOrWhiteSpace(sanitizedInner))
        {
            result.Add(sanitizedInner);
        }

        for (int index = leadingCount; index < envelopeLines.Count; index++)
        {
            result.Add(envelopeLines[index]);
        }

        return string.Join("\n", result);
    }

    private static bool TryMatchPromptEnvelope(
        string[] lines,
        out int leadingCount,
        out int trailingCount)
    {
        leadingCount = 0;
        trailingCount = 0;
        if (lines.Length < 2)
        {
            return false;
        }

        string first = lines[0].Trim();
        string last = lines[^1].Trim();

        if (first.StartsWith("[CHARACTER MEMORY rev ", StringComparison.Ordinal)
            || first.StartsWith("[CHARACTER MEMORY UPDATED rev ", StringComparison.Ordinal))
        {
            if (!string.Equals(last, "[/CHARACTER MEMORY]", StringComparison.Ordinal))
            {
                return false;
            }

            leadingCount = 1;
            trailingCount = 1;
            return true;
        }

        if (first.StartsWith("[DURABLE MEMORY UPDATED rev ", StringComparison.Ordinal)
            || first.StartsWith("[DURABLE MEMORY:", StringComparison.Ordinal)
            || string.Equals(first, "[DURABLE MEMORY]", StringComparison.Ordinal))
        {
            if (!string.Equals(last, "[/DURABLE MEMORY]", StringComparison.Ordinal))
            {
                return false;
            }

            leadingCount = 1;
            trailingCount = 1;
            if (lines.Length >= 4 && string.Equals(lines[1].Trim(), "<<<", StringComparison.Ordinal))
            {
                leadingCount = 2;
            }

            if (lines.Length >= 4 && string.Equals(lines[^2].Trim(), ">>>", StringComparison.Ordinal))
            {
                trailingCount = 2;
            }

            if (leadingCount + trailingCount > lines.Length)
            {
                leadingCount = 1;
                trailingCount = 1;
            }

            return true;
        }

        if (first.StartsWith("[SESSION HANDOFF from ", StringComparison.Ordinal)
            || string.Equals(first, "[SESSION HANDOFF]", StringComparison.Ordinal))
        {
            if (!string.Equals(last, "[/SESSION HANDOFF]", StringComparison.Ordinal))
            {
                return false;
            }

            leadingCount = 1;
            trailingCount = 1;
            return true;
        }

        if (first.StartsWith("[PLAYER PROFILE UPDATED rev ", StringComparison.Ordinal)
            || string.Equals(first, "[PLAYER PROFILE]", StringComparison.Ordinal))
        {
            if (!string.Equals(last, "[/PLAYER PROFILE]", StringComparison.Ordinal))
            {
                return false;
            }

            leadingCount = 1;
            trailingCount = 1;
            return true;
        }

        if (first.StartsWith("[SOUL UPDATED ", StringComparison.Ordinal)
            || first.StartsWith("[SOUL:", StringComparison.Ordinal)
            || string.Equals(first, "[SOUL]", StringComparison.Ordinal))
        {
            if (!string.Equals(last, "[/SOUL]", StringComparison.Ordinal))
            {
                return false;
            }

            leadingCount = 1;
            trailingCount = 1;
            return true;
        }

        if (first.StartsWith("[TRUSTED RESOURCE LINKS UPDATED ", StringComparison.Ordinal)
            || first.StartsWith("[TRUSTED RESOURCE LINKS:", StringComparison.Ordinal)
            || string.Equals(first, "[TRUSTED RESOURCE LINKS]", StringComparison.Ordinal))
        {
            if (!string.Equals(last, "[/TRUSTED RESOURCE LINKS]", StringComparison.Ordinal))
            {
                return false;
            }

            leadingCount = 1;
            trailingCount = 1;
            return true;
        }

        if (first.StartsWith("[INPUT CHANNELS", StringComparison.Ordinal))
        {
            if (!string.Equals(last, "[/INPUT CHANNELS]", StringComparison.Ordinal))
            {
                return false;
            }

            leadingCount = 1;
            trailingCount = 1;
            return true;
        }

        if (first.StartsWith("[PLAYTHROUGH BRIEF:", StringComparison.Ordinal)
            || string.Equals(first, "[PLAYTHROUGH BRIEF]", StringComparison.Ordinal))
        {
            if (!string.Equals(last, "[/PLAYTHROUGH BRIEF]", StringComparison.Ordinal))
            {
                return false;
            }

            leadingCount = 1;
            trailingCount = 1;
            if (lines.Length >= 4 && string.Equals(lines[1].Trim(), "<<<", StringComparison.Ordinal))
            {
                leadingCount = 2;
            }

            if (lines.Length >= 4 && string.Equals(lines[^2].Trim(), ">>>", StringComparison.Ordinal))
            {
                trailingCount = 2;
            }

            if (leadingCount + trailingCount > lines.Length)
            {
                leadingCount = 1;
                trailingCount = 1;
            }

            return true;
        }

        return false;
    }

    public void BeginTurn(TurnContext ctx)
    {
        ArgumentNullException.ThrowIfNull(ctx);
        lock (_lock)
        {
            _latestTurn[ctx.ProfileKey] = ctx;
        }
    }

    public void EndTurn(string turnId)
    {
        lock (_lock)
        {
            // Keep the most recent context until the next begin_turn.
            foreach (KeyValuePair<string, TurnContext> pair in _latestTurn)
            {
                if (string.Equals(pair.Value.TurnId, turnId, StringComparison.Ordinal))
                {
                    _latestTurn[pair.Key] = pair.Value;
                    break;
                }
            }
        }
    }

    public void BindSession(string sessionId, string profileKey)
    {
        lock (_lock)
        {
            if (_sessions.ContainsKey(sessionId))
            {
                _sessionOrder.Remove(sessionId);
            }

            _sessions[sessionId] = profileKey;
            _sessionOrder.Add(sessionId);
            while (_sessionOrder.Count > MaxSessionBindings)
            {
                string oldest = _sessionOrder[0];
                _sessionOrder.RemoveAt(0);
                _sessions.Remove(oldest);
            }
        }
    }

    public string? SessionProfile(string sessionId)
    {
        lock (_lock)
        {
            return _sessions.TryGetValue(sessionId, out string? profileKey)
                ? profileKey
                : null;
        }
    }

    public MemoryEvent? Reconcile(string profileKey)
    {
        EnsureEnabled();
        MemoryEvent? memoryEvent;
        lock (_lock)
        {
            memoryEvent = ReconcileLocked(profileKey);
        }

        if (memoryEvent is not null)
        {
            FireEvents([memoryEvent]);
        }

        return memoryEvent;
    }

    public void AddListener(Action<MemoryEvent> listener)
    {
        ArgumentNullException.ThrowIfNull(listener);
        lock (_lock)
        {
            _listeners.Add(listener);
        }
    }

    public void Close()
    {
        lock (_lock)
        {
            if (_closed)
            {
                return;
            }

            _closed = true;
            if (_ownerLock is not null)
            {
                _ownerLock.Release();
                _ownerLock = null;
            }

            foreach (ProfileState pstate in _profiles.Values)
            {
                pstate.MemorySearchIndex.Dispose();
            }
        }
    }

    public void Dispose() => Close();

    private string? DeriveLockPath()
    {
        foreach (GameProfile profile in _cfg.Profiles.Values)
        {
            foreach (string? candidate in new[]
                     {
                         profile.CharacterFile,
                         profile.HandoffFile,
                         profile.GearFile,
                     })
            {
                if (!string.IsNullOrEmpty(candidate))
                {
                    string dir = Path.GetDirectoryName(candidate) ?? "";
                    if (dir.Length == 0)
                    {
                        dir = ".";
                    }

                    return Path.Combine(dir, ".backseat-history", ".owner.lock");
                }
            }
        }

        return null;
    }

    private ProfileState BuildProfileState(string key, GameProfile profile)
    {
        GameSchema schema = MemSchema.GetSchema(profile.MemorySchema);
        CharacterStore? characterStore = null;
        if (!string.IsNullOrEmpty(profile.CharacterFile))
        {
            characterStore = new CharacterStore(
                profile.CharacterFile,
                logger: _logger,
                utcNow: _utcNow);
        }

        JsonObject state = MemSchema.NormalizeState(
            characterStore?.Data,
            schema.Key,
            key);

        GearLocker? locker = null;
        if (!string.IsNullOrEmpty(profile.GearFile) && schema.Key == "poe2")
        {
            locker = new GearLocker(profile.GearFile);
        }

        var livePaths = new Dictionary<string, string>(StringComparer.Ordinal);
        if (!string.IsNullOrEmpty(profile.CharacterFile))
        {
            livePaths["character"] = profile.CharacterFile;
        }

        if (!string.IsNullOrEmpty(profile.GearFile) && schema.Key == "poe2")
        {
            livePaths["gear"] = profile.GearFile;
        }

        if (!string.IsNullOrEmpty(profile.HandoffFile))
        {
            livePaths["handoff"] = profile.HandoffFile;
        }

        PlayerProfileAdapter? playerProfileAdapter = null;
        string? promptPathError = null;
        if (!string.IsNullOrWhiteSpace(profile.PromptFile))
        {
            try
            {
                string root = ResolveWorkspaceRoot(profile);
                string confined = GuidePath.ConfinePromptPath(root, profile.PromptFile);
                playerProfileAdapter = new PlayerProfileAdapter(confined);
            }
            catch (GuidePathException ex)
            {
                promptPathError = ex.Message;
            }
        }

        string profilesDirectory = ResolveProfilesDirectory(profile);
        var memoryStore = new MemoryFileStore(
            Path.Combine(profilesDirectory, "memory"),
            key,
            logger: _logger,
            utcNow: _utcNow);
        var memorySearchIndex = new SqliteMemorySearchIndex(
            memoryStore.ProfileDirectory,
            _utcNow,
            _logger);
        bool migratedLegacyProfile = MigrateLegacyPlayerProfileLocked(
            memoryStore,
            playerProfileAdapter,
            state);

        HistoryStore? history = null;
        if (livePaths.Count > 0 || playerProfileAdapter is not null)
        {
            string parent = HistoryParent(profile);
            var sectionAdapters = new Dictionary<string, IHistorySectionAdapter>(StringComparer.Ordinal);
            sectionAdapters["memory"] = new MemoryIndexHistoryAdapter(memoryStore);
            if (playerProfileAdapter is not null)
            {
                sectionAdapters["player_profile"] = playerProfileAdapter;
            }

            history = new HistoryStore(
                Path.Combine(parent, ".backseat-history"),
                key,
                livePaths,
                historyLimit: _cfg.Memory.HistoryLimit,
                logger: _logger,
                sectionAdapters: sectionAdapters);
            RegisterMemoryFileAdaptersFromDisk(history, memoryStore);
            IReadOnlyList<HistoryEntry> recovered = history.Initialize();
            if (migratedLegacyProfile)
            {
                history.EnsureBaselineFile("memory");
            }

            RegisterMemoryFileAdaptersFromEntries(history, memoryStore);
            if (recovered.Count > 0)
            {
                _logger.LogInformation(
                    "Recovered {Count} interrupted history revision(s) for profile '{ProfileKey}'",
                    recovered.Count,
                    key);
            }
        }

        var pstate = new ProfileState(
            profile,
            schema,
            characterStore,
            locker,
            history,
            state,
            playerProfileAdapter,
            memoryStore,
            memorySearchIndex)
        {
            PromptPathError = promptPathError,
        };
        LoadHandoffLocked(pstate);
        if (playerProfileAdapter is not null)
        {
            SyncPlayerProfileStateLocked(pstate);
        }

        return pstate;
    }

    private string ResolveProfilesDirectory(GameProfile profile)
    {
        if (_profilesDirectoryOverride is not null)
        {
            return _profilesDirectoryOverride;
        }

        foreach (string? candidate in new[]
                 {
                     profile.PromptFile,
                     profile.CharacterFile,
                     profile.GearFile,
                     profile.HandoffFile,
                 })
        {
            if (string.IsNullOrWhiteSpace(candidate))
            {
                continue;
            }

            try
            {
                string full = Path.GetFullPath(candidate);
                string? directory = Path.GetDirectoryName(full);
                if (!string.IsNullOrEmpty(directory))
                {
                    return directory;
                }
            }
            catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException)
            {
                // Try the next configured file.
            }
        }

        return Directory.GetCurrentDirectory();
    }

    private bool MigrateLegacyPlayerProfileLocked(
        MemoryFileStore store,
        PlayerProfileAdapter? profileAdapter,
        JsonObject? characterState)
    {
        if (store.IndexExists())
        {
            return false;
        }

        IReadOnlyList<string> bullets = [];
        if (profileAdapter is not null)
        {
            try
            {
                bullets = profileAdapter.ReadBullets();
            }
            catch (MemoryOpError ex)
            {
                _logger.LogWarning(
                    "Could not read legacy player profile from {Path}: {Reason}",
                    profileAdapter.PromptPath,
                    ex.Message);
            }
        }

        IReadOnlyList<LegacyMemoryNote> legacyNotes = ReadLegacyNotes(characterState);
        return store.MigrateLegacyEntries(bullets, legacyNotes);
    }

    private static IReadOnlyList<LegacyMemoryNote> ReadLegacyNotes(JsonObject? characterState)
    {
        if (characterState?["notes"] is not JsonArray notesArray || notesArray.Count == 0)
        {
            return [];
        }

        var notes = new List<LegacyMemoryNote>(notesArray.Count);
        foreach (JsonNode? item in notesArray)
        {
            if (item is not JsonObject noteObj)
            {
                continue;
            }

            string text = GetString(noteObj, "text");
            if (string.IsNullOrWhiteSpace(text))
            {
                continue;
            }

            string createdAt = GetString(noteObj, "created_at");
            notes.Add(new LegacyMemoryNote(
                text,
                string.IsNullOrWhiteSpace(createdAt) ? null : createdAt));
        }

        return notes;
    }

    private static void RegisterMemoryFileAdaptersFromDisk(
        HistoryStore history,
        MemoryFileStore store)
    {
        foreach (MemoryFileEntry entry in store.ListFiles())
        {
            if (entry.Kind == "topic")
            {
                history.RegisterFileAdapter(
                    "memory_topic:" + entry.DisplayName,
                    new MemoryTopicHistoryAdapter(store, entry.DisplayName));
            }
            else if (entry.Kind == "journal")
            {
                history.RegisterFileAdapter(
                    "memory_journal:" + entry.DisplayName,
                    new MemoryJournalHistoryAdapter(store, entry.DisplayName));
            }
        }
    }

    private static void RegisterMemoryFileAdaptersFromEntries(
        HistoryStore history,
        MemoryFileStore store)
    {
        foreach (HistoryEntry entry in history.Entries())
        {
            foreach (string fileName in entry.Files)
            {
                if (!HistoryStore.TryParseDynamicSnapshotFileName(fileName, out string role))
                {
                    continue;
                }

                if (role.StartsWith("memory_topic:", StringComparison.Ordinal))
                {
                    string slug = role["memory_topic:".Length..];
                    history.RegisterFileAdapter(role, new MemoryTopicHistoryAdapter(store, slug));
                }
                else if (role.StartsWith("memory_journal:", StringComparison.Ordinal))
                {
                    string month = role["memory_journal:".Length..];
                    history.RegisterFileAdapter(role, new MemoryJournalHistoryAdapter(store, month));
                }
            }
        }
    }

    private static void RegisterMemoryFileAdapterForRole(
        HistoryStore history,
        MemoryFileStore store,
        string role)
    {
        if (role.StartsWith("memory_topic:", StringComparison.Ordinal))
        {
            string slug = role["memory_topic:".Length..];
            history.RegisterFileAdapter(role, new MemoryTopicHistoryAdapter(store, slug));
        }
        else if (role.StartsWith("memory_journal:", StringComparison.Ordinal))
        {
            string month = role["memory_journal:".Length..];
            history.RegisterFileAdapter(role, new MemoryJournalHistoryAdapter(store, month));
        }
    }

    private static string HistoryParent(GameProfile profile)
    {
        foreach (string? candidate in new[]
                 {
                     profile.CharacterFile,
                     profile.HandoffFile,
                     profile.GearFile,
                     profile.PromptFile,
                 })
        {
            if (!string.IsNullOrEmpty(candidate))
            {
                string dir = Path.GetDirectoryName(candidate) ?? "";
                return dir.Length == 0 ? "." : dir;
            }
        }

        return ".";
    }

    private string ResolveWorkspaceRoot(GameProfile profile)
    {
        if (_workspaceRoot is not null)
        {
            return _workspaceRoot;
        }

        foreach (string? raw in new[]
                 {
                     profile.PromptFile,
                     profile.CharacterFile,
                     profile.GearFile,
                     profile.HandoffFile,
                 })
        {
            if (string.IsNullOrWhiteSpace(raw))
            {
                continue;
            }

            string full;
            try
            {
                full = Path.GetFullPath(raw);
            }
            catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException)
            {
                continue;
            }

            DirectoryInfo? directory = new FileInfo(full).Directory;
            while (directory is not null)
            {
                if (string.Equals(directory.Name, "profiles", StringComparison.OrdinalIgnoreCase)
                    && directory.Parent is not null)
                {
                    return directory.Parent.FullName;
                }

                directory = directory.Parent;
            }
        }

        if (!string.IsNullOrWhiteSpace(profile.PromptFile))
        {
            try
            {
                string full = Path.GetFullPath(profile.PromptFile);
                return Path.GetDirectoryName(full) ?? Directory.GetCurrentDirectory();
            }
            catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException)
            {
                // Fall through to the current directory.
            }
        }

        return Directory.GetCurrentDirectory();
    }

    private void LoadHandoffLocked(ProfileState pstate)
    {
        string? pathStr = pstate.Profile.HandoffFile;
        if (string.IsNullOrEmpty(pathStr))
        {
            pstate.Handoff = null;
            pstate.HandoffText = null;
            pstate.HandoffStat = null;
            pstate.HandoffInvalid = false;
            return;
        }

        pstate.HandoffStat = FileStat(pathStr);
        if (!File.Exists(pathStr))
        {
            pstate.Handoff = null;
            pstate.HandoffText = null;
            pstate.HandoffInvalid = false;
            return;
        }

        string text;
        try
        {
            text = File.ReadAllText(pathStr);
        }
        catch (Exception ex) when (IsFileAccessException(ex))
        {
            _logger.LogWarning("Could not read handoff {Path}: {Reason}", pathStr, ex.Message);
            pstate.Handoff = null;
            pstate.HandoffText = null;
            pstate.HandoffInvalid = true;
            return;
        }

        pstate.HandoffText = text;
        try
        {
            pstate.Handoff = HandoffCodec.ParseHandoffMarkdown(text);
            pstate.HandoffInvalid = false;
        }
        catch (HandoffRejected ex)
        {
            _logger.LogWarning("Invalid handoff file {Path}: {Reason}", pathStr, ex.Reason);
            pstate.Handoff = null;
            pstate.HandoffInvalid = true;
        }
    }

    private ProfileState GetProfileState(string profileKey)
    {
        if (!_profiles.TryGetValue(profileKey, out ProfileState? pstate))
        {
            throw new MemoryOpError(
                MemoryErrorCodes.ValidationError,
                $"Unknown profile: '{profileKey}'");
        }

        if (pstate.History is not null)
        {
            pstate.History.HistoryLimit = Math.Max(1, _cfg.Memory.HistoryLimit);
        }

        return pstate;
    }

    private void EnsureEnabled()
    {
        if (!_cfg.Memory.Enabled)
        {
            throw new MemoryOpError(
                MemoryErrorCodes.NotApplicable,
                "Memory is disabled",
                hint: "Enable memory in config.toml or Settings, then retry.");
        }
    }

    private void FireEvents(IReadOnlyList<MemoryEvent> events)
    {
        if (events.Count == 0)
        {
            return;
        }

        List<Action<MemoryEvent>> listeners;
        lock (_lock)
        {
            listeners = [.. _listeners];
        }

        foreach (MemoryEvent memoryEvent in events)
        {
            foreach (Action<MemoryEvent> listener in listeners)
            {
                try
                {
                    listener(memoryEvent);
                }
                catch (Exception ex)
                {
                    _logger.LogError(
                        ex,
                        "Memory listener failed for rev {Rev}",
                        memoryEvent.Rev);
                }
            }
        }
    }

    private MemoryEvent? ReconcileLocked(string profileKey)
    {
        ProfileState pstate = GetProfileState(profileKey);
        var updates = new Dictionary<string, string?>(StringComparer.Ordinal);
        var rolesChanged = new List<string>();

        if (pstate.CharacterStore is not null)
        {
            CharacterStore store = pstate.CharacterStore;
            if (store.HasChanged() && store.ReloadIfChanged())
            {
                if (store.LoadError is not null)
                {
                    _logger.LogWarning(
                        "Character memory file {Path} is corrupt; keeping last valid state until restored",
                        store.Path);
                }
                else
                {
                    bool readOk = true;
                    string? characterText = null;
                    try
                    {
                        characterText = File.Exists(store.Path)
                            ? File.ReadAllText(store.Path)
                            : null;
                    }
                    catch (Exception ex) when (IsFileAccessException(ex))
                    {
                        readOk = false;
                        _logger.LogWarning(
                            "Could not read character file {Path} during reconcile: {Reason}",
                            store.Path,
                            ex.Message);
                    }

                    if (readOk)
                    {
                        updates["character"] = characterText;
                        rolesChanged.Add("character");
                        pstate.State = MemSchema.NormalizeState(
                            store.Data,
                            pstate.Schema.Key,
                            profileKey);
                    }
                }
            }
        }

        if (pstate.Locker is not null)
        {
            GearLocker locker = pstate.Locker;
            if (locker.ReloadIfChanged())
            {
                bool readOk = true;
                string? gearText = null;
                try
                {
                    gearText = File.Exists(locker.FilePath)
                        ? File.ReadAllText(locker.FilePath)
                        : null;
                }
                catch (Exception ex) when (IsFileAccessException(ex))
                {
                    readOk = false;
                    _logger.LogWarning(
                        "Could not read gear file {Path} during reconcile: {Reason}",
                        locker.FilePath,
                        ex.Message);
                }

                if (readOk)
                {
                    updates["gear"] = gearText;
                    rolesChanged.Add("gear");
                }
            }
        }

        if (!string.IsNullOrEmpty(pstate.Profile.HandoffFile))
        {
            string path = pstate.Profile.HandoffFile;
            (long MtimeTicks, long Size)? currentStat = FileStat(path);
            if (currentStat != pstate.HandoffStat)
            {
                if (!File.Exists(path))
                {
                    pstate.Handoff = null;
                    pstate.HandoffText = null;
                    pstate.HandoffInvalid = false;
                    updates["handoff"] = null;
                    rolesChanged.Add("handoff");
                }
                else
                {
                    bool readOk = true;
                    string text = "";
                    try
                    {
                        text = File.ReadAllText(path);
                    }
                    catch (Exception ex) when (IsFileAccessException(ex))
                    {
                        readOk = false;
                        _logger.LogWarning(
                            "Could not read handoff file {Path} during reconcile: {Reason}",
                            path,
                            ex.Message);
                    }

                    if (readOk)
                    {
                        pstate.HandoffText = text;
                        try
                        {
                            pstate.Handoff = HandoffCodec.ParseHandoffMarkdown(text);
                            pstate.HandoffInvalid = false;
                        }
                        catch (HandoffRejected ex)
                        {
                            _logger.LogWarning(
                                "Invalid handoff file {Path}: {Reason}",
                                path,
                                ex.Reason);
                            pstate.Handoff = null;
                            pstate.HandoffInvalid = true;
                        }

                        updates["handoff"] = text;
                        rolesChanged.Add("handoff");
                    }
                }
            }
        }

        if (pstate.PlayerProfileAdapter is not null)
        {
            PlayerProfileAdapter adapter = pstate.PlayerProfileAdapter;
            (long MtimeTicks, long Size)? currentStat = FileStat(adapter.PromptPath);
            if (currentStat != pstate.PlayerProfileStat)
            {
                pstate.PlayerProfileStat = currentStat;
                bool readOk = true;
                IReadOnlyList<string> bullets = [];
                try
                {
                    bullets = adapter.ReadBullets();
                }
                catch (Exception ex) when (ex is MemoryOpError || IsFileAccessException(ex))
                {
                    readOk = false;
                    _logger.LogWarning(
                        "Could not read player profile {Path} during reconcile: {Reason}",
                        adapter.PromptPath,
                        ex.Message);
                }

                if (readOk)
                {
                    string hash = PlayerProfileHash(bullets);
                    if (!string.Equals(hash, pstate.PlayerProfileBulletsHash, StringComparison.Ordinal))
                    {
                        pstate.PlayerProfileBulletsHash = hash;
                        updates["player_profile"] = bullets.Count == 0
                            ? null
                            : PlayerProfileSection.RenderBlock(bullets) + "\n";
                        rolesChanged.Add("player_profile");
                    }
                }
            }
        }

        if (rolesChanged.Count == 0)
        {
            return null;
        }

        if (pstate.History is null)
        {
            return null;
        }

        int rev = pstate.History.NextRev();
        var kinds = new List<string>(rolesChanged.Count);
        var kindEnums = new HashSet<ChangeKind>();
        var changes = new List<ChangeSummary>(rolesChanged.Count);
        foreach (string role in rolesChanged)
        {
            (ChangeKind Kind, string Label) descriptor = role switch
            {
                "character" => (ChangeKind.Character, "Recovered external edit in character memory"),
                "gear" => (ChangeKind.Gear, "Recovered external edit in gear locker"),
                "handoff" => (ChangeKind.Handoff, "Recovered external edit in session handoff"),
                "player_profile" => (ChangeKind.PlayerProfile, "Recovered external edit in player profile"),
                _ => throw new InvalidOperationException($"Unknown role: {role}"),
            };
            kinds.Add(descriptor.Kind.ToWire());
            kindEnums.Add(descriptor.Kind);
            changes.Add(new ChangeSummary
            {
                Kind = descriptor.Kind,
                Label = descriptor.Label,
                Rev = rev,
                Origin = MemoryOrigin.Recovered,
                Undoable = true,
            });
        }

        HistoryEntry line = pstate.History.Commit(
            updates,
            new HistoryCommitMeta
            {
                Rev = rev,
                Origin = "recovered",
                SessionId = null,
                TurnId = null,
                Kinds = kinds,
                Summary = "Recovered external edit",
                Reason = "",
                Ops = [],
                Undoes = null,
            });
        int actualRev = line.Rev;
        pstate.CharacterStore?.SyncStat();
        pstate.Locker?.SyncStat();
        if (!string.IsNullOrEmpty(pstate.Profile.HandoffFile))
        {
            pstate.HandoffStat = FileStat(pstate.Profile.HandoffFile);
        }

        SyncPlayerProfileStateLocked(pstate);

        if (actualRev != rev)
        {
            changes = changes
                .Select(change => new ChangeSummary
                {
                    Kind = change.Kind,
                    Label = change.Label,
                    Rev = actualRev,
                    Origin = change.Origin,
                    Undoable = change.Undoable,
                    Undoes = change.Undoes,
                })
                .ToList();
        }

        return new MemoryEvent
        {
            ProfileKey = profileKey,
            Rev = actualRev,
            Origin = MemoryOrigin.Recovered,
            Changes = changes,
            TurnId = null,
            SessionId = null,
            FromCurrentSession = false,
            Kinds = kindEnums,
        };
    }

    private (ApplyResult Result, MemoryEvent? Event) ApplyLocked(
        string profileKey,
        OpsRequest request,
        MemoryOrigin origin,
        string? sessionId)
    {
        ProfileState pstate = GetProfileState(profileKey);
        var rawPayload = new JsonObject();
        var requestOps = new JsonArray();
        foreach (JsonObject op in request.Ops)
        {
            requestOps.Add(op.DeepClone());
        }

        rawPayload["ops"] = requestOps;
        if (!string.IsNullOrEmpty(request.Reason))
        {
            rawPayload["reason"] = request.Reason;
        }

        IReadOnlyList<JsonObject> validatedOps = MemSchema.ValidateOpsPayload(
            rawPayload,
            pstate.Schema.Key);

        foreach (JsonObject op in validatedOps)
        {
            string opName = GetString(op, "op");
            if (MemSchema.IsGearOp(opName))
            {
                if (!string.IsNullOrEmpty(pstate.Profile.GearFile) && pstate.Locker is not null)
                {
                    continue;
                }

                throw new MemoryOpError(
                    MemoryErrorCodes.NotApplicable,
                    $"Profile '{profileKey}' has no gear locker configured");
            }

            if (MemSchema.IsPlayerProfileOp(opName))
            {
                if (pstate.PlayerProfileAdapter is null)
                {
                    throw new MemoryOpError(
                        MemoryErrorCodes.ValidationError,
                        pstate.PromptPathError
                            ?? $"Profile '{profileKey}' has no prompt_file configured for player profile");
                }

                continue;
            }

            if (MemSchema.IsMemoryOp(opName))
            {
                continue;
            }

            if (pstate.CharacterStore is null || string.IsNullOrEmpty(pstate.Profile.CharacterFile))
            {
                throw new MemoryOpError(
                    MemoryErrorCodes.NotApplicable,
                    $"Character memory is disabled for profile '{profileKey}'");
            }

            if (pstate.CharacterStore.LoadError is not null)
            {
                throw new MemoryOpError(
                    MemoryErrorCodes.HistoryConflict,
                    "Character memory could not be read and must be restored before making changes",
                    hint: "Restore the last saved version in My Build, or run backseat-mem undo first.");
            }
        }

        TurnContext? ctx = _latestTurn.GetValueOrDefault(profileKey);
        string? turnId = ctx?.TurnId;
        PttMode? mode = ctx?.Mode;
        string source = MemSchema.SourceForOrigin(origin, mode);
        bool fromScreenshot = ctx?.Mode == PttMode.Vision;
        string now = NowIso();

        var candidateState = (JsonObject)pstate.State.DeepClone();
        GearClone? gearClone = null;
        try
        {
            var changesByIndex = new Dictionary<int, List<OpChange>>();

            for (int index = 0; index < validatedOps.Count; index++)
            {
                JsonObject op = validatedOps[index];
                string opName = GetString(op, "op");
                if (opName == "gear.set")
                {
                    if (pstate.Locker is null)
                    {
                        throw new MemoryOpError(
                            MemoryErrorCodes.NotApplicable,
                            $"Profile '{profileKey}' has no gear locker configured");
                    }

                    gearClone ??= new GearClone(pstate.Locker);
                    GearLocker locker = gearClone.Locker;
                    string rawText;
                    string suffix = "";
                    string? explicitSlot = op.TryGetPropertyValue("slot", out JsonNode? slotNode)
                        && slotNode is not null
                        ? GetString(op, "slot")
                        : null;

                    if (op.TryGetPropertyValue("from_clipboard", out JsonNode? clipNode)
                        && clipNode is not null
                        && JsonHelpers.TryGetInt(clipNode, out int clipIndex))
                    {
                        if (ctx is null || clipIndex > ctx.ClipboardItems.Count)
                        {
                            throw new MemoryOpError(
                                MemoryErrorCodes.ClipboardUnavailable,
                                $"Clipboard item {clipIndex.ToString(CultureInfo.InvariantCulture)} is not available for this turn",
                                hint: "Copy the item with Ctrl+C before asking to save it.");
                        }

                        rawText = ctx.ClipboardItems[clipIndex - 1] ?? "";
                        ParsedPoe2Item parsedClip;
                        try
                        {
                            parsedClip = ItemParser.Parse(rawText);
                        }
                        catch (FormatException ex)
                        {
                            throw new MemoryOpError(
                                MemoryErrorCodes.ClipboardUnavailable,
                                $"Clipboard item {clipIndex.ToString(CultureInfo.InvariantCulture)} is not an equippable item: {ex.Message}");
                        }

                        if (ItemParser.HasReservedPromptMarkers(parsedClip.RawText))
                        {
                            throw new MemoryOpError(
                                MemoryErrorCodes.ValidationError,
                                $"ops[{index.ToString(CultureInfo.InvariantCulture)}].from_clipboard: must not contain reserved prompt markers");
                        }

                        if (explicitSlot is not null)
                        {
                            try
                            {
                                ItemParser.ValidateExplicitSlot(parsedClip, explicitSlot);
                            }
                            catch (FormatException ex)
                            {
                                throw new MemoryOpError(
                                    MemoryErrorCodes.ValidationError,
                                    $"ops[{index.ToString(CultureInfo.InvariantCulture)}].slot: {ex.Message}");
                            }
                        }
                    }
                    else if (op.ContainsKey("item_text"))
                    {
                        rawText = GetString(op, "item_text");
                        ParsedPoe2Item parsedPreview;
                        try
                        {
                            parsedPreview = ItemParser.Parse(rawText);
                        }
                        catch (FormatException ex)
                        {
                            throw new MemoryOpError(
                                MemoryErrorCodes.ValidationError,
                                $"ops[{index.ToString(CultureInfo.InvariantCulture)}].item_text: {ex.Message}");
                        }

                        if (explicitSlot is not null)
                        {
                            try
                            {
                                ItemParser.ValidateExplicitSlot(parsedPreview, explicitSlot);
                            }
                            catch (FormatException ex)
                            {
                                throw new MemoryOpError(
                                    MemoryErrorCodes.ValidationError,
                                    $"ops[{index.ToString(CultureInfo.InvariantCulture)}].slot: {ex.Message}");
                            }
                        }
                    }
                    else
                    {
                        JsonObject item = op["item"] as JsonObject ?? new JsonObject();
                        TranscribedItem transcribed = TranscribedItemFromJson(item);
                        rawText = ItemParser.RenderTranscribedItem(
                            transcribed,
                            fromScreenshot: fromScreenshot);
                        suffix = fromScreenshot ? " (from screenshot)" : "";
                        ParsedPoe2Item parsedPreview;
                        try
                        {
                            parsedPreview = ItemParser.Parse(rawText);
                        }
                        catch (FormatException ex)
                        {
                            throw new MemoryOpError(
                                MemoryErrorCodes.ValidationError,
                                $"ops[{index.ToString(CultureInfo.InvariantCulture)}].item: {ex.Message}");
                        }

                        if (explicitSlot is not null)
                        {
                            try
                            {
                                ItemParser.ValidateExplicitSlot(parsedPreview, explicitSlot);
                            }
                            catch (FormatException ex)
                            {
                                throw new MemoryOpError(
                                    MemoryErrorCodes.ValidationError,
                                    $"ops[{index.ToString(CultureInfo.InvariantCulture)}].slot: {ex.Message}");
                            }
                        }
                    }

                    ParsedPoe2Item stored;
                    try
                    {
                        stored = locker.SetItem(rawText, explicitSlot);
                    }
                    catch (FormatException ex)
                    {
                        throw new MemoryOpError(
                            MemoryErrorCodes.ValidationError,
                            $"ops[{index.ToString(CultureInfo.InvariantCulture)}]: {ex.Message}");
                    }

                    changesByIndex[index] =
                    [
                        new OpChange("gear", $"Updated {stored.Slot} -> {stored.Name}{suffix}"),
                    ];
                }
                else if (opName == "gear.remove")
                {
                    if (pstate.Locker is null)
                    {
                        throw new MemoryOpError(
                            MemoryErrorCodes.NotApplicable,
                            $"Profile '{profileKey}' has no gear locker configured");
                    }

                    gearClone ??= new GearClone(pstate.Locker);
                    string slot = GetString(op, "slot");
                    if (!gearClone.Locker.RemoveSlot(slot))
                    {
                        throw new MemoryOpError(
                            MemoryErrorCodes.NotApplicable,
                            $"Slot '{slot}' is already empty");
                    }

                    changesByIndex[index] = [new OpChange("gear", $"Removed {slot}")];
                }
            }

            string todayUtc = _utcNow().UtcDateTime.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
            var memoryStaged = new Dictionary<string, string?>(StringComparer.Ordinal);
            var memoryOriginals = new Dictionary<string, string?>(StringComparer.Ordinal);
            var memoryOpIndexes = new List<int>();
            HashSet<string>? topicSlugs = null;

            HashSet<string> GetTopicSlugs()
            {
                topicSlugs ??= new HashSet<string>(
                    pstate.MemoryStore.ListFiles()
                        .Where(entry => string.Equals(entry.Kind, "topic", StringComparison.Ordinal))
                        .Select(entry => entry.DisplayName),
                    StringComparer.OrdinalIgnoreCase);
                return topicSlugs;
            }

            string? GetStagedMemory(string role)
            {
                if (memoryStaged.TryGetValue(role, out string? staged))
                {
                    return staged;
                }

                string? original;
                if (role == "memory")
                {
                    original = pstate.MemoryStore.ReadIndexRaw();
                }
                else if (role.StartsWith("memory_topic:", StringComparison.Ordinal))
                {
                    original = pstate.MemoryStore.ReadTopic(role["memory_topic:".Length..]);
                }
                else if (role.StartsWith("memory_journal:", StringComparison.Ordinal))
                {
                    original = pstate.MemoryStore.ReadJournalRaw(role["memory_journal:".Length..]);
                }
                else
                {
                    original = null;
                }

                memoryStaged[role] = original;
                memoryOriginals[role] = original;
                return original;
            }

            void SetStagedMemory(string role, string? value)
            {
                _ = GetStagedMemory(role);
                memoryStaged[role] = value;
            }

            for (int index = 0; index < validatedOps.Count; index++)
            {
                JsonObject op = validatedOps[index];
                string opName = GetString(op, "op");
                if (!MemSchema.IsMemoryOp(opName))
                {
                    continue;
                }

                memoryOpIndexes.Add(index);
                string? date = op.TryGetPropertyValue("date", out JsonNode? dateNode) && dateNode is not null
                    ? GetString(op, "date")
                    : null;
                OpChange? memoryChange = null;
                List<OpChange>? extraMemoryChanges = null;
                switch (opName)
                {
                    case "memory.add":
                    {
                        string fact = GetString(op, "fact");
                        MemoryDefenseResult defense = DefenseFilter.SanitizeFact(fact);
                        if (!defense.Accepted)
                        {
                            throw DefenseRejected(index, "fact", defense);
                        }

                        fact = defense.SanitizedText;
                        op["fact"] = fact;
                        string factDate = date ?? todayUtc;
                        string current = GetStagedMemory("memory") ?? "";
                        List<MemoryFactLine> facts = MemoryFileStore.ParseFacts(current).ToList();
                        string factKey = ObservationRefiner.NormalizeFactKey(fact);
                        bool duplicateExists = factKey.Length > 0
                            && facts.Any(item => string.Equals(
                                ObservationRefiner.NormalizeFactKey(item.Text),
                                factKey,
                                StringComparison.Ordinal));
                        if (!duplicateExists)
                        {
                            int insertAt = 0;
                            while (insertAt < facts.Count
                                && string.CompareOrdinal(facts[insertAt].Date, factDate) > 0)
                            {
                                insertAt++;
                            }

                            facts.Insert(insertAt, new MemoryFactLine { Date = factDate, Text = fact });
                            MemoryRefinementPlan plan = new ObservationRefiner(_utcNow)
                                .BuildAddPlan(facts);
                            bool factKept = plan.KeptFacts.Any(item =>
                                string.Equals(item.Date, factDate, StringComparison.Ordinal)
                                && string.Equals(item.Text, fact, StringComparison.Ordinal));
                            if (factKept)
                            {
                                string next = SerializeFactsChecked(plan.KeptFacts.ToList());
                                if (!string.Equals(next, current, StringComparison.Ordinal))
                                {
                                    SetStagedMemory("memory", next);
                                    memoryChange = new OpChange(
                                        "memory",
                                        "Saved memory",
                                        $"Saved memory -> {TruncateText(fact, 60)}");
                                    foreach (RefinementChange change in plan.Report.Changes)
                                    {
                                        if (change.Before is null)
                                        {
                                            continue;
                                        }

                                        bool superseded = string.Equals(
                                            change.Kind,
                                            RefinementChangeKinds.Superseded,
                                            StringComparison.Ordinal);
                                        extraMemoryChanges ??= [];
                                        extraMemoryChanges.Add(new OpChange(
                                            "memory",
                                            superseded
                                                ? "Retired superseded memory"
                                                : "Merged duplicate memory",
                                            superseded
                                                ? $"Retired superseded memory -> {TruncateText(change.Before.Text, 60)}"
                                                : $"Merged duplicate memory -> {TruncateText(change.Before.Text, 60)}"));
                                    }
                                }
                            }
                        }

                        break;
                    }

                    case "memory.replace":
                    {
                        string match = GetString(op, "match");
                        string fact = GetString(op, "fact");
                        MemoryDefenseResult defense = DefenseFilter.SanitizeFact(fact);
                        if (!defense.Accepted)
                        {
                            throw DefenseRejected(index, "fact", defense);
                        }

                        fact = defense.SanitizedText;
                        op["fact"] = fact;
                        string factDate = date ?? todayUtc;
                        string current = GetStagedMemory("memory") ?? "";
                        var facts = MemoryFileStore.ParseFacts(current).ToList();
                        int matchIndex = FindUniqueFactIndex(facts, match, "memory.replace");
                        facts[matchIndex] = new MemoryFactLine { Date = factDate, Text = fact };
                        string next = SerializeFactsChecked(facts);
                        SetStagedMemory("memory", next);
                        memoryChange = new OpChange(
                            "memory",
                            "Updated memory",
                            $"Updated memory -> {TruncateText(fact, 60)}");
                        break;
                    }

                    case "memory.forget":
                    {
                        string match = GetString(op, "match");
                        string current = GetStagedMemory("memory") ?? "";
                        var facts = MemoryFileStore.ParseFacts(current).ToList();
                        int matchIndex = FindUniqueFactIndex(facts, match, "memory.forget");
                        facts.RemoveAt(matchIndex);
                        SetStagedMemory("memory", MemoryFileStore.SerializeFacts(facts));
                        memoryChange = new OpChange("memory", "Forgot memory");
                        break;
                    }

                    case "memory.topic_write":
                    {
                        string slug = GetString(op, "slug");
                        string content = GetString(op, "content");
                        MemoryDefenseResult defense = DefenseFilter.SanitizeText(
                            content,
                            maxChars: MemoryGuardrails.MaxTopicBytes,
                            allowNewlines: true);
                        if (!defense.Accepted)
                        {
                            throw DefenseRejected(index, "content", defense);
                        }

                        content = defense.SanitizedText;
                        op["content"] = content;
                        string role = "memory_topic:" + slug;
                        string? existing = GetStagedMemory(role);
                        if (!string.Equals(existing, content, StringComparison.Ordinal))
                        {
                            HashSet<string> topics = GetTopicSlugs();
                            if (!topics.Contains(slug)
                                && topics.Count >= MemoryGuardrails.MaxTopicsPerProfile)
                            {
                                throw new MemoryOpError(
                                    MemoryErrorCodes.ValidationError,
                                    $"At most {MemoryGuardrails.MaxTopicsPerProfile} topic files are allowed per profile",
                                    hint: "Remove an unused topic first.");
                            }

                            topics.Add(slug);
                            SetStagedMemory(role, content);
                            memoryChange = new OpChange("memory_topic", $"Saved topic -> {slug}");
                        }

                        break;
                    }

                    case "memory.topic_remove":
                    {
                        string slug = GetString(op, "slug");
                        string role = "memory_topic:" + slug;
                        string? existing = GetStagedMemory(role);
                        if (existing is not null)
                        {
                            GetTopicSlugs().Remove(slug);
                            SetStagedMemory(role, null);
                            memoryChange = new OpChange("memory_topic", $"Removed topic -> {slug}");
                        }

                        break;
                    }

                    case "memory.journal_add":
                    {
                        string entry = GetString(op, "entry");
                        MemoryDefenseResult defense = DefenseFilter.SanitizeFact(entry);
                        if (!defense.Accepted)
                        {
                            throw DefenseRejected(index, "entry", defense);
                        }

                        entry = defense.SanitizedText;
                        op["entry"] = entry;
                        string entryDate = date ?? todayUtc;
                        string month = entryDate[..7];
                        string role = "memory_journal:" + month;
                        string current = GetStagedMemory(role) ?? "";
                        string journalLine = $"- {entryDate} {entry}";
                        string[] existingLines = current
                            .Split('\n')
                            .Select(item => item.TrimEnd('\r').Trim())
                            .Where(item => item.Length > 0)
                            .ToArray();
                        if (!existingLines.Contains(journalLine, StringComparer.Ordinal))
                        {
                            var builder = new StringBuilder(current);
                            if (builder.Length > 0 && builder[^1] != '\n')
                            {
                                builder.Append('\n');
                            }

                            builder.Append(journalLine).Append('\n');
                            string next = builder.ToString();
                            CheckJournalCaps(next, month);
                            SetStagedMemory(role, next);
                            memoryChange = new OpChange(
                                "memory_journal",
                                "Logged milestone",
                                $"Logged milestone -> {TruncateText(entry, 60)}");
                        }

                        break;
                    }
                }

                if (memoryChange is not null)
                {
                    var memoryChanges = new List<OpChange> { memoryChange };
                    if (extraMemoryChanges is not null)
                    {
                        memoryChanges.AddRange(extraMemoryChanges);
                    }

                    changesByIndex[index] = memoryChanges;
                }
            }

            var memoryUpdates = new Dictionary<string, string?>(StringComparer.Ordinal);
            foreach (KeyValuePair<string, string?> pair in memoryStaged)
            {
                string? original = memoryOriginals[pair.Key];
                if (string.Equals(pair.Value, original, StringComparison.Ordinal))
                {
                    continue;
                }

                if (pair.Key == "memory")
                {
                    memoryUpdates[pair.Key] = pair.Value ?? "";
                }
                else
                {
                    memoryUpdates[pair.Key] = pair.Value;
                }
            }

            if (memoryUpdates.Count == 0)
            {
                foreach (int memoryIndex in memoryOpIndexes)
                {
                    changesByIndex.Remove(memoryIndex);
                }
            }

            var stateOps = new List<JsonObject>(validatedOps.Count);
            var stateOriginalIndexes = new List<int>(validatedOps.Count);
            var profileOps = new List<JsonObject>();
            var profileOriginalIndexes = new List<int>();
            for (int index = 0; index < validatedOps.Count; index++)
            {
                JsonObject op = validatedOps[index];
                string opName = GetString(op, "op");
                if (MemSchema.IsPlayerProfileOp(opName))
                {
                    profileOps.Add(op);
                    profileOriginalIndexes.Add(index);
                }
                else if (MemSchema.IsMemoryOp(opName))
                {
                    continue;
                }
                else
                {
                    stateOps.Add(op);
                    stateOriginalIndexes.Add(index);
                }
            }

            OpApplyResult charResult = MemSchema.ApplyOps(
                candidateState,
                stateOps,
                pstate.Schema.Key,
                now,
                defaultSource: source,
                confirmedByPlayer: request.Confirm);
            JsonObject newState = charResult.State;
            foreach (KeyValuePair<int, IReadOnlyList<OpChange>> pair in charResult.Changes)
            {
                changesByIndex[stateOriginalIndexes[pair.Key]] = pair.Value.ToList();
            }

            IReadOnlyList<string> currentProfileBullets = pstate.PlayerProfileAdapter?.ReadBullets() ?? [];
            IReadOnlyList<string> finalProfileBullets = currentProfileBullets;
            OpApplyResult? profileResult = null;
            if (profileOps.Count > 0)
            {
                var profileState = new JsonObject
                {
                    ["player_profile"] = BulletArray(currentProfileBullets),
                };
                profileResult = MemSchema.ApplyOps(
                    profileState,
                    profileOps,
                    pstate.Schema.Key,
                    now,
                    defaultSource: source,
                    confirmedByPlayer: request.Confirm);
                finalProfileBullets = ReadBulletArray(profileResult.State["player_profile"]);
                foreach (KeyValuePair<int, IReadOnlyList<OpChange>> pair in profileResult.Changes)
                {
                    changesByIndex[profileOriginalIndexes[pair.Key]] = pair.Value.ToList();
                }
            }

            if (changesByIndex.Count == 0)
            {
                return (
                    new ApplyResult
                    {
                        Rev = CurrentRev(pstate),
                        Summary = "No changes",
                        Changes = [],
                        DryRun = request.DryRun,
                        NoOp = true,
                    },
                    null);
            }

            if (_cfg.Memory.ConfirmMassChanges
                && !request.Confirm
                && charResult.Changes.Count > 0)
            {
                string? massSummary = MemSchema.DescribeMassChange(
                    pstate.State,
                    newState,
                    pstate.Schema.Key);
                if (!string.IsNullOrEmpty(massSummary))
                {
                    throw new MemoryOpError(
                        MemoryErrorCodes.NeedsConfirmation,
                        massSummary,
                        hint: "Ask the player to confirm, then retry with confirm set to true.",
                        details: new Dictionary<string, object?>(StringComparer.Ordinal)
                        {
                            ["summary"] = massSummary,
                        });
                }
            }

            var orderedChanges = new List<OpChange>();
            foreach (int index in changesByIndex.Keys.OrderBy(index => index))
            {
                orderedChanges.AddRange(changesByIndex[index]);
            }

            string summary = string.Join("; ", orderedChanges.Select(change => change.Summary ?? change.Label));
            var kinds = new List<string>();
            foreach (OpChange change in orderedChanges)
            {
                if (!kinds.Contains(change.Kind, StringComparer.Ordinal))
                {
                    kinds.Add(change.Kind);
                }
            }

            if (request.DryRun)
            {
                int currentRev = CurrentRev(pstate);
                List<ChangeSummary> drySummaries = orderedChanges
                    .Select(change => new ChangeSummary
                    {
                        Kind = ContractEnumMaps.ParseChangeKind(change.Kind),
                        Label = change.Label,
                        Rev = currentRev,
                        Origin = origin,
                        Undoable = true,
                    })
                    .ToList();
                return (
                    new ApplyResult
                    {
                        Rev = currentRev,
                        Summary = summary,
                        Changes = drySummaries,
                        DryRun = true,
                        NoOp = false,
                    },
                    null);
            }

            if (pstate.History is null)
            {
                throw new MemoryOpError(
                    MemoryErrorCodes.IoError,
                    $"Memory storage is not configured for profile '{profileKey}'");
            }

            bool charChanged = charResult.Changes.Count > 0;
            bool gearChanged = orderedChanges.Any(change => change.Kind == "gear");
            bool profileChanged = profileResult is not null && profileResult.Changes.Count > 0;
            int rev = pstate.History.NextRev();
            var updates = new Dictionary<string, string?>(StringComparer.Ordinal);
            if (charChanged)
            {
                newState["rev"] = rev;
                if (string.IsNullOrEmpty(GetString(newState, "updated_at")))
                {
                    newState["updated_at"] = now;
                }

                updates["character"] = pstate.CharacterStore!.RenderBytes(newState);
            }

            if (gearChanged && gearClone is not null)
            {
                updates["gear"] = gearClone.Locker.Slots().Count > 0
                    ? gearClone.Locker.RenderBytes()
                    : null;
            }

            if (profileChanged)
            {
                updates["player_profile"] = finalProfileBullets.Count == 0
                    ? null
                    : PlayerProfileSection.RenderBlock(finalProfileBullets) + "\n";
            }

            foreach (KeyValuePair<string, string?> pair in memoryUpdates)
            {
                if (pair.Key != "memory")
                {
                    RegisterMemoryFileAdapterForRole(pstate.History, pstate.MemoryStore, pair.Key);
                }

                updates[pair.Key] = pair.Value;
            }

            HistoryEntry line = pstate.History.Commit(
                updates,
                new HistoryCommitMeta
                {
                    Rev = rev,
                    Origin = origin.ToWire(),
                    SessionId = sessionId,
                    TurnId = turnId,
                    Kinds = kinds,
                    Summary = summary,
                    Reason = request.Reason ?? "",
                    Ops = validatedOps,
                    Undoes = null,
                });
            rev = line.Rev;
            if (charChanged)
            {
                pstate.State = newState;
                pstate.CharacterStore!.SetData(newState);
                pstate.CharacterStore.SyncStat();
            }

            if (gearChanged && gearClone is not null && pstate.Locker is not null)
            {
                pstate.Locker.CopyStateFrom(gearClone.Locker);
                pstate.Locker.SyncStat();
            }

            if (profileChanged)
            {
                SyncPlayerProfileStateLocked(pstate, finalProfileBullets);
            }

            List<ChangeSummary> changeSummaries = orderedChanges
                .Select(change => new ChangeSummary
                {
                    Kind = ContractEnumMaps.ParseChangeKind(change.Kind),
                    Label = change.Label,
                    Rev = rev,
                    Origin = origin,
                    Undoable = true,
                })
                .ToList();
            var kindSet = new HashSet<ChangeKind>(changeSummaries.Select(change => change.Kind));
            var memoryEvent = new MemoryEvent
            {
                ProfileKey = profileKey,
                Rev = rev,
                Origin = origin,
                Changes = changeSummaries,
                TurnId = turnId,
                SessionId = sessionId,
                FromCurrentSession = IsCurrentSession(sessionId),
                Kinds = kindSet,
            };
            return (
                new ApplyResult
                {
                    Rev = rev,
                    Summary = summary,
                    Changes = changeSummaries,
                    DryRun = false,
                    NoOp = false,
                },
                memoryEvent);
        }
        finally
        {
            gearClone?.Dispose();
        }
    }

    private (ApplyResult Result, MemoryEvent Event) RestoreCorruptCharacterLocked(
        ProfileState pstate,
        string profileKey)
    {
        CharacterStore? store = pstate.CharacterStore;
        HistoryStore? history = pstate.History;
        if (store is null || history is null)
        {
            throw new MemoryOpError(
                MemoryErrorCodes.HistoryConflict,
                "No saved character memory version is available to restore",
                hint: "Add the information again in My Build.");
        }

        string filename = Path.GetFileName(store.Path);
        string? restoredText = null;
        IReadOnlyList<HistoryEntry> entries = history.Entries();
        for (int index = entries.Count - 1; index >= 0; index--)
        {
            HistoryEntry entry = entries[index];
            if (!entry.Files.Contains(filename, StringComparer.Ordinal))
            {
                continue;
            }

            string image = Path.Combine(history.RevDir(entry.Rev), filename);
            if (!File.Exists(image))
            {
                continue;
            }

            try
            {
                byte[] bytes = File.ReadAllBytes(image);
                string candidate = StrictUtf8.GetString(bytes);
                JsonNode? parsed = JsonNode.Parse(candidate);
                if (parsed is JsonObject)
                {
                    restoredText = candidate;
                    break;
                }
            }
            catch (Exception ex) when (
                IsFileAccessException(ex) || ex is JsonException || ex is DecoderFallbackException)
            {
                // Try the next older post-image.
            }
        }

        if (restoredText is null)
        {
            throw new MemoryOpError(
                MemoryErrorCodes.HistoryConflict,
                "No saved character memory version is available to restore",
                hint: "Add the information again in My Build.");
        }

        int newRev = history.NextRev();
        HistoryEntry line = history.Commit(
            new Dictionary<string, string?>(StringComparer.Ordinal)
            {
                ["character"] = restoredText,
            },
            new HistoryCommitMeta
            {
                Rev = newRev,
                Origin = "recovered",
                SessionId = null,
                TurnId = null,
                Kinds = ["character"],
                Summary = "Restored last saved version",
                Reason = "",
                Ops = [],
                Undoes = null,
            });
        newRev = line.Rev;
        store.Load();
        pstate.State = MemSchema.NormalizeState(
            store.Data,
            pstate.Schema.Key,
            profileKey);
        store.SyncStat();
        var change = new ChangeSummary
        {
            Kind = ChangeKind.Character,
            Label = "Restored last saved version",
            Rev = newRev,
            Origin = MemoryOrigin.Recovered,
            Undoable = true,
        };
        var memoryEvent = new MemoryEvent
        {
            ProfileKey = profileKey,
            Rev = newRev,
            Origin = MemoryOrigin.Recovered,
            Changes = [change],
            TurnId = null,
            SessionId = null,
            FromCurrentSession = false,
            Kinds = new HashSet<ChangeKind> { ChangeKind.Character },
        };
        var result = new ApplyResult
        {
            Rev = newRev,
            Summary = "Restored last saved version",
            Changes = [change],
            DryRun = false,
            NoOp = false,
        };
        return (result, memoryEvent);
    }

    private void ReloadAfterDiskChangeLocked(ProfileState pstate, string profileKey)
    {
        if (pstate.CharacterStore is not null)
        {
            pstate.CharacterStore.Load();
            if (pstate.CharacterStore.LoadError is null)
            {
                pstate.State = MemSchema.NormalizeState(
                    pstate.CharacterStore.Data,
                    pstate.Schema.Key,
                    profileKey);
            }
        }

        pstate.Locker?.ReloadIfChanged();
        LoadHandoffLocked(pstate);
        SyncPlayerProfileStateLocked(pstate);
    }

    private MemoryView ViewLocked(string profileKey)
    {
        ProfileState pstate = GetProfileState(profileKey);
        JsonObject state = pstate.State;
        int rev = CurrentRev(pstate);
        IReadOnlyList<string> playerProfile = ReadProfileBulletsSafe(pstate);
        var sections = new List<string>(pstate.Schema.Sections);
        if (playerProfile.Count > 0)
        {
            sections.Add("player_profile");
        }
        JsonObject character = state["character"] as JsonObject ?? new JsonObject();

        int? level = null;
        if (character.TryGetPropertyValue("level", out JsonNode? levelNode)
            && JsonHelpers.TryGetInt(levelNode, out int parsedLevel))
        {
            level = parsedLevel;
        }

        var characterView = new CharacterInfoView
        {
            Name = BuildProvenance.SanitizeUntrustedDisplay(GetString(character, "name"), 80),
            CharClass = BuildProvenance.SanitizeUntrustedDisplay(GetString(character, "class"), 80),
            Ascendancy = BuildProvenance.SanitizeUntrustedDisplay(GetString(character, "ascendancy"), 80),
            Level = level,
            League = BuildProvenance.SanitizeUntrustedDisplay(GetString(character, "league"), 80),
            Summary = BuildProvenance.SanitizeUntrustedDisplay(GetString(character, "summary"), 280),
            Confidence = BuildProvenance.ReadConfidence(character),
            Source = BuildProvenance.SanitizeUntrustedDisplay(BuildProvenance.ReadSource(character), 40),
            UpdatedAtUtc = BuildProvenance.ReadUpdatedAtUtc(character),
        };

        var skillsView = new List<SkillView>();
        if (state["skills"] is JsonArray skillsArray)
        {
            foreach (JsonNode? node in skillsArray)
            {
                if (node is not JsonObject skill)
                {
                    continue;
                }

                string kind = GetString(skill, "kind", "active");
                if (kind is not ("active" or "spirit" or "meta"))
                {
                    kind = "active";
                }

                int? skillLevel = null;
                if (skill.TryGetPropertyValue("level", out JsonNode? skillLevelNode)
                    && JsonHelpers.TryGetInt(skillLevelNode, out int parsedSkillLevel))
                {
                    skillLevel = parsedSkillLevel;
                }

                int? weaponSet = null;
                if (skill.TryGetPropertyValue("weapon_set", out JsonNode? weaponSetNode)
                    && JsonHelpers.TryGetInt(weaponSetNode, out int parsedWeaponSet)
                    && parsedWeaponSet is 1 or 2)
                {
                    weaponSet = parsedWeaponSet;
                }

                var supports = new List<string>();
                if (skill["supports"] is JsonArray supportsArray)
                {
                    foreach (JsonNode? support in supportsArray)
                    {
                        string sanitizedSupport = BuildProvenance.SanitizeUntrustedDisplay(
                            Normalization.PythonStr(support),
                            80);
                        if (sanitizedSupport.Length > 0)
                        {
                            supports.Add(sanitizedSupport);
                        }
                    }
                }

                skillsView.Add(new SkillView
                {
                    Name = BuildProvenance.SanitizeUntrustedDisplay(GetString(skill, "name"), 80),
                    Kind = kind,
                    Level = skillLevel,
                    Supports = supports,
                    WeaponSet = weaponSet,
                    Source = BuildProvenance.SanitizeUntrustedDisplay(GetString(skill, "source"), 40),
                    UpdatedAt = GetString(skill, "updated_at"),
                    UpdatedAtUtc = BuildProvenance.ReadUpdatedAtUtc(skill),
                    Confidence = BuildProvenance.ReadConfidence(skill),
                    DeviationReason = BuildProvenance.SanitizeUntrustedDisplay(
                        BuildProvenance.ReadDeviationReason(skill),
                        280),
                    Note = BuildProvenance.SanitizeUntrustedDisplay(BuildProvenance.ReadNote(skill), 280),
                    IntentOrigin = BuildProvenance.ReadIntentOrigin(skill),
                });
            }
        }

        PassivesView? passivesView = null;
        if (pstate.Schema.Key == "poe2")
        {
            JsonObject passives = state["passives"] as JsonObject ?? new JsonObject();

            static List<PassiveNodeView> Nodes(JsonObject source, string fieldName)
            {
                var result = new List<PassiveNodeView>();
                if (source[fieldName] is not JsonArray nodesArray)
                {
                    return result;
                }

                foreach (JsonNode? node in nodesArray)
                {
                    string name;
                    int? weaponSet = null;
                    JsonObject? nodeObject = node as JsonObject;
                    if (nodeObject is not null)
                    {
                        name = BuildProvenance.SanitizeUntrustedDisplay(GetString(nodeObject, "name"), 80);
                        if (nodeObject.TryGetPropertyValue("weapon_set", out JsonNode? weaponSetNode)
                            && JsonHelpers.TryGetInt(weaponSetNode, out int parsedWeaponSet)
                            && parsedWeaponSet is 1 or 2)
                        {
                            weaponSet = parsedWeaponSet;
                        }
                    }
                    else
                    {
                        name = BuildProvenance.SanitizeUntrustedDisplay(Normalization.PythonStr(node), 80);
                    }

                    if (name.Length == 0)
                    {
                        continue;
                    }

                    result.Add(new PassiveNodeView
                    {
                        Name = name,
                        WeaponSet = weaponSet,
                        Confidence = nodeObject is null
                            ? FactConfidence.Observed
                            : BuildProvenance.ReadConfidence(nodeObject),
                        Source = nodeObject is null
                            ? ""
                            : BuildProvenance.SanitizeUntrustedDisplay(
                                BuildProvenance.ReadSource(nodeObject),
                                40),
                        UpdatedAtUtc = nodeObject is null
                            ? null
                            : BuildProvenance.ReadUpdatedAtUtc(nodeObject),
                        DeviationReason = nodeObject is null
                            ? ""
                            : BuildProvenance.SanitizeUntrustedDisplay(
                                BuildProvenance.ReadDeviationReason(nodeObject),
                                280),
                        Note = nodeObject is null
                            ? ""
                            : BuildProvenance.SanitizeUntrustedDisplay(
                                BuildProvenance.ReadNote(nodeObject),
                                280),
                        IntentOrigin = nodeObject is null
                            ? IntentOrigin.Unspecified
                            : BuildProvenance.ReadIntentOrigin(nodeObject),
                    });
                }

                return result;
            }

            int? pointsTotal = null;
            if (passives.TryGetPropertyValue("points_total", out JsonNode? pointsNode)
                && JsonHelpers.TryGetInt(pointsNode, out int parsedPoints))
            {
                pointsTotal = parsedPoints;
            }

            passivesView = new PassivesView
            {
                Keystones = Nodes(passives, "keystones"),
                Notables = Nodes(passives, "notables"),
                Ascendancy = Nodes(passives, "ascendancy"),
                PointsTotal = pointsTotal,
                UpdatedAt = GetString(passives, "updated_at"),
                UpdatedAtUtc = BuildProvenance.ReadUpdatedAtUtc(passives),
                Confidence = BuildProvenance.ReadConfidence(passives),
                Source = BuildProvenance.SanitizeUntrustedDisplay(BuildProvenance.ReadSource(passives), 40),
                DeviationReason = BuildProvenance.SanitizeUntrustedDisplay(
                    BuildProvenance.ReadDeviationReason(passives),
                    280),
                Note = BuildProvenance.SanitizeUntrustedDisplay(BuildProvenance.ReadNote(passives), 280),
                IntentOrigin = BuildProvenance.ReadIntentOrigin(passives),
            };
        }

        var loadoutView = new List<LoadoutEntryView>();
        if (state["loadout"] is JsonArray loadoutArray)
        {
            foreach (JsonNode? node in loadoutArray)
            {
                if (node is JsonObject entry)
                {
                    loadoutView.Add(new LoadoutEntryView
                    {
                        Label = BuildProvenance.SanitizeUntrustedDisplay(GetString(entry, "label"), 80),
                        Value = BuildProvenance.SanitizeUntrustedDisplay(GetString(entry, "value"), 280),
                        Confidence = BuildProvenance.ReadConfidence(entry),
                        Source = BuildProvenance.SanitizeUntrustedDisplay(
                            BuildProvenance.ReadSource(entry),
                            40),
                        UpdatedAtUtc = BuildProvenance.ReadUpdatedAtUtc(entry),
                        IntentOrigin = BuildProvenance.ReadIntentOrigin(entry),
                        DeviationReason = BuildProvenance.SanitizeUntrustedDisplay(
                            BuildProvenance.ReadDeviationReason(entry),
                            280),
                        Note = BuildProvenance.SanitizeUntrustedDisplay(
                            BuildProvenance.ReadNote(entry),
                            280),
                    });
                }
            }
        }

        var goalsView = new List<GoalView>();
        if (state["goals"] is JsonArray goalsArray)
        {
            foreach (JsonNode? node in goalsArray)
            {
                if (node is JsonObject goal)
                {
                    goalsView.Add(new GoalView
                    {
                        Id = GetString(goal, "id"),
                        Text = BuildProvenance.SanitizeUntrustedDisplay(GetString(goal, "text"), 280),
                        Done = JsonHelpers.IsTruthy(goal["done"]),
                        CreatedAt = GetString(goal, "created_at"),
                    });
                }
            }
        }

        var notesView = new List<NoteView>();
        if (state["notes"] is JsonArray notesArray)
        {
            foreach (JsonNode? node in notesArray)
            {
                if (node is JsonObject note)
                {
                    notesView.Add(new NoteView
                    {
                        Id = GetString(note, "id"),
                        Text = BuildProvenance.SanitizeUntrustedDisplay(GetString(note, "text"), 280),
                        CreatedAt = GetString(note, "created_at"),
                        Kind = NormalizeNoteKind(GetString(note, "kind", "note")),
                        Confidence = BuildProvenance.ReadConfidence(note),
                        Source = BuildProvenance.SanitizeUntrustedDisplay(
                            BuildProvenance.ReadSource(note),
                            40),
                        UpdatedAtUtc = BuildProvenance.ReadUpdatedAtUtc(note),
                        IntentOrigin = BuildProvenance.ReadIntentOrigin(note),
                        DeviationReason = BuildProvenance.SanitizeUntrustedDisplay(
                            BuildProvenance.ReadDeviationReason(note),
                            280),
                    });
                }
            }
        }

        var deviationsView = new List<BuildDeviationView>();
        foreach (SkillView skill in skillsView)
        {
            if (skill.DeviationReason.Length == 0)
            {
                continue;
            }

            deviationsView.Add(new BuildDeviationView
            {
                Target = skill.Name,
                TargetKind = "skill",
                Reason = skill.DeviationReason,
                IntentOrigin = skill.IntentOrigin,
                Confidence = skill.Confidence,
                UpdatedAtUtc = skill.UpdatedAtUtc,
            });
        }

        if (passivesView is not null)
        {
            if (passivesView.DeviationReason.Length > 0)
            {
                deviationsView.Add(new BuildDeviationView
                {
                    Target = "Passives",
                    TargetKind = "passive_section",
                    Reason = passivesView.DeviationReason,
                    IntentOrigin = passivesView.IntentOrigin,
                    Confidence = passivesView.Confidence,
                    UpdatedAtUtc = passivesView.UpdatedAtUtc,
                });
            }

            foreach (PassiveNodeView node in passivesView.Keystones
                         .Concat(passivesView.Notables)
                         .Concat(passivesView.Ascendancy))
            {
                if (node.DeviationReason.Length == 0)
                {
                    continue;
                }

                deviationsView.Add(new BuildDeviationView
                {
                    Target = node.Name,
                    TargetKind = "passive",
                    Reason = node.DeviationReason,
                    IntentOrigin = node.IntentOrigin,
                    Confidence = node.Confidence,
                    UpdatedAtUtc = node.UpdatedAtUtc,
                });
            }
        }

        foreach (NoteView note in notesView)
        {
            bool isDeviation = note.DeviationReason.Length > 0
                || string.Equals(note.Kind, "deviation", StringComparison.OrdinalIgnoreCase);
            if (!isDeviation)
            {
                continue;
            }

            deviationsView.Add(new BuildDeviationView
            {
                Target = note.Text,
                TargetKind = note.Kind,
                Reason = note.DeviationReason.Length > 0 ? note.DeviationReason : note.Text,
                IntentOrigin = note.IntentOrigin,
                Confidence = note.Confidence,
                UpdatedAtUtc = note.UpdatedAtUtc,
            });
        }

        IReadOnlyList<MemoryFileEntry> memoryFiles = pstate.MemoryStore.ListFiles();
        IReadOnlyList<MemoryFactLine> memoryFacts = pstate.MemoryStore.ReadFacts();
        return new MemoryView
        {
            Profile = profileKey,
            SchemaKey = pstate.Schema.Key,
            Rev = rev,
            Sections = sections,
            Character = characterView,
            Skills = skillsView,
            Passives = passivesView,
            Loadout = loadoutView,
            Goals = goalsView,
            Notes = notesView,
            PlayerProfile = playerProfile,
            MemoryFiles = memoryFiles,
            MemoryFacts = memoryFacts,
            Deviations = deviationsView,
            UpdatedAt = GetString(state, "updated_at"),
            LoadError = pstate.CharacterStore?.LoadError,
        };
    }

    private static string NormalizeNoteKind(string? raw)
    {
        string normalized = (raw ?? "").Trim().ToLowerInvariant();
        return normalized is "preference" or "deviation" ? normalized : "note";
    }

    private int CurrentRev(ProfileState pstate)
    {
        if (pstate.History is not null)
        {
            return pstate.History.LastRev();
        }

        return StateRev(pstate);
    }

    private static int StateRev(ProfileState pstate)
    {
        if (pstate.State.TryGetPropertyValue("rev", out JsonNode? revNode)
            && JsonHelpers.TryGetInt(revNode, out int rev))
        {
            return rev;
        }

        return 0;
    }

    private string? LatestTurnId(string profileKey)
    {
        return _latestTurn.TryGetValue(profileKey, out TurnContext? ctx)
            ? ctx.TurnId
            : null;
    }

    private bool IsCurrentSession(string? sessionId)
    {
        if (string.IsNullOrEmpty(sessionId) || _sessionOrder.Count == 0)
        {
            return false;
        }

        return string.Equals(_sessionOrder[^1], sessionId, StringComparison.Ordinal);
    }

    private string NowIso()
    {
        return _utcNow()
            .ToUniversalTime()
            .ToString("yyyy-MM-ddTHH:mm:ssZ", CultureInfo.InvariantCulture);
    }

    private static (long MtimeTicks, long Size)? FileStat(string path)
    {
        try
        {
            var info = new FileInfo(path);
            if (!info.Exists)
            {
                return null;
            }

            return (info.LastWriteTimeUtc.Ticks, info.Length);
        }
        catch (Exception ex) when (IsFileAccessException(ex))
        {
            return null;
        }
    }

    private static JsonArray BulletArray(IReadOnlyList<string> bullets)
    {
        var array = new JsonArray();
        foreach (string bullet in bullets)
        {
            array.Add(JsonValue.Create(bullet));
        }

        return array;
    }

    private static IReadOnlyList<string> ReadBulletArray(JsonNode? node)
    {
        var result = new List<string>();
        if (node is JsonArray array)
        {
            foreach (JsonNode? item in array)
            {
                if (JsonHelpers.TryGetString(item, out string? text) && text is not null)
                {
                    result.Add(text);
                }
            }
        }

        return result;
    }

    private static string PlayerProfileHash(IReadOnlyList<string> bullets)
    {
        if (bullets.Count == 0)
        {
            return "";
        }

        byte[] hash = SHA256.HashData(Encoding.UTF8.GetBytes(string.Join("\n", bullets)));
        return Convert.ToHexString(hash);
    }

    private IReadOnlyList<string> ReadProfileBulletsSafe(ProfileState pstate)
    {
        if (pstate.PlayerProfileAdapter is null)
        {
            return [];
        }

        try
        {
            return pstate.PlayerProfileAdapter.ReadBullets();
        }
        catch (Exception ex) when (ex is MemoryOpError || IsFileAccessException(ex))
        {
            _logger.LogWarning(
                "Could not read player profile {Path}: {Reason}",
                pstate.PlayerProfileAdapter.PromptPath,
                ex.Message);
            return [];
        }
    }

    private void SyncPlayerProfileStateLocked(
        ProfileState pstate,
        IReadOnlyList<string>? knownBullets = null)
    {
        if (pstate.PlayerProfileAdapter is null)
        {
            pstate.PlayerProfileStat = null;
            pstate.PlayerProfileBulletsHash = "";
            return;
        }

        pstate.PlayerProfileStat = FileStat(pstate.PlayerProfileAdapter.PromptPath);
        if (knownBullets is not null)
        {
            pstate.PlayerProfileBulletsHash = PlayerProfileHash(knownBullets);
            return;
        }

        try
        {
            pstate.PlayerProfileBulletsHash = PlayerProfileHash(
                pstate.PlayerProfileAdapter.ReadBullets());
        }
        catch (Exception ex) when (ex is MemoryOpError || IsFileAccessException(ex))
        {
            _logger.LogWarning(
                "Could not read player profile {Path}: {Reason}",
                pstate.PlayerProfileAdapter.PromptPath,
                ex.Message);
        }
    }

    private static TranscribedItem TranscribedItemFromJson(JsonObject item)
    {
        int? itemLevel = null;
        if (item.TryGetPropertyValue("item_level", out JsonNode? levelNode)
            && JsonHelpers.TryGetInt(levelNode, out int parsedLevel))
        {
            itemLevel = parsedLevel;
        }

        int? quality = null;
        if (item.TryGetPropertyValue("quality", out JsonNode? qualityNode)
            && JsonHelpers.TryGetInt(qualityNode, out int parsedQuality))
        {
            quality = parsedQuality;
        }

        return new TranscribedItem
        {
            ItemClass = GetString(item, "item_class"),
            Rarity = GetString(item, "rarity"),
            Name = GetString(item, "name"),
            Base = GetString(item, "base"),
            ItemLevel = itemLevel,
            Quality = quality,
            Implicits = ReadStringList(item, "implicits"),
            Mods = ReadStringList(item, "mods"),
        };
    }

    private static IReadOnlyList<string> ReadStringList(JsonObject item, string key)
    {
        var result = new List<string>();
        if (item[key] is not JsonArray array)
        {
            return result;
        }

        foreach (JsonNode? node in array)
        {
            if (JsonHelpers.TryGetString(node, out string? text) && text is not null)
            {
                result.Add(text);
            }
        }

        return result;
    }

    private static string GetString(JsonObject obj, string key, string fallback = "")
    {
        if (!obj.TryGetPropertyValue(key, out JsonNode? node) || node is null)
        {
            return fallback;
        }

        if (JsonHelpers.TryGetString(node, out string? text) && text is not null)
        {
            return text;
        }

        if (node is JsonValue value && value.GetValueKind() == JsonValueKind.Null)
        {
            return fallback;
        }

        return Normalization.JsonScalarToString(node, fallback);
    }

    private static bool IsFileAccessException(Exception ex)
    {
        return ex is IOException
            or UnauthorizedAccessException
            or NotSupportedException
            or ArgumentException
            or System.Security.SecurityException;
    }

    private static MemoryOpError DefenseRejected(
        int index,
        string field,
        MemoryDefenseResult result) =>
        new(
            MemoryErrorCodes.ValidationError,
            $"ops[{index.ToString(CultureInfo.InvariantCulture)}].{field}: {result.RejectionReason}",
            hint: "Memory writes must contain plain game notes without prompt-injection text.");

    private static int FindUniqueFactIndex(
        List<MemoryFactLine> facts,
        string match,
        string opName)
    {
        var exact = new List<int>();
        for (int index = 0; index < facts.Count; index++)
        {
            if (string.Equals(facts[index].Text, match, StringComparison.OrdinalIgnoreCase))
            {
                exact.Add(index);
            }
        }

        if (exact.Count == 1)
        {
            return exact[0];
        }

        if (exact.Count > 1)
        {
            throw new MemoryOpError(
                MemoryErrorCodes.ValidationError,
                $"{opName}: match is ambiguous ({exact.Count} lines)",
                hint: "Use a more specific match so exactly one line matches.");
        }

        string matchKey = NormalizeFactLookupKey(match);
        if (matchKey.Length > 0)
        {
            var normalizedExact = new List<int>();
            for (int index = 0; index < facts.Count; index++)
            {
                if (string.Equals(
                        NormalizeFactLookupKey(facts[index].Text),
                        matchKey,
                        StringComparison.Ordinal))
                {
                    normalizedExact.Add(index);
                }
            }

            if (normalizedExact.Count == 1)
            {
                return normalizedExact[0];
            }

            if (normalizedExact.Count > 1)
            {
                throw new MemoryOpError(
                    MemoryErrorCodes.ValidationError,
                    $"{opName}: match is ambiguous ({normalizedExact.Count} lines)",
                    hint: "Use a more specific match so exactly one line matches.");
            }
        }

        var partial = new List<int>();
        for (int index = 0; index < facts.Count; index++)
        {
            if (ContainsPartialMatch(facts[index].Text, match, StringComparison.OrdinalIgnoreCase))
            {
                partial.Add(index);
            }
        }

        if (partial.Count > 1)
        {
            throw new MemoryOpError(
                MemoryErrorCodes.ValidationError,
                $"{opName}: match is ambiguous ({partial.Count} lines)",
                hint: "Use a more specific match so exactly one line matches.");
        }

        if (partial.Count == 1)
        {
            return partial[0];
        }

        if (matchKey.Length > 0)
        {
            var normalizedPartial = new List<int>();
            for (int index = 0; index < facts.Count; index++)
            {
                if (ContainsPartialMatch(
                        NormalizeFactLookupKey(facts[index].Text),
                        matchKey,
                        StringComparison.Ordinal))
                {
                    normalizedPartial.Add(index);
                }
            }

            if (normalizedPartial.Count == 1)
            {
                return normalizedPartial[0];
            }

            if (normalizedPartial.Count > 1)
            {
                throw new MemoryOpError(
                    MemoryErrorCodes.ValidationError,
                    $"{opName}: match is ambiguous ({normalizedPartial.Count} lines)",
                    hint: "Use a more specific match so exactly one line matches.");
            }
        }

        throw new MemoryOpError(
            MemoryErrorCodes.ValidationError,
            $"{opName}: no memory line matches '{TruncateText(match, 60)}'",
            hint: "Read the current memory lines first.");
    }

    private static bool ContainsPartialMatch(
        string haystack,
        string needle,
        StringComparison comparison)
    {
        if (string.IsNullOrEmpty(needle) || needle.Length > haystack.Length)
        {
            return false;
        }

        int searchStart = 0;
        while (searchStart <= haystack.Length - needle.Length)
        {
            int index = haystack.IndexOf(needle, searchStart, comparison);
            if (index < 0)
            {
                return false;
            }

            bool startOk = true;
            if (char.IsDigit(needle[0]) && index > 0)
            {
                char previous = haystack[index - 1];
                startOk = previous != '-'
                    && previous != '+'
                    && !char.IsDigit(previous);
            }

            bool endOk = true;
            int end = index + needle.Length;
            if (char.IsDigit(needle[^1]) && end < haystack.Length)
            {
                endOk = !char.IsDigit(haystack[end]);
            }

            if (startOk && endOk)
            {
                return true;
            }

            searchStart = index + 1;
        }

        return false;
    }

    private static string NormalizeFactLookupKey(string text)
    {
        string key = ObservationRefiner.NormalizeFactKey(text)
            .Replace('\u2019', '\'')
            .Replace('\u2018', '\'')
            .Replace('\u02BC', '\'')
            .Replace('\uFF07', '\'');
        return Normalization.NormalizeText(key);
    }

    private static string SerializeFactsChecked(List<MemoryFactLine> facts)
    {
        if (facts.Count > MemoryGuardrails.MaxMemoryLines)
        {
            throw new MemoryOpError(
                MemoryErrorCodes.ValidationError,
                $"MEMORY.md would have {facts.Count} lines; at most {MemoryGuardrails.MaxMemoryLines} are allowed",
                hint: "Forget an old memory line first.");
        }

        foreach (MemoryFactLine fact in facts)
        {
            if (Normalization.RuneLength(fact.Text) > MemoryGuardrails.MaxFactChars)
            {
                throw new MemoryOpError(
                    MemoryErrorCodes.ValidationError,
                    $"memory fact must be at most {MemoryGuardrails.MaxFactChars} characters");
            }
        }

        string content = MemoryFileStore.SerializeFacts(facts);
        if (Encoding.UTF8.GetByteCount(content) > MemoryGuardrails.MaxMemoryBytes)
        {
            throw new MemoryOpError(
                MemoryErrorCodes.ValidationError,
                $"MEMORY.md would exceed the {MemoryGuardrails.MaxMemoryBytes} byte limit",
                hint: "Forget an old memory line first.");
        }

        return content;
    }

    private static void CheckJournalCaps(string content, string yearMonth)
    {
        int entries = content
            .Split('\n')
            .Count(line => line.Trim().Length > 0);
        if (entries > MemoryGuardrails.MaxJournalEntriesPerMonth)
        {
            throw new MemoryOpError(
                MemoryErrorCodes.ValidationError,
                $"Journal {yearMonth} would exceed {MemoryGuardrails.MaxJournalEntriesPerMonth} entries",
                hint: "Keep at most 500 journal entries per month.");
        }

        if (Encoding.UTF8.GetByteCount(content) > MemoryGuardrails.MaxJournalBytes)
        {
            throw new MemoryOpError(
                MemoryErrorCodes.ValidationError,
                $"Journal {yearMonth} would exceed the {MemoryGuardrails.MaxJournalBytes} byte limit",
                hint: "Archive or shorten older journal entries first.");
        }
    }

    private static string TruncateText(string text, int maxRunes)
    {
        if (Normalization.RuneLength(text) <= maxRunes || maxRunes <= 3)
        {
            return text;
        }

        return Normalization.TakeRunes(text, maxRunes - 3) + "...";
    }

    private sealed class MemoryIndexHistoryAdapter : IHistorySectionAdapter
    {
        private readonly MemoryFileStore _store;

        public MemoryIndexHistoryAdapter(MemoryFileStore store)
        {
            _store = store;
        }

        public string SnapshotFileName => "memory.md";

        public string? ReadSection()
        {
            string? raw = _store.ReadIndexRaw();
            return string.IsNullOrEmpty(raw) ? null : raw;
        }

        public void WriteSection(string? text)
        {
            _store.WriteIndexRaw(text ?? "");
        }
    }

    private sealed class MemoryTopicHistoryAdapter : IHistoryFileAdapter
    {
        private readonly MemoryFileStore _store;
        private readonly string _slug;

        public MemoryTopicHistoryAdapter(MemoryFileStore store, string slug)
        {
            _store = store;
            _slug = slug;
        }

        public string SnapshotFileName => $"mem-topic-{_slug}.md";

        public string? ReadFile() => _store.ReadTopic(_slug);

        public void WriteFile(string? content)
        {
            if (content is null)
            {
                _store.RemoveTopic(_slug);
            }
            else
            {
                _store.WriteTopicSnapshot(_slug, content);
            }
        }
    }

    private sealed class MemoryJournalHistoryAdapter : IHistoryFileAdapter
    {
        private readonly MemoryFileStore _store;
        private readonly string _month;

        public MemoryJournalHistoryAdapter(MemoryFileStore store, string month)
        {
            _store = store;
            _month = month;
        }

        public string SnapshotFileName => $"mem-journal-{_month}.md";

        public string? ReadFile() => _store.ReadJournalRaw(_month);

        public void WriteFile(string? content)
        {
            _store.WriteJournalRaw(_month, content);
        }
    }

    private sealed class ProfileState
    {
        public ProfileState(
            GameProfile profile,
            GameSchema schema,
            CharacterStore? characterStore,
            GearLocker? locker,
            HistoryStore? history,
            JsonObject state,
            PlayerProfileAdapter? playerProfileAdapter,
            MemoryFileStore memoryStore,
            SqliteMemorySearchIndex memorySearchIndex)
        {
            Profile = profile;
            Schema = schema;
            CharacterStore = characterStore;
            Locker = locker;
            History = history;
            State = state;
            PlayerProfileAdapter = playerProfileAdapter;
            MemoryStore = memoryStore;
            MemorySearchIndex = memorySearchIndex;
        }

        public GameProfile Profile { get; }

        public GameSchema Schema { get; }

        public CharacterStore? CharacterStore { get; }

        public GearLocker? Locker { get; set; }

        public HistoryStore? History { get; }

        public JsonObject State { get; set; }

        public PlayerProfileAdapter? PlayerProfileAdapter { get; }

        public MemoryFileStore MemoryStore { get; }

        public SqliteMemorySearchIndex MemorySearchIndex { get; }

        public string? PromptPathError { get; set; }

        public (long MtimeTicks, long Size)? PlayerProfileStat { get; set; }

        public string PlayerProfileBulletsHash { get; set; } = "";

        public Handoff? Handoff { get; set; }

        public string? HandoffText { get; set; }

        public (long MtimeTicks, long Size)? HandoffStat { get; set; }

        public bool HandoffInvalid { get; set; }
    }

    private sealed class PlayerProfileAdapter : IHistorySectionAdapter
    {
        private static readonly AtomicFileStore Store = new();

        public PlayerProfileAdapter(string promptPath)
        {
            PromptPath = promptPath;
        }

        public string PromptPath { get; }

        public string SnapshotFileName => "player-profile.md";

        public IReadOnlyList<string> ReadBullets()
        {
            if (!File.Exists(PromptPath))
            {
                return [];
            }

            string text;
            try
            {
                text = StrictUtf8.GetString(File.ReadAllBytes(PromptPath));
            }
            catch (Exception ex) when (IsFileAccessException(ex) || ex is DecoderFallbackException)
            {
                throw new MemoryOpError(
                    MemoryErrorCodes.IoError,
                    $"Could not read profile prompt file: {ex.Message}");
            }

            return PlayerProfileSection.ExtractBullets(text);
        }

        public string? ReadSection()
        {
            IReadOnlyList<string> bullets = ReadBullets();
            if (bullets.Count == 0)
            {
                return null;
            }

            return string.Join("\n", bullets.Select(bullet => "- " + bullet)) + "\n";
        }

        public void WriteSection(string? text)
        {
            string fileText;
            try
            {
                fileText = File.Exists(PromptPath)
                    ? StrictUtf8.GetString(File.ReadAllBytes(PromptPath))
                    : "";
            }
            catch (Exception ex) when (IsFileAccessException(ex) || ex is DecoderFallbackException)
            {
                throw new MemoryOpError(
                    MemoryErrorCodes.IoError,
                    $"Could not read profile prompt file: {ex.Message}");
            }

            IReadOnlyList<string> bullets = ParseSnapshot(text);
            string updated = PlayerProfileSection.Replace(fileText, bullets);
            try
            {
                Store.WriteText(PromptPath, updated);
            }
            catch (Exception ex) when (IsFileAccessException(ex))
            {
                throw new MemoryOpError(
                    MemoryErrorCodes.IoError,
                    $"Could not write profile prompt file: {ex.Message}");
            }
        }

        private static IReadOnlyList<string> ParseSnapshot(string? text)
        {
            if (string.IsNullOrWhiteSpace(text))
            {
                return [];
            }

            if (text.Contains(PlayerProfileSection.Heading, StringComparison.Ordinal))
            {
                return PlayerProfileSection.ExtractBullets(text);
            }

            string normalized = text
                .Replace("\r\n", "\n", StringComparison.Ordinal)
                .Replace('\r', '\n');
            return PlayerProfileSection.ValidateBullets(
                normalized
                    .Split('\n')
                    .Where(line => line.Trim().Length > 0)
                    .ToArray());
        }
    }

    private sealed class GearClone : IDisposable
    {
        private readonly string _directory;

        public GearClone(GearLocker source)
        {
            _directory = Path.Combine(
                Path.GetTempPath(),
                "backseat-gear-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(_directory);
            string path = Path.Combine(_directory, "gear.md");
            Locker = new GearLocker(path, source);
        }

        public GearLocker Locker { get; }

        public void Dispose()
        {
            try
            {
                if (Directory.Exists(_directory))
                {
                    Directory.Delete(_directory, recursive: true);
                }
            }
            catch (Exception ex) when (IsFileAccessException(ex))
            {
                // Best-effort cleanup of the staging copy.
            }
        }
    }
}
