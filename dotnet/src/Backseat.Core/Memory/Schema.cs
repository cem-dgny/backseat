using System.Diagnostics.CodeAnalysis;
using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using Backseat.Core.Contracts;

namespace Backseat.Core.Memory;

public sealed record GameSchema(
    string Key,
    IReadOnlyList<string> Sections,
    IReadOnlySet<string> AllowedOps);

public sealed record OpChange(string Kind, string Label, string? Summary = null);

public sealed record OpApplyResult(
    JsonObject State,
    IReadOnlyDictionary<int, IReadOnlyList<OpChange>> Changes);

/// <summary>
/// Schema registry, op validation, deterministic state transitions, mass-change
/// guard, and origin-to-source mapping. Mirrors Python memory/schema.py.
/// </summary>
public static class MemSchema
{
    public const int MaxPayloadBytes = 64 * 1024;
    public const int MaxItemTextBytes = 8 * 1024;

    private const string Base36 = "0123456789abcdefghijklmnopqrstuvwxyz";

    private static readonly JsonSerializerOptions CompactOptions = new()
    {
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
    };

    private static readonly string[] AllOpNames =
    [
        "gear.set",
        "gear.remove",
        "skills.set",
        "skills.upsert",
        "skills.remove",
        "skills.support_mutate",
        "passives.set",
        "passives.add",
        "passives.remove",
        "character.set",
        "loadout.upsert",
        "loadout.remove",
        "goals.add",
        "goals.done",
        "goals.remove",
        "notes.add",
        "notes.remove",
        "player_profile.set",
        "player_profile.clear",
        "memory.add",
        "memory.replace",
        "memory.forget",
        "memory.topic_write",
        "memory.topic_remove",
        "memory.journal_add",
    ];

    private static readonly HashSet<string> AllOps =
        new(AllOpNames, StringComparer.Ordinal);

    public static IReadOnlySet<string> GearOps { get; } =
        new HashSet<string>(StringComparer.Ordinal) { "gear.set", "gear.remove" };

    private static readonly HashSet<string> Poe2AllowedOps =
        new(AllOpNames.Where(name => name is not ("loadout.upsert" or "loadout.remove")), StringComparer.Ordinal);

    private static readonly HashSet<string> GenericAllowedOps =
        new(
            new[]
            {
                "character.set",
                "loadout.upsert",
                "loadout.remove",
                "goals.add",
                "goals.done",
                "goals.remove",
                "notes.add",
                "notes.remove",
                "player_profile.set",
                "player_profile.clear",
                "memory.add",
                "memory.replace",
                "memory.forget",
                "memory.topic_write",
                "memory.topic_remove",
                "memory.journal_add",
            },
            StringComparer.Ordinal);

    private static readonly Dictionary<string, GameSchema> Schemas =
        new(StringComparer.Ordinal)
        {
            ["poe2"] = new GameSchema(
                "poe2",
                ["gear", "skills", "passives", "character", "goals", "notes"],
                Poe2AllowedOps),
            ["generic"] = new GameSchema(
                "generic",
                ["character", "loadout", "goals", "notes"],
                GenericAllowedOps),
        };

    public static GameSchema GetSchema(string? key)
    {
        if (key is not null && Schemas.TryGetValue(key, out GameSchema? schema))
        {
            return schema;
        }

        throw new MemoryOpError(
            MemoryErrorCodes.ValidationError,
            $"Unknown memory schema: '{key}'");
    }

    public static JsonObject InitialState(string schemaKey, string profileKey) =>
        SchemaState.InitialState(schemaKey, profileKey);

    public static JsonObject NormalizeState(JsonNode? data, string schemaKey, string profileKey) =>
        SchemaState.NormalizeState(data, schemaKey, profileKey);

    public static IReadOnlyList<JsonObject> ValidateOpsPayload(JsonNode? rawData, string schemaKey)
    {
        GameSchema schema = GetSchema(schemaKey);
        string encoded = rawData is null ? "null" : rawData.ToJsonString(CompactOptions);
        if (Encoding.UTF8.GetByteCount(encoded) > MaxPayloadBytes)
        {
            throw Normalization.ValidationError("ops", "payload must be at most 64 KB");
        }

        if (rawData is not JsonObject rawObject)
        {
            throw Normalization.ValidationError("ops", "top-level value must be an object");
        }

        JsonArray opsRaw;
        if (rawObject.ContainsKey("ops") || rawObject.ContainsKey("reason"))
        {
            CheckKeys(
                rawObject,
                new HashSet<string>(StringComparer.Ordinal) { "ops", "reason" },
                "ops");
            if (rawObject.TryGetPropertyValue("reason", out JsonNode? reasonNode) && reasonNode is not null)
            {
                if (!JsonHelpers.TryGetString(reasonNode, out _))
                {
                    throw Normalization.ValidationError("reason", "must be a string");
                }

                Normalization.NormalizeDisplay(
                    reasonNode,
                    "reason",
                    minLen: 1,
                    maxLen: 500,
                    allowEmpty: true);
            }

            if (!rawObject.TryGetPropertyValue("ops", out JsonNode? opsNode) || opsNode is not JsonArray array)
            {
                throw Normalization.ValidationError("ops", "must be a list");
            }

            if (array.Count > 100)
            {
                throw Normalization.ValidationError("ops", "must have at most 100 ops");
            }

            opsRaw = array;
        }
        else
        {
            if (!rawObject.ContainsKey("op"))
            {
                throw Normalization.ValidationError(
                    "ops",
                    "object must contain an 'op' field or envelope");
            }

            opsRaw = new JsonArray(rawObject.DeepClone());
        }

        var validated = new List<JsonObject>(opsRaw.Count);
        for (int index = 0; index < opsRaw.Count; index++)
        {
            JsonNode? opNode = opsRaw[index];
            if (opNode is not JsonObject opObject)
            {
                throw Normalization.ValidationError($"ops[{index}]", "must be an object");
            }

            validated.Add(ValidateOp(opObject, schema, $"ops[{index}]"));
        }

        return validated;
    }

    public static IReadOnlyList<JsonObject> ValidateOpsPayload(JsonElement rawData, string schemaKey)
    {
        return ValidateOpsPayload(JsonNode.Parse(rawData.GetRawText()), schemaKey);
    }

    public static OpApplyResult ApplyOps(
        JsonObject state,
        IReadOnlyList<JsonObject> ops,
        string schemaKey,
        string now,
        string defaultSource = "ui",
        Func<string, IReadOnlySet<string>, string>? idGenerator = null,
        bool confirmedByPlayer = false)
    {
        GameSchema schema = GetSchema(schemaKey);
        string profile = state.TryGetPropertyValue("profile", out JsonNode? profileNode)
            ? Normalization.JsonScalarToString(profileNode)
            : "";
        JsonObject newState = SchemaState.NormalizeState(state, schema.Key, profile);
        var changesByIndex = new Dictionary<int, IReadOnlyList<OpChange>>();
        bool anyChanged = false;

        for (int index = 0; index < ops.Count; index++)
        {
            JsonObject op = ops[index];
            string opName = op.TryGetPropertyValue("op", out JsonNode? nameNode)
                && JsonHelpers.TryGetString(nameNode, out string? parsedName)
                && parsedName is not null
                ? parsedName
                : "";
            if (GearOps.Contains(opName))
            {
                continue;
            }

            JsonNode? beforeUpdated = newState.TryGetPropertyValue("updated_at", out JsonNode? updatedNode)
                ? updatedNode?.DeepClone()
                : null;
            List<OpChange> changes = ApplySingle(
                newState,
                op,
                schema.Key,
                now,
                defaultSource,
                idGenerator,
                confirmedByPlayer);
            if (changes.Count > 0)
            {
                CheckStateLimits(newState, schema.Key, $"ops[{index}]");
                anyChanged = true;
                newState["updated_at"] = now;
                changesByIndex[index] = changes;
            }
            else
            {
                newState["updated_at"] = beforeUpdated;
            }
        }

        if (!anyChanged)
        {
            newState["updated_at"] = state.TryGetPropertyValue("updated_at", out JsonNode? originalUpdated)
                ? originalUpdated?.DeepClone()
                : "";
        }

        return new OpApplyResult(newState, changesByIndex);
    }

    public static bool IsGearOp(string? opName) =>
        opName is not null && GearOps.Contains(opName);

    public static bool IsPlayerProfileOp(string? opName) =>
        opName is "player_profile.set" or "player_profile.clear";

    public static bool IsMemoryOp(string? opName) =>
        opName is "memory.add"
            or "memory.replace"
            or "memory.forget"
            or "memory.topic_write"
            or "memory.topic_remove"
            or "memory.journal_add";

    /// <summary>
    /// Raise the exact needs_confirmation error when a batch crosses the
    /// mass-change threshold and confirmation was not supplied.
    /// </summary>
    public static void EnforceMassChangeGuard(
        JsonObject oldState,
        JsonObject newState,
        string schemaKey,
        bool confirmMassChanges,
        bool confirm)
    {
        if (!confirmMassChanges || confirm)
        {
            return;
        }

        string? summary = DescribeMassChange(oldState, newState, schemaKey);
        if (string.IsNullOrEmpty(summary))
        {
            return;
        }

        throw new MemoryOpError(
            MemoryErrorCodes.NeedsConfirmation,
            summary,
            hint: "Ask the player to confirm, then retry with confirm set to true.",
            details: new Dictionary<string, object?>(StringComparer.Ordinal)
            {
                ["summary"] = summary,
            });
    }

    public static string? DescribeMassChange(
        JsonObject oldState,
        JsonObject newState,
        string schemaKey)
    {
        GameSchema schema = GetSchema(schemaKey);
        var clauses = new List<string>();

        List<JsonObject> oldSkills = ObjectList(oldState, "skills");
        List<JsonObject> newSkills = ObjectList(newState, "skills");
        (List<string> oldOrder, Dictionary<string, JsonObject> oldMap) = IndexByName(oldSkills);
        (List<string> newOrder, Dictionary<string, JsonObject> newMap) = IndexByName(newSkills);

        var removedSkills = new List<string>();
        foreach (string key in oldOrder)
        {
            if (!newMap.ContainsKey(key))
            {
                removedSkills.Add(GetStringOr(oldMap[key], "name", ""));
            }
        }

        var addedSkills = new List<string>();
        foreach (string key in newOrder)
        {
            if (!oldMap.ContainsKey(key))
            {
                addedSkills.Add(GetStringOr(newMap[key], "name", ""));
            }
        }

        int kept = oldOrder.Count(key => newMap.ContainsKey(key));
        bool skillsMass = removedSkills.Count >= 3
            || (oldSkills.Count >= 4 && kept * 2 < oldSkills.Count);
        if (skillsMass)
        {
            if (removedSkills.Count > 0 && addedSkills.Count > 0)
            {
                clauses.Add(
                    $"Would remove {SpeakList(removedSkills)} and add {SpeakList(addedSkills)}");
            }
            else if (removedSkills.Count > 0)
            {
                clauses.Add($"Would remove {SpeakList(removedSkills)}");
            }
        }

        if (schema.Key == "poe2")
        {
            HashSet<(string Field, string Name)> removedPassives = NodeKeys(oldState);
            removedPassives.ExceptWith(NodeKeys(newState));
            if (removedPassives.Count >= 6)
            {
                clauses.Add(
                    $"Would remove {removedPassives.Count.ToString(CultureInfo.InvariantCulture)} passive nodes");
            }
        }

        int removedGoals = CountRemovedIds(oldState, newState, "goals");
        int removedNotes = CountRemovedIds(oldState, newState, "notes");
        if (removedGoals + removedNotes >= 3)
        {
            if (removedGoals > 0 && removedNotes > 0)
            {
                clauses.Add(
                    $"Would remove {removedGoals.ToString(CultureInfo.InvariantCulture)} goals and {removedNotes.ToString(CultureInfo.InvariantCulture)} notes");
            }
            else if (removedGoals > 0)
            {
                clauses.Add(
                    $"Would remove {removedGoals.ToString(CultureInfo.InvariantCulture)} goals");
            }
            else
            {
                clauses.Add(
                    $"Would remove {removedNotes.ToString(CultureInfo.InvariantCulture)} notes");
            }
        }

        return clauses.Count == 0 ? null : string.Join(". ", clauses);
    }

    public static string SourceForOrigin(MemoryOrigin origin, PttMode? mode = null) => origin switch
    {
        MemoryOrigin.Agent => mode switch
        {
            PttMode.Vision => "screenshot",
            PttMode.Clipboard => "clipboard",
            PttMode.Voice => "voice",
            _ => "screenshot",
        },
        MemoryOrigin.Ui or MemoryOrigin.Hotkey => "ui",
        MemoryOrigin.Cli => "voice",
        _ => "ui",
    };

    public static string SourceForOrigin(string originWire, string modeWire = "") => originWire switch
    {
        "agent" => modeWire switch
        {
            "vision" => "screenshot",
            "clipboard" => "clipboard",
            "voice" => "voice",
            _ => "screenshot",
        },
        "ui" or "hotkey" => "ui",
        "cli" => "voice",
        _ => "ui",
    };

    private static JsonObject ValidateOp(JsonObject op, GameSchema schema, string path)
    {
        if (!op.TryGetPropertyValue("op", out JsonNode? nameNode)
            || !JsonHelpers.TryGetString(nameNode, out string? name)
            || string.IsNullOrEmpty(name))
        {
            throw Normalization.ValidationError($"{path}.op", "must be a non-empty string");
        }

        if (name.StartsWith("soul.", StringComparison.Ordinal))
        {
            throw new MemoryOpError(
                MemoryErrorCodes.ValidationError,
                "Soul is owner-controlled and cannot be modified by Backseat.");
        }

        if (!AllOps.Contains(name))
        {
            throw Normalization.ValidationError($"{path}.op", $"unknown op '{name}'");
        }

        if (!schema.AllowedOps.Contains(name))
        {
            throw new MemoryOpError(
                MemoryErrorCodes.NotApplicable,
                $"{path}: op '{name}' is not supported for schema '{schema.Key}'");
        }

        return name switch
        {
            "gear.set" => ValidateGearSet(op, path),
            "gear.remove" => ValidateGearRemove(op, path),
            "skills.set" => ValidateSkillsSetOrUpsert(op, path, "skills.set", partial: false),
            "skills.upsert" => ValidateSkillsSetOrUpsert(op, path, "skills.upsert", partial: true),
            "skills.remove" => ValidateSkillsRemove(op, path),
            "skills.support_mutate" => ValidateSkillSupportMutate(op, path),
            "passives.set" => ValidatePassiveFields(op, path, allowPoints: true),
            "passives.add" => ValidatePassiveFields(op, path, allowPoints: false),
            "passives.remove" => ValidatePassiveFields(op, path, allowPoints: false),
            "character.set" => ValidateCharacterSet(op, path, schema.Key),
            "loadout.upsert" => ValidateLoadoutUpsert(op, path),
            "loadout.remove" => ValidateLoadoutRemove(op, path),
            "goals.add" => ValidateTextAdd(op, path),
            "notes.add" => ValidateTextAdd(op, path),
            "goals.done" => ValidateTargetOp(op, path),
            "goals.remove" => ValidateTargetOp(op, path),
            "notes.remove" => ValidateTargetOp(op, path),
            "player_profile.set" => ValidatePlayerProfileSet(op, path),
            "player_profile.clear" => ValidatePlayerProfileClear(op, path),
            "memory.add" => ValidateMemoryAdd(op, path),
            "memory.replace" => ValidateMemoryReplace(op, path),
            "memory.forget" => ValidateMemoryForget(op, path),
            "memory.topic_write" => ValidateMemoryTopicWrite(op, path),
            "memory.topic_remove" => ValidateMemoryTopicRemove(op, path),
            "memory.journal_add" => ValidateMemoryJournalAdd(op, path),
            _ => throw Normalization.ValidationError($"{path}.op", $"unknown op '{name}'"),
        };
    }

    private static JsonObject ValidateGearSet(JsonObject op, string path)
    {
        CheckKeys(
            op,
            new HashSet<string>(StringComparer.Ordinal)
            {
                "op", "from_clipboard", "item_text", "item", "slot",
            },
            path);

        string[] modeKeys = ["from_clipboard", "item_text", "item"];
        var modes = new List<string>();
        foreach (string modeKey in modeKeys)
        {
            if (op.TryGetPropertyValue(modeKey, out JsonNode? node) && node is not null)
            {
                modes.Add(modeKey);
            }
        }

        if (modes.Count != 1)
        {
            throw Normalization.ValidationError(
                path,
                "requires exactly one of from_clipboard, item_text, or item");
        }

        var result = new JsonObject { ["op"] = "gear.set" };
        string? slot = null;
        if (op.TryGetPropertyValue("slot", out JsonNode? slotNode) && slotNode is not null)
        {
            slot = Normalization.NormalizeDisplay(slotNode, $"{path}.slot", maxLen: 40);
            result["slot"] = slot;
        }

        string mode = modes[0];
        if (mode == "from_clipboard")
        {
            JsonNode? valueNode = op["from_clipboard"];
            if (!JsonHelpers.TryGetInt(valueNode, out int index) || index < 1)
            {
                throw Normalization.ValidationError(
                    $"{path}.from_clipboard",
                    "must be a positive 1-based integer");
            }

            result["from_clipboard"] = index;
            return result;
        }

        if (mode == "item_text")
        {
            JsonNode? rawNode = op["item_text"];
            if (!JsonHelpers.TryGetString(rawNode, out string? rawText) || rawText is null)
            {
                throw Normalization.ValidationError($"{path}.item_text", "must be a string");
            }

            if (Encoding.UTF8.GetByteCount(rawText) > MaxItemTextBytes)
            {
                throw Normalization.ValidationError($"{path}.item_text", "must be at most 8 KB");
            }

            if (rawText.Trim().Length == 0)
            {
                throw Normalization.ValidationError($"{path}.item_text", "must not be empty");
            }

            GearValidation.ParsedGearItem parsed;
            try
            {
                parsed = GearValidation.ParseItem(rawText);
            }
            catch (GearValidationException ex)
            {
                throw Normalization.ValidationError($"{path}.item_text", ex.Message);
            }

            if (Normalization.HasReservedPromptMarkers(rawText))
            {
                throw Normalization.ValidationError(
                    $"{path}.item_text",
                    "must not contain reserved prompt markers");
            }

            if (slot is not null)
            {
                try
                {
                    GearValidation.ValidateExplicitSlot(parsed, slot);
                }
                catch (GearValidationException ex)
                {
                    throw Normalization.ValidationError($"{path}.slot", ex.Message);
                }
            }

            result["item_text"] = rawText;
            return result;
        }

        JsonNode? itemNode = op["item"];
        JsonObject item = ValidateTranscribedItem(itemNode, $"{path}.item");
        GearValidation.ParsedGearItem parsedItem;
        try
        {
            string rendered = GearValidation.RenderTranscribedItem(item);
            parsedItem = GearValidation.ParseItem(rendered);
        }
        catch (GearValidationException ex)
        {
            throw Normalization.ValidationError($"{path}.item.item_class", ex.Message);
        }

        if (slot is not null)
        {
            try
            {
                GearValidation.ValidateExplicitSlot(parsedItem, slot);
            }
            catch (GearValidationException ex)
            {
                throw Normalization.ValidationError($"{path}.slot", ex.Message);
            }
        }

        result["item"] = item;
        return result;
    }

    private static JsonObject ValidateGearRemove(JsonObject op, string path)
    {
        CheckKeys(op, new HashSet<string>(StringComparer.Ordinal) { "op", "slot" }, path);
        if (!op.ContainsKey("slot"))
        {
            throw Normalization.ValidationError($"{path}.slot", "is required");
        }

        return new JsonObject
        {
            ["op"] = "gear.remove",
            ["slot"] = Normalization.NormalizeDisplay(op["slot"], $"{path}.slot", maxLen: 40),
        };
    }

    private static JsonObject ValidateSkillsSetOrUpsert(
        JsonObject op,
        string path,
        string opName,
        bool partial)
    {
        CheckKeys(op, new HashSet<string>(StringComparer.Ordinal) { "op", "skills" }, path);
        if (!op.ContainsKey("skills"))
        {
            throw Normalization.ValidationError($"{path}.skills", "is required");
        }

        return new JsonObject
        {
            ["op"] = opName,
            ["skills"] = ValidateSkillsList(op["skills"], $"{path}.skills", partial),
        };
    }

    private static JsonArray ValidateSkillsList(JsonNode? value, string path, bool partial)
    {
        if (value is not JsonArray array)
        {
            throw Normalization.ValidationError(path, "must be a list");
        }

        if (array.Count > 120)
        {
            throw Normalization.ValidationError(path, "has too many entries");
        }

        var parsed = new List<JsonObject>(array.Count);
        for (int index = 0; index < array.Count; index++)
        {
            JsonNode? itemNode = array[index];
            if (itemNode is not JsonObject item)
            {
                throw Normalization.ValidationError($"{path}[{index}]", "must be an object");
            }

            parsed.Add(ValidateSkill(item, $"{path}[{index}]", partial));
        }

        List<JsonObject> deduped = JsonHelpers.DedupeOrdered(
            parsed,
            item => Normalization.NormalizeKey(GetStringOr(item, "name", "")));
        if (deduped.Count > 24)
        {
            throw Normalization.ValidationError(path, "must have at most 24 entries");
        }

        var result = new JsonArray();
        foreach (JsonObject skill in deduped)
        {
            result.Add(skill);
        }

        return result;
    }

    private static JsonObject ValidateSkill(JsonObject item, string path, bool partial)
    {
        CheckKeys(
            item,
            new HashSet<string>(StringComparer.Ordinal)
            {
                "name", "kind", "level", "supports", "weapon_set", "source",
                "confidence", "updated_at_utc", "deviation_reason", "note", "intent_origin",
            },
            path);
        if (!item.ContainsKey("name"))
        {
            throw Normalization.ValidationError($"{path}.name", "is required");
        }

        var result = new JsonObject
        {
            ["name"] = NormalizeProvenanceDisplay(item["name"], $"{path}.name", maxLen: 80),
        };

        if (partial)
        {
            if (item.ContainsKey("kind"))
            {
                if (!TryGetKind(item["kind"], out string? kind))
                {
                    throw Normalization.ValidationError(
                        $"{path}.kind",
                        "must be active, spirit, or meta");
                }

                result["kind"] = kind;
            }

            if (item.ContainsKey("level"))
            {
                if (item["level"] is null)
                {
                    result["level"] = null;
                }
                else
                {
                    result["level"] = RequireInt(
                        item["level"],
                        $"{path}.level",
                        minValue: 1,
                        maxValue: 100);
                }
            }

            if (item.ContainsKey("supports"))
            {
                result["supports"] = ValidateSupports(item["supports"], $"{path}.supports");
            }

            if (item.ContainsKey("weapon_set"))
            {
                result["weapon_set"] = ValidateWeaponSet(item["weapon_set"], $"{path}.weapon_set");
            }

            if (item.ContainsKey("source"))
            {
                if (!TryGetSource(item["source"], out string? source))
                {
                    throw Normalization.ValidationError(
                        $"{path}.source",
                        "must be screenshot, clipboard, voice, ui, import, chat, manual, or pob2");
                }

                result["source"] = source;
            }

            CopyOptionalSkillProvenance(item, result, path);
            return result;
        }

        if (!item.TryGetPropertyValue("kind", out JsonNode? kindNode))
        {
            result["kind"] = "active";
        }
        else
        {
            if (!TryGetKind(kindNode, out string? kind))
            {
                throw Normalization.ValidationError(
                    $"{path}.kind",
                    "must be active, spirit, or meta");
            }

            result["kind"] = kind;
        }

        if (item.TryGetPropertyValue("level", out JsonNode? levelNode) && levelNode is not null)
        {
            result["level"] = RequireInt(levelNode, $"{path}.level", minValue: 1, maxValue: 100);
        }
        else
        {
            result["level"] = null;
        }

        if (item.TryGetPropertyValue("supports", out JsonNode? supportsNode))
        {
            result["supports"] = ValidateSupports(supportsNode, $"{path}.supports");
        }
        else
        {
            result["supports"] = new JsonArray();
        }

        if (item.TryGetPropertyValue("weapon_set", out JsonNode? weaponSetNode))
        {
            result["weapon_set"] = ValidateWeaponSet(weaponSetNode, $"{path}.weapon_set");
        }
        else
        {
            result["weapon_set"] = null;
        }

        if (item.ContainsKey("source"))
        {
            if (!TryGetSource(item["source"], out string? source))
            {
                throw Normalization.ValidationError(
                    $"{path}.source",
                    "must be screenshot, clipboard, voice, ui, import, chat, manual, or pob2");
            }

            result["source"] = source;
        }

        CopyOptionalSkillProvenance(item, result, path);
        return result;
    }

    private static void CopyOptionalSkillProvenance(JsonObject item, JsonObject result, string path)
    {
        if (item.ContainsKey("confidence"))
        {
            string raw = RequireString(item, "confidence", $"{path}.confidence");
            BuildProvenance.FromConfidenceWireOrThrow(raw);
            result["confidence"] = BuildProvenance.ToWire(BuildProvenance.ParseConfidence(raw));
        }

        if (item.ContainsKey("updated_at_utc"))
        {
            string raw = RequireString(item, "updated_at_utc", $"{path}.updated_at_utc");
            if (BuildProvenance.ParseTimestamp(raw) is null)
            {
                throw Normalization.ValidationError($"{path}.updated_at_utc", "must be an ISO-8601 timestamp");
            }

            result["updated_at_utc"] = raw;
        }

        if (item.ContainsKey("deviation_reason"))
        {
            JsonNode? node = item["deviation_reason"];
            if (node is null || node.GetValueKind() == JsonValueKind.Null)
            {
                result["deviation_reason"] = null;
            }
            else
            {
                string normalized = NormalizeProvenanceDisplay(
                    node,
                    $"{path}.deviation_reason",
                    maxLen: 280);
                result["deviation_reason"] = normalized.Length == 0 ? null : normalized;
            }
        }

        if (item.ContainsKey("note"))
        {
            JsonNode? node = item["note"];
            if (node is null || node.GetValueKind() == JsonValueKind.Null)
            {
                result["note"] = null;
            }
            else
            {
                string normalized = NormalizeProvenanceDisplay(node, $"{path}.note", maxLen: 280);
                result["note"] = normalized.Length == 0 ? null : normalized;
            }
        }

        if (item.ContainsKey("intent_origin"))
        {
            string raw = RequireString(item, "intent_origin", $"{path}.intent_origin");
            IntentOrigin parsed = BuildProvenance.FromIntentOriginWireOrThrow(raw);
            result["intent_origin"] = BuildProvenance.ToWire(parsed);
        }
    }

    private static string NormalizeProvenanceDisplay(JsonNode? value, string path, int maxLen)
    {
        string normalized = Normalization.NormalizeDisplay(
            value,
            path,
            minLen: 1,
            maxLen: maxLen,
            allowEmpty: true);
        if (normalized.Length > 0
            && (BuildProvenance.ContainsPromptInjection(normalized)
                || MemoryGuardrails.ContainsReservedPromptTag(normalized)))
        {
            throw Normalization.ValidationError(path, "must not contain prompt-injection text");
        }

        return normalized;
    }

    private static JsonArray ValidateSupports(JsonNode? supportsNode, string path)
    {
        if (supportsNode is null)
        {
            return new JsonArray();
        }

        if (supportsNode is not JsonArray supportsArray)
        {
            throw Normalization.ValidationError(path, "must be a list");
        }

        if (supportsArray.Count > 24)
        {
            throw Normalization.ValidationError(path, "has too many entries");
        }

        var names = new List<string>(supportsArray.Count);
        for (int index = 0; index < supportsArray.Count; index++)
        {
            names.Add(NormalizeProvenanceDisplay(
                supportsArray[index],
                $"{path}[{index}]",
                maxLen: 80));
        }

        List<string> deduped = JsonHelpers.DedupeNames(names);
        if (deduped.Count > 6)
        {
            throw Normalization.ValidationError(path, "must have at most 6 supports");
        }

        return JsonHelpers.CloneStringArray(deduped);
    }

    private static JsonNode? ValidateWeaponSet(JsonNode? value, string path)
    {
        if (value is null)
        {
            return null;
        }

        if (!JsonHelpers.TryGetInt(value, out int weaponSet) || weaponSet is not (1 or 2))
        {
            throw Normalization.ValidationError(path, "must be 1, 2, or null");
        }

        return JsonValue.Create(weaponSet);
    }

    private static bool TryGetKind(JsonNode? value, [NotNullWhen(true)] out string? kind)
    {
        kind = null;
        if (!JsonHelpers.TryGetString(value, out string? text) || text is null)
        {
            return false;
        }

        if (text is "active" or "spirit" or "meta")
        {
            kind = text;
            return true;
        }

        return false;
    }

    private static bool TryGetSource(JsonNode? value, [NotNullWhen(true)] out string? source)
    {
        source = null;
        if (!JsonHelpers.TryGetString(value, out string? text) || text is null)
        {
            return false;
        }

        if (text is "screenshot" or "clipboard" or "voice" or "ui" or "import" or "chat" or "manual" or "pob2")
        {
            source = text;
            return true;
        }

        return false;
    }

    private static JsonObject ValidateSkillsRemove(JsonObject op, string path)
    {
        CheckKeys(op, new HashSet<string>(StringComparer.Ordinal) { "op", "names" }, path);
        if (!op.TryGetPropertyValue("names", out JsonNode? namesNode) || namesNode is not JsonArray namesArray)
        {
            throw Normalization.ValidationError($"{path}.names", "must be a list");
        }

        if (namesArray.Count > 24)
        {
            throw Normalization.ValidationError($"{path}.names", "must have at most 24 entries");
        }

        var names = new List<string>(namesArray.Count);
        for (int index = 0; index < namesArray.Count; index++)
        {
            names.Add(Normalization.NormalizeDisplay(
                namesArray[index],
                $"{path}.names[{index}]",
                maxLen: 80));
        }

        List<string> deduped = JsonHelpers.DedupeNames(names);
        return new JsonObject
        {
            ["op"] = "skills.remove",
            ["names"] = JsonHelpers.CloneStringArray(deduped),
        };
    }

    private static JsonObject ValidateSkillSupportMutate(JsonObject op, string path)
    {
        CheckKeys(
            op,
            new HashSet<string>(StringComparer.Ordinal)
            {
                "op", "action", "skill", "support", "replacement", "reason",
                "confidence", "source", "intent_origin", "note",
            },
            path);
        string actionRaw = RequireString(op, "action", $"{path}.action");
        if (!SkillSupportMutations.TryParseKind(actionRaw, out SkillSupportMutationKind kind))
        {
            throw Normalization.ValidationError($"{path}.action", "must be add, remove, or swap");
        }

        if (!op.ContainsKey("support"))
        {
            throw Normalization.ValidationError($"{path}.support", "is required");
        }

        string support = NormalizeProvenanceDisplay(op["support"], $"{path}.support", maxLen: 80);
        var result = new JsonObject
        {
            ["op"] = SkillSupportMutations.OpName,
            ["action"] = SkillSupportMutations.KindToWire(kind),
            ["support"] = support,
        };

        if (op.TryGetPropertyValue("skill", out JsonNode? skillNode) && skillNode is not null)
        {
            string skill = NormalizeProvenanceDisplay(skillNode, $"{path}.skill", maxLen: 80);
            if (skill.Length > 0)
            {
                result["skill"] = skill;
            }
        }

        if (kind == SkillSupportMutationKind.Swap)
        {
            if (!op.TryGetPropertyValue("replacement", out JsonNode? replacementNode) || replacementNode is null)
            {
                throw Normalization.ValidationError(
                    $"{path}.replacement",
                    "is required when action is swap");
            }

            result["replacement"] = NormalizeProvenanceDisplay(
                replacementNode,
                $"{path}.replacement",
                maxLen: 80);
        }
        else if (op.TryGetPropertyValue("replacement", out JsonNode? unusedReplacement)
                 && unusedReplacement is not null)
        {
            _ = NormalizeProvenanceDisplay(unusedReplacement, $"{path}.replacement", maxLen: 80);
        }

        string reason = "";
        if (op.TryGetPropertyValue("reason", out JsonNode? reasonNode) && reasonNode is not null)
        {
            reason = NormalizeProvenanceDisplay(
                reasonNode,
                $"{path}.reason",
                maxLen: 280);
            if (reason.Length > 0)
            {
                result["reason"] = reason;
            }
        }

        if (op.TryGetPropertyValue("note", out JsonNode? noteNode) && noteNode is not null)
        {
            string note = NormalizeProvenanceDisplay(
                noteNode,
                $"{path}.note",
                maxLen: 280);
            if (note.Length > 0)
            {
                result["note"] = note;
            }
        }

        string confidenceRaw = "confirmed";
        if (op.TryGetPropertyValue("confidence", out JsonNode? confidenceNode) && confidenceNode is not null)
        {
            confidenceRaw = RequireString(op, "confidence", $"{path}.confidence");
            if (!BuildProvenance.TryParseConfidence(confidenceRaw, out _))
            {
                throw Normalization.ValidationError(
                    $"{path}.confidence",
                    "must be confirmed, observed, or unsure");
            }
        }

        result["confidence"] = BuildProvenance.ToWire(BuildProvenance.ParseConfidence(confidenceRaw));

        string sourceRaw = BuildProvenance.SourceChat;
        if (op.TryGetPropertyValue("source", out JsonNode? sourceNode) && sourceNode is not null)
        {
            string candidate = RequireString(op, "source", $"{path}.source");
            if (!TryGetSource(JsonValue.Create(candidate), out string? source))
            {
                throw Normalization.ValidationError(
                    $"{path}.source",
                    "must be screenshot, clipboard, voice, ui, import, chat, manual, or pob2");
            }

            sourceRaw = source ?? BuildProvenance.SourceChat;
        }

        result["source"] = sourceRaw;

        if (op.TryGetPropertyValue("intent_origin", out JsonNode? intentNode) && intentNode is not null)
        {
            string raw = RequireString(op, "intent_origin", $"{path}.intent_origin");
            if (!BuildProvenance.TryParseIntentOrigin(raw, out IntentOrigin intent))
            {
                throw Normalization.ValidationError(
                    $"{path}.intent_origin",
                    "must be explicit_player, inferred, or unspecified");
            }

            result["intent_origin"] = BuildProvenance.ToWire(intent);
        }

        return result;
    }

    private static JsonObject ValidatePassiveFields(JsonObject op, string path, bool allowPoints)
    {
        var allowed = new HashSet<string>(StringComparer.Ordinal)
        {
            "op", "keystones", "notables", "ascendancy", "confidence", "source",
            "updated_at_utc", "deviation_reason", "note", "intent_origin",
        };
        if (allowPoints)
        {
            allowed.Add("points_total");
        }

        CheckKeys(op, allowed, path);
        var result = new JsonObject { ["op"] = op["op"]!.DeepClone() };
        bool present = false;
        foreach ((string fieldName, int maxItems) in new[]
                 {
                     ("keystones", 8),
                     ("notables", 80),
                     ("ascendancy", 12),
                 })
        {
            if (op.ContainsKey(fieldName))
            {
                present = true;
                List<JsonObject> nodes = ValidatePassiveList(
                    op[fieldName],
                    $"{path}.{fieldName}",
                    maxItems);
                var array = new JsonArray();
                foreach (JsonObject node in nodes)
                {
                    array.Add(node);
                }

                result[fieldName] = array;
            }
        }

        if (allowPoints && op.ContainsKey("points_total"))
        {
            present = true;
            JsonNode? points = op["points_total"];
            if (points is null)
            {
                result["points_total"] = null;
            }
            else
            {
                result["points_total"] = RequireInt(
                    points,
                    $"{path}.points_total",
                    minValue: 0,
                    maxValue: 200);
            }
        }

        if (op.ContainsKey("confidence"))
        {
            present = true;
            string raw = RequireString(op, "confidence", $"{path}.confidence");
            if (!BuildProvenance.TryParseConfidence(raw, out _))
            {
                throw Normalization.ValidationError(
                    $"{path}.confidence",
                    "must be confirmed, observed, or unsure");
            }

            result["confidence"] = BuildProvenance.ToWire(BuildProvenance.ParseConfidence(raw));
        }

        if (op.ContainsKey("source"))
        {
            present = true;
            string raw = RequireString(op, "source", $"{path}.source");
            if (!TryGetSource(JsonValue.Create(raw), out string? source))
            {
                throw Normalization.ValidationError(
                    $"{path}.source",
                    "must be screenshot, clipboard, voice, ui, import, chat, manual, or pob2");
            }

            result["source"] = source;
        }

        if (op.ContainsKey("updated_at_utc"))
        {
            present = true;
            string raw = RequireString(op, "updated_at_utc", $"{path}.updated_at_utc");
            if (BuildProvenance.ParseTimestamp(raw) is null)
            {
                throw Normalization.ValidationError($"{path}.updated_at_utc", "must be an ISO-8601 timestamp");
            }

            result["updated_at_utc"] = raw;
        }

        if (op.ContainsKey("deviation_reason")
            || op.ContainsKey("note")
            || op.ContainsKey("intent_origin"))
        {
            present = true;
        }

        CopyOptionalSectionProvenance(op, result, path);

        if (!present)
        {
            throw Normalization.ValidationError(path, "requires at least one passive field");
        }

        return result;
    }

    private static List<JsonObject> ValidatePassiveList(
        JsonNode? value,
        string path,
        int maxItems)
    {
        if (value is not JsonArray array)
        {
            throw Normalization.ValidationError(path, "must be a list");
        }

        if (array.Count > 80)
        {
            throw Normalization.ValidationError(path, "has too many entries");
        }

        var nodes = new List<JsonObject>(array.Count);
        for (int index = 0; index < array.Count; index++)
        {
            JsonNode? itemNode = array[index];
            string itemPath = $"{path}[{index}]";
            string name;
            JsonNode? weaponSetNode = null;
            if (JsonHelpers.TryGetString(itemNode, out _))
            {
                name = Normalization.NormalizeDisplay(itemNode, itemPath, maxLen: 80);
            }
            else if (itemNode is JsonObject item)
            {
                CheckKeys(
                    item,
                    new HashSet<string>(StringComparer.Ordinal)
                    {
                        "name", "weapon_set", "confidence", "source",
                        "updated_at_utc", "deviation_reason", "note", "intent_origin",
                    },
                    itemPath);
                if (!item.ContainsKey("name"))
                {
                    throw Normalization.ValidationError($"{itemPath}.name", "is required");
                }

                name = NormalizeProvenanceDisplay(
                    item["name"],
                    $"{itemPath}.name",
                    maxLen: 80);
                if (item.TryGetPropertyValue("weapon_set", out JsonNode? setNode))
                {
                    weaponSetNode = ValidateWeaponSet(setNode, $"{itemPath}.weapon_set");
                }

                var coercedNode = new JsonObject
                {
                    ["name"] = name,
                    ["weapon_set"] = weaponSetNode,
                };
                CopyOptionalPassiveProvenance(item, coercedNode, itemPath);
                nodes.Add(coercedNode);
                continue;
            }
            else
            {
                throw Normalization.ValidationError(itemPath, "must be a string or object");
            }

            var node = new JsonObject
            {
                ["name"] = name,
                ["weapon_set"] = weaponSetNode,
            };
            nodes.Add(node);
        }

        List<JsonObject> deduped = JsonHelpers.DedupeOrdered(
            nodes,
            node => Normalization.NormalizeKey(GetStringOr(node, "name", "")));
        if (deduped.Count > maxItems)
        {
            throw Normalization.ValidationError(path, $"must have at most {maxItems} entries");
        }

        return deduped;
    }

    private static void CopyOptionalPassiveProvenance(JsonObject item, JsonObject node, string path)
    {
        if (item.ContainsKey("confidence"))
        {
            string raw = RequireString(item, "confidence", $"{path}.confidence");
            if (!BuildProvenance.TryParseConfidence(raw, out _))
            {
                throw Normalization.ValidationError(
                    $"{path}.confidence",
                    "must be confirmed, observed, or unsure");
            }

            node["confidence"] = BuildProvenance.ToWire(BuildProvenance.ParseConfidence(raw));
        }

        if (item.ContainsKey("source"))
        {
            string raw = RequireString(item, "source", $"{path}.source");
            if (!TryGetSource(JsonValue.Create(raw), out string? source))
            {
                throw Normalization.ValidationError(
                    $"{path}.source",
                    "must be screenshot, clipboard, voice, ui, import, chat, manual, or pob2");
            }

            node["source"] = source;
        }

        if (item.ContainsKey("updated_at_utc"))
        {
            string raw = RequireString(item, "updated_at_utc", $"{path}.updated_at_utc");
            if (BuildProvenance.ParseTimestamp(raw) is null)
            {
                throw Normalization.ValidationError($"{path}.updated_at_utc", "must be an ISO-8601 timestamp");
            }

            node["updated_at_utc"] = raw;
        }

        if (item.ContainsKey("deviation_reason"))
        {
            JsonNode? nodeValue = item["deviation_reason"];
            if (nodeValue is null || (nodeValue is JsonValue value && value.GetValueKind() == JsonValueKind.Null))
            {
                node["deviation_reason"] = null;
            }
            else
            {
                string reason = NormalizeProvenanceDisplay(
                    nodeValue,
                    $"{path}.deviation_reason",
                    maxLen: 280);
                if (reason.Length > 0)
                {
                    node["deviation_reason"] = reason;
                }
            }
        }

        if (item.ContainsKey("note"))
        {
            JsonNode? nodeValue = item["note"];
            if (nodeValue is null || (nodeValue is JsonValue value && value.GetValueKind() == JsonValueKind.Null))
            {
                node["note"] = null;
            }
            else
            {
                string note = NormalizeProvenanceDisplay(nodeValue, $"{path}.note", maxLen: 280);
                if (note.Length > 0)
                {
                    node["note"] = note;
                }
            }
        }

        if (item.ContainsKey("intent_origin"))
        {
            string raw = RequireString(item, "intent_origin", $"{path}.intent_origin");
            if (!BuildProvenance.TryParseIntentOrigin(raw, out IntentOrigin intent))
            {
                throw Normalization.ValidationError(
                    $"{path}.intent_origin",
                    "must be explicit_player, inferred, or unspecified");
            }

            node["intent_origin"] = BuildProvenance.ToWire(intent);
        }
    }

    private static void CopyOptionalSectionProvenance(JsonObject source, JsonObject target, string path)
    {
        if (source.ContainsKey("deviation_reason"))
        {
            JsonNode? node = source["deviation_reason"];
            if (node is null || (node is JsonValue value && value.GetValueKind() == JsonValueKind.Null))
            {
                target["deviation_reason"] = null;
            }
            else
            {
                string reason = NormalizeProvenanceDisplay(
                    node,
                    $"{path}.deviation_reason",
                    maxLen: 280);
                target["deviation_reason"] = reason.Length == 0 ? null : reason;
            }
        }

        if (source.ContainsKey("note"))
        {
            JsonNode? node = source["note"];
            if (node is null || (node is JsonValue value && value.GetValueKind() == JsonValueKind.Null))
            {
                target["note"] = null;
            }
            else
            {
                string note = NormalizeProvenanceDisplay(node, $"{path}.note", maxLen: 280);
                target["note"] = note.Length == 0 ? null : note;
            }
        }

        if (source.ContainsKey("intent_origin"))
        {
            string raw = RequireString(source, "intent_origin", $"{path}.intent_origin");
            IntentOrigin intent = BuildProvenance.FromIntentOriginWireOrThrow(raw);
            target["intent_origin"] = BuildProvenance.ToWire(intent);
        }
    }

    private static JsonObject ValidateCharacterSet(JsonObject op, string path, string schemaKey)
    {
        var result = new JsonObject { ["op"] = "character.set" };
        if (schemaKey == "poe2")
        {
            CheckKeys(
                op,
                new HashSet<string>(StringComparer.Ordinal)
                {
                    "op", "name", "class", "ascendancy", "level", "league",
                },
                path);
            foreach (string fieldName in new[] { "name", "class", "ascendancy", "league" })
            {
                if (op.ContainsKey(fieldName))
                {
                    result[fieldName] = Normalization.NormalizeDisplay(
                        op[fieldName],
                        $"{path}.{fieldName}",
                        maxLen: 80);
                }
            }

            if (op.ContainsKey("level"))
            {
                result["level"] = RequireInt(op["level"], $"{path}.level", minValue: 1, maxValue: 100);
            }

            if (result.Count == 1)
            {
                throw Normalization.ValidationError(path, "requires at least one field");
            }

            return result;
        }

        CheckKeys(
            op,
            new HashSet<string>(StringComparer.Ordinal)
            {
                "op", "name", "class", "ascendancy", "level", "league", "summary",
            },
            path);
        foreach ((string fieldName, int maxLen) in new[]
                 {
                     ("name", 80),
                     ("class", 80),
                     ("ascendancy", 80),
                     ("league", 80),
                     ("summary", 280),
                 })
        {
            if (op.ContainsKey(fieldName))
            {
                result[fieldName] = Normalization.NormalizeDisplay(
                    op[fieldName],
                    $"{path}.{fieldName}",
                    maxLen: maxLen);
            }
        }

        if (op.ContainsKey("level"))
        {
            result["level"] = RequireInt(op["level"], $"{path}.level", minValue: 1, maxValue: 100);
        }

        if (result.Count == 1)
        {
            throw Normalization.ValidationError(path, "requires at least one field");
        }

        return result;
    }

    private static JsonObject ValidateLoadoutUpsert(JsonObject op, string path)
    {
        CheckKeys(op, new HashSet<string>(StringComparer.Ordinal) { "op", "entries" }, path);
        if (!op.TryGetPropertyValue("entries", out JsonNode? entriesNode) || entriesNode is not JsonArray entries)
        {
            throw Normalization.ValidationError($"{path}.entries", "must be a list");
        }

        if (entries.Count > 120)
        {
            throw Normalization.ValidationError($"{path}.entries", "has too many entries");
        }

        var cleaned = new List<JsonObject>(entries.Count);
        for (int index = 0; index < entries.Count; index++)
        {
            JsonNode? entryNode = entries[index];
            string entryPath = $"{path}.entries[{index}]";
            if (entryNode is not JsonObject entry)
            {
                throw Normalization.ValidationError(entryPath, "must be an object");
            }

            CheckKeys(
                entry,
                new HashSet<string>(StringComparer.Ordinal)
                {
                    "label", "value", "confidence", "source", "updated_at_utc",
                    "deviation_reason", "note", "intent_origin",
                },
                entryPath);
            if (!entry.ContainsKey("label"))
            {
                throw Normalization.ValidationError($"{entryPath}.label", "is required");
            }

            if (!entry.ContainsKey("value"))
            {
                throw Normalization.ValidationError($"{entryPath}.value", "is required");
            }

            var cleanedEntry = new JsonObject
            {
                ["label"] = Normalization.NormalizeDisplay(entry["label"], $"{entryPath}.label", maxLen: 80),
                ["value"] = Normalization.NormalizeDisplay(entry["value"], $"{entryPath}.value", maxLen: 280),
            };
            if (entry.TryGetPropertyValue("source", out JsonNode? sourceNode) && sourceNode is not null)
            {
                string raw = RequireString(entry, "source", $"{entryPath}.source");
                if (!TryGetSource(JsonValue.Create(raw), out string? source))
                {
                    throw Normalization.ValidationError(
                        $"{entryPath}.source",
                        "must be screenshot, clipboard, voice, ui, import, chat, manual, or pob2");
                }

                cleanedEntry["source"] = source;
            }

            CopyOptionalSkillProvenance(entry, cleanedEntry, entryPath);
            cleaned.Add(cleanedEntry);
        }

        List<JsonObject> deduped = JsonHelpers.DedupeOrdered(
            cleaned,
            entry => Normalization.NormalizeKey(GetStringOr(entry, "label", "")));
        if (deduped.Count > 24)
        {
            throw Normalization.ValidationError($"{path}.entries", "must have at most 24 entries");
        }

        var array = new JsonArray();
        foreach (JsonObject entry in deduped)
        {
            array.Add(entry);
        }

        return new JsonObject
        {
            ["op"] = "loadout.upsert",
            ["entries"] = array,
        };
    }

    private static JsonObject ValidateLoadoutRemove(JsonObject op, string path)
    {
        CheckKeys(op, new HashSet<string>(StringComparer.Ordinal) { "op", "labels" }, path);
        if (!op.TryGetPropertyValue("labels", out JsonNode? labelsNode) || labelsNode is not JsonArray labels)
        {
            throw Normalization.ValidationError($"{path}.labels", "must be a list");
        }

        if (labels.Count > 24)
        {
            throw Normalization.ValidationError($"{path}.labels", "must have at most 24 entries");
        }

        var cleaned = new List<string>(labels.Count);
        for (int index = 0; index < labels.Count; index++)
        {
            cleaned.Add(Normalization.NormalizeDisplay(
                labels[index],
                $"{path}.labels[{index}]",
                maxLen: 80));
        }

        List<string> deduped = JsonHelpers.DedupeNames(cleaned);
        return new JsonObject
        {
            ["op"] = "loadout.remove",
            ["labels"] = JsonHelpers.CloneStringArray(deduped),
        };
    }

    private static JsonObject ValidatePlayerProfileSet(JsonObject op, string path)
    {
        CheckKeys(op, new HashSet<string>(StringComparer.Ordinal) { "op", "bullets" }, path);
        if (!op.TryGetPropertyValue("bullets", out JsonNode? bulletsNode)
            || bulletsNode is not JsonArray array)
        {
            throw Normalization.ValidationError($"{path}.bullets", "must be a list of strings");
        }

        var rawBullets = new List<string>(array.Count);
        for (int index = 0; index < array.Count; index++)
        {
            if (!JsonHelpers.TryGetString(array[index], out string? text) || text is null)
            {
                throw Normalization.ValidationError(
                    $"{path}.bullets[{index}]",
                    "must be a string");
            }

            rawBullets.Add(text);
        }

        IReadOnlyList<string> normalized;
        try
        {
            normalized = PlayerProfileSection.ValidateBullets(rawBullets);
        }
        catch (MemoryOpError ex)
        {
            throw new MemoryOpError(
                MemoryErrorCodes.ValidationError,
                $"{path}.bullets: {ex.Message}",
                ex.Hint);
        }

        return new JsonObject
        {
            ["op"] = "player_profile.set",
            ["bullets"] = JsonHelpers.CloneStringArray(normalized),
        };
    }

    private static JsonObject ValidatePlayerProfileClear(JsonObject op, string path)
    {
        CheckKeys(op, new HashSet<string>(StringComparer.Ordinal) { "op" }, path);
        return new JsonObject
        {
            ["op"] = "player_profile.clear",
        };
    }

    private static JsonObject ValidateMemoryAdd(JsonObject op, string path)
    {
        CheckKeys(op, new HashSet<string>(StringComparer.Ordinal) { "op", "fact", "date" }, path);
        string fact = RequireString(op, "fact", $"{path}.fact");
        string normalizedFact = MemoryGuardrails.ValidateFactText(fact, $"{path}.fact");
        var result = new JsonObject
        {
            ["op"] = "memory.add",
            ["fact"] = normalizedFact,
        };
        AddOptionalDate(op, result, path);
        return result;
    }

    private static JsonObject ValidateMemoryReplace(JsonObject op, string path)
    {
        CheckKeys(
            op,
            new HashSet<string>(StringComparer.Ordinal) { "op", "match", "fact", "date" },
            path);
        string match = RequireString(op, "match", $"{path}.match");
        string fact = RequireString(op, "fact", $"{path}.fact");
        string normalizedMatch = MemoryGuardrails.ValidateFactText(match, $"{path}.match");
        string normalizedFact = MemoryGuardrails.ValidateFactText(fact, $"{path}.fact");
        var result = new JsonObject
        {
            ["op"] = "memory.replace",
            ["match"] = normalizedMatch,
            ["fact"] = normalizedFact,
        };
        AddOptionalDate(op, result, path);
        return result;
    }

    private static JsonObject ValidateMemoryForget(JsonObject op, string path)
    {
        CheckKeys(op, new HashSet<string>(StringComparer.Ordinal) { "op", "match" }, path);
        string match = RequireString(op, "match", $"{path}.match");
        return new JsonObject
        {
            ["op"] = "memory.forget",
            ["match"] = MemoryGuardrails.ValidateFactText(match, $"{path}.match"),
        };
    }

    private static JsonObject ValidateMemoryTopicWrite(JsonObject op, string path)
    {
        CheckKeys(op, new HashSet<string>(StringComparer.Ordinal) { "op", "slug", "content" }, path);
        string slug = RequireString(op, "slug", $"{path}.slug");
        string content = RequireString(op, "content", $"{path}.content");
        return new JsonObject
        {
            ["op"] = "memory.topic_write",
            ["slug"] = MemoryGuardrails.ValidateSlug(slug, $"{path}.slug"),
            ["content"] = MemoryGuardrails.ValidateTopicContent(content, $"{path}.content"),
        };
    }

    private static JsonObject ValidateMemoryTopicRemove(JsonObject op, string path)
    {
        CheckKeys(op, new HashSet<string>(StringComparer.Ordinal) { "op", "slug" }, path);
        string slug = RequireString(op, "slug", $"{path}.slug");
        return new JsonObject
        {
            ["op"] = "memory.topic_remove",
            ["slug"] = MemoryGuardrails.ValidateSlug(slug, $"{path}.slug"),
        };
    }

    private static JsonObject ValidateMemoryJournalAdd(JsonObject op, string path)
    {
        CheckKeys(op, new HashSet<string>(StringComparer.Ordinal) { "op", "entry", "date" }, path);
        string entry = RequireString(op, "entry", $"{path}.entry");
        var result = new JsonObject
        {
            ["op"] = "memory.journal_add",
            ["entry"] = MemoryGuardrails.ValidateFactText(entry, $"{path}.entry"),
        };
        AddOptionalDate(op, result, path);
        return result;
    }

    private static string RequireString(JsonObject op, string key, string path)
    {
        if (!op.TryGetPropertyValue(key, out JsonNode? node)
            || !JsonHelpers.TryGetString(node, out string? value)
            || value is null)
        {
            throw Normalization.ValidationError(path, "must be a string");
        }

        return value;
    }

    private static void AddOptionalDate(JsonObject op, JsonObject result, string path)
    {
        if (!op.TryGetPropertyValue("date", out JsonNode? dateNode) || dateNode is null)
        {
            return;
        }

        if (!JsonHelpers.TryGetString(dateNode, out string? date) || date is null)
        {
            throw Normalization.ValidationError($"{path}.date", "must be a string");
        }

        result["date"] = MemoryGuardrails.ValidateDate(date, $"{path}.date");
    }

    private static JsonObject ValidateTextAdd(JsonObject op, string path)
    {
        string opName = GetStringOr(op, "op", "");
        bool isNote = string.Equals(opName, "notes.add", StringComparison.Ordinal);
        var allowed = new HashSet<string>(StringComparer.Ordinal) { "op", "text", "id" };
        if (isNote)
        {
            allowed.Add("kind");
            allowed.Add("confidence");
            allowed.Add("source");
            allowed.Add("updated_at_utc");
            allowed.Add("intent_origin");
            allowed.Add("deviation_reason");
        }

        CheckKeys(op, allowed, path);
        if (!op.ContainsKey("text"))
        {
            throw Normalization.ValidationError($"{path}.text", "is required");
        }

        var result = new JsonObject
        {
            ["op"] = op["op"]!.DeepClone(),
            ["text"] = Normalization.NormalizeDisplay(op["text"], $"{path}.text", maxLen: 280),
        };
        if (op.TryGetPropertyValue("id", out JsonNode? idNode) && idNode is not null)
        {
            result["id"] = Normalization.NormalizeDisplay(idNode, $"{path}.id", maxLen: 80);
        }

        if (!isNote)
        {
            return result;
        }

        if (op.TryGetPropertyValue("kind", out JsonNode? kindNode) && kindNode is not null)
        {
            string kindRaw = RequireString(op, "kind", $"{path}.kind");
            string kind = NormalizeNoteKind(kindRaw, $"{path}.kind");
            result["kind"] = kind;
        }

        if (op.TryGetPropertyValue("confidence", out JsonNode? confidenceNode) && confidenceNode is not null)
        {
            string raw = RequireString(op, "confidence", $"{path}.confidence");
            if (!BuildProvenance.TryParseConfidence(raw, out _))
            {
                throw Normalization.ValidationError(
                    $"{path}.confidence",
                    "must be confirmed, observed, or unsure");
            }

            result["confidence"] = BuildProvenance.ToWire(BuildProvenance.ParseConfidence(raw));
        }

        if (op.TryGetPropertyValue("source", out JsonNode? sourceNode) && sourceNode is not null)
        {
            string raw = RequireString(op, "source", $"{path}.source");
            if (!TryGetSource(JsonValue.Create(raw), out string? source))
            {
                throw Normalization.ValidationError(
                    $"{path}.source",
                    "must be screenshot, clipboard, voice, ui, import, chat, manual, or pob2");
            }

            result["source"] = source;
        }

        if (op.TryGetPropertyValue("updated_at_utc", out JsonNode? utcNode) && utcNode is not null)
        {
            string raw = RequireString(op, "updated_at_utc", $"{path}.updated_at_utc");
            if (BuildProvenance.ParseTimestamp(raw) is null)
            {
                throw Normalization.ValidationError($"{path}.updated_at_utc", "must be an ISO-8601 timestamp");
            }

            result["updated_at_utc"] = raw;
        }

        if (op.TryGetPropertyValue("intent_origin", out JsonNode? intentNode) && intentNode is not null)
        {
            string raw = RequireString(op, "intent_origin", $"{path}.intent_origin");
            if (!BuildProvenance.TryParseIntentOrigin(raw, out IntentOrigin intent))
            {
                throw Normalization.ValidationError(
                    $"{path}.intent_origin",
                    "must be explicit_player, inferred, or unspecified");
            }

            result["intent_origin"] = BuildProvenance.ToWire(intent);
        }

        if (op.TryGetPropertyValue("deviation_reason", out JsonNode? deviationNode) && deviationNode is not null)
        {
            string reason = NormalizeProvenanceDisplay(
                deviationNode,
                $"{path}.deviation_reason",
                maxLen: 280);
            if (reason.Length > 0)
            {
                result["deviation_reason"] = reason;
            }
        }

        return result;
    }

    private static string NormalizeNoteKind(string raw, string path)
    {
        string normalized = Normalization.NormalizeText(raw).ToLowerInvariant();
        if (normalized is "note" or "preference" or "deviation")
        {
            return normalized;
        }

        throw Normalization.ValidationError(path, "must be note, preference, or deviation");
    }

    private static JsonObject ValidateTargetOp(JsonObject op, string path)
    {
        CheckKeys(op, new HashSet<string>(StringComparer.Ordinal) { "op", "id", "text" }, path);
        bool hasId = op.ContainsKey("id");
        bool hasText = op.ContainsKey("text");
        if (hasId == hasText)
        {
            throw Normalization.ValidationError(path, "requires exactly one of id or text");
        }

        var result = new JsonObject { ["op"] = op["op"]!.DeepClone() };
        if (hasId)
        {
            result["id"] = Normalization.NormalizeDisplay(op["id"], $"{path}.id", maxLen: 80);
        }
        else
        {
            result["text"] = Normalization.NormalizeDisplay(op["text"], $"{path}.text", maxLen: 280);
        }

        return result;
    }

    private static JsonObject ValidateTranscribedItem(JsonNode? itemNode, string path)
    {
        if (itemNode is not JsonObject item)
        {
            throw Normalization.ValidationError(path, "must be an object");
        }

        CheckKeys(
            item,
            new HashSet<string>(StringComparer.Ordinal)
            {
                "item_class", "rarity", "name", "base", "item_level", "quality", "implicits", "mods",
            },
            path);
        foreach (string required in new[] { "item_class", "rarity", "name" })
        {
            if (!item.ContainsKey(required))
            {
                throw Normalization.ValidationError($"{path}.{required}", "is required");
            }
        }

        JsonNode? classNode = item["item_class"];
        if (!JsonHelpers.TryGetString(classNode, out string? classRaw) || classRaw is null)
        {
            throw Normalization.ValidationError($"{path}.item_class", "must be a string");
        }

        string itemClass = GearValidation.NormalizeItemClass(Normalization.NormalizeText(classRaw));
        if (itemClass.Length == 0)
        {
            throw Normalization.ValidationError($"{path}.item_class", "must not be empty");
        }

        if (Normalization.HasReservedPromptMarkers(itemClass))
        {
            throw Normalization.ValidationError(
                $"{path}.item_class",
                "must not contain reserved prompt markers");
        }

        JsonNode? rarityNode = item["rarity"];
        if (!JsonHelpers.TryGetString(rarityNode, out string? rarityRaw) || rarityRaw is null)
        {
            throw Normalization.ValidationError($"{path}.rarity", "must be a string");
        }

        string? rarity = Normalization.NormalizeText(rarityRaw).ToLowerInvariant() switch
        {
            "normal" => "Normal",
            "magic" => "Magic",
            "rare" => "Rare",
            "unique" => "Unique",
            _ => null,
        };
        if (rarity is null)
        {
            throw Normalization.ValidationError(
                $"{path}.rarity",
                "must be one of Normal, Magic, Rare, Unique");
        }

        string name = Normalization.NormalizeDisplay(item["name"], $"{path}.name", maxLen: 80);
        var result = new JsonObject
        {
            ["item_class"] = itemClass,
            ["rarity"] = rarity,
            ["name"] = name,
            ["implicits"] = new JsonArray(),
            ["mods"] = new JsonArray(),
        };

        if (item.TryGetPropertyValue("base", out JsonNode? baseNode)
            && baseNode is not null
            && !(JsonHelpers.TryGetString(baseNode, out string? baseString)
                 && string.Equals(baseString, "", StringComparison.Ordinal)))
        {
            result["base"] = Normalization.NormalizeDisplay(baseNode, $"{path}.base", maxLen: 80);
        }

        if (item.TryGetPropertyValue("item_level", out JsonNode? levelNode) && levelNode is not null)
        {
            result["item_level"] = RequireInt(
                levelNode,
                $"{path}.item_level",
                minValue: 1,
                maxValue: 100);
        }

        if (item.TryGetPropertyValue("quality", out JsonNode? qualityNode) && qualityNode is not null)
        {
            result["quality"] = RequireInt(
                qualityNode,
                $"{path}.quality",
                minValue: 0,
                maxValue: 100);
        }

        int totalLines = 0;
        foreach (string fieldName in new[] { "implicits", "mods" })
        {
            JsonNode? rawLines = item.TryGetPropertyValue(fieldName, out JsonNode? fieldNode)
                ? fieldNode
                : new JsonArray();
            if (rawLines is null)
            {
                rawLines = new JsonArray();
            }

            if (rawLines is not JsonArray linesArray)
            {
                throw Normalization.ValidationError($"{path}.{fieldName}", "must be a list");
            }

            var lines = new JsonArray();
            for (int index = 0; index < linesArray.Count; index++)
            {
                lines.Add(Normalization.NormalizeDisplay(
                    linesArray[index],
                    $"{path}.{fieldName}[{index}]",
                    maxLen: 160));
            }

            totalLines += lines.Count;
            if (totalLines > 16)
            {
                throw Normalization.ValidationError(
                    $"{path}.implicits",
                    "total implicits plus mods must be at most 16");
            }

            result[fieldName] = lines;
        }

        return result;
    }

    private static JsonNode RequireInt(JsonNode? value, string path, int minValue, int maxValue)
    {
        if (!JsonHelpers.TryGetInt(value, out int number))
        {
            throw Normalization.ValidationError(path, "must be an integer");
        }

        if (number < minValue || number > maxValue)
        {
            throw Normalization.ValidationError(
                path,
                $"must be between {minValue} and {maxValue}");
        }

        return JsonValue.Create(number);
    }

    private static void CheckKeys(JsonObject obj, IReadOnlySet<string> allowed, string path)
    {
        var unknown = new List<string>();
        foreach (KeyValuePair<string, JsonNode?> pair in obj)
        {
            if (!allowed.Contains(pair.Key))
            {
                unknown.Add(pair.Key);
            }
        }

        if (unknown.Count > 0)
        {
            unknown.Sort(StringComparer.Ordinal);
            throw Normalization.ValidationError(
                path,
                $"unknown field(s): {string.Join(", ", unknown)}");
        }
    }

    private static List<OpChange> ApplySingle(
        JsonObject state,
        JsonObject op,
        string schemaKey,
        string now,
        string source,
        Func<string, IReadOnlySet<string>, string>? idGenerator,
        bool confirmedByPlayer)
    {
        string name = GetStringOr(op, "op", "");
        return name switch
        {
            "skills.set" => ApplySkillsSet(state, op, now, source, confirmedByPlayer),
            "skills.upsert" => ApplySkillsUpsert(state, op, now, source, confirmedByPlayer),
            "skills.remove" => ApplySkillsRemove(state, op),
            "skills.support_mutate" => SkillSupportMutations.ApplyToState(state, op, now, confirmedByPlayer),
            "passives.set" or "passives.add" or "passives.remove" =>
                ApplyPassives(state, op, name, now, source, confirmedByPlayer),
            "character.set" => ApplyCharacterSet(state, op, now, source),
            "loadout.upsert" => ApplyLoadoutUpsert(state, op, now, source),
            "loadout.remove" => ApplyLoadoutRemove(state, op),
            "goals.add" => ApplyGoalAdd(state, op, now, idGenerator),
            "goals.done" => ApplyGoalDone(state, op),
            "goals.remove" => ApplyGoalRemove(state, op),
            "notes.add" => ApplyNoteAdd(state, op, now, idGenerator, source, confirmedByPlayer),
            "notes.remove" => ApplyNoteRemove(state, op),
            "player_profile.set" => ApplyPlayerProfileSet(state, op),
            "player_profile.clear" => ApplyPlayerProfileClear(state),
            _ => [],
        };
    }

    private static List<OpChange> ApplyPlayerProfileSet(JsonObject state, JsonObject op)
    {
        var incoming = new List<string>();
        foreach (JsonNode? node in EnumerateArray(op["bullets"]))
        {
            if (JsonHelpers.TryGetString(node, out string? text) && text is not null)
            {
                incoming.Add(text);
            }
        }

        List<string> current = PlayerProfileBulletsFromState(state);
        if (current.SequenceEqual(incoming, StringComparer.Ordinal))
        {
            return [];
        }

        if (incoming.Count == 0)
        {
            state.Remove("player_profile");
            return [new OpChange("player_profile", "Cleared player profile")];
        }

        state["player_profile"] = JsonHelpers.CloneStringArray(incoming);
        return [new OpChange("player_profile", "Saved player profile")];
    }

    private static List<OpChange> ApplyPlayerProfileClear(JsonObject state)
    {
        List<string> current = PlayerProfileBulletsFromState(state);
        if (current.Count == 0)
        {
            return [];
        }

        state.Remove("player_profile");
        return [new OpChange("player_profile", "Cleared player profile")];
    }

    private static List<string> PlayerProfileBulletsFromState(JsonObject state)
    {
        var result = new List<string>();
        if (state["player_profile"] is JsonArray array)
        {
            foreach (JsonNode? node in array)
            {
                if (JsonHelpers.TryGetString(node, out string? text) && text is not null)
                {
                    result.Add(text);
                }
            }
        }

        return result;
    }

    private static List<OpChange> ApplySkillsSet(
        JsonObject state,
        JsonObject op,
        string now,
        string source,
        bool confirmedByPlayer)
    {
        JsonArray old = GetArrayOrEmpty(state, "skills");
        var oldByName = new Dictionary<string, JsonObject>(StringComparer.Ordinal);
        foreach (JsonNode? oldNode in old)
        {
            if (oldNode is JsonObject oldSkill)
            {
                oldByName[Normalization.NormalizeKey(GetStringOr(oldSkill, "name", ""))] = oldSkill;
            }
        }

        var newSkills = new List<JsonObject>();
        var explicitUtcFlags = new List<bool>();
        foreach (JsonNode? node in EnumerateArray(op["skills"]))
        {
            if (node is not JsonObject skill)
            {
                continue;
            }

            var created = new JsonObject
            {
                ["name"] = GetStringOr(skill, "name", ""),
            };
            created["kind"] = skill.TryGetPropertyValue("kind", out JsonNode? kindNode)
                ? kindNode?.DeepClone()
                : JsonValue.Create("active");
            created["level"] = skill.TryGetPropertyValue("level", out JsonNode? levelNode)
                ? levelNode?.DeepClone()
                : null;
            created["supports"] = CloneArrayNode(skill.TryGetPropertyValue("supports", out JsonNode? supportsNode) ? supportsNode : null);
            created["weapon_set"] = skill.TryGetPropertyValue("weapon_set", out JsonNode? weaponSetNode)
                ? weaponSetNode?.DeepClone()
                : null;
            created["source"] = skill.TryGetPropertyValue("source", out JsonNode? sourceNode)
                ? sourceNode?.DeepClone()
                : JsonValue.Create(source);
            string effectiveSource = created["source"] is JsonValue createdSourceValue
                && createdSourceValue.TryGetValue<string>(out string? createdSourceText)
                && !string.IsNullOrWhiteSpace(createdSourceText)
                ? createdSourceText
                : source;
            ApplyExplicitSkillProvenance(skill, created);
            StampSkillDeviationTimestamp(skill, created, now);
            FinalizeSkillProvenance(
                skill,
                created,
                effectiveSource,
                now,
                stampTimestamp: false,
                confirmedByPlayer: confirmedByPlayer);
            bool explicitUtc = skill.TryGetPropertyValue("updated_at_utc", out JsonNode? utcNode)
                && !IsJsonNull(utcNode);
            string createdKey = Normalization.NormalizeKey(GetStringOr(created, "name", ""));
            if (!explicitUtc
                && oldByName.TryGetValue(createdKey, out JsonObject? oldSkill)
                && oldSkill.TryGetPropertyValue("updated_at_utc", out JsonNode? oldUtc)
                && !IsJsonNull(oldUtc))
            {
                created["updated_at_utc"] = oldUtc!.DeepClone();
            }

            explicitUtcFlags.Add(explicitUtc);
            newSkills.Add(created);
        }

        if (SkillsEqual(old, newSkills))
        {
            return [];
        }

        for (int index = 0; index < newSkills.Count; index++)
        {
            JsonObject created = newSkills[index];
            created["updated_at"] = now;
            if (!explicitUtcFlags[index])
            {
                created["updated_at_utc"] = now;
            }
        }

        state["skills"] = ToJsonArray(newSkills);
        string label = newSkills.Count > 0
            ? $"Updated skills -> {string.Join(", ", SkillNames(newSkills))}"
            : "Cleared skills";
        return [new OpChange("skills", label)];
    }

    private static List<OpChange> ApplySkillsUpsert(
        JsonObject state,
        JsonObject op,
        string now,
        string source,
        bool confirmedByPlayer)
    {
        JsonArray oldArray = GetArrayOrEmpty(state, "skills");
        var byKey = new Dictionary<string, JsonObject>(StringComparer.Ordinal);
        var keyOrder = new List<string>();
        foreach (JsonNode? node in oldArray)
        {
            if (node is not JsonObject oldSkill)
            {
                continue;
            }

            string key = Normalization.NormalizeKey(GetStringOr(oldSkill, "name", ""));
            if (!byKey.ContainsKey(key))
            {
                keyOrder.Add(key);
            }

            byKey[key] = (JsonObject)oldSkill.DeepClone();
        }

        var changedNames = new List<string>();
        foreach (JsonNode? node in EnumerateArray(op["skills"]))
        {
            if (node is not JsonObject incoming)
            {
                continue;
            }

            string key = Normalization.NormalizeKey(GetStringOr(incoming, "name", ""));
            if (byKey.TryGetValue(key, out JsonObject? existing))
            {
                var candidate = (JsonObject)existing.DeepClone();
                foreach (string fieldName in new[] { "name", "kind", "level", "supports", "weapon_set" })
                {
                    if (incoming.TryGetPropertyValue(fieldName, out JsonNode? incomingValue))
                    {
                        candidate[fieldName] = incomingValue?.DeepClone();
                    }
                }

                if (candidate.ContainsKey("supports"))
                {
                    candidate["supports"] = CloneArrayNode(candidate["supports"]);
                }

                string existingSource = existing.TryGetPropertyValue("source", out JsonNode? oldSourceNode)
                    && JsonHelpers.IsTruthy(oldSourceNode)
                    ? Normalization.PythonStr(oldSourceNode)
                    : "";
                if (incoming.TryGetPropertyValue("source", out JsonNode? sourceNode))
                {
                    candidate["source"] = sourceNode?.DeepClone();
                }
                else
                {
                    candidate["source"] = existingSource.Length > 0
                        ? existingSource
                        : source;
                }

                string effectiveSource = candidate["source"] is JsonValue sourceValue
                    && sourceValue.TryGetValue<string>(out string? sourceText)
                    && !string.IsNullOrWhiteSpace(sourceText)
                    ? sourceText
                    : source;
                ApplyExplicitSkillProvenance(incoming, candidate);
                bool reasonProvided = incoming.ContainsKey(BuildProvenance.DeviationReasonKey);
                bool supportsChanged = incoming.ContainsKey("supports")
                    && !SupportsEqual(existing, incoming);
                if (!reasonProvided && supportsChanged)
                {
                    BuildProvenance.RemoveDeviationMetadata(candidate);
                }

                if (reasonProvided)
                {
                    StampSkillDeviationTimestamp(incoming, candidate, now);
                }

                NormalizeIncomingSkillProvenance(
                    incoming,
                    candidate,
                    effectiveSource,
                    confirmedByPlayer);
                if (!SkillContentEqual(existing, candidate))
                {
                    FinalizeSkillProvenance(
                        incoming,
                        candidate,
                        effectiveSource,
                        now,
                        stampTimestamp: true,
                        confirmedByPlayer: confirmedByPlayer);
                    changedNames.Add(GetStringOr(candidate, "name", ""));
                    byKey[key] = candidate;
                }
            }
            else
            {
                var created = new JsonObject
                {
                    ["name"] = GetStringOr(incoming, "name", ""),
                };
                created["kind"] = incoming.TryGetPropertyValue("kind", out JsonNode? kindNode)
                    ? kindNode?.DeepClone()
                    : JsonValue.Create("active");
                created["level"] = incoming.TryGetPropertyValue("level", out JsonNode? levelNode)
                    ? levelNode?.DeepClone()
                    : null;
                created["supports"] = incoming.TryGetPropertyValue("supports", out JsonNode? supportsNode)
                    ? CloneArrayNode(supportsNode)
                    : new JsonArray();
                created["weapon_set"] = incoming.TryGetPropertyValue("weapon_set", out JsonNode? weaponSetNode)
                    ? weaponSetNode?.DeepClone()
                    : null;
                created["source"] = incoming.TryGetPropertyValue("source", out JsonNode? sourceNode)
                    ? sourceNode?.DeepClone()
                    : JsonValue.Create(source);
                string createdSource = created["source"] is JsonValue createdSourceValue
                    && createdSourceValue.TryGetValue<string>(out string? createdSourceText)
                    && !string.IsNullOrWhiteSpace(createdSourceText)
                    ? createdSourceText
                    : source;
                ApplyExplicitSkillProvenance(incoming, created);
                StampSkillDeviationTimestamp(incoming, created, now);
                FinalizeSkillProvenance(
                    incoming,
                    created,
                    createdSource,
                    now,
                    stampTimestamp: true,
                    confirmedByPlayer: confirmedByPlayer);
                changedNames.Add(GetStringOr(created, "name", ""));
                keyOrder.Add(key);
                byKey[key] = created;
            }
        }

        if (changedNames.Count == 0)
        {
            return [];
        }

        var result = new JsonArray();
        foreach (string key in keyOrder)
        {
            result.Add(byKey[key]);
        }

        state["skills"] = result;
        return [new OpChange("skills", $"Updated skills -> {string.Join(", ", changedNames)}")];
    }

    private static void ApplyExplicitSkillProvenance(JsonObject sourceSkill, JsonObject targetSkill)
    {
        foreach (string key in new[]
                 {
                     "confidence", "updated_at_utc", "deviation_reason", "deviation_at_utc", "note", "intent_origin",
                 })
        {
            if (!sourceSkill.TryGetPropertyValue(key, out JsonNode? value))
            {
                continue;
            }

            if (IsJsonNull(value))
            {
                targetSkill.Remove(key);
            }
            else
            {
                targetSkill[key] = value!.DeepClone();
            }
        }
    }

    private static void FinalizeSkillProvenance(
        JsonObject sourceSkill,
        JsonObject targetSkill,
        string effectiveSource,
        string now,
        bool stampTimestamp,
        bool confirmedByPlayer = false)
    {
        NormalizeIncomingSkillProvenance(sourceSkill, targetSkill, effectiveSource, confirmedByPlayer);
        FactConfidence confidence = BuildProvenance.ReadConfidence(targetSkill);
        if (!targetSkill.ContainsKey("confidence"))
        {
            confidence = BuildProvenance.DefaultConfidenceForSource(effectiveSource);
            targetSkill["confidence"] = BuildProvenance.ToWire(confidence);
        }

        if (stampTimestamp)
        {
            bool explicitUtc = sourceSkill.TryGetPropertyValue("updated_at_utc", out JsonNode? utcNode)
                && !IsJsonNull(utcNode);
            targetSkill["updated_at"] = now;
            if (!explicitUtc)
            {
                targetSkill["updated_at_utc"] = now;
            }
        }
    }

    private static void StampSkillDeviationTimestamp(
        JsonObject sourceSkill,
        JsonObject targetSkill,
        string now)
    {
        if (!sourceSkill.ContainsKey(BuildProvenance.DeviationReasonKey))
        {
            return;
        }

        if (BuildProvenance.ReadDeviationReason(targetSkill).Length == 0)
        {
            targetSkill.Remove(BuildProvenance.DeviationAtUtcKey);
            return;
        }

        string stamp = sourceSkill.TryGetPropertyValue("updated_at_utc", out JsonNode? utcNode)
            && JsonHelpers.TryGetString(utcNode, out string? utcText)
            && !string.IsNullOrWhiteSpace(utcText)
            ? utcText
            : now;
        targetSkill[BuildProvenance.DeviationAtUtcKey] = JsonValue.Create(stamp);
    }

    private static void NormalizeIncomingSkillProvenance(
        JsonObject sourceSkill,
        JsonObject targetSkill,
        string effectiveSource,
        bool confirmedByPlayer = false)
    {
        bool incomingHasReason = sourceSkill.ContainsKey("deviation_reason");
        bool incomingHasIntent = sourceSkill.ContainsKey("intent_origin");
        FactConfidence confidence = targetSkill.ContainsKey("confidence")
            ? BuildProvenance.ReadConfidence(targetSkill)
            : BuildProvenance.DefaultConfidenceForSource(effectiveSource);
        if (incomingHasReason)
        {
            string reason = BuildProvenance.ReadDeviationReason(targetSkill);
            if (reason.Length > 0)
            {
                if (!incomingHasIntent)
                {
                    targetSkill[BuildProvenance.IntentOriginKey] = BuildProvenance.ToWire(
                        BuildProvenance.ResolveIntentOrigin(
                            IntentOrigin.Unspecified,
                            reason,
                            confidence,
                            confirmedByPlayer));
                }
            }
            else if (!incomingHasIntent)
            {
                BuildProvenance.RemoveDeviationMetadata(targetSkill);
            }
        }
        else
        {
            string reason = BuildProvenance.ReadDeviationReason(targetSkill);
            if (reason.Length > 0 && !targetSkill.ContainsKey(BuildProvenance.IntentOriginKey))
            {
                targetSkill[BuildProvenance.IntentOriginKey] = BuildProvenance.ToWire(
                    BuildProvenance.ResolveIntentOrigin(
                        IntentOrigin.Unspecified,
                        reason,
                        confidence,
                        confirmedByPlayer));
            }
        }

        if (BuildProvenance.ReadDeviationReason(targetSkill).Length == 0)
        {
            targetSkill.Remove(BuildProvenance.DeviationAtUtcKey);
        }
    }

    private static bool IsJsonNull(JsonNode? node) =>
        node is null || (node is JsonValue value && value.GetValueKind() == JsonValueKind.Null);

    private static List<OpChange> ApplySkillsRemove(JsonObject state, JsonObject op)
    {
        var removeKeys = new HashSet<string>(StringComparer.Ordinal);
        foreach (JsonNode? node in EnumerateArray(op["names"]))
        {
            removeKeys.Add(Normalization.NormalizeKey(Normalization.PythonStr(node)));
        }

        JsonArray old = GetArrayOrEmpty(state, "skills");
        var kept = new JsonArray();
        var removed = new List<JsonObject>();
        foreach (JsonNode? node in old)
        {
            if (node is not JsonObject skill)
            {
                kept.Add(node?.DeepClone());
                continue;
            }

            string key = Normalization.NormalizeKey(GetStringOr(skill, "name", ""));
            if (removeKeys.Contains(key))
            {
                removed.Add((JsonObject)skill.DeepClone());
            }
            else
            {
                kept.Add(skill.DeepClone());
            }
        }

        if (removed.Count == 0)
        {
            return [];
        }

        state["skills"] = kept;
        return
        [
            new OpChange(
                "skills",
                $"Removed skills -> {string.Join(", ", SkillNames(removed))}"),
        ];
    }

    private static List<OpChange> ApplyPassives(
        JsonObject state,
        JsonObject op,
        string opName,
        string now,
        string source,
        bool confirmedByPlayer)
    {
        JsonObject passives = state.TryGetPropertyValue("passives", out JsonNode? passivesNode)
            && passivesNode is JsonObject existingPassives
            ? (JsonObject)existingPassives.DeepClone()
            : new JsonObject();
        foreach (string fieldName in new[] { "keystones", "notables", "ascendancy" })
        {
            if (passives[fieldName] is not JsonArray)
            {
                passives[fieldName] = new JsonArray();
            }
        }

        string oldContent = PassiveContentSignature(passives);
        var addedLabels = new List<string>();
        var removedNames = new List<string>();

        if (opName == "passives.set")
        {
            foreach (string fieldName in new[] { "keystones", "notables", "ascendancy" })
            {
                if (!op.ContainsKey(fieldName))
                {
                    continue;
                }

                var array = new JsonArray();
                foreach (JsonNode? node in EnumerateArray(op[fieldName]))
                {
                    array.Add(CoercePassiveNode(node));
                }

                passives[fieldName] = array;
            }

            if (op.ContainsKey("points_total"))
            {
                passives["points_total"] = op["points_total"]?.DeepClone();
            }
        }
        else if (opName == "passives.add")
        {
            foreach (string fieldName in new[] { "keystones", "notables", "ascendancy" })
            {
                if (!op.ContainsKey(fieldName))
                {
                    continue;
                }

                var current = new Dictionary<string, JsonObject>(StringComparer.Ordinal);
                var order = new List<string>();
                foreach (JsonNode? node in GetArrayOrEmpty(passives, fieldName))
                {
                    JsonObject existing = node is JsonObject obj
                        ? (JsonObject)obj.DeepClone()
                        : CoercePassiveNode(node);
                    string key = Normalization.NormalizeKey(GetStringOr(existing, "name", ""));
                    if (!current.ContainsKey(key))
                    {
                        order.Add(key);
                    }

                    current[key] = existing;
                }

                foreach (JsonNode? rawNode in EnumerateArray(op[fieldName]))
                {
                    JsonObject node = CoercePassiveNode(rawNode);
                    string key = Normalization.NormalizeKey(GetStringOr(node, "name", ""));
                    if (!current.TryGetValue(key, out JsonObject? existingNode)
                        || !JsonHelpers.JsonEquals(
                            existingNode.TryGetPropertyValue("weapon_set", out JsonNode? oldSet) ? oldSet : null,
                            node.TryGetPropertyValue("weapon_set", out JsonNode? newSet) ? newSet : null))
                    {
                        addedLabels.Add(GetStringOr(node, "name", ""));
                    }

                    if (!current.ContainsKey(key))
                    {
                        order.Add(key);
                    }

                    current[key] = node;
                }

                var array = new JsonArray();
                foreach (string key in order)
                {
                    array.Add(current[key]);
                }

                passives[fieldName] = array;
            }
        }
        else
        {
            var removeKeys = new HashSet<string>(StringComparer.Ordinal);
            foreach (string fieldName in new[] { "keystones", "notables", "ascendancy" })
            {
                if (!op.ContainsKey(fieldName))
                {
                    continue;
                }

                foreach (JsonNode? node in EnumerateArray(op[fieldName]))
                {
                    JsonObject coerced = CoercePassiveNode(node);
                    removeKeys.Add(Normalization.NormalizeKey(GetStringOr(coerced, "name", "")));
                }
            }

            foreach (string fieldName in new[] { "keystones", "notables", "ascendancy" })
            {
                if (!op.ContainsKey(fieldName))
                {
                    continue;
                }

                var kept = new JsonArray();
                foreach (JsonNode? node in GetArrayOrEmpty(passives, fieldName))
                {
                    string nodeName = node is JsonObject obj
                        ? GetStringOr(obj, "name", "")
                        : GetStringOr(CoercePassiveNode(node), "name", "");
                    string key = Normalization.NormalizeKey(nodeName);
                    if (removeKeys.Contains(key))
                    {
                        removedNames.Add(nodeName);
                    }
                    else
                    {
                        kept.Add(node?.DeepClone());
                    }
                }

                passives[fieldName] = kept;
            }
        }

        bool explicitUpdatedAtUtc = op.TryGetPropertyValue("updated_at_utc", out JsonNode? explicitUtcNode)
            && !IsJsonNull(explicitUtcNode);
        bool incomingHasReason = op.ContainsKey("deviation_reason");
        bool incomingHasIntent = op.ContainsKey("intent_origin");
        foreach (string key in ProvenanceFieldNames)
        {
            if (!op.TryGetPropertyValue(key, out JsonNode? opValue))
            {
                continue;
            }

            if (IsJsonNull(opValue))
            {
                passives.Remove(key);
            }
            else
            {
                passives[key] = opValue!.DeepClone();
            }
        }

        string effectiveSource = passives.TryGetPropertyValue("source", out JsonNode? opSource)
            && JsonHelpers.TryGetString(opSource, out string? opSourceText)
            && !string.IsNullOrWhiteSpace(opSourceText)
            ? opSourceText
            : source;
        FactConfidence confidence = passives.ContainsKey("confidence")
            ? BuildProvenance.ReadConfidence(passives)
            : BuildProvenance.DefaultConfidenceForSource(effectiveSource);
        string deviationReason = BuildProvenance.ReadDeviationReason(passives);
        if (incomingHasReason)
        {
            if (deviationReason.Length > 0)
            {
                if (!incomingHasIntent)
                {
                    passives[BuildProvenance.IntentOriginKey] = BuildProvenance.ToWire(
                        BuildProvenance.ResolveIntentOrigin(
                            IntentOrigin.Unspecified,
                            deviationReason,
                            confidence,
                            confirmedByPlayer));
                }
            }
            else if (!incomingHasIntent)
            {
                BuildProvenance.RemoveDeviationMetadata(passives);
            }
        }
        else if (deviationReason.Length > 0 && !passives.ContainsKey(BuildProvenance.IntentOriginKey))
        {
            passives[BuildProvenance.IntentOriginKey] = BuildProvenance.ToWire(
                BuildProvenance.ResolveIntentOrigin(
                    IntentOrigin.Unspecified,
                    deviationReason,
                    confidence,
                    confirmedByPlayer));
        }

        if (BuildProvenance.ReadDeviationReason(passives).Length == 0)
        {
            passives.Remove(BuildProvenance.DeviationAtUtcKey);
        }

        if (string.Equals(PassiveContentSignature(passives), oldContent, StringComparison.Ordinal))
        {
            return [];
        }

        if (!passives.ContainsKey("confidence"))
        {
            passives["confidence"] = BuildProvenance.ToWire(confidence);
        }

        passives["source"] = effectiveSource;
        passives["updated_at"] = now;
        if (!explicitUpdatedAtUtc)
        {
            passives["updated_at_utc"] = now;
        }

        state["passives"] = passives;

        string label;
        if (opName == "passives.set")
        {
            int total = 0;
            foreach (string fieldName in new[] { "keystones", "notables", "ascendancy" })
            {
                total += passives[fieldName] is JsonArray array ? array.Count : 0;
            }

            label = $"Updated passives -> {total.ToString(CultureInfo.InvariantCulture)} nodes";
        }
        else if (opName == "passives.add")
        {
            string joined = string.Join(", ", JsonHelpers.DedupeNames(addedLabels));
            label = $"Added passives -> {(joined.Length > 0 ? joined : "updated nodes")}";
        }
        else
        {
            string joined = string.Join(", ", JsonHelpers.DedupeNames(removedNames));
            label = $"Removed passives -> {joined}";
        }

        return [new OpChange("passives", label)];
    }

    private static List<OpChange> ApplyCharacterSet(
        JsonObject state,
        JsonObject op,
        string now,
        string source)
    {
        JsonObject character = state.TryGetPropertyValue("character", out JsonNode? characterNode)
            && characterNode is JsonObject existing
            ? (JsonObject)existing.DeepClone()
            : new JsonObject();
        var changedFields = new List<string>();
        foreach (KeyValuePair<string, JsonNode?> pair in op)
        {
            if (pair.Key == "op")
            {
                continue;
            }

            JsonNode? current = character.TryGetPropertyValue(pair.Key, out JsonNode? existingValue)
                ? existingValue
                : null;
            if (!JsonHelpers.JsonEquals(current, pair.Value))
            {
                character[pair.Key] = pair.Value?.DeepClone();
                changedFields.Add(pair.Key);
            }
        }

        if (changedFields.Count == 0)
        {
            return [];
        }

        character["source"] = source;
        character["confidence"] = BuildProvenance.ToWire(BuildProvenance.DefaultConfidenceForSource(source));
        character["updated_at_utc"] = now;
        state["character"] = character;
        return
        [
            new OpChange(
                "character",
                $"Updated character -> {string.Join(", ", changedFields)}"),
        ];
    }

    private static List<OpChange> ApplyLoadoutUpsert(
        JsonObject state,
        JsonObject op,
        string now,
        string source)
    {
        JsonArray old = GetArrayOrEmpty(state, "loadout");
        var byKey = new Dictionary<string, JsonObject>(StringComparer.Ordinal);
        var keyOrder = new List<string>();
        foreach (JsonNode? node in old)
        {
            if (node is not JsonObject entry)
            {
                continue;
            }

            string key = Normalization.NormalizeKey(GetStringOr(entry, "label", ""));
            if (!byKey.ContainsKey(key))
            {
                keyOrder.Add(key);
            }

            byKey[key] = (JsonObject)entry.DeepClone();
        }

        var changedLabels = new List<string>();
        foreach (JsonNode? node in EnumerateArray(op["entries"]))
        {
            if (node is not JsonObject entry)
            {
                continue;
            }

            string key = Normalization.NormalizeKey(GetStringOr(entry, "label", ""));
            bool existed = byKey.TryGetValue(key, out JsonObject? existing);
            var candidate = existed && existing is not null
                ? (JsonObject)existing.DeepClone()
                : new JsonObject();
            candidate["label"] = entry["label"]?.DeepClone();
            candidate["value"] = entry["value"]?.DeepClone();
            bool incomingHasReason = entry.ContainsKey("deviation_reason");
            bool incomingHasIntent = entry.ContainsKey("intent_origin");
            foreach (string field in new[]
                     {
                         "confidence", "source", "updated_at_utc",
                         "deviation_reason", "note", "intent_origin",
                     })
            {
                if (!entry.TryGetPropertyValue(field, out JsonNode? value))
                {
                    continue;
                }

                if (IsJsonNull(value))
                {
                    candidate.Remove(field);
                }
                else
                {
                    candidate[field] = value!.DeepClone();
                }
            }

            string effectiveSource = candidate.TryGetPropertyValue("source", out JsonNode? sourceNode)
                && JsonHelpers.TryGetString(sourceNode, out string? sourceText)
                && !string.IsNullOrWhiteSpace(sourceText)
                ? sourceText
                : source;
            FactConfidence confidence = candidate.ContainsKey("confidence")
                ? BuildProvenance.ReadConfidence(candidate)
                : BuildProvenance.DefaultConfidenceForSource(effectiveSource);
            string deviationReason = BuildProvenance.ReadDeviationReason(candidate);
            if (incomingHasReason)
            {
                if (deviationReason.Length > 0)
                {
                    if (!incomingHasIntent)
                    {
                        candidate[BuildProvenance.IntentOriginKey] = BuildProvenance.ToWire(
                            BuildProvenance.ResolveIntentOrigin(
                                IntentOrigin.Unspecified,
                                deviationReason,
                                confidence));
                    }
                }
                else if (!incomingHasIntent)
                {
                    BuildProvenance.RemoveDeviationMetadata(candidate);
                }
            }
            else if (deviationReason.Length > 0
                     && !candidate.ContainsKey(BuildProvenance.IntentOriginKey))
            {
                candidate[BuildProvenance.IntentOriginKey] = BuildProvenance.ToWire(
                    BuildProvenance.ResolveIntentOrigin(
                        IntentOrigin.Unspecified,
                        deviationReason,
                        confidence));
            }

            bool changed = !existed || !JsonHelpers.JsonEquals(existing, candidate);
            if (!changed)
            {
                continue;
            }

            if (!candidate.ContainsKey("source"))
            {
                candidate["source"] = source;
            }

            if (!candidate.ContainsKey("confidence"))
            {
                candidate["confidence"] = BuildProvenance.ToWire(
                    BuildProvenance.DefaultConfidenceForSource(
                        GetStringOr(candidate, "source", source)));
            }

            if (!candidate.ContainsKey("updated_at_utc"))
            {
                candidate["updated_at_utc"] = now;
            }

            changedLabels.Add(GetStringOr(entry, "label", ""));
            if (!byKey.ContainsKey(key))
            {
                keyOrder.Add(key);
            }

            byKey[key] = candidate;
        }

        if (changedLabels.Count == 0)
        {
            return [];
        }

        var result = new JsonArray();
        foreach (string key in keyOrder)
        {
            result.Add(byKey[key]);
        }

        state["loadout"] = result;
        return [new OpChange("loadout", $"Updated loadout -> {string.Join(", ", changedLabels)}")];
    }

    private static List<OpChange> ApplyLoadoutRemove(JsonObject state, JsonObject op)
    {
        var removeKeys = new HashSet<string>(StringComparer.Ordinal);
        foreach (JsonNode? node in EnumerateArray(op["labels"]))
        {
            removeKeys.Add(Normalization.NormalizeKey(Normalization.PythonStr(node)));
        }

        JsonArray old = GetArrayOrEmpty(state, "loadout");
        var kept = new JsonArray();
        var removed = new List<string>();
        foreach (JsonNode? node in old)
        {
            if (node is not JsonObject entry)
            {
                kept.Add(node?.DeepClone());
                continue;
            }

            string label = GetStringOr(entry, "label", "");
            if (removeKeys.Contains(Normalization.NormalizeKey(label)))
            {
                removed.Add(label);
            }
            else
            {
                kept.Add(entry.DeepClone());
            }
        }

        if (removed.Count == 0)
        {
            return [];
        }

        state["loadout"] = kept;
        return [new OpChange("loadout", $"Removed loadout -> {string.Join(", ", removed)}")];
    }

    private static List<OpChange> ApplyGoalAdd(
        JsonObject state,
        JsonObject op,
        string now,
        Func<string, IReadOnlySet<string>, string>? idGenerator)
    {
        var goals = CloneObjectList(GetArrayOrEmpty(state, "goals"));
        string text = GetStringOr(op, "text", "");
        string key = Normalization.NormalizeKey(text);
        if (goals.Any(goal => Normalization.NormalizeKey(GetStringOr(goal, "text", "")) == key))
        {
            return [];
        }

        var existingIds = new HashSet<string>(
            goals.Select(goal => GetStringOr(goal, "id", "")),
            StringComparer.Ordinal);
        string explicitId = GetStringOr(op, "id", "").Trim();
        string id;
        if (explicitId.Length > 0)
        {
            if (!existingIds.Add(explicitId))
            {
                throw new MemoryOpError(
                    MemoryErrorCodes.ValidationError,
                    $"ops: goal id already exists: {explicitId}");
            }

            id = explicitId;
        }
        else
        {
            id = GenerateId("g", existingIds, idGenerator);
        }

        var created = new JsonObject
        {
            ["id"] = id,
            ["text"] = text,
            ["done"] = false,
            ["created_at"] = now,
        };
        goals.Add(created);
        state["goals"] = ToJsonArray(goals);
        return [new OpChange("goals", $"Added goal -> {text}")];
    }

    private static List<OpChange> ApplyGoalDone(JsonObject state, JsonObject op)
    {
        var goals = CloneObjectList(GetArrayOrEmpty(state, "goals"));
        int index = FindEntryIndex(goals, op);
        if (index < 0)
        {
            throw new MemoryOpError(
                MemoryErrorCodes.ValidationError,
                $"ops: goal not found: {TargetLabel(op)}");
        }

        JsonObject current = goals[index];
        if (current.TryGetPropertyValue("done", out JsonNode? doneNode)
            && JsonHelpers.IsTruthy(doneNode))
        {
            return [];
        }

        var updated = (JsonObject)current.DeepClone();
        updated["done"] = true;
        goals[index] = updated;
        state["goals"] = ToJsonArray(goals);
        return
        [
            new OpChange("goals", $"Completed goal -> {GetStringOr(updated, "text", "")}"),
        ];
    }

    private static List<OpChange> ApplyGoalRemove(JsonObject state, JsonObject op)
    {
        var goals = CloneObjectList(GetArrayOrEmpty(state, "goals"));
        int index = FindEntryIndex(goals, op);
        if (index < 0)
        {
            throw new MemoryOpError(
                MemoryErrorCodes.ValidationError,
                $"ops: goal not found: {TargetLabel(op)}");
        }

        string text = GetStringOr(goals[index], "text", "");
        goals.RemoveAt(index);
        state["goals"] = ToJsonArray(goals);
        return [new OpChange("goals", $"Removed goal -> {text}")];
    }

    private static List<OpChange> ApplyNoteAdd(
        JsonObject state,
        JsonObject op,
        string now,
        Func<string, IReadOnlySet<string>, string>? idGenerator,
        string defaultSource,
        bool confirmedByPlayer)
    {
        var notes = CloneObjectList(GetArrayOrEmpty(state, "notes"));
        string text = GetStringOr(op, "text", "");
        string key = Normalization.NormalizeKey(text);
        if (notes.Any(note => Normalization.NormalizeKey(GetStringOr(note, "text", "")) == key))
        {
            return [];
        }

        var existingIds = new HashSet<string>(
            notes.Select(note => GetStringOr(note, "id", "")),
            StringComparer.Ordinal);
        string explicitId = GetStringOr(op, "id", "").Trim();
        string id;
        if (explicitId.Length > 0)
        {
            if (!existingIds.Add(explicitId))
            {
                throw new MemoryOpError(
                    MemoryErrorCodes.ValidationError,
                    $"ops: note id already exists: {explicitId}");
            }

            id = explicitId;
        }
        else
        {
            id = GenerateId("n", existingIds, idGenerator);
        }

        var created = new JsonObject
        {
            ["id"] = id,
            ["text"] = text,
            ["created_at"] = now,
        };
        string source = op.TryGetPropertyValue("source", out JsonNode? sourceNode)
            && JsonHelpers.TryGetString(sourceNode, out string? sourceText)
            && !string.IsNullOrWhiteSpace(sourceText)
            ? sourceText
            : defaultSource;
        FactConfidence confidence = op.TryGetPropertyValue("confidence", out JsonNode? confidenceNode)
            && JsonHelpers.TryGetString(confidenceNode, out string? confidenceText)
            ? BuildProvenance.ParseConfidence(confidenceText)
            : BuildProvenance.DefaultConfidenceForSource(source);
        string kind = GetStringOr(op, "kind", "note");
        if (kind.Length == 0)
        {
            kind = "note";
        }

        string deviationReason = BuildProvenance.ReadDeviationReason(op);
        bool hasExplicitIntent = op.TryGetPropertyValue("intent_origin", out JsonNode? intentNode)
            && intentNode is not null;
        IntentOrigin intent = hasExplicitIntent
            ? BuildProvenance.ReadIntentOrigin(op)
            : BuildProvenance.ResolveIntentOrigin(
                IntentOrigin.Unspecified,
                deviationReason,
                confidence,
                confirmedByPlayer);
        string updatedAtUtc = op.TryGetPropertyValue("updated_at_utc", out JsonNode? utcNode)
            && JsonHelpers.TryGetString(utcNode, out string? utcText)
            && !string.IsNullOrWhiteSpace(utcText)
            ? utcText
            : now;

        created["kind"] = kind;
        created["source"] = source;
        created["confidence"] = BuildProvenance.ToWire(confidence);
        created["updated_at_utc"] = updatedAtUtc;
        if (deviationReason.Length > 0)
        {
            created[BuildProvenance.DeviationReasonKey] = JsonValue.Create(deviationReason);
        }

        if (hasExplicitIntent || intent != IntentOrigin.Unspecified)
        {
            created[BuildProvenance.IntentOriginKey] = BuildProvenance.ToWire(intent);
        }

        notes.Add(created);
        state["notes"] = ToJsonArray(notes);
        return [new OpChange("notes", $"Added note -> {text}")];
    }

    private static List<OpChange> ApplyNoteRemove(JsonObject state, JsonObject op)
    {
        var notes = CloneObjectList(GetArrayOrEmpty(state, "notes"));
        int index = FindEntryIndex(notes, op);
        if (index < 0)
        {
            throw new MemoryOpError(
                MemoryErrorCodes.ValidationError,
                $"ops: note not found: {TargetLabel(op)}");
        }

        string text = GetStringOr(notes[index], "text", "");
        notes.RemoveAt(index);
        state["notes"] = ToJsonArray(notes);
        return [new OpChange("notes", $"Removed note -> {text}")];
    }

    private static string GenerateId(
        string prefix,
        IReadOnlySet<string> existing,
        Func<string, IReadOnlySet<string>, string>? idGenerator)
    {
        if (idGenerator is not null)
        {
            return idGenerator(prefix, existing);
        }

        while (true)
        {
            var chars = new char[6];
            for (int index = 0; index < chars.Length; index++)
            {
                chars[index] = Base36[RandomNumberGenerator.GetInt32(Base36.Length)];
            }

            string candidate = $"{prefix}-{new string(chars)}";
            if (!existing.Contains(candidate))
            {
                return candidate;
            }
        }
    }

    private static int FindEntryIndex(List<JsonObject> entries, JsonObject op)
    {
        if (op.ContainsKey("id"))
        {
            string wanted = GetStringOr(op, "id", "");
            for (int index = 0; index < entries.Count; index++)
            {
                if (string.Equals(GetStringOr(entries[index], "id", ""), wanted, StringComparison.Ordinal))
                {
                    return index;
                }
            }

            return -1;
        }

        string wantedText = Normalization.NormalizeKey(GetStringOr(op, "text", ""));
        for (int index = 0; index < entries.Count; index++)
        {
            if (Normalization.NormalizeKey(GetStringOr(entries[index], "text", "")) == wantedText)
            {
                return index;
            }
        }

        return -1;
    }

    private static string TargetLabel(JsonObject op)
    {
        if (op.TryGetPropertyValue("id", out JsonNode? idNode) && JsonHelpers.IsTruthy(idNode))
        {
            return Normalization.PythonStr(idNode);
        }

        if (op.TryGetPropertyValue("text", out JsonNode? textNode))
        {
            return Normalization.PythonStr(textNode);
        }

        return "";
    }

    private static void CheckStateLimits(JsonObject state, string schemaKey, string path)
    {
        if (GetArrayOrEmpty(state, "skills").Count > 24)
        {
            throw Normalization.ValidationError(path, "skills must have at most 24 entries");
        }

        if (GetArrayOrEmpty(state, "goals").Count > 10)
        {
            throw Normalization.ValidationError(path, "goals must have at most 10 entries");
        }

        if (GetArrayOrEmpty(state, "notes").Count > 20)
        {
            throw Normalization.ValidationError(path, "notes must have at most 20 entries");
        }

        if (GetArrayOrEmpty(state, "loadout").Count > 24)
        {
            throw Normalization.ValidationError(path, "loadout must have at most 24 entries");
        }

        if (schemaKey == "poe2"
            && state.TryGetPropertyValue("passives", out JsonNode? passivesNode)
            && passivesNode is JsonObject passives)
        {
            foreach ((string fieldName, int limit) in new[]
                     {
                         ("keystones", 8),
                         ("notables", 80),
                         ("ascendancy", 12),
                     })
            {
                int count = passives.TryGetPropertyValue(fieldName, out JsonNode? fieldNode)
                    && fieldNode is JsonArray array
                    ? array.Count
                    : 0;
                if (count > limit)
                {
                    throw Normalization.ValidationError(
                        path,
                        $"passives.{fieldName} must have at most {limit} entries");
                }
            }
        }
    }

    private static bool SkillsEqual(JsonArray oldSkills, List<JsonObject> newSkills)
    {
        if (oldSkills.Count != newSkills.Count)
        {
            return false;
        }

        for (int index = 0; index < oldSkills.Count; index++)
        {
            if (!SkillContentEqual(oldSkills[index], newSkills[index]))
            {
                return false;
            }
        }

        return true;
    }

    private static bool SkillContentEqual(JsonNode? leftNode, JsonNode? rightNode)
    {
        if (leftNode is not JsonObject left || rightNode is not JsonObject right)
        {
            return false;
        }

        return JsonHelpers.JsonEquals(GetFieldOrNull(left, "name"), GetFieldOrNull(right, "name"))
            && JsonHelpers.JsonEquals(GetFieldOrDefault(left, "kind", "active"), GetFieldOrDefault(right, "kind", "active"))
            && JsonHelpers.JsonEquals(GetFieldOrNull(left, "level"), GetFieldOrNull(right, "level"))
            && SupportsEqual(left, right)
            && JsonHelpers.JsonEquals(GetFieldOrNull(left, "weapon_set"), GetFieldOrNull(right, "weapon_set"))
            && JsonHelpers.JsonEquals(GetFieldOrNull(left, "source"), GetFieldOrNull(right, "source"))
            && ProvenanceFieldsEqual(left, right);
    }

    private static bool ProvenanceFieldsEqual(JsonObject left, JsonObject right)
    {
        foreach (string key in ProvenanceFieldNames)
        {
            if (!JsonHelpers.JsonEquals(
                    GetFieldOrNull(left, key),
                    GetFieldOrNull(right, key)))
            {
                return false;
            }
        }

        return true;
    }

    private static readonly string[] ProvenanceFieldNames =
    [
        "confidence",
        "source",
        "updated_at_utc",
        "deviation_reason",
        "deviation_at_utc",
        "note",
        "intent_origin",
    ];

    private static JsonNode? GetFieldOrNull(JsonObject obj, string key) =>
        obj.TryGetPropertyValue(key, out JsonNode? node) ? node : null;

    private static JsonNode? GetFieldOrDefault(JsonObject obj, string key, string defaultValue) =>
        obj.TryGetPropertyValue(key, out JsonNode? node) ? node : JsonValue.Create(defaultValue);

    private static bool SupportsEqual(JsonObject left, JsonObject right)
    {
        List<JsonNode?> leftSupports = SupportList(left);
        List<JsonNode?> rightSupports = SupportList(right);
        if (leftSupports.Count != rightSupports.Count)
        {
            return false;
        }

        for (int index = 0; index < leftSupports.Count; index++)
        {
            if (!JsonHelpers.JsonEquals(leftSupports[index], rightSupports[index]))
            {
                return false;
            }
        }

        return true;
    }

    private static List<JsonNode?> SupportList(JsonObject skill)
    {
        var result = new List<JsonNode?>();
        if (skill.TryGetPropertyValue("supports", out JsonNode? supportsNode)
            && supportsNode is JsonArray array)
        {
            foreach (JsonNode? item in array)
            {
                result.Add(item);
            }
        }

        return result;
    }

    private static string PassiveContentSignature(JsonObject passives)
    {
        var builder = new StringBuilder();
        AppendProvenanceSignature(builder, passives);
        foreach (string fieldName in new[] { "keystones", "notables", "ascendancy" })
        {
            builder.Append(fieldName).Append('=');
            if (passives.TryGetPropertyValue(fieldName, out JsonNode? fieldNode)
                && fieldNode is JsonArray array)
            {
                foreach (JsonNode? node in array)
                {
                    if (node is not JsonObject mapping)
                    {
                        continue;
                    }

                    string name = Normalization.NormalizeKey(GetStringOr(mapping, "name", ""));
                    JsonNode? weaponSet = mapping.TryGetPropertyValue("weapon_set", out JsonNode? setNode)
                        ? setNode
                        : null;
                    builder.Append(name)
                        .Append('\u001F')
                        .Append(weaponSet?.ToJsonString() ?? "null")
                        .Append('\u001E');
                    AppendProvenanceSignature(builder, mapping);
                    builder.Append('\u001E');
                }
            }

            builder.Append('\u001D');
        }

        JsonNode? points = passives.TryGetPropertyValue("points_total", out JsonNode? pointsNode)
            ? pointsNode
            : null;
        builder.Append("points=").Append(points?.ToJsonString() ?? "null");
        return builder.ToString();
    }

    private static void AppendProvenanceSignature(StringBuilder builder, JsonObject obj)
    {
        foreach (string key in ProvenanceFieldNames)
        {
            builder.Append(key)
                .Append('=')
                .Append(GetFieldOrNull(obj, key)?.ToJsonString() ?? "null")
                .Append('\u001F');
        }
    }

    private static JsonObject CoercePassiveNode(JsonNode? node)
    {
        if (node is JsonObject mapping)
        {
            var coerced = new JsonObject
            {
                ["name"] = GetStringOr(mapping, "name", ""),
                ["weapon_set"] = mapping.TryGetPropertyValue("weapon_set", out JsonNode? weaponSet)
                    ? weaponSet?.DeepClone()
                    : null,
            };
            foreach (string key in new[]
                     {
                         "confidence", "source", "updated_at_utc",
                         "deviation_reason", "note", "intent_origin",
                     })
            {
                if (mapping.TryGetPropertyValue(key, out JsonNode? value) && value is not null)
                {
                    coerced[key] = value.DeepClone();
                }
            }

            return coerced;
        }

        return new JsonObject
        {
            ["name"] = Normalization.PythonStr(node),
            ["weapon_set"] = null,
        };
    }

    private static List<JsonObject> ObjectList(JsonObject state, string key)
    {
        var result = new List<JsonObject>();
        if (state.TryGetPropertyValue(key, out JsonNode? node) && node is JsonArray array)
        {
            foreach (JsonNode? item in array)
            {
                if (item is JsonObject obj)
                {
                    result.Add(obj);
                }
            }
        }

        return result;
    }

    private static (List<string> Order, Dictionary<string, JsonObject> Map) IndexByName(
        List<JsonObject> skills)
    {
        var order = new List<string>();
        var map = new Dictionary<string, JsonObject>(StringComparer.Ordinal);
        foreach (JsonObject skill in skills)
        {
            string key = Normalization.NormalizeKey(GetStringOr(skill, "name", ""));
            if (!map.ContainsKey(key))
            {
                order.Add(key);
            }

            map[key] = skill;
        }

        return (order, map);
    }

    private static string SpeakList(IReadOnlyList<string> names)
    {
        List<string> cleaned = names.Where(name => name.Length > 0).ToList();
        if (cleaned.Count == 0)
        {
            return "";
        }

        if (cleaned.Count == 1)
        {
            return cleaned[0];
        }

        if (cleaned.Count == 2)
        {
            return $"{cleaned[0]} and {cleaned[1]}";
        }

        return $"{string.Join(", ", cleaned.Take(cleaned.Count - 1))} and {cleaned[^1]}";
    }

    private static HashSet<(string Field, string Name)> NodeKeys(JsonObject state)
    {
        var keys = new HashSet<(string Field, string Name)>();
        if (state.TryGetPropertyValue("passives", out JsonNode? passivesNode)
            && passivesNode is JsonObject passives)
        {
            foreach (string fieldName in new[] { "keystones", "notables", "ascendancy" })
            {
                if (!passives.TryGetPropertyValue(fieldName, out JsonNode? fieldNode)
                    || fieldNode is not JsonArray array)
                {
                    continue;
                }

                foreach (JsonNode? node in array)
                {
                    if (node is JsonObject mapping
                        && mapping.TryGetPropertyValue("name", out JsonNode? nameNode)
                        && JsonHelpers.IsTruthy(nameNode))
                    {
                        keys.Add((fieldName, Normalization.NormalizeKey(Normalization.PythonStr(nameNode))));
                    }
                }
            }
        }

        return keys;
    }

    private static int CountRemovedIds(JsonObject oldState, JsonObject newState, string key)
    {
        HashSet<string> oldIds = EntryIds(oldState, key);
        HashSet<string> newIds = EntryIds(newState, key);
        oldIds.ExceptWith(newIds);
        return oldIds.Count;
    }

    private static HashSet<string> EntryIds(JsonObject state, string key)
    {
        var ids = new HashSet<string>(StringComparer.Ordinal);
        if (state.TryGetPropertyValue(key, out JsonNode? node) && node is JsonArray array)
        {
            foreach (JsonNode? item in array)
            {
                if (item is JsonObject obj)
                {
                    ids.Add(GetStringOr(obj, "id", ""));
                }
            }
        }

        return ids;
    }

    private static List<string> SkillNames(IEnumerable<JsonObject> skills)
    {
        var names = new List<string>();
        foreach (JsonObject skill in skills)
        {
            if (skill.TryGetPropertyValue("name", out JsonNode? nameNode)
                && JsonHelpers.IsTruthy(nameNode))
            {
                names.Add(Normalization.PythonStr(nameNode));
            }
        }

        return names;
    }

    private static string GetStringOr(JsonObject obj, string key, string fallback)
    {
        if (!obj.TryGetPropertyValue(key, out JsonNode? node))
        {
            return fallback;
        }

        if (JsonHelpers.TryGetString(node, out string? text) && text is not null)
        {
            return text;
        }

        return Normalization.PythonStr(node);
    }

    private static JsonArray GetArrayOrEmpty(JsonObject obj, string key)
    {
        if (obj.TryGetPropertyValue(key, out JsonNode? node) && node is JsonArray array)
        {
            return array;
        }

        return new JsonArray();
    }

    private static IEnumerable<JsonNode?> EnumerateArray(JsonNode? node)
    {
        if (node is JsonArray array)
        {
            return array;
        }

        return Enumerable.Empty<JsonNode?>();
    }

    private static JsonArray CloneArrayNode(JsonNode? node)
    {
        if (node is not JsonArray array)
        {
            return new JsonArray();
        }

        return (JsonArray)array.DeepClone();
    }

    private static List<JsonObject> CloneObjectList(JsonArray array)
    {
        var result = new List<JsonObject>();
        foreach (JsonNode? node in array)
        {
            if (node is JsonObject obj)
            {
                result.Add((JsonObject)obj.DeepClone());
            }
        }

        return result;
    }

    private static JsonArray ToJsonArray(IEnumerable<JsonObject> items)
    {
        var array = new JsonArray();
        foreach (JsonObject item in items)
        {
            array.Add(item);
        }

        return array;
    }
}

[SuppressMessage(
    "Design",
    "CA1032:Implement standard exception constructors",
    Justification = "Gear parsing failures mirror Python ValueError boundaries.")]
internal sealed class GearValidationException : Exception
{
    public GearValidationException(string message)
        : base(message)
    {
    }
}

/// <summary>
/// Minimal PoE2 item parsing, slot validation, and transcribed-item rendering
/// needed by gear.set schema validation. Full gear locker behavior lives with
/// its own slice; parse rules mirror Python poe2/gear_locker.py.
/// </summary>
internal static partial class GearValidation
{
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
        }.Select(Normalization.CaseFold),
        StringComparer.Ordinal);

    private static readonly Dictionary<string, string> ItemClassToSlot = BuildItemClassToSlot();

    private static readonly Dictionary<string, string> ItemClassAliases = BuildItemClassAliases();

    private static readonly Dictionary<string, string[]> SlotAccepts = new(StringComparer.Ordinal)
    {
        ["Weapon"] = ["Weapon", "Weapon Swap"],
        ["Offhand"] = ["Offhand", "Offhand Swap"],
        ["Ring"] = ["Ring 1", "Ring 2"],
        ["Charm"] = ["Charm 1", "Charm 2", "Charm 3"],
    };

    private const string TranscribedProvenance =
        "Note: Transcribed by Backseat from a screenshot. Values may be approximate.";

    [GeneratedRegex(@"^item class:[ \t]*(.*)$", RegexOptions.IgnoreCase | RegexOptions.Multiline | RegexOptions.CultureInvariant)]
    private static partial Regex ItemClassRegex();

    [GeneratedRegex(@"^rarity:\s*(.*)$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex RarityRegex();

    [GeneratedRegex(@"^-{8,}$", RegexOptions.CultureInvariant)]
    private static partial Regex SeparatorRegex();

    public static string NormalizeItemClass(string value)
    {
        string cleaned = string.Join(
            ' ',
            (value ?? "").Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));
        if (cleaned.Length == 0)
        {
            return "";
        }

        return ItemClassAliases.TryGetValue(Normalization.CaseFold(cleaned), out string? canonical)
            ? canonical
            : cleaned;
    }

    public static ParsedGearItem ParseItem(string text)
    {
        string normalized = text.Replace("\r\n", "\n", StringComparison.Ordinal)
            .Replace("\r", "\n", StringComparison.Ordinal)
            .Trim();
        Match classMatch = ItemClassRegex().Match(normalized);
        if (!classMatch.Success || classMatch.Groups[1].Value.Trim().Length == 0)
        {
            throw new GearValidationException("Clipboard does not contain a Path of Exile 2 item");
        }

        string itemClass = classMatch.Groups[1].Value.Trim();
        string folded = Normalization.CaseFold(itemClass);
        if (NonEquippableClasses.Contains(folded))
        {
            throw new GearValidationException(
                $"Item class '{itemClass}' is not an equippable gear slot");
        }

        if (!ItemClassToSlot.TryGetValue(folded, out string? slot))
        {
            throw new GearValidationException($"Unsupported PoE2 item class: '{itemClass}'");
        }

        string[] lines = normalized.Split('\n');
        string rarity = "Unknown";
        string name = "";
        int rarityIndex = -1;
        for (int index = 0; index < lines.Length; index++)
        {
            Match match = RarityRegex().Match(lines[index].Trim());
            if (match.Success)
            {
                string value = match.Groups[1].Value.Trim();
                rarity = value.Length > 0 ? value : "Unknown";
                rarityIndex = index;
                break;
            }
        }

        string baseType = "";
        if (rarityIndex >= 0)
        {
            var headerLines = new List<string>();
            for (int index = rarityIndex + 1; index < lines.Length; index++)
            {
                string stripped = lines[index].Trim();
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

        return new ParsedGearItem(itemClass, slot, name, rarity, normalized, baseType);
    }

    public static string ValidateExplicitSlot(ParsedGearItem item, string slot)
    {
        string cleaned = slot.Trim();
        string[] allowed = SlotAccepts.TryGetValue(item.Slot, out string[]? accepted)
            ? accepted
            : [item.Slot];
        if (!allowed.Contains(cleaned, StringComparer.Ordinal))
        {
            throw new GearValidationException(
                $"Slot '{cleaned}' does not accept item class '{item.ItemClass}'; "
                + $"allowed slots: {string.Join(", ", allowed)}");
        }

        return cleaned;
    }

    public static string RenderTranscribedItem(JsonObject item)
    {
        string itemClass = NormalizeItemClass(GetString(item, "item_class"));
        string rarity = GetString(item, "rarity").Trim();
        if (rarity.Length == 0)
        {
            rarity = "Normal";
        }

        string name = string.Join(
            ' ',
            GetString(item, "name").Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));
        string baseType = string.Join(
            ' ',
            GetString(item, "base").Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));

        var sections = new List<List<string>>
        {
            new()
            {
                $"Item Class: {itemClass}",
                $"Rarity: {rarity}",
            },
        };
        if (name.Length > 0)
        {
            sections[0].Add(name);
        }

        if (baseType.Length > 0)
        {
            sections[0].Add(baseType);
        }

        var info = new List<string>();
        if (item.TryGetPropertyValue("item_level", out JsonNode? levelNode)
            && levelNode is not null
            && JsonHelpers.TryGetInt(levelNode, out int itemLevel))
        {
            info.Add(
                "Item Level: " + itemLevel.ToString(CultureInfo.InvariantCulture));
        }

        if (item.TryGetPropertyValue("quality", out JsonNode? qualityNode)
            && qualityNode is not null
            && JsonHelpers.TryGetInt(qualityNode, out int quality))
        {
            info.Add("Quality: +" + quality.ToString(CultureInfo.InvariantCulture) + "%");
        }

        if (info.Count > 0)
        {
            sections.Add(info);
        }

        List<string> implicits = Lines(item, "implicits");
        if (implicits.Count > 0)
        {
            sections.Add(implicits);
        }

        List<string> mods = Lines(item, "mods");
        if (mods.Count > 0)
        {
            sections.Add(mods);
        }

        string body = string.Join(
            "\n--------\n",
            sections.Select(section => string.Join("\n", section)));
        return $"{body}\n--------\n{TranscribedProvenance}";
    }

    internal sealed record ParsedGearItem(
        string ItemClass,
        string Slot,
        string Name,
        string Rarity,
        string RawText,
        string BaseType);

    private static string GetString(JsonObject item, string key)
    {
        if (!item.TryGetPropertyValue(key, out JsonNode? node) || node is null)
        {
            return "";
        }

        return JsonHelpers.TryGetString(node, out string? text) && text is not null
            ? text
            : Normalization.PythonStr(node);
    }

    private static List<string> Lines(JsonObject item, string key)
    {
        var lines = new List<string>();
        if (item.TryGetPropertyValue(key, out JsonNode? node) && node is JsonArray array)
        {
            foreach (JsonNode? line in array)
            {
                string text = Normalization.PythonStr(line).Trim();
                if (text.Length > 0)
                {
                    lines.Add(text);
                }
            }
        }

        return lines;
    }

    private static Dictionary<string, string> BuildItemClassToSlot()
    {
        var map = new Dictionary<string, string>(StringComparer.Ordinal);
        void Add(string slot, params string[] classes)
        {
            foreach (string itemClass in classes)
            {
                map[Normalization.CaseFold(itemClass)] = slot;
            }
        }

        Add(
            "Weapon",
            "wands", "staves", "sceptres", "bows", "crossbows", "quarterstaves", "spears",
            "flails", "one hand swords", "two hand swords", "one hand axes", "two hand axes",
            "one hand maces", "two hand maces", "daggers", "claws", "traps", "warstaves",
            "fishing rods");
        Add("Offhand", "focus", "foci", "shields", "quivers", "bucklers");
        Add("Helm", "helmets");
        Add("Body Armour", "body armours");
        Add("Gloves", "gloves");
        Add("Boots", "boots");
        Add("Amulet", "amulets");
        Add("Belt", "belts");
        Add("Ring", "rings");
        Add("Life Flask", "life flasks");
        Add("Mana Flask", "mana flasks");
        Add("Charm", "charms");
        return map;
    }

    private static Dictionary<string, string> BuildItemClassAliases()
    {
        var map = new Dictionary<string, string>(StringComparer.Ordinal);
        void Add(string canonical, params string[] aliases)
        {
            map[Normalization.CaseFold(canonical)] = canonical;
            foreach (string alias in aliases)
            {
                map[Normalization.CaseFold(alias)] = canonical;
            }
        }

        Add("Wands", "wand");
        Add("Staves", "staff");
        Add("Sceptres", "sceptre", "scepter");
        Add("Bows", "bow");
        Add("Crossbows", "crossbow");
        Add("Quarterstaves", "quarterstaff");
        Add("Spears", "spear");
        Add("Flails", "flail");
        Add("Daggers", "dagger");
        Add("Claws", "claw");
        Add("Traps", "trap");
        Add("Warstaves", "warstaff");
        Add("Fishing Rods", "fishing rod");
        Add("One Hand Swords", "one hand sword");
        Add("Two Hand Swords", "two hand sword");
        Add("One Hand Axes", "one hand axe");
        Add("Two Hand Axes", "two hand axe");
        Add("One Hand Maces", "one hand mace");
        Add("Two Hand Maces", "two hand mace");
        Add("Focus", "focus");
        Add("Foci", "foci");
        Add("Shields", "shield");
        Add("Quivers", "quiver");
        Add("Bucklers", "buckler");
        Add("Helmets", "helmet");
        Add("Body Armours", "body armour", "body armor");
        Add("Gloves", "glove");
        Add("Boots", "boot");
        Add("Amulets", "amulet");
        Add("Belts", "belt");
        Add("Rings", "ring");
        Add("Life Flasks", "life flask");
        Add("Mana Flasks", "mana flask");
        Add("Charms", "charm");
        return map;
    }
}
