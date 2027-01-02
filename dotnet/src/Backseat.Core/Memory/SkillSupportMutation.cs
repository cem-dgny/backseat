using System.Text.Json.Nodes;
using Backseat.Core.Contracts;

namespace Backseat.Core.Memory;

/// <summary>Action supported by scoped skill support-gem mutations.</summary>
public enum SkillSupportMutationKind
{
    Add = 0,
    Remove = 1,
    Swap = 2,
}

/// <summary>
/// Result of a scoped skill support mutation. When <see cref="Ambiguous"/> is
/// true no state changed and <see cref="AmbiguousSkillMatches"/> names every
/// skill that carries the support gem so the caller can ask one clarifying question.
/// </summary>
public sealed record SkillSupportMutationResult
{
    public bool Succeeded { get; init; }

    public bool Ambiguous { get; init; }

    public IReadOnlyList<string> AmbiguousSkillMatches { get; init; } = [];

    public bool NoOp { get; init; }

    public string SkillName { get; init; } = "";

    public SkillSupportMutationKind Kind { get; init; }

    public string SupportGem { get; init; } = "";

    public string ReplacementGem { get; init; } = "";

    public string DeviationReason { get; init; } = "";

    public FactConfidence Confidence { get; init; } = FactConfidence.Confirmed;

    public string Source { get; init; } = "";

    public IntentOrigin IntentOrigin { get; init; } = IntentOrigin.Unspecified;

    public string Summary { get; init; } = "";

    public string Question { get; init; } = "";

    public ApplyResult? Apply { get; init; }
}

/// <summary>
/// Pure state-level operations for scoped skill support gems. Used by the
/// <c>skills.support_mutate</c> op and by MemoryService/MCP callers.
/// </summary>
public static class SkillSupportMutations
{
    public const string OpName = "skills.support_mutate";

    public static string KindToWire(SkillSupportMutationKind kind) => kind switch
    {
        SkillSupportMutationKind.Add => "add",
        SkillSupportMutationKind.Remove => "remove",
        SkillSupportMutationKind.Swap => "swap",
        _ => "remove",
    };

    public static bool TryParseKind(string? raw, out SkillSupportMutationKind kind)
    {
        kind = SkillSupportMutationKind.Add;
        if (string.IsNullOrWhiteSpace(raw))
        {
            return false;
        }

        switch (raw.Trim().ToLowerInvariant())
        {
            case "add":
                kind = SkillSupportMutationKind.Add;
                return true;
            case "remove":
                kind = SkillSupportMutationKind.Remove;
                return true;
            case "swap":
                kind = SkillSupportMutationKind.Swap;
                return true;
            default:
                return false;
        }
    }

    public static IReadOnlyList<string> FindSkillsWithSupport(JsonObject state, string supportGem)
    {
        var matches = new List<string>();
        string key = Normalization.NormalizeKey(supportGem ?? "");
        if (key.Length == 0 || state["skills"] is not JsonArray skills)
        {
            return matches;
        }

        foreach (JsonNode? node in skills)
        {
            if (node is not JsonObject skill)
            {
                continue;
            }

            string name = GetString(skill, "name");
            if (name.Length == 0 || !SupportsContain(skill, key))
            {
                continue;
            }

            matches.Add(name);
        }

        return matches;
    }

    public static List<OpChange> ApplyToState(
        JsonObject state,
        JsonObject op,
        string now,
        bool confirmedByPlayer = false)
    {
        string action = GetString(op, "action");
        if (!TryParseKind(action, out SkillSupportMutationKind kind))
        {
            throw Normalization.ValidationError("action", "must be add, remove, or swap");
        }

        string supportGem = GetString(op, "support");
        string skillName = GetString(op, "skill");
        string replacementGem = GetString(op, "replacement");
        string reason = GetString(op, "reason");
        string note = GetString(op, "note");
        FactConfidence confidence = BuildProvenance.ParseConfidence(
            op.TryGetPropertyValue("confidence", out JsonNode? confidenceNode)
                ? Normalization.PythonStr(confidenceNode)
                : BuildProvenance.WireConfirmed);
        string source = GetString(op, "source");
        if (source.Length == 0)
        {
            source = BuildProvenance.SourceChat;
        }

        bool explicitIntent = op.TryGetPropertyValue("intent_origin", out JsonNode? intentNode)
            && intentNode is not null;
        IntentOrigin requestedIntent = explicitIntent
            ? BuildProvenance.ParseIntentOrigin(Normalization.PythonStr(intentNode))
            : IntentOrigin.Unspecified;
        IntentOrigin intent = explicitIntent
            ? requestedIntent
            : BuildProvenance.ResolveIntentOrigin(
                IntentOrigin.Unspecified,
                reason,
                confidence,
                confirmedByPlayer);

        if (state["skills"] is not JsonArray skillsArray)
        {
            throw new MemoryOpError(
                MemoryErrorCodes.ValidationError,
                "skills.support_mutate: no skills are recorded for this profile",
                "Ask the player which skill they mean, or add the skill first.");
        }

        JsonObject? skill;
        if (skillName.Length == 0)
        {
            if (kind == SkillSupportMutationKind.Add)
            {
                throw new MemoryOpError(
                    MemoryErrorCodes.ValidationError,
                    "skills.support_mutate: skill is required when adding a support gem",
                    "Name the active skill that should receive the support gem.");
            }

            IReadOnlyList<string> matches = FindSkillsWithSupport(state, supportGem);
            if (matches.Count == 0)
            {
                throw new MemoryOpError(
                    MemoryErrorCodes.ValidationError,
                    $"skills.support_mutate: support '{supportGem}' is not socketed on any skill",
                    "Read the current skills first, or ask the player which skill they mean.");
            }

            if (matches.Count > 1)
            {
                throw new MemoryOpError(
                    MemoryErrorCodes.ValidationError,
                    $"skills.support_mutate: support '{supportGem}' is socketed on multiple skills: {string.Join(", ", matches)}",
                    "Ask the player which skill they mean and retry with skill set.",
                    new Dictionary<string, object?>(StringComparer.Ordinal)
                    {
                        ["ambiguous_skill_matches"] = matches,
                    });
            }

            skillName = matches[0];
            skill = FindSkillByExactName(skillsArray, skillName);
        }
        else
        {
            skill = FindSkillByExactName(skillsArray, skillName);
        }

        if (skill is null)
        {
            throw new MemoryOpError(
                MemoryErrorCodes.ValidationError,
                $"skills.support_mutate: skill '{skillName}' was not found",
                "Read the current skills or ask the player which skill they mean.");
        }

        string canonicalSkillName = GetString(skill, "name");
        if (canonicalSkillName.Length == 0)
        {
            canonicalSkillName = skillName;
        }

        List<string> supports = ReadSupports(skill);
        string supportKey = Normalization.NormalizeKey(supportGem);
        string replacementKey = Normalization.NormalizeKey(replacementGem);
        DateTimeOffset timestamp = BuildProvenance.ParseTimestamp(now) ?? DateTimeOffset.UtcNow;
        List<OpChange>? changes = null;

        switch (kind)
        {
            case SkillSupportMutationKind.Add:
            {
                if (supports.Any(item => Normalization.NormalizeKey(item) == supportKey))
                {
                    return [];
                }

                if (supports.Count >= 6)
                {
                    throw new MemoryOpError(
                        MemoryErrorCodes.ValidationError,
                        $"skills.support_mutate: skill '{canonicalSkillName}' already has 6 supports",
                        "Remove a support gem first.");
                }

                supports.Add(supportGem);
                changes = [new OpChange("skills", $"Added {supportGem} to {canonicalSkillName}")];
                break;
            }

            case SkillSupportMutationKind.Remove:
            {
                int index = supports.FindIndex(item => Normalization.NormalizeKey(item) == supportKey);
                if (index < 0)
                {
                    return [];
                }

                supports.RemoveAt(index);
                var others = new List<string>();
                foreach (JsonObject other in EnumerateSkills(skillsArray))
                {
                    if (ReferenceEquals(other, skill))
                    {
                        continue;
                    }

                    if (SupportsContain(other, supportKey))
                    {
                        string otherName = GetString(other, "name");
                        if (otherName.Length > 0)
                        {
                            others.Add(otherName);
                        }
                    }
                }

                string suffix = others.Count > 0 ? $" ({string.Join(", ", others)} unchanged)" : "";
                changes = [new OpChange("skills", $"Removed {supportGem} from {canonicalSkillName}{suffix}")];
                break;
            }

            case SkillSupportMutationKind.Swap:
            {
                if (replacementGem.Length == 0)
                {
                    throw new MemoryOpError(
                        MemoryErrorCodes.ValidationError,
                        "skills.support_mutate: replacement is required when action is swap",
                        "Pass the support gem that replaces the old one.");
                }

                if (string.Equals(replacementKey, supportKey, StringComparison.Ordinal))
                {
                    throw new MemoryOpError(
                        MemoryErrorCodes.ValidationError,
                        "skills.support_mutate: replacement must differ from support",
                        "Pass a different support gem name.");
                }

                int index = supports.FindIndex(item => Normalization.NormalizeKey(item) == supportKey);
                if (index < 0)
                {
                    throw new MemoryOpError(
                        MemoryErrorCodes.ValidationError,
                        $"skills.support_mutate: support '{supportGem}' is not socketed on skill '{canonicalSkillName}'",
                        "Read the current skills first.");
                }

                if (supports.Count >= 6
                    && !supports.Any(item => Normalization.NormalizeKey(item) == replacementKey))
                {
                    throw new MemoryOpError(
                        MemoryErrorCodes.ValidationError,
                        $"skills.support_mutate: skill '{canonicalSkillName}' already has 6 supports",
                        "Remove a support gem first.");
                }

                supports[index] = replacementGem;
                // Preserve ordering while avoiding duplicates when the replacement
                // was already socketed later in the list.
                var deduped = new List<string>(supports.Count);
                var seen = new HashSet<string>(StringComparer.Ordinal);
                foreach (string item in supports)
                {
                    if (seen.Add(Normalization.NormalizeKey(item)))
                    {
                        deduped.Add(item);
                    }
                }

                if (deduped.Count != supports.Count)
                {
                    supports = deduped;
                }

                changes =
                [
                    new OpChange("skills", $"Swapped {supportGem} to {replacementGem} on {canonicalSkillName}"),
                ];
                break;
            }
        }

        var supportsArray = new JsonArray();
        foreach (string item in supports)
        {
            supportsArray.Add(JsonValue.Create(item));
        }

        skill["supports"] = supportsArray;
        BuildProvenance.ApplyMetadata(
            skill,
            confidence,
            source,
            timestamp,
            deviationReason: string.IsNullOrWhiteSpace(reason) ? null : reason,
            intentOrigin: intent,
            note: string.IsNullOrWhiteSpace(note) ? null : note);
        if (explicitIntent && requestedIntent == IntentOrigin.Unspecified)
        {
            skill[BuildProvenance.IntentOriginKey] = JsonValue.Create(
                BuildProvenance.ToWire(IntentOrigin.Unspecified));
        }

        if (string.IsNullOrWhiteSpace(reason))
        {
            BuildProvenance.RemoveDeviationMetadata(skill);
            if (explicitIntent && requestedIntent != IntentOrigin.Unspecified)
            {
                skill[BuildProvenance.IntentOriginKey] = JsonValue.Create(
                    BuildProvenance.ToWire(requestedIntent));
            }
        }

        return changes ?? [];
    }

    public static IReadOnlyList<string> FindSkillsWithSupportInView(
        IReadOnlyList<SkillView> skills,
        string supportGem)
    {
        string key = Normalization.NormalizeKey(supportGem ?? "");
        if (key.Length == 0)
        {
            return [];
        }

        var matches = new List<string>();
        foreach (SkillView skill in skills)
        {
            if (skill.Name.Length == 0)
            {
                continue;
            }

            if (skill.Supports.Any(item => Normalization.NormalizeKey(item) == key))
            {
                matches.Add(skill.Name);
            }
        }

        return matches;
    }

    private static JsonObject? FindSkillByExactName(JsonArray skills, string name)
    {
        string key = Normalization.NormalizeKey(name);
        foreach (JsonNode? node in skills)
        {
            if (node is JsonObject skill
                && string.Equals(Normalization.NormalizeKey(GetString(skill, "name")), key, StringComparison.Ordinal))
            {
                return skill;
            }
        }

        return null;
    }

    private static IEnumerable<JsonObject> EnumerateSkills(JsonArray skills)
    {
        foreach (JsonNode? node in skills)
        {
            if (node is JsonObject skill)
            {
                yield return skill;
            }
        }
    }

    private static bool SupportsContain(JsonObject skill, string supportKey)
    {
        if (skill["supports"] is not JsonArray supports)
        {
            return false;
        }

        foreach (JsonNode? node in supports)
        {
            if (string.Equals(Normalization.NormalizeKey(Normalization.PythonStr(node)), supportKey, StringComparison.Ordinal))
            {
                return true;
            }
        }

        return false;
    }

    private static List<string> ReadSupports(JsonObject skill)
    {
        var result = new List<string>();
        if (skill["supports"] is not JsonArray supports)
        {
            return result;
        }

        foreach (JsonNode? node in supports)
        {
            string value = Normalization.PythonStr(node);
            if (value.Length > 0)
            {
                result.Add(value);
            }
        }

        return result;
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
}
