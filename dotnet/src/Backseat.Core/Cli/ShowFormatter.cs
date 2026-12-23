using System.Globalization;
using System.Text;
using System.Text.Json.Nodes;
using Backseat.Core.Contracts;
using Backseat.Core.Rpc;

namespace Backseat.Core.Cli;

/// <summary>
/// Builds backseat-mem show payloads and formats human-readable show text.
/// Mirrors Python memory/cli.py::_show_payload_from_parts/_format_show_text.
/// </summary>
public static class ShowFormatter
{
    private static readonly string[] SectionsToShow =
    [
        "gear", "character", "skills", "passives", "loadout", "goals", "notes",
        "player_profile", "handoff",
    ];

    public static JsonObject BuildOnlinePayload(
        string profileKey,
        JsonObject response,
        string section,
        bool raw)
    {
        ArgumentNullException.ThrowIfNull(response);
        JsonObject memory = response.TryGetPropertyValue("memory", out JsonNode? memoryNode)
            && memoryNode is JsonObject memoryObj
                ? (JsonObject)memoryObj.DeepClone()
                : new JsonObject();
        if (!memory.ContainsKey("player_profile"))
        {
            memory["player_profile"] = new JsonArray();
        }
        JsonObject gear = response.TryGetPropertyValue("gear", out JsonNode? gearNode)
            && gearNode is JsonObject gearObj
                ? (JsonObject)gearObj.DeepClone()
                : new JsonObject();
        JsonNode? handoff = response.TryGetPropertyValue("handoff", out JsonNode? handoffNode)
            ? handoffNode?.DeepClone()
            : null;
        JsonObject? rawTexts = response.TryGetPropertyValue("raw", out JsonNode? rawNode)
            && rawNode is JsonObject rawObj
                ? (JsonObject)rawObj.DeepClone()
                : null;
        string resolvedProfile = !string.IsNullOrEmpty(profileKey)
            ? profileKey
            : GetString(memory, "profile") ?? "";
        int rev = GetInt(memory, "rev") ?? 0;
        return BuildPayloadCore(
            resolvedProfile,
            memory,
            gear,
            handoff,
            section,
            raw,
            rawTexts,
            rev);
    }

    public static JsonObject BuildOfflinePayload(
        string profileKey,
        MemoryView view,
        IReadOnlyList<GearSlotInfo> slots,
        string gearFile,
        HandoffInfo? handoff,
        string section,
        bool raw,
        IReadOnlyDictionary<string, string>? rawTexts)
    {
        ArgumentNullException.ThrowIfNull(view);
        ArgumentNullException.ThrowIfNull(slots);
        JsonObject memory = MemoryJson.ViewJson(view);
        var gear = new JsonObject
        {
            ["slots"] = MemoryJson.GearSlotsJson(slots),
            ["gear_file"] = gearFile,
        };
        JsonNode? handoffNode = MemoryJson.HandoffJson(handoff);
        JsonObject? rawObject = null;
        if (raw && rawTexts is not null)
        {
            rawObject = new JsonObject
            {
                ["gear"] = rawTexts.TryGetValue("gear", out string? gearText) ? gearText : "",
                ["character"] = rawTexts.TryGetValue("character", out string? characterText) ? characterText : "",
                ["handoff"] = rawTexts.TryGetValue("handoff", out string? handoffText) ? handoffText : "",
            };
        }

        return BuildPayloadCore(
            profileKey,
            memory,
            gear,
            handoffNode,
            section,
            raw,
            rawObject,
            view.Rev);
    }

    public static string FormatText(JsonObject payload)
    {
        ArgumentNullException.ThrowIfNull(payload);
        var lines = new List<string>();
        string profile = payload.TryGetPropertyValue("profile", out JsonNode? profileNode)
            ? GetString(profileNode) ?? ""
            : "";
        lines.Add($"Profile: {profile}");
        if (payload.ContainsKey("rev"))
        {
            int rev = payload.TryGetPropertyValue("rev", out JsonNode? revNode)
                ? GetInt(revNode) ?? 0
                : 0;
            lines.Add($"Rev: {rev.ToString(CultureInfo.InvariantCulture)}");
        }

        if (payload.ContainsKey("memory"))
        {
            JsonObject memory = payload.TryGetPropertyValue("memory", out JsonNode? memoryNode)
                && memoryNode is JsonObject memoryObj
                    ? memoryObj
                    : new JsonObject();
            JsonObject gear = payload.TryGetPropertyValue("gear", out JsonNode? gearNode)
                && gearNode is JsonObject gearObj
                    ? gearObj
                    : new JsonObject();
            JsonNode? handoff = payload.TryGetPropertyValue("handoff", out JsonNode? handoffNode)
                ? handoffNode
                : null;
            foreach (string section in SectionsToShow)
            {
                JsonNode? value;
                if (string.Equals(section, "gear", StringComparison.Ordinal))
                {
                    value = gear;
                }
                else if (string.Equals(section, "handoff", StringComparison.Ordinal))
                {
                    value = handoff;
                }
                else
                {
                    value = memory.TryGetPropertyValue(section, out JsonNode? sectionNode)
                        ? sectionNode
                        : null;
                }

                lines.AddRange(FormatSection(section, value));
            }
        }
        else if (payload.ContainsKey("section"))
        {
            string section = payload.TryGetPropertyValue("section", out JsonNode? sectionNode)
                ? GetString(sectionNode) ?? ""
                : "";
            JsonNode? data = payload.TryGetPropertyValue("data", out JsonNode? dataNode)
                ? dataNode
                : null;
            lines.AddRange(FormatSection(section, data));
        }

        return string.Join("\n", lines) + "\n";
    }

    private static JsonObject BuildPayloadCore(
        string profileKey,
        JsonObject memory,
        JsonObject gear,
        JsonNode? handoff,
        string section,
        bool raw,
        JsonObject? rawTexts,
        int rev)
    {
        if (string.Equals(section, "all", StringComparison.Ordinal))
        {
            var payload = new JsonObject
            {
                ["ok"] = true,
                ["profile"] = profileKey,
                ["rev"] = rev,
                ["memory"] = memory.DeepClone(),
                ["gear"] = gear.DeepClone(),
                ["handoff"] = handoff?.DeepClone(),
            };
            if (raw && rawTexts is not null)
            {
                payload["raw"] = rawTexts.DeepClone();
            }

            return payload;
        }

        JsonNode? data;
        if (string.Equals(section, "gear", StringComparison.Ordinal))
        {
            data = raw && rawTexts is not null
                ? JsonValue.Create(GetString(rawTexts, "gear") ?? "")
                : gear.DeepClone();
        }
        else if (string.Equals(section, "handoff", StringComparison.Ordinal))
        {
            data = raw && rawTexts is not null
                ? JsonValue.Create(GetString(rawTexts, "handoff") ?? "")
                : handoff?.DeepClone();
        }
        else if (raw && rawTexts is not null && string.Equals(section, "character", StringComparison.Ordinal))
        {
            data = JsonValue.Create(GetString(rawTexts, "character") ?? "");
        }
        else
        {
            data = memory.TryGetPropertyValue(section, out JsonNode? value)
                ? value?.DeepClone()
                : null;
        }

        return new JsonObject
        {
            ["ok"] = true,
            ["profile"] = profileKey,
            ["rev"] = rev,
            ["section"] = section,
            ["data"] = data,
        };
    }

    private static List<string> FormatSection(string section, JsonNode? value)
    {
        var lines = new List<string> { $"[{section}]" };
        if (value is null)
        {
            lines.Add("(none)");
            return lines;
        }

        if (string.Equals(section, "gear", StringComparison.Ordinal))
        {
            if (value is JsonValue gearValue && gearValue.TryGetValue<string>(out string? gearText))
            {
                AddRawLines(lines, gearText, "(empty)");
                return lines;
            }

            if (value is JsonObject gearObj)
            {
                JsonArray? slots = gearObj.TryGetPropertyValue("slots", out JsonNode? slotsNode)
                    ? slotsNode as JsonArray
                    : null;
                var occupied = new List<JsonObject>();
                if (slots is not null)
                {
                    foreach (JsonNode? item in slots)
                    {
                        if (item is JsonObject slotObj && IsTrue(slotObj, "occupied"))
                        {
                            occupied.Add(slotObj);
                        }
                    }
                }

                if (occupied.Count == 0)
                {
                    lines.Add("(none equipped)");
                    return lines;
                }

                foreach (JsonObject slot in occupied)
                {
                    string name = FirstNonEmpty(
                        GetString(slot, "name"),
                        GetString(slot, "base_type"),
                        GetString(slot, "item_class")) ?? "item";
                    lines.Add($"{GetString(slot, "slot") ?? ""}: {name}");
                }

                return lines;
            }
        }
        else if (string.Equals(section, "character", StringComparison.Ordinal))
        {
            if (value is JsonValue characterValue && characterValue.TryGetValue<string>(out string? characterText))
            {
                AddRawLines(lines, characterText, "(empty)");
                return lines;
            }

            if (value is JsonObject character)
            {
                var parts = new List<string>();
                AddIfNotEmpty(parts, GetString(character, "name"));
                AddIfNotEmpty(parts, GetString(character, "char_class"));
                AddIfNotEmpty(parts, GetString(character, "ascendancy"));
                if (character.TryGetPropertyValue("level", out JsonNode? levelNode) && levelNode is not null)
                {
                    int? level = GetInt(levelNode);
                    if (level is int levelValue)
                    {
                        parts.Add($"level {levelValue.ToString(CultureInfo.InvariantCulture)}");
                    }
                    else
                    {
                        parts.Add($"level {NodeText(levelNode)}");
                    }
                }

                AddIfNotEmpty(parts, GetString(character, "league"));
                AddIfNotEmpty(parts, GetString(character, "summary"));
                lines.Add(parts.Count > 0 ? string.Join(", ", parts) : "(empty)");
                return lines;
            }
        }
        else if (string.Equals(section, "skills", StringComparison.Ordinal) && value is JsonArray skills)
        {
            if (skills.Count == 0)
            {
                lines.Add("(none)");
                return lines;
            }

            foreach (JsonNode? item in skills)
            {
                if (item is not JsonObject skill)
                {
                    continue;
                }

                var supportNames = new List<string>();
                if (skill.TryGetPropertyValue("supports", out JsonNode? supportsNode)
                    && supportsNode is JsonArray supports)
                {
                    foreach (JsonNode? support in supports)
                    {
                        supportNames.Add(NodeText(support));
                    }
                }

                string supportsText = string.Join(", ", supportNames);
                string detail = "";
                if (skill.TryGetPropertyValue("level", out JsonNode? levelNode) && levelNode is not null)
                {
                    int? level = GetInt(levelNode);
                    detail = level is int levelValue
                        ? $" L{levelValue.ToString(CultureInfo.InvariantCulture)}"
                        : $" L{NodeText(levelNode)}";
                }

                string suffix = supportNames.Count > 0 ? $" ({supportsText})" : "";
                lines.Add($"{GetString(skill, "name") ?? ""}{detail}{suffix}");
            }

            return lines;
        }
        else if (string.Equals(section, "passives", StringComparison.Ordinal) && value is JsonObject passives)
        {
            bool emitted = false;
            foreach (string key in new[] { "keystones", "notables", "ascendancy" })
            {
                var names = new List<string>();
                if (passives.TryGetPropertyValue(key, out JsonNode? nodesNode)
                    && nodesNode is JsonArray nodes)
                {
                    foreach (JsonNode? node in nodes)
                    {
                        if (node is JsonObject nodeObj)
                        {
                            names.Add(GetString(nodeObj, "name") ?? "");
                        }
                        else
                        {
                            names.Add(NodeText(node));
                        }
                    }
                }

                if (names.Count > 0)
                {
                    emitted = true;
                    lines.Add($"{key}: {string.Join(", ", names)}");
                }
            }

            if (passives.TryGetPropertyValue("points_total", out JsonNode? pointsNode) && pointsNode is not null)
            {
                emitted = true;
                int? points = GetInt(pointsNode);
                lines.Add($"points_total: {(points is int pointsValue ? pointsValue.ToString(CultureInfo.InvariantCulture) : NodeText(pointsNode))}");
            }

            if (!emitted)
            {
                lines.Add("(none)");
            }

            return lines;
        }
        else if (string.Equals(section, "loadout", StringComparison.Ordinal) && value is JsonArray loadout)
        {
            if (loadout.Count == 0)
            {
                lines.Add("(none)");
                return lines;
            }

            foreach (JsonNode? item in loadout)
            {
                if (item is not JsonObject entry)
                {
                    continue;
                }

                lines.Add($"{GetString(entry, "label") ?? ""}: {GetString(entry, "value") ?? ""}");
            }

            return lines;
        }
        else if (string.Equals(section, "goals", StringComparison.Ordinal) && value is JsonArray goals)
        {
            if (goals.Count == 0)
            {
                lines.Add("(none)");
                return lines;
            }

            foreach (JsonNode? item in goals)
            {
                if (item is not JsonObject goal)
                {
                    continue;
                }

                string mark = IsTrue(goal, "done") ? "x" : " ";
                lines.Add($"[{mark}] {GetString(goal, "text") ?? ""}");
            }

            return lines;
        }
        else if (string.Equals(section, "notes", StringComparison.Ordinal) && value is JsonArray notes)
        {
            if (notes.Count == 0)
            {
                lines.Add("(none)");
                return lines;
            }

            foreach (JsonNode? item in notes)
            {
                if (item is JsonObject note)
                {
                    lines.Add(GetString(note, "text") ?? "");
                }
            }

            return lines;
        }
        else if (string.Equals(section, "player_profile", StringComparison.Ordinal)
            && value is JsonArray profileBullets)
        {
            if (profileBullets.Count == 0)
            {
                lines.Add("(none)");
                return lines;
            }

            lines.Add("Player Profile:");
            foreach (JsonNode? item in profileBullets)
            {
                lines.Add("- " + NodeText(item));
            }

            return lines;
        }
        else if (string.Equals(section, "handoff", StringComparison.Ordinal))
        {
            if (value is JsonValue handoffValue && handoffValue.TryGetValue<string>(out string? handoffText))
            {
                AddRawLines(lines, handoffText, "(none)");
                return lines;
            }

            if (value is JsonObject handoff)
            {
                bool emitted = false;
                foreach (string key in new[]
                         {
                             "current_goal", "recent_decisions", "open_questions", "active_warnings",
                         })
                {
                    if (handoff.TryGetPropertyValue(key, out JsonNode? itemsNode)
                        && itemsNode is JsonArray items
                        && items.Count > 0)
                    {
                        emitted = true;
                        foreach (JsonNode? item in items)
                        {
                            lines.Add($"{key}: {NodeText(item)}");
                        }
                    }
                }

                if (!emitted)
                {
                    lines.Add("(none)");
                }

                if (IsTrue(handoff, "stale"))
                {
                    lines.Add("stale: true");
                }

                return lines;
            }
        }

        lines.Add(value.ToJsonString(MemoryJson.CompactOptions));
        return lines;
    }

    private static void AddRawLines(List<string> lines, string text, string emptyMarker)
    {
        if (text.Length == 0)
        {
            lines.Add(emptyMarker);
            return;
        }

        string stripped = text.TrimEnd('\n');
        lines.AddRange(SplitLines(stripped));
    }

    private static IEnumerable<string> SplitLines(string text)
    {
        var lines = new List<string>();
        if (text.Length == 0)
        {
            return lines;
        }

        var current = new StringBuilder();
        for (int index = 0; index < text.Length; index++)
        {
            char ch = text[index];
            if (ch == '\r')
            {
                lines.Add(current.ToString());
                current.Clear();
                if (index + 1 < text.Length && text[index + 1] == '\n')
                {
                    index++;
                }
            }
            else if (ch == '\n')
            {
                lines.Add(current.ToString());
                current.Clear();
            }
            else
            {
                current.Append(ch);
            }
        }

        lines.Add(current.ToString());
        return lines;
    }

    private static void AddIfNotEmpty(List<string> parts, string? value)
    {
        if (!string.IsNullOrEmpty(value))
        {
            parts.Add(value);
        }
    }

    private static string? FirstNonEmpty(params string?[] values)
    {
        foreach (string? value in values)
        {
            if (!string.IsNullOrEmpty(value))
            {
                return value;
            }
        }

        return null;
    }

    private static string? GetString(JsonObject obj, string name)
    {
        if (obj.TryGetPropertyValue(name, out JsonNode? node) && node is JsonValue value
            && value.TryGetValue<string>(out string? text))
        {
            return text;
        }

        return null;
    }

    private static string? GetString(JsonNode? node) =>
        node is JsonValue value && value.TryGetValue<string>(out string? text) ? text : null;

    private static string NodeText(JsonNode? node) =>
        node is null ? "" : GetString(node) ?? node.ToJsonString(MemoryJson.CompactOptions);

    private static bool IsTrue(JsonObject obj, string name) =>
        obj.TryGetPropertyValue(name, out JsonNode? node)
        && node is JsonValue value
        && value.TryGetValue<bool>(out bool parsed)
        && parsed;

    private static int? GetInt(JsonObject obj, string name) =>
        obj.TryGetPropertyValue(name, out JsonNode? node) ? GetInt(node) : null;

    private static int? GetInt(JsonNode? node)
    {
        if (node is not JsonValue value)
        {
            return null;
        }

        if (value.TryGetValue<int>(out int intValue))
        {
            return intValue;
        }

        if (value.TryGetValue<long>(out long longValue)
            && longValue is >= int.MinValue and <= int.MaxValue)
        {
            return (int)longValue;
        }

        return null;
    }
}
