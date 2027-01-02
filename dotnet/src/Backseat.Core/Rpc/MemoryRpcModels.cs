using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Nodes;
using Backseat.Core.Contracts;
using Backseat.Core.Memory;

namespace Backseat.Core.Rpc;

/// <summary>
/// Minimal request model produced by <see cref="LoopbackHttpServer"/>.
/// </summary>
public sealed class RpcRequest
{
    public string Method { get; init; } = "";

    public string Path { get; init; } = "";

    public IReadOnlyDictionary<string, string> Query { get; init; } =
        new Dictionary<string, string>(StringComparer.Ordinal);

    public IReadOnlyDictionary<string, string> Headers { get; init; } =
        new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);

    public byte[] Body { get; init; } = [];

    public bool TryGetHeader(string name, out string value)
    {
        if (Headers.TryGetValue(name, out string? found))
        {
            value = found;
            return true;
        }

        value = "";
        return false;
    }

    public string? HeaderOrNull(string name) =>
        Headers.TryGetValue(name, out string? value) ? value : null;

    public string? QueryParam(string name) =>
        Query.TryGetValue(name, out string? value) ? value : null;
}

/// <summary>
/// JSON response produced by the memory RPC app or a test handler.
/// </summary>
public sealed class RpcResponse
{
    public int Status { get; init; }

    public JsonNode? Body { get; init; }

    public string ContentType { get; init; } = "application/json";

    public static RpcResponse Json(int status, JsonNode? body) =>
        new() { Status = status, Body = body };

    public string SerializeBody() => MemoryJson.Serialize(Body);
}

public sealed record RpcHttpResult(int Status, string Body);

public interface IMemoryRpcEventBus
{
    string? ActiveTurnId();

    void EmitToolStep(string turnId, string label, bool done);

    void RecordAppliedMutation(string turnId, JsonObject op);
}

/// <summary>
/// Per-launch loopback capability token helpers (24 random bytes, base64url, no padding).
/// </summary>
public static class MemoryRpcToken
{
    public static string Generate()
    {
        byte[] bytes = RandomNumberGenerator.GetBytes(24);
        return Convert.ToBase64String(bytes)
            .TrimEnd('=')
            .Replace('+', '-')
            .Replace('/', '_');
    }

    public static bool Matches(string? expected, string? supplied)
    {
        if (string.IsNullOrEmpty(expected) || string.IsNullOrEmpty(supplied))
        {
            return false;
        }

        byte[] expectedBytes = Encoding.UTF8.GetBytes(expected);
        byte[] suppliedBytes = Encoding.UTF8.GetBytes(supplied);
        return CryptographicOperations.FixedTimeEquals(expectedBytes, suppliedBytes);
    }
}

/// <summary>
/// JSON serialization helpers shared by the RPC app and the memory CLI.
/// Shapes mirror Python memory/rpc.py and memory/cli.py payloads (snake_case).
/// </summary>
public static class MemoryJson
{
    public static readonly JsonSerializerOptions CompactOptions = new()
    {
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
        WriteIndented = false,
    };

    private static readonly JsonSerializerOptions DisplayOptions = new()
    {
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
        WriteIndented = false,
    };

    public static string Serialize(JsonNode? node) =>
        node is null ? "null" : node.ToJsonString(CompactOptions);

    public static string SerializeCompact(JsonNode? node) =>
        node is null ? "null" : node.ToJsonString(DisplayOptions);

    public static JsonNode? ToNode(object? value)
    {
        if (value is null)
        {
            return null;
        }

        if (value is JsonNode node)
        {
            return node.DeepClone();
        }

        return JsonSerializer.SerializeToNode(value, CompactOptions);
    }

    public static JsonObject ErrorPayload(MemoryOpError error, bool includeDetailsWhenNull)
    {
        ArgumentNullException.ThrowIfNull(error);
        var payload = new JsonObject
        {
            ["ok"] = false,
            ["code"] = error.Code,
            ["exit_code"] = error.ExitCode,
            ["message"] = error.Message,
            ["hint"] = error.Hint,
        };
        if (error.Details is not null)
        {
            var details = new JsonObject();
            foreach (KeyValuePair<string, object?> pair in error.Details)
            {
                details[pair.Key] = ToNode(pair.Value);
            }

            payload["details"] = details;
        }
        else if (includeDetailsWhenNull)
        {
            payload["details"] = null;
        }

        return payload;
    }

    public static JsonObject ApplyResultJson(ApplyResult result, bool richChanges)
    {
        ArgumentNullException.ThrowIfNull(result);
        return new JsonObject
        {
            ["ok"] = true,
            ["rev"] = result.Rev,
            ["summary"] = result.Summary,
            ["changes"] = ChangesJson(result.Changes, richChanges),
            ["dry_run"] = result.DryRun,
        };
    }

    public static JsonArray ChangesJson(IReadOnlyList<ChangeSummary> changes, bool rich)
    {
        var array = new JsonArray();
        foreach (ChangeSummary change in changes)
        {
            var item = new JsonObject
            {
                ["kind"] = change.Kind.ToWire(),
                ["label"] = change.Label,
                ["rev"] = change.Rev,
            };
            if (rich)
            {
                item["origin"] = change.Origin.ToWire();
                item["undoable"] = change.Undoable;
                item["undone"] = false;
                item["undoes"] = change.Undoes is int undoes ? JsonValue.Create(undoes) : null;
            }

            array.Add(item);
        }

        return array;
    }

    public static JsonObject ViewJson(MemoryView view)
    {
        ArgumentNullException.ThrowIfNull(view);
        var character = new JsonObject
        {
            ["name"] = view.Character.Name,
            ["char_class"] = view.Character.CharClass,
            ["ascendancy"] = view.Character.Ascendancy,
            ["level"] = view.Character.Level is int level ? JsonValue.Create(level) : null,
            ["league"] = view.Character.League,
            ["summary"] = view.Character.Summary,
            ["confidence"] = BuildProvenance.ToWire(view.Character.Confidence),
            ["source"] = view.Character.Source,
            ["updated_at_utc"] = TimestampJson(view.Character.UpdatedAtUtc),
        };

        var skills = new JsonArray();
        foreach (SkillView skill in view.Skills)
        {
            var item = new JsonObject
            {
                ["name"] = skill.Name,
                ["kind"] = skill.Kind,
                ["level"] = skill.Level is int skillLevel ? JsonValue.Create(skillLevel) : null,
                ["supports"] = StringArray(skill.Supports),
                ["weapon_set"] = skill.WeaponSet is int weaponSet ? JsonValue.Create(weaponSet) : null,
                ["source"] = skill.Source,
                ["updated_at"] = skill.UpdatedAt,
                ["updated_at_utc"] = TimestampJson(skill.UpdatedAtUtc),
                ["confidence"] = BuildProvenance.ToWire(skill.Confidence),
                ["deviation_reason"] = skill.DeviationReason,
                ["note"] = skill.Note,
                ["intent_origin"] = BuildProvenance.ToWire(skill.IntentOrigin),
            };
            skills.Add(item);
        }

        JsonNode? passives = null;
        if (view.Passives is not null)
        {
            passives = new JsonObject
            {
                ["keystones"] = PassiveNodesJson(view.Passives.Keystones),
                ["notables"] = PassiveNodesJson(view.Passives.Notables),
                ["ascendancy"] = PassiveNodesJson(view.Passives.Ascendancy),
                ["points_total"] = view.Passives.PointsTotal is int points ? JsonValue.Create(points) : null,
                ["updated_at"] = view.Passives.UpdatedAt,
                ["updated_at_utc"] = TimestampJson(view.Passives.UpdatedAtUtc),
                ["confidence"] = BuildProvenance.ToWire(view.Passives.Confidence),
                ["source"] = view.Passives.Source,
                ["deviation_reason"] = view.Passives.DeviationReason,
                ["note"] = view.Passives.Note,
                ["intent_origin"] = BuildProvenance.ToWire(view.Passives.IntentOrigin),
            };
        }

        var loadout = new JsonArray();
        foreach (LoadoutEntryView entry in view.Loadout)
        {
            loadout.Add(new JsonObject
            {
                ["label"] = entry.Label,
                ["value"] = entry.Value,
                ["confidence"] = BuildProvenance.ToWire(entry.Confidence),
                ["source"] = entry.Source,
                ["updated_at_utc"] = TimestampJson(entry.UpdatedAtUtc),
                ["intent_origin"] = BuildProvenance.ToWire(entry.IntentOrigin),
                ["deviation_reason"] = entry.DeviationReason,
                ["note"] = entry.Note,
            });
        }

        var goals = new JsonArray();
        foreach (GoalView goal in view.Goals)
        {
            goals.Add(new JsonObject
            {
                ["id"] = goal.Id,
                ["text"] = goal.Text,
                ["done"] = goal.Done,
                ["created_at"] = goal.CreatedAt,
            });
        }

        var notes = new JsonArray();
        foreach (NoteView note in view.Notes)
        {
            notes.Add(new JsonObject
            {
                ["id"] = note.Id,
                ["text"] = note.Text,
                ["created_at"] = note.CreatedAt,
                ["kind"] = note.Kind,
                ["confidence"] = BuildProvenance.ToWire(note.Confidence),
                ["source"] = note.Source,
                ["updated_at_utc"] = TimestampJson(note.UpdatedAtUtc),
                ["intent_origin"] = BuildProvenance.ToWire(note.IntentOrigin),
                ["deviation_reason"] = note.DeviationReason,
            });
        }

        var deviations = new JsonArray();
        foreach (BuildDeviationView deviation in view.Deviations)
        {
            deviations.Add(new JsonObject
            {
                ["target"] = deviation.Target,
                ["target_kind"] = deviation.TargetKind,
                ["reason"] = deviation.Reason,
                ["intent_origin"] = BuildProvenance.ToWire(deviation.IntentOrigin),
                ["confidence"] = BuildProvenance.ToWire(deviation.Confidence),
                ["updated_at_utc"] = TimestampJson(deviation.UpdatedAtUtc),
            });
        }

        JsonNode? loadError = null;
        if (view.LoadError is not null)
        {
            loadError = new JsonObject
            {
                ["code"] = view.LoadError.Code,
                ["title"] = view.LoadError.Title,
                ["message"] = view.LoadError.Message,
                ["hint"] = view.LoadError.Hint,
                ["recoverable"] = view.LoadError.Recoverable,
            };
        }

        return new JsonObject
        {
            ["profile"] = view.Profile,
            ["schema_key"] = view.SchemaKey,
            ["rev"] = view.Rev,
            ["sections"] = StringArray(view.Sections),
            ["character"] = character,
            ["skills"] = skills,
            ["passives"] = passives,
            ["loadout"] = loadout,
            ["goals"] = goals,
            ["notes"] = notes,
            ["player_profile"] = StringArray(view.PlayerProfile),
            ["deviations"] = deviations,
            ["updated_at"] = view.UpdatedAt,
            ["load_error"] = loadError,
        };
    }

    public static JsonObject SkillSupportMutationJson(SkillSupportMutationResult result)
    {
        ArgumentNullException.ThrowIfNull(result);
        var payload = new JsonObject
        {
            ["ok"] = true,
            ["ambiguous"] = result.Ambiguous,
            ["ambiguous_skill_matches"] = StringArray(result.AmbiguousSkillMatches),
            ["question"] = result.Question,
            ["skill"] = result.SkillName,
            ["action"] = SkillSupportMutations.KindToWire(result.Kind),
            ["support"] = result.SupportGem,
            ["replacement"] = string.IsNullOrEmpty(result.ReplacementGem)
                ? null
                : JsonValue.Create(result.ReplacementGem),
            ["deviation_reason"] = result.DeviationReason,
            ["intent_origin"] = BuildProvenance.ToWire(result.IntentOrigin),
            ["confidence"] = BuildProvenance.ToWire(result.Confidence),
            ["source"] = result.Source,
            ["no_op"] = result.NoOp,
        };
        if (result.Apply is not null)
        {
            JsonObject apply = ApplyResultJson(result.Apply, richChanges: true);
            foreach (KeyValuePair<string, JsonNode?> pair in apply)
            {
                if (!payload.ContainsKey(pair.Key))
                {
                    payload[pair.Key] = pair.Value?.DeepClone();
                }
            }
        }
        else
        {
            payload["summary"] = result.Summary;
            payload["changes"] = new JsonArray();
        }

        return payload;
    }

    public static JsonObject MemoryFileJson(MemoryFileEntry entry) => new()
    {
        ["relative_path"] = entry.RelativePath,
        ["kind"] = entry.Kind,
        ["display_name"] = entry.DisplayName,
        ["size_bytes"] = entry.SizeBytes,
        ["line_count"] = entry.LineCount,
        ["updated_at"] = entry.UpdatedAt,
    };

    public static JsonArray MemoryFilesJson(IReadOnlyList<MemoryFileEntry> files)
    {
        ArgumentNullException.ThrowIfNull(files);
        var array = new JsonArray();
        foreach (MemoryFileEntry file in files)
        {
            array.Add(MemoryFileJson(file));
        }

        return array;
    }

    public static JsonObject MemorySearchHitJson(MemorySearchHit hit) => new()
    {
        ["relative_path"] = hit.RelativePath,
        ["line_number"] = hit.LineNumber,
        ["snippet"] = hit.Snippet,
    };

    public static JsonArray MemorySearchHitsJson(IReadOnlyList<MemorySearchHit> hits)
    {
        ArgumentNullException.ThrowIfNull(hits);
        var array = new JsonArray();
        foreach (MemorySearchHit hit in hits)
        {
            array.Add(MemorySearchHitJson(hit));
        }

        return array;
    }

    public static JsonArray GearSlotsJson(IReadOnlyList<GearSlotInfo> slots)
    {
        ArgumentNullException.ThrowIfNull(slots);
        var array = new JsonArray();
        foreach (GearSlotInfo slot in slots)
        {
            array.Add(new JsonObject
            {
                ["slot"] = slot.Slot,
                ["group"] = slot.Group,
                ["occupied"] = slot.Occupied,
                ["name"] = slot.Name,
                ["base_type"] = slot.BaseType,
                ["item_class"] = slot.ItemClass,
                ["rarity"] = slot.Rarity,
                ["raw_text"] = slot.RawText,
                ["summary_lines"] = StringArray(slot.SummaryLines),
            });
        }

        return array;
    }

    public static JsonObject? HandoffJson(HandoffInfo? handoff)
    {
        if (handoff is null)
        {
            return null;
        }

        return new JsonObject
        {
            ["profile"] = handoff.Profile,
            ["created_at"] = handoff.CreatedAt,
            ["turns_summarized"] = handoff.TurnsSummarized,
            ["reason"] = handoff.Reason.ToWire(),
            ["current_goal"] = StringArray(handoff.CurrentGoal),
            ["recent_decisions"] = StringArray(handoff.RecentDecisions),
            ["open_questions"] = StringArray(handoff.OpenQuestions),
            ["active_warnings"] = StringArray(handoff.ActiveWarnings),
            ["stale"] = handoff.Stale,
        };
    }

    public static JsonObject HistoryEntryJson(MemoryHistoryEntry entry)
    {
        ArgumentNullException.ThrowIfNull(entry);
        var kinds = new JsonArray();
        foreach (ChangeKind kind in entry.Kinds)
        {
            kinds.Add(JsonValue.Create(kind.ToWire()));
        }

        return new JsonObject
        {
            ["rev"] = entry.Rev,
            ["ts"] = entry.Ts,
            ["origin"] = entry.Origin.ToWire(),
            ["summary"] = entry.Summary,
            ["kinds"] = kinds,
            ["files"] = StringArray(entry.Files),
            ["reason"] = entry.Reason,
            ["undoes"] = entry.Undoes is int undoes ? JsonValue.Create(undoes) : null,
            ["undone"] = entry.Undone,
            ["undoable"] = entry.Undoable,
        };
    }

    public static JsonArray HistoryEntriesJson(IReadOnlyList<MemoryHistoryEntry> entries)
    {
        ArgumentNullException.ThrowIfNull(entries);
        var array = new JsonArray();
        foreach (MemoryHistoryEntry entry in entries)
        {
            array.Add(HistoryEntryJson(entry));
        }

        return array;
    }

    public static string SoulToneWire(SoulTone tone) => tone switch
    {
        SoulTone.CalmDirect => "calm_direct",
        SoulTone.HypeFriendly => "hype_friendly",
        SoulTone.DryTactical => "dry_tactical",
        _ => "custom",
    };

    public static string SoulReplyLengthWire(SoulReplyLength length) => length switch
    {
        SoulReplyLength.ShortVoice => "short_voice",
        SoulReplyLength.Balanced => "balanced",
        SoulReplyLength.Detailed => "detailed",
        _ => "custom",
    };

    public static string SoulSpoilerGuardWire(SoulSpoilerGuard guard) => guard switch
    {
        SoulSpoilerGuard.NoSpoilers => "no_spoilers",
        SoulSpoilerGuard.LightHints => "light_hints",
        SoulSpoilerGuard.FullInfo => "full_info",
        _ => "custom",
    };

    public static JsonObject SoulStyleJson(SoulStyleState state)
    {
        ArgumentNullException.ThrowIfNull(state);
        return new JsonObject
        {
            ["tone"] = SoulToneWire(state.Tone),
            ["reply_length"] = SoulReplyLengthWire(state.ReplyLength),
            ["spoiler_guard"] = SoulSpoilerGuardWire(state.SpoilerGuard),
            ["focus_areas"] = StringArray(state.FocusAreas),
            ["custom_instructions"] = state.CustomInstructions,
        };
    }

    public static JsonObject SoulUpdateResultJson(SoulUpdateResult result)
    {
        ArgumentNullException.ThrowIfNull(result);
        return new JsonObject
        {
            ["ok"] = true,
            ["soul_rev"] = result.SoulRev,
            ["no_op"] = result.NoOp,
            ["summary"] = result.Summary,
            ["soul"] = SoulStyleJson(result.State),
        };
    }

    public static JsonArray StringArray(IEnumerable<string> values)
    {
        var array = new JsonArray();
        foreach (string value in values)
        {
            array.Add(JsonValue.Create(value));
        }

        return array;
    }

    public static string Invariant(int value) =>
        value.ToString(CultureInfo.InvariantCulture);

    private static JsonArray PassiveNodesJson(IReadOnlyList<PassiveNodeView> nodes)
    {
        var array = new JsonArray();
        foreach (PassiveNodeView node in nodes)
        {
            array.Add(new JsonObject
            {
                ["name"] = node.Name,
                ["weapon_set"] = node.WeaponSet is int weaponSet ? JsonValue.Create(weaponSet) : null,
                ["confidence"] = BuildProvenance.ToWire(node.Confidence),
                ["source"] = node.Source,
                ["updated_at_utc"] = TimestampJson(node.UpdatedAtUtc),
                ["deviation_reason"] = node.DeviationReason,
                ["note"] = node.Note,
                ["intent_origin"] = BuildProvenance.ToWire(node.IntentOrigin),
            });
        }

        return array;
    }

    private static JsonNode? TimestampJson(DateTimeOffset? value) =>
        value.HasValue
            ? JsonValue.Create(BuildProvenance.FormatTimestamp(value.Value))
            : null;
}
