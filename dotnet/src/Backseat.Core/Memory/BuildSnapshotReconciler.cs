using System.Text.Json.Nodes;
using Backseat.Core.Contracts;
using Backseat.Core.Poe2;

namespace Backseat.Core.Memory;

/// <summary>
/// A conflict between a Confirmed player override in My Build and a newer
/// Observed PoB2 snapshot. Confirmed values are preserved and the conflict is
/// surfaced instead of silently resurrecting removed gems.
/// </summary>
public sealed record BuildSyncConflict
{
    public string Kind { get; init; } = "";

    public string Target { get; init; } = "";

    public string Field { get; init; } = "";

    public string ConfirmedValue { get; init; } = "";

    public string ObservedValue { get; init; } = "";

    public string Message { get; init; } = "";

    public DateTimeOffset SnapshotTimestampUtc { get; init; }

    public DateTimeOffset? ConfirmedUpdatedAtUtc { get; init; }
}

/// <summary>
/// Result of evaluating whether a PoB2 snapshot is level-stale compared to the
/// live Client.txt character level.
/// </summary>
public sealed record BuildSnapshotStaleness
{
    public bool IsStale { get; init; }

    public int? Pob2Level { get; init; }

    public int? LiveLevel { get; init; }

    public int LevelGap { get; init; }

    public string Marker { get; init; } = "";

    public FactConfidence SuggestedConfidence =>
        IsStale ? FactConfidence.Unsure : FactConfidence.Observed;
}

/// <summary>Outcome of reconciling an Observed PoB2 snapshot into Character Memory.</summary>
public sealed record BuildSnapshotReconciliation
{
    public JsonObject State { get; init; } = new();

    public IReadOnlyList<BuildSyncConflict> Conflicts { get; init; } = [];

    public IReadOnlyList<string> UpdatedSkills { get; init; } = [];

    public IReadOnlyList<string> AddedSkills { get; init; } = [];

    public IReadOnlyList<string> PreservedConfirmed { get; init; } = [];

    public bool SkillsChanged { get; init; }

    public bool PassivesChanged { get; init; }

    public bool Changed => SkillsChanged || PassivesChanged;
}

/// <summary>Result of applying a PoB2 snapshot through MemoryService history.</summary>
public sealed record Pob2SnapshotSyncResult
{
    public bool Changed { get; init; }

    public IReadOnlyList<BuildSyncConflict> Conflicts { get; init; } = [];

    public IReadOnlyList<string> UpdatedSkills { get; init; } = [];

    public IReadOnlyList<string> AddedSkills { get; init; } = [];

    public IReadOnlyList<string> PreservedConfirmed { get; init; } = [];

    public string Summary { get; init; } = "";

    public ApplyResult? Apply { get; init; }
}

/// <summary>
/// Pure reconciliation of an Observed PoB2 snapshot against Character Memory.
/// Confirmed facts newer than or equal to the snapshot are never overwritten.
/// A strictly newer snapshot that contradicts a Confirmed fact records a
/// <see cref="BuildSyncConflict"/> and preserves the player's override.
/// </summary>
public static class BuildSnapshotReconciler
{
    public const int DefaultLevelGapThreshold = 10;
    public const int MaxSkillNameChars = 80;
    public const int MaxSupportNameChars = 80;
    public const int MaxSupportsPerSkill = 6;
    public const int MaxSkills = 24;
    public const int MaxConflictFieldChars = 240;
    public const int MaxConflictMessageChars = 320;
    public const string Pob2AllocatedNodeCountKey = "pob2_allocated_node_count";
    public const string Pob2NodeIdsKey = "pob2_node_ids";

    public static BuildSnapshotStaleness EvaluateSnapshotStaleness(
        int? pob2Level,
        int? liveClientLevel,
        int levelGapThreshold = DefaultLevelGapThreshold)
    {
        int? normalizedPob2 = pob2Level is > 0 ? pob2Level : null;
        int? normalizedLive = liveClientLevel is > 0 ? liveClientLevel : null;
        if (!normalizedPob2.HasValue || !normalizedLive.HasValue)
        {
            return new BuildSnapshotStaleness
            {
                IsStale = false,
                Pob2Level = normalizedPob2,
                LiveLevel = normalizedLive,
                LevelGap = 0,
                Marker = "",
            };
        }

        int threshold = Math.Max(1, levelGapThreshold);
        int gap = normalizedLive.Value - normalizedPob2.Value;
        bool stale = gap >= threshold;
        string marker = stale
            ? $"Stale - PoB2 Lv {normalizedPob2.Value.ToString(System.Globalization.CultureInfo.InvariantCulture)} vs Live Lv {normalizedLive.Value.ToString(System.Globalization.CultureInfo.InvariantCulture)}"
            : "";
        return new BuildSnapshotStaleness
        {
            IsStale = stale,
            Pob2Level = normalizedPob2,
            LiveLevel = normalizedLive,
            LevelGap = gap,
            Marker = marker,
        };
    }

    public static BuildSnapshotReconciliation Reconcile(
        JsonObject characterState,
        Pob2BuildSnapshot snapshot,
        DateTimeOffset? snapshotTimestampUtc = null)
    {
        ArgumentNullException.ThrowIfNull(characterState);
        ArgumentNullException.ThrowIfNull(snapshot);

        DateTimeOffset timestamp = snapshotTimestampUtc
            ?? (snapshot.SyncedAtUtc != default ? snapshot.SyncedAtUtc : DateTimeOffset.UnixEpoch);
        string timestampIso = BuildProvenance.FormatTimestamp(timestamp);

        JsonObject state = (JsonObject)characterState.DeepClone();
        if (state["skills"] is not JsonArray skillsArray)
        {
            skillsArray = new JsonArray();
        }
        else
        {
            skillsArray = (JsonArray)skillsArray.DeepClone();
        }

        var conflicts = new List<BuildSyncConflict>();
        var updatedSkills = new List<string>();
        var addedSkills = new List<string>();
        var preservedConfirmed = new List<string>();
        bool skillsChanged = false;

        foreach (ObservedSkill observed in ExtractObservedSkillModels(snapshot))
        {
            string key = Normalization.NormalizeKey(observed.Name);
            if (key.Length == 0)
            {
                continue;
            }

            JsonObject? existing = null;
            foreach (JsonNode? node in skillsArray)
            {
                if (node is JsonObject candidate
                    && string.Equals(
                        Normalization.NormalizeKey(GetString(candidate, "name")),
                        key,
                        StringComparison.Ordinal))
                {
                    existing = candidate;
                    break;
                }
            }

            if (existing is null)
            {
                if (skillsArray.Count >= MaxSkills)
                {
                    continue;
                }

                JsonObject created = BuildObservedSkill(observed, timestampIso);
                skillsArray.Add(created);
                addedSkills.Add(observed.Name);
                skillsChanged = true;
                continue;
            }

            FactConfidence existingConfidence = BuildProvenance.ReadConfidence(existing);
            DateTimeOffset? existingTime = BuildProvenance.ReadUpdatedAtUtc(existing);
            if (existingConfidence == FactConfidence.Confirmed)
            {
                DateTimeOffset effectiveExistingTime = existingTime ?? DateTimeOffset.MinValue;
                if (timestamp <= effectiveExistingTime)
                {
                    preservedConfirmed.Add(observed.Name);
                    continue;
                }

                BuildSyncConflict? conflict = FindConfirmedConflict(existing, observed, timestamp, existingTime);
                if (conflict is not null)
                {
                    conflicts.Add(conflict);
                }

                preservedConfirmed.Add(observed.Name);
                continue;
            }

            if (existingTime.HasValue && timestamp < existingTime.Value)
            {
                continue;
            }

            var before = (JsonObject)existing.DeepClone();
            ApplyObservedSkill(existing, observed, timestampIso);
            if (!JsonHelpers.JsonEquals(before, existing))
            {
                updatedSkills.Add(observed.Name);
                skillsChanged = true;
            }
        }

        if (skillsChanged)
        {
            state["skills"] = skillsArray;
        }

        bool passivesChanged = ReconcilePassives(state, snapshot, timestamp, timestampIso, conflicts, preservedConfirmed);
        return new BuildSnapshotReconciliation
        {
            State = state,
            Conflicts = conflicts,
            UpdatedSkills = updatedSkills,
            AddedSkills = addedSkills,
            PreservedConfirmed = preservedConfirmed,
            SkillsChanged = skillsChanged,
            PassivesChanged = passivesChanged,
        };
    }

    public static IReadOnlyList<(string Name, IReadOnlyList<string> Supports)> ExtractObservedSkills(
        Pob2BuildSnapshot snapshot)
    {
        return ExtractObservedSkillModels(snapshot)
            .Select(skill => (skill.Name, skill.Supports))
            .ToList();
    }

    private static List<ObservedSkill> ExtractObservedSkillModels(Pob2BuildSnapshot snapshot)
    {
        var result = new List<ObservedSkill>();
        if (snapshot.Skills?.Groups is null)
        {
            return result;
        }

        foreach (Pob2SkillGroup group in snapshot.Skills.Groups)
        {
            if (group is null || !group.Enabled)
            {
                continue;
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
                continue;
            }

            string name = SanitizeName(primary.Name, MaxSkillNameChars);
            if (name.Length == 0)
            {
                name = SanitizeName(group.Label, MaxSkillNameChars);
            }

            if (name.Length == 0)
            {
                continue;
            }

            var supports = new List<string>();
            foreach (Pob2GemInfo support in group.SupportGems ?? [])
            {
                if (support is null || !support.Enabled)
                {
                    continue;
                }

                if (supports.Count >= MaxSupportsPerSkill)
                {
                    break;
                }

                string supportName = SanitizeName(support.Name, MaxSupportNameChars);
                if (supportName.Length > 0
                    && !supports.Contains(supportName, StringComparer.OrdinalIgnoreCase))
                {
                    supports.Add(supportName);
                }
            }

            result.Add(new ObservedSkill(
                name,
                primary.Level > 0 ? primary.Level : null,
                supports));
            if (result.Count >= MaxSkills)
            {
                break;
            }
        }

        return result;
    }

    private static JsonObject BuildObservedSkill(ObservedSkill observed, string timestampIso)
    {
        var supports = new JsonArray();
        foreach (string support in observed.Supports)
        {
            supports.Add(JsonValue.Create(support));
        }

        return new JsonObject
        {
            ["name"] = observed.Name,
            ["kind"] = "active",
            ["level"] = observed.Level.HasValue ? JsonValue.Create(observed.Level.Value) : null,
            ["supports"] = supports,
            ["weapon_set"] = null,
            [BuildProvenance.SourceKey] = BuildProvenance.SourcePob2,
            [BuildProvenance.ConfidenceKey] = BuildProvenance.WireObserved,
            [BuildProvenance.UpdatedAtKey] = timestampIso,
            [BuildProvenance.UpdatedAtUtcKey] = timestampIso,
        };
    }

    private static void ApplyObservedSkill(JsonObject existing, ObservedSkill observed, string timestampIso)
    {
        List<string> existingSupports = ReadSupports(existing);
        bool supportsChanged = !SameSupportsInOrder(existingSupports, observed.Supports);
        var supports = new JsonArray();
        foreach (string support in observed.Supports)
        {
            supports.Add(JsonValue.Create(support));
        }

        existing["supports"] = supports;
        if (observed.Level.HasValue)
        {
            existing["level"] = JsonValue.Create(observed.Level.Value);
        }

        existing[BuildProvenance.SourceKey] = BuildProvenance.SourcePob2;
        existing[BuildProvenance.ConfidenceKey] = BuildProvenance.WireObserved;
        existing[BuildProvenance.UpdatedAtKey] = timestampIso;
        existing[BuildProvenance.UpdatedAtUtcKey] = timestampIso;
        if (supportsChanged)
        {
            BuildProvenance.RemoveDeviationMetadata(existing);
        }
    }

    private static bool SameSupportsInOrder(IReadOnlyList<string> left, IReadOnlyList<string> right)
    {
        if (left.Count != right.Count)
        {
            return false;
        }

        for (int index = 0; index < left.Count; index++)
        {
            if (!string.Equals(
                    Normalization.NormalizeKey(left[index]),
                    Normalization.NormalizeKey(right[index]),
                    StringComparison.Ordinal))
            {
                return false;
            }
        }

        return true;
    }

    private static BuildSyncConflict? FindConfirmedConflict(
        JsonObject existing,
        ObservedSkill observed,
        DateTimeOffset timestamp,
        DateTimeOffset? existingTime)
    {
        List<string> confirmedSupports = ReadSupports(existing);
        string confirmedSupportsText = ClampConflictField(
            string.Join(", ", confirmedSupports
                .Select(support => SanitizeName(support, MaxSupportNameChars))
                .Where(support => support.Length > 0)));
        string observedSupportsText = ClampConflictField(
            string.Join(", ", observed.Supports));
        if (!SameStringSet(confirmedSupports, observed.Supports))
        {
            return new BuildSyncConflict
            {
                Kind = "skill_supports",
                Target = SanitizeName(observed.Name, MaxSkillNameChars),
                Field = "supports",
                ConfirmedValue = confirmedSupportsText,
                ObservedValue = observedSupportsText,
                Message = SanitizeConflictMessage(
                    $"PoB2 snapshot has different supports for {observed.Name}; your Confirmed setup was kept."),
                SnapshotTimestampUtc = timestamp,
                ConfirmedUpdatedAtUtc = existingTime,
            };
        }

        int? confirmedLevel = existing["level"] is JsonNode levelNode
            && JsonHelpers.TryGetInt(levelNode, out int parsedLevel)
            && parsedLevel > 0
            ? parsedLevel
            : null;
        if (observed.Level.HasValue && confirmedLevel != observed.Level)
        {
            return new BuildSyncConflict
            {
                Kind = "skill_level",
                Target = SanitizeName(observed.Name, MaxSkillNameChars),
                Field = "level",
                ConfirmedValue = confirmedLevel?.ToString(System.Globalization.CultureInfo.InvariantCulture) ?? "",
                ObservedValue = observed.Level.Value.ToString(System.Globalization.CultureInfo.InvariantCulture),
                Message = SanitizeConflictMessage(
                    $"PoB2 snapshot has a different level for {observed.Name}; your Confirmed setup was kept."),
                SnapshotTimestampUtc = timestamp,
                ConfirmedUpdatedAtUtc = existingTime,
            };
        }

        return null;
    }

    private static bool ReconcilePassives(
        JsonObject state,
        Pob2BuildSnapshot snapshot,
        DateTimeOffset timestamp,
        string timestampIso,
        List<BuildSyncConflict> conflicts,
        List<string> preservedConfirmed)
    {
        int allocated = snapshot.Tree?.AllocatedNodeCount ?? 0;
        if (allocated <= 0)
        {
            allocated = snapshot.Tree?.AllocatedNodeIds?
                .Where(id => id > 0)
                .Distinct()
                .Count() ?? 0;
        }

        if (allocated <= 0)
        {
            return false;
        }

        JsonObject? passives = state["passives"] as JsonObject;
        if (passives is null)
        {
            return false;
        }

        string nodeIds = BuildNodeIdsSignature(snapshot.Tree);
        FactConfidence confidence = BuildProvenance.ReadConfidence(passives);
        DateTimeOffset? sectionTime = BuildProvenance.ReadUpdatedAtUtc(passives);
        if (confidence == FactConfidence.Confirmed)
        {
            DateTimeOffset effectiveTime = sectionTime ?? DateTimeOffset.MinValue;
            if (timestamp <= effectiveTime)
            {
                preservedConfirmed.Add("Passives");
                return false;
            }

            int? priorCount = TryGetPositiveInt(passives, Pob2AllocatedNodeCountKey);
            string priorIds = GetString(passives, Pob2NodeIdsKey);
            bool hasPriorBaseline = priorCount.HasValue || priorIds.Length > 0;
            bool baselineChanged = false;
            if (hasPriorBaseline)
            {
                if (priorIds.Length > 0 && nodeIds.Length > 0)
                {
                    baselineChanged = !string.Equals(priorIds, nodeIds, StringComparison.Ordinal);
                }
                else if (priorCount.HasValue)
                {
                    baselineChanged = priorCount.Value != allocated;
                }
            }

            if (baselineChanged)
            {
                string confirmedValue = priorCount.HasValue
                    ? priorCount.Value.ToString(System.Globalization.CultureInfo.InvariantCulture)
                    : ClampConflictField(SanitizeName(priorIds, MaxConflictFieldChars));
                conflicts.Add(new BuildSyncConflict
                {
                    Kind = "passive_count",
                    Target = "Passives",
                    Field = "count",
                    ConfirmedValue = confirmedValue,
                    ObservedValue = allocated.ToString(System.Globalization.CultureInfo.InvariantCulture),
                    Message = SanitizeConflictMessage(
                        "PoB2 snapshot changed the allocated passive tree; your Confirmed passives were kept."),
                    SnapshotTimestampUtc = timestamp,
                    ConfirmedUpdatedAtUtc = sectionTime,
                });
            }

            var beforeConfirmed = (JsonObject)passives.DeepClone();
            passives[Pob2AllocatedNodeCountKey] = allocated;
            if (nodeIds.Length > 0)
            {
                passives[Pob2NodeIdsKey] = nodeIds;
            }
            else
            {
                passives.Remove(Pob2NodeIdsKey);
            }

            preservedConfirmed.Add("Passives");
            return !JsonHelpers.JsonEquals(beforeConfirmed, passives);
        }

        if (sectionTime.HasValue && timestamp < sectionTime.Value)
        {
            return false;
        }

        var before = (JsonObject)passives.DeepClone();
        passives[BuildProvenance.SourceKey] = BuildProvenance.SourcePob2;
        passives[BuildProvenance.ConfidenceKey] = BuildProvenance.WireObserved;
        passives[BuildProvenance.UpdatedAtKey] = timestampIso;
        passives[BuildProvenance.UpdatedAtUtcKey] = timestampIso;
        passives[Pob2AllocatedNodeCountKey] = allocated;
        if (nodeIds.Length > 0)
        {
            passives[Pob2NodeIdsKey] = nodeIds;
        }
        else
        {
            passives.Remove(Pob2NodeIdsKey);
        }

        return !JsonHelpers.JsonEquals(before, passives);
    }

    private static string BuildNodeIdsSignature(Pob2TreeSection? tree)
    {
        if (tree?.AllocatedNodeIds is null || tree.AllocatedNodeIds.Count == 0)
        {
            return "";
        }

        return string.Join(
            ",",
            tree.AllocatedNodeIds
                .Where(id => id > 0)
                .Distinct()
                .OrderBy(id => id)
                .Select(id => id.ToString(System.Globalization.CultureInfo.InvariantCulture)));
    }

    private static int? TryGetPositiveInt(JsonObject obj, string key)
    {
        if (obj.TryGetPropertyValue(key, out JsonNode? node)
            && JsonHelpers.TryGetInt(node, out int value)
            && value > 0)
        {
            return value;
        }

        return null;
    }

    private static List<string> ReadSupports(JsonObject skill)
    {
        var result = new List<string>();
        if (skill["supports"] is not JsonArray array)
        {
            return result;
        }

        foreach (JsonNode? node in array)
        {
            string value = Normalization.PythonStr(node).Trim();
            if (value.Length > 0)
            {
                result.Add(value);
            }
        }

        return result;
    }

    private static bool SameStringSet(IReadOnlyList<string> left, IReadOnlyList<string> right)
    {
        if (left.Count != right.Count)
        {
            return false;
        }

        var leftSet = new HashSet<string>(left.Select(Normalization.NormalizeKey), StringComparer.Ordinal);
        var rightSet = new HashSet<string>(right.Select(Normalization.NormalizeKey), StringComparer.Ordinal);
        return leftSet.SetEquals(rightSet);
    }

    private static string GetString(JsonObject obj, string key)
    {
        if (!obj.TryGetPropertyValue(key, out JsonNode? node) || node is null)
        {
            return "";
        }

        if (JsonHelpers.TryGetString(node, out string? text) && text is not null)
        {
            return text.Trim();
        }

        return Normalization.PythonStr(node).Trim();
    }

    private static string SanitizeName(string? raw, int maxChars) =>
        BuildProvenance.SanitizeUntrustedDisplay(raw, maxChars);

    private static string ClampConflictField(string value) =>
        BuildProvenance.SanitizeUntrustedDisplay(value, MaxConflictFieldChars);

    private static string SanitizeConflictMessage(string value) =>
        BuildProvenance.SanitizeUntrustedDisplay(value, MaxConflictMessageChars);

    private sealed record ObservedSkill(
        string Name,
        int? Level,
        IReadOnlyList<string> Supports);
}
