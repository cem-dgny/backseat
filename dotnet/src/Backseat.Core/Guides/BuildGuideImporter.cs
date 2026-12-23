using System.Globalization;
using System.Text.Json;
using System.Text.RegularExpressions;
using Backseat.Core.Contracts;

namespace Backseat.Core.Guides;

public sealed record GuideImport
{
    public string Markdown { get; init; } = "";

    public string InferredName { get; init; } = "";

    public string InferredSource { get; init; } = "";
}

/// <summary>
/// Combines pasted Markdown and uploaded files, rendering Mobalytics-style build JSON to
/// Markdown with parity to <c>game_copilot.ui.guides.import_guide_inputs</c>.
/// </summary>
public static partial class BuildGuideImporter
{
    private static readonly HashSet<string> BuildStructKeys = new(StringComparer.Ordinal)
    {
        "skills",
        "skillgroups",
        "gemgroups",
        "gems",
        "skillprogression",
        "passives",
        "passivectree",
        "passivenodes",
        "passiveskills",
        "passivetree",
        "passive_skills",
        "skilltree",
        "tree",
        "equipment",
        "gear",
        "items",
        "inventory",
        "inventoryslots",
        "gearslots",
        "itemsets",
        "notables",
        "keystones",
    };

    private static readonly HashSet<string> BuildMetaKeys = new(StringComparer.Ordinal)
    {
        "name",
        "title",
        "buildname",
        "guidename",
        "ascendancy",
        "class",
        "characterclass",
        "classes",
        "author",
        "link",
        "url",
        "description",
        "variant",
        "acts",
        "level",
        "league",
    };

    public static GuideImport Import(
        string? content,
        IReadOnlyList<GuideFilePayload>? files,
        GameProfile profile)
    {
        ArgumentNullException.ThrowIfNull(profile);

        var pieces = new List<(string FileName, string Raw)>();
        if (content is not null && !string.IsNullOrWhiteSpace(content))
        {
            pieces.Add(("", content));
        }

        var fileNames = new List<string>();
        if (files is not null)
        {
            foreach (GuideFilePayload entry in files)
            {
                string name = (entry.Name ?? "").Trim();
                if (name.Length > 0)
                {
                    fileNames.Add(name);
                }

                string fileContent = entry.Content ?? "";
                if (!string.IsNullOrWhiteSpace(fileContent))
                {
                    pieces.Add((name, fileContent));
                }
            }
        }

        var markdownParts = new List<string>();
        string inferredName = "";
        foreach ((string _, string raw) in pieces)
        {
            (string Markdown, string Name)? parsed = ParseBuildJsonMarkdown(raw);
            if (parsed is not null)
            {
                markdownParts.Add(parsed.Value.Markdown);
                if (inferredName.Length == 0 && parsed.Value.Name.Length > 0)
                {
                    inferredName = parsed.Value.Name;
                }
            }
            else
            {
                markdownParts.Add(raw.Replace("\r\n", "\n", StringComparison.Ordinal)
                    .Replace("\r", "\n", StringComparison.Ordinal)
                    .Trim());
                if (inferredName.Length == 0)
                {
                    string fromMarkdown = GuidePrompts.NameFromMarkdown(raw);
                    if (fromMarkdown.Length > 0)
                    {
                        inferredName = fromMarkdown;
                    }
                }
            }
        }

        if (inferredName.Length == 0 && fileNames.Count > 0)
        {
            string stem = FileStem(fileNames[0]);
            if (stem.Length > 0)
            {
                inferredName = HumanizeIdentifier(stem);
            }
        }

        if (inferredName.Length == 0)
        {
            inferredName = $"{profile.DisplayName} Guide";
        }

        string combined = string.Join(
                "\n\n",
                markdownParts.Where(part => !string.IsNullOrWhiteSpace(part)))
            .Trim();
        string inferredSource = fileNames.Count > 0 ? string.Join(", ", fileNames) : "";

        return new GuideImport
        {
            Markdown = combined,
            InferredName = inferredName,
            InferredSource = inferredSource,
        };
    }

    public static (string Markdown, string Name)? ParseBuildJsonMarkdown(string text)
    {
        string stripped = text.TrimStart('\uFEFF').Trim();
        if (stripped.Length == 0 || (stripped[0] != '{' && stripped[0] != '['))
        {
            return null;
        }

        JsonDocument document;
        try
        {
            document = JsonDocument.Parse(stripped);
        }
        catch (JsonException)
        {
            return null;
        }

        using (document)
        {
            List<JsonElement> builds = CollectBuildObjects(document.RootElement);
            if (builds.Count == 0)
            {
                return null;
            }

            var rendered = new List<string>();
            string primaryName = "";
            foreach (JsonElement build in builds)
            {
                if (primaryName.Length == 0)
                {
                    primaryName = ExtractBuildName(build);
                }

                rendered.Add(FormatSingleBuild(build));
            }

            return (string.Join("\n\n", rendered), primaryName);
        }
    }

    private static string FileStem(string fileName)
    {
        string normalized = fileName.Replace('\\', '/');
        int slash = normalized.LastIndexOf('/');
        if (slash >= 0)
        {
            normalized = normalized[(slash + 1)..];
        }

        int dot = normalized.LastIndexOf('.');
        string stem = dot > 0 ? normalized[..dot] : normalized;
        return stem.Trim();
    }

    private static string NormKey(string key)
    {
        return NonAlphanumericRegex().Replace(key.ToLowerInvariant(), "");
    }

    private static JsonElement? Lookup(JsonElement? mapping, params string[] names)
    {
        if (mapping is null || mapping.Value.ValueKind != JsonValueKind.Object)
        {
            return null;
        }

        var targets = new HashSet<string>(StringComparer.Ordinal);
        foreach (string name in names)
        {
            targets.Add(NormKey(name));
        }

        foreach (JsonProperty property in mapping.Value.EnumerateObject())
        {
            if (targets.Contains(NormKey(property.Name)))
            {
                return property.Value.ValueKind == JsonValueKind.Null ? null : property.Value;
            }
        }

        return null;
    }

    private static JsonElement? LookupFirst(JsonElement? mapping, params string[] names)
    {
        if (mapping is null || mapping.Value.ValueKind != JsonValueKind.Object)
        {
            return null;
        }

        foreach (string name in names)
        {
            JsonElement? value = Lookup(mapping, name);
            if (value is not null && !IsEmptyValue(value.Value))
            {
                return value;
            }
        }

        return null;
    }

    private static bool IsEmptyValue(JsonElement value)
    {
        return value.ValueKind switch
        {
            JsonValueKind.Null or JsonValueKind.Undefined => true,
            JsonValueKind.String => value.GetString() is { Length: 0 },
            JsonValueKind.Array => value.GetArrayLength() == 0,
            JsonValueKind.Object => !value.EnumerateObject().Any(),
            _ => false,
        };
    }

    private static bool IsTruthy(JsonElement? value)
    {
        if (value is null)
        {
            return false;
        }

        return value.Value.ValueKind switch
        {
            JsonValueKind.Null or JsonValueKind.Undefined => false,
            JsonValueKind.True => true,
            JsonValueKind.False => false,
            JsonValueKind.String => value.Value.GetString() is { Length: > 0 },
            JsonValueKind.Number => value.Value.GetDouble() != 0,
            JsonValueKind.Array => value.Value.GetArrayLength() > 0,
            JsonValueKind.Object => value.Value.EnumerateObject().Any(),
            _ => false,
        };
    }

    private static string ToPythonString(JsonElement? value)
    {
        if (value is null)
        {
            return "None";
        }

        return value.Value.ValueKind switch
        {
            JsonValueKind.String => value.Value.GetString() ?? "",
            JsonValueKind.Number => value.Value.GetRawText(),
            JsonValueKind.True => "True",
            JsonValueKind.False => "False",
            JsonValueKind.Null or JsonValueKind.Undefined => "None",
            _ => value.Value.GetRawText(),
        };
    }

    private static string StripGameMarkup(string text)
    {
        if (!GameMarkupRegex().IsMatch(text))
        {
            return text;
        }

        string cleaned = GameMarkupRegex().Replace(text, "");
        return cleaned.Replace("{", "", StringComparison.Ordinal)
            .Replace("}", "", StringComparison.Ordinal);
    }

    private static string CleanInline(string text)
    {
        string cleaned = StripGameMarkup(text);
        return WhitespaceRegex().Replace(cleaned, " ").Trim();
    }

    private static string HumanizeIdentifier(string value)
    {
        string text = CleanInline(value);
        int slash = text.LastIndexOf('/');
        if (slash >= 0)
        {
            text = text[(slash + 1)..];
        }

        text = text.Replace("_", " ", StringComparison.Ordinal);
        text = CamelSplitRegex().Replace(text, " ");
        return WhitespaceRegex().Replace(text, " ").Trim();
    }

    private static string DisplayValue(JsonElement? value, bool humanizeStrings = false)
    {
        if (value is null)
        {
            return "";
        }

        JsonElement element = value.Value;
        switch (element.ValueKind)
        {
            case JsonValueKind.Null:
            case JsonValueKind.Undefined:
                return "";
            case JsonValueKind.True:
                return "yes";
            case JsonValueKind.False:
                return "no";
            case JsonValueKind.Number:
                return element.GetRawText();
            case JsonValueKind.String:
                string text = humanizeStrings
                    ? HumanizeIdentifier(element.GetString() ?? "")
                    : CleanInline(element.GetString() ?? "");
                return text.Trim();
            case JsonValueKind.Array:
                var parts = new List<string>();
                foreach (JsonElement item in element.EnumerateArray())
                {
                    string part = DisplayValue(item, humanizeStrings);
                    if (part.Length > 0)
                    {
                        parts.Add(part);
                    }
                }

                return string.Join(", ", parts);
            case JsonValueKind.Object:
                foreach (string name in new[]
                {
                    "name",
                    "displayName",
                    "display_name",
                    "title",
                    "label",
                    "gemName",
                    "gem_name",
                    "gem",
                    "skillName",
                    "skill_name",
                    "skill",
                    "supportName",
                    "support_name",
                    "supportGem",
                    "support_gem",
                    "itemName",
                    "item_name",
                    "uniqueName",
                    "unique_name",
                    "baseType",
                    "base_type",
                    "text",
                    "id",
                    "slug",
                })
                {
                    JsonElement? found = Lookup(element, name);
                    if (found is not null
                        && found.Value.ValueKind == JsonValueKind.String
                        && !string.IsNullOrWhiteSpace(found.Value.GetString()))
                    {
                        bool humanize = name is "id" or "slug";
                        return DisplayValue(found, humanize);
                    }
                }

                foreach (JsonProperty property in element.EnumerateObject())
                {
                    if (property.Value.ValueKind == JsonValueKind.String
                        && !string.IsNullOrWhiteSpace(property.Value.GetString()))
                    {
                        return DisplayValue(property.Value);
                    }
                }

                return "";
            default:
                return element.GetRawText().Trim();
        }
    }

    private static string DisplayNameFromDict(JsonElement? mapping)
    {
        JsonElement? found = LookupFirst(
            mapping,
            "name",
            "displayName",
            "display_name",
            "title",
            "label",
            "gemName",
            "gem_name",
            "gem",
            "skillName",
            "skill_name",
            "skill",
            "supportName",
            "support_name",
            "supportGem",
            "support_gem",
            "itemName",
            "item_name",
            "uniqueName",
            "unique_name",
            "baseType",
            "base_type",
            "type",
            "text");
        if (found is not null)
        {
            return DisplayValue(found);
        }

        JsonElement? identifier = LookupFirst(mapping, "id", "slug", "key");
        if (identifier is not null)
        {
            return DisplayValue(identifier, humanizeStrings: true);
        }

        return "";
    }

    private static bool TryPythonInt(JsonElement? value, out long result)
    {
        result = 0;
        if (value is null)
        {
            return false;
        }

        switch (value.Value.ValueKind)
        {
            case JsonValueKind.Number:
                double number = value.Value.GetDouble();
                if (double.IsNaN(number) || double.IsInfinity(number)
                    || number > long.MaxValue || number < long.MinValue)
                {
                    return false;
                }

                result = (long)Math.Truncate(number);
                return true;
            case JsonValueKind.String:
                string? text = value.Value.GetString()?.Trim();
                return text is not null && long.TryParse(
                    text,
                    NumberStyles.Integer,
                    CultureInfo.InvariantCulture,
                    out result);
            case JsonValueKind.True:
                result = 1;
                return true;
            case JsonValueKind.False:
                result = 0;
                return true;
            default:
                return false;
        }
    }

    private static string FormatLevel(JsonElement? value)
    {
        if (value is null)
        {
            return "";
        }

        JsonElement element = value.Value;
        if (element.ValueKind == JsonValueKind.String && (element.GetString() ?? "").Length == 0)
        {
            return "";
        }

        switch (element.ValueKind)
        {
            case JsonValueKind.Null:
            case JsonValueKind.Undefined:
            case JsonValueKind.True:
            case JsonValueKind.False:
                return "";
            case JsonValueKind.Number:
                if (TryPythonInt(element, out long number))
                {
                    return $"lvl {number.ToString(CultureInfo.InvariantCulture)}";
                }

                return "";
            case JsonValueKind.Object:
                JsonElement? low = LookupFirst(element, "min", "from", "start", "low");
                JsonElement? high = LookupFirst(element, "max", "to", "end", "high");
                if (low is null && high is null)
                {
                    return DisplayValue(element);
                }

                return FormatLevelRange(low, high);
            case JsonValueKind.Array:
                int length = element.GetArrayLength();
                if (length == 0)
                {
                    return "";
                }

                if (length == 1)
                {
                    return FormatLevel(element[0]);
                }

                return FormatLevelRange(element[0], element[1]);
            default:
                string text = CleanInline(ToPythonString(element));
                if (text.Length == 0)
                {
                    return "";
                }

                if (text.Contains("lvl", StringComparison.OrdinalIgnoreCase)
                    || text.Contains("level", StringComparison.OrdinalIgnoreCase))
                {
                    return text;
                }

                return "lvl " + text;
        }
    }

    private static string FormatLevelRange(JsonElement? low, JsonElement? high)
    {
        if (TryPythonInt(low, out long lowInt) && TryPythonInt(high, out long highInt))
        {
            if (lowInt <= 0 && highInt >= 100)
            {
                return "";
            }

            if (highInt >= 99)
            {
                return $"lvl {lowInt.ToString(CultureInfo.InvariantCulture)}+";
            }

            if (lowInt == highInt)
            {
                return $"lvl {lowInt.ToString(CultureInfo.InvariantCulture)}";
            }

            return $"lvl {lowInt.ToString(CultureInfo.InvariantCulture)}-{highInt.ToString(CultureInfo.InvariantCulture)}";
        }

        return "lvl " + CleanInline(ToPythonString(low)) + " to " + CleanInline(ToPythonString(high));
    }

    private static string FormatSupports(JsonElement? value)
    {
        if (value is null)
        {
            return "";
        }

        JsonElement element = value.Value;
        if (element.ValueKind == JsonValueKind.Null || element.ValueKind == JsonValueKind.Undefined)
        {
            return "";
        }

        if (element.ValueKind == JsonValueKind.String)
        {
            string raw = element.GetString() ?? "";
            return raw.Length == 0 ? "" : CleanInline(raw);
        }

        if (element.ValueKind == JsonValueKind.Object)
        {
            if (Lookup(element, "name") is not null
                || Lookup(element, "gemName") is not null
                || Lookup(element, "skillName") is not null
                || Lookup(element, "supportName") is not null
                || Lookup(element, "id") is not null)
            {
                return DisplayNameFromDict(element);
            }

            var parts = new List<string>();
            foreach (JsonProperty property in element.EnumerateObject())
            {
                string label = HumanizeIdentifier(property.Name);
                if (property.Value.ValueKind == JsonValueKind.True)
                {
                    parts.Add(label);
                }
                else if (property.Value.ValueKind == JsonValueKind.False)
                {
                    // Mirrors Python: false booleans are skipped.
                    continue;
                }
                else
                {
                    string display = DisplayValue(property.Value);
                    parts.Add(display.Length > 0 ? $"{label}: {display}" : label);
                }
            }

            return string.Join(", ", parts);
        }

        if (element.ValueKind == JsonValueKind.Array)
        {
            var parts = new List<string>();
            foreach (JsonElement item in element.EnumerateArray())
            {
                string display = item.ValueKind == JsonValueKind.Object
                    ? DisplayNameFromDict(item)
                    : DisplayValue(item, humanizeStrings: true);
                if (display.Length > 0)
                {
                    parts.Add(display);
                }
            }

            return string.Join(", ", parts);
        }

        return DisplayValue(element);
    }

    private static (string Name, string Supports, string Level, string Notes)? SkillParts(JsonElement? item)
    {
        if (item is null)
        {
            return null;
        }

        if (item.Value.ValueKind == JsonValueKind.String)
        {
            return (HumanizeIdentifier(item.Value.GetString() ?? ""), "", "", "");
        }

        if (item.Value.ValueKind != JsonValueKind.Object)
        {
            return null;
        }

        string name = DisplayNameFromDict(item);
        JsonElement? supports = LookupFirst(
            item,
            "supports",
            "supportSkills",
            "support_skills",
            "supportGems",
            "support_gems",
            "supportList",
            "support_list",
            "linkedSupports",
            "linked_supports",
            "support");
        JsonElement? level = LookupFirst(
            item,
            "levelInterval",
            "level_interval",
            "level",
            "levels",
            "levelRange",
            "level_range",
            "tier",
            "minLevel",
            "min_level",
            "requiredLevel",
            "required_level",
            "lvl");
        JsonElement? notes = LookupFirst(
            item,
            "additionalText",
            "additional_text",
            "notes",
            "note",
            "description",
            "effect");

        return (
            name,
            FormatSupports(supports),
            FormatLevel(level),
            notes is not null ? DisplayValue(notes) : "");
    }

    private static string SkillLine((string Name, string Supports, string Level, string Notes) parts, string indent)
    {
        string name = parts.Name.Length > 0 ? parts.Name : "Skill";
        string line = $"{indent}- **{name}**";
        if (parts.Level.Length > 0)
        {
            line += $" ({parts.Level})";
        }

        if (parts.Supports.Length > 0)
        {
            line += $": {parts.Supports}";
        }

        if (parts.Notes.Length > 0)
        {
            line += $" - {parts.Notes}";
        }

        return line;
    }

    private static void RenderSkillEntry(
        JsonElement? value,
        List<string> lines,
        string indent = "",
        string? mappingKey = null)
    {
        if (value is null)
        {
            return;
        }

        JsonElement element = value.Value;
        if (element.ValueKind == JsonValueKind.Null || element.ValueKind == JsonValueKind.Undefined)
        {
            return;
        }

        if (element.ValueKind == JsonValueKind.String)
        {
            string raw = element.GetString() ?? "";
            if (mappingKey is not null)
            {
                lines.Add(SkillLine(
                    (HumanizeIdentifier(mappingKey), FormatSupports(element), "", ""),
                    indent));
            }
            else
            {
                lines.Add(SkillLine((HumanizeIdentifier(raw), "", "", ""), indent));
            }

            return;
        }

        if (element.ValueKind == JsonValueKind.Array)
        {
            if (mappingKey is not null)
            {
                lines.Add(SkillLine(
                    (HumanizeIdentifier(mappingKey), FormatSupports(element), "", ""),
                    indent));
                return;
            }

            foreach (JsonElement item in element.EnumerateArray())
            {
                RenderSkillEntry(item, lines, indent);
            }

            return;
        }

        if (element.ValueKind != JsonValueKind.Object)
        {
            return;
        }

        JsonElement? child = LookupFirst(
            element,
            "skills",
            "gems",
            "activeSkills",
            "active_skills",
            "groups",
            "entries",
            "items");
        if (child is not null
            && child.Value.ValueKind is JsonValueKind.Array or JsonValueKind.Object)
        {
            JsonElement? groupName = LookupFirst(
                element,
                "name",
                "title",
                "label",
                "phase",
                "act",
                "variant",
                "stage");
            if (groupName is not null)
            {
                lines.Add($"{indent}- **{DisplayValue(groupName)}**");
                RenderSkillEntry(child, lines, indent + "  ");
            }
            else
            {
                RenderSkillEntry(child, lines, indent);
            }

            return;
        }

        (string Name, string Supports, string Level, string Notes)? parts = SkillParts(element);
        if (parts is not null
            && (parts.Value.Name.Length > 0
                || parts.Value.Supports.Length > 0
                || parts.Value.Level.Length > 0
                || parts.Value.Notes.Length > 0))
        {
            (string Name, string Supports, string Level, string Notes) resolved = parts.Value;
            if (resolved.Name.Length == 0 && mappingKey is not null)
            {
                resolved.Name = HumanizeIdentifier(mappingKey);
            }

            lines.Add(SkillLine(resolved, indent));
            return;
        }

        if (mappingKey is not null)
        {
            lines.Add(SkillLine(
                (HumanizeIdentifier(mappingKey), FormatSupports(element), "", ""),
                indent));
            return;
        }

        foreach (JsonProperty property in element.EnumerateObject())
        {
            RenderSkillEntry(property.Value, lines, indent, property.Name);
        }
    }

    private static List<string> FormatSkillSection(JsonElement build)
    {
        JsonElement? data = LookupFirst(
            build,
            "skillGroups",
            "skill_groups",
            "gemGroups",
            "gem_groups",
            "skills",
            "gems",
            "skillProgression",
            "skill_progression",
            "activeSkills",
            "active_skills");
        if (data is null)
        {
            return [];
        }

        var lines = new List<string>();
        RenderSkillEntry(data, lines);
        return lines;
    }

    private static void RenderPassiveEntry(JsonElement? value, List<string> lines, string? hint = null)
    {
        if (value is null)
        {
            lines.Add("- ");
            return;
        }

        JsonElement element = value.Value;
        if (element.ValueKind == JsonValueKind.Null || element.ValueKind == JsonValueKind.Undefined)
        {
            lines.Add("- ");
            return;
        }

        if (element.ValueKind == JsonValueKind.String)
        {
            string name = HumanizeIdentifier(hint ?? element.GetString() ?? "");
            lines.Add($"- **{name}**");
            return;
        }

        if (element.ValueKind == JsonValueKind.Array)
        {
            foreach (JsonElement item in element.EnumerateArray())
            {
                RenderPassiveEntry(item, lines, hint);
            }

            return;
        }

        if (element.ValueKind == JsonValueKind.Object)
        {
            JsonElement? sub = LookupFirst(
                element,
                "nodes",
                "allocated",
                "passives",
                "clusters",
                "notables",
                "keystones",
                "ascendancy",
                "ascendancyNodes",
                "ascendancy_nodes");
            if (sub is not null
                && sub.Value.ValueKind is JsonValueKind.Array or JsonValueKind.Object)
            {
                JsonElement? groupName = LookupFirst(element, "name", "title", "label", "group");
                if (groupName is not null)
                {
                    lines.Add($"- **{DisplayValue(groupName)}:**");
                    if (sub.Value.ValueKind == JsonValueKind.Array)
                    {
                        foreach (JsonElement item in sub.Value.EnumerateArray())
                        {
                            RenderPassiveEntry(item, lines);
                        }
                    }
                    else
                    {
                        foreach (JsonProperty property in sub.Value.EnumerateObject())
                        {
                            RenderPassiveEntry(property.Value, lines, property.Name);
                        }
                    }
                }
                else if (sub.Value.ValueKind == JsonValueKind.Object)
                {
                    foreach (JsonProperty property in sub.Value.EnumerateObject())
                    {
                        RenderPassiveEntry(property.Value, lines, property.Name);
                    }
                }
                else
                {
                    foreach (JsonElement item in sub.Value.EnumerateArray())
                    {
                        RenderPassiveEntry(item, lines);
                    }
                }

                return;
            }

            string nameShort = DisplayNameFromDict(element);
            string passiveName = nameShort.Length > 0
                ? nameShort
                : HumanizeIdentifier(hint ?? "");
            JsonElement? notes = LookupFirst(
                element,
                "additionalText",
                "additional_text",
                "description",
                "notes");
            JsonElement? level = LookupFirst(
                element,
                "levelInterval",
                "level_interval",
                "level",
                "levels",
                "tier",
                "minLevel",
                "min_level",
                "requiredLevel",
                "required_level");
            JsonElement? weaponSet = LookupFirst(element, "weaponSet", "weapon_set", "weapon");

            var suffixes = new List<string>();
            string levelText = FormatLevel(level);
            if (levelText.Length > 0)
            {
                suffixes.Add(levelText);
            }

            if (weaponSet is not null
                && weaponSet.Value.ValueKind is not (JsonValueKind.True or JsonValueKind.False))
            {
                suffixes.Add($"weapon set {DisplayValue(weaponSet)}");
            }

            string line = $"- **{(passiveName.Length > 0 ? passiveName : "Passive")}**";
            if (suffixes.Count > 0)
            {
                line += $" ({string.Join(", ", suffixes)})";
            }

            string noteText = notes is not null ? DisplayValue(notes) : "";
            if (noteText.Length > 0)
            {
                line += $" - {noteText}";
            }

            lines.Add(line);
            return;
        }

        lines.Add($"- {DisplayValue(element)}");
    }

    private static List<string> FormatPassiveSection(JsonElement build)
    {
        JsonElement? data = LookupFirst(
            build,
            "passives",
            "passiveTree",
            "passive_tree",
            "passiveNodes",
            "passive_nodes",
            "passiveSkills",
            "passive_skills",
            "skillTree",
            "skill_tree",
            "tree",
            "notables",
            "keystones");
        if (data is null)
        {
            return [];
        }

        var lines = new List<string>();
        if (data.Value.ValueKind == JsonValueKind.Object)
        {
            string[] subKeys =
            [
                "nodes",
                "allocated",
                "passives",
                "clusters",
                "notables",
                "keystones",
                "ascendancy",
                "ascendancyNodes",
                "ascendancy_nodes",
            ];
            bool foundSub = false;
            foreach (string subKey in subKeys)
            {
                JsonElement? sub = Lookup(data, subKey);
                if (sub is null)
                {
                    continue;
                }

                if (sub.Value.ValueKind == JsonValueKind.Array && sub.Value.GetArrayLength() == 0)
                {
                    continue;
                }

                if (sub.Value.ValueKind == JsonValueKind.Object && !sub.Value.EnumerateObject().Any())
                {
                    continue;
                }

                foundSub = true;
                string label = HumanizeIdentifier(subKey);
                if (sub.Value.ValueKind == JsonValueKind.Object)
                {
                    lines.Add($"- **{label}:**");
                    foreach (JsonProperty property in sub.Value.EnumerateObject())
                    {
                        RenderPassiveEntry(property.Value, lines, property.Name);
                    }
                }
                else if (sub.Value.ValueKind == JsonValueKind.Array)
                {
                    lines.Add($"- **{label}:**");
                    foreach (JsonElement item in sub.Value.EnumerateArray())
                    {
                        RenderPassiveEntry(item, lines);
                    }
                }
                else
                {
                    lines.Add($"- **{label}:** {DisplayValue(sub)}");
                }
            }

            if (!foundSub)
            {
                string single = DisplayNameFromDict(data);
                if (single.Length > 0 && LookupFirst(data, "id", "slug") is not null)
                {
                    RenderPassiveEntry(data, lines);
                }
                else
                {
                    foreach (JsonProperty property in data.Value.EnumerateObject())
                    {
                        if (NormKey(property.Name) is "name" or "title" or "label" or "description"
                            or "weaponset" or "levelinterval")
                        {
                            continue;
                        }

                        RenderPassiveEntry(property.Value, lines, property.Name);
                    }
                }
            }
        }
        else
        {
            RenderPassiveEntry(data, lines);
        }

        return lines;
    }

    private static List<string> GearDetailLines(JsonElement? value, string indent)
    {
        var lines = new List<string>();
        if (value is null)
        {
            return lines;
        }

        JsonElement element = value.Value;
        if (element.ValueKind == JsonValueKind.Null || element.ValueKind == JsonValueKind.Undefined)
        {
            return lines;
        }

        if (element.ValueKind == JsonValueKind.String)
        {
            string cleaned = StripGameMarkup(element.GetString() ?? "");
            string normalized = cleaned.Replace("\r\n", "\n", StringComparison.Ordinal)
                .Replace("\r", "\n", StringComparison.Ordinal);
            foreach (string rawLine in normalized.Split('\n'))
            {
                string text = CleanInline(rawLine);
                if (text.Length > 0)
                {
                    lines.Add($"{indent}- {text}");
                }
            }

            return lines;
        }

        if (element.ValueKind == JsonValueKind.Array)
        {
            foreach (JsonElement item in element.EnumerateArray())
            {
                lines.AddRange(GearDetailLines(item, indent));
            }

            return lines;
        }

        if (element.ValueKind == JsonValueKind.Object)
        {
            foreach (JsonProperty property in element.EnumerateObject())
            {
                string label = HumanizeIdentifier(property.Name);
                if (property.Value.ValueKind is JsonValueKind.Array or JsonValueKind.Object)
                {
                    List<string> subLines = GearDetailLines(property.Value, indent + "  ");
                    if (subLines.Count > 0)
                    {
                        lines.Add($"{indent}- **{label}:**");
                        lines.AddRange(subLines);
                    }
                }
                else
                {
                    string text = DisplayValue(property.Value);
                    lines.Add(text.Length > 0
                        ? $"{indent}- **{label}:** {text}"
                        : $"{indent}- **{label}**");
                }
            }

            return lines;
        }

        string scalar = DisplayValue(element);
        if (scalar.Length > 0)
        {
            lines.Add($"{indent}- {scalar}");
        }

        return lines;
    }

    private static void RenderGearEntry(
        JsonElement? value,
        List<string> lines,
        string? slotHint = null,
        int? slotPosition = null)
    {
        if (value is null)
        {
            return;
        }

        JsonElement element = value.Value;
        if (element.ValueKind == JsonValueKind.Null || element.ValueKind == JsonValueKind.Undefined)
        {
            return;
        }

        if (element.ValueKind == JsonValueKind.String)
        {
            string text = CleanInline(element.GetString() ?? "");
            if (text.Length == 0)
            {
                return;
            }

            string prefix = "";
            if (!string.IsNullOrEmpty(slotHint))
            {
                string slotLabel = HumanizeIdentifier(slotHint);
                if (slotPosition is not null)
                {
                    slotLabel += $" {slotPosition.Value.ToString(CultureInfo.InvariantCulture)}";
                }

                prefix = $"**{slotLabel}:** ";
            }

            lines.Add($"- {prefix}{text}");
            return;
        }

        if (element.ValueKind == JsonValueKind.Array)
        {
            int count = element.GetArrayLength();
            int idx = 0;
            foreach (JsonElement item in element.EnumerateArray())
            {
                idx += 1;
                RenderGearEntry(
                    item,
                    lines,
                    slotHint,
                    count > 1 ? idx : slotPosition);
            }

            return;
        }

        if (element.ValueKind == JsonValueKind.Object)
        {
            JsonElement? nested = LookupFirst(element, "items", "entries", "equipment", "slots");
            if (nested is not null
                && nested.Value.ValueKind is JsonValueKind.Array or JsonValueKind.Object)
            {
                RenderGearEntry(nested, lines, slotHint);
                return;
            }

            JsonElement? slot = LookupFirst(
                element,
                "inventoryId",
                "inventory_id",
                "inventorySlot",
                "inventory_slot",
                "slotName",
                "slot_name",
                "slot",
                "equipmentSlot",
                "equipment_slot",
                "location");
            string slotLabel = slot is not null
                ? DisplayValue(slot)
                : (slotHint ?? "");
            if (slotPosition is not null && !string.IsNullOrEmpty(slotHint))
            {
                slotLabel = $"{HumanizeIdentifier(slotHint)} {slotPosition.Value.ToString(CultureInfo.InvariantCulture)}";
            }
            else if (slotLabel.Length > 0)
            {
                slotLabel = HumanizeIdentifier(slotLabel);
            }

            JsonElement? name = LookupFirst(
                element,
                "uniqueName",
                "unique_name",
                "itemName",
                "item_name",
                "name",
                "baseType",
                "base_type",
                "displayName",
                "display_name",
                "title",
                "label",
                "id");
            string nameText = "";
            if (name is not null)
            {
                nameText = DisplayValue(name);
                JsonElement? explicitName = LookupFirst(
                    element,
                    "uniqueName",
                    "unique_name",
                    "itemName",
                    "item_name",
                    "name");
                if (name.Value.ValueKind == JsonValueKind.String && explicitName is null)
                {
                    nameText = HumanizeIdentifier(name.Value.GetString() ?? "");
                }
            }

            if (nameText.Length == 0)
            {
                nameText = DisplayNameFromDict(element);
            }

            JsonElement? rarity = LookupFirst(element, "rarity");
            JsonElement? level = LookupFirst(
                element,
                "levelInterval",
                "level_interval",
                "level",
                "levels",
                "tier",
                "minLevel",
                "min_level",
                "requiredLevel",
                "required_level");
            JsonElement? mods = LookupFirst(
                element,
                "additionalText",
                "additional_text",
                "mods",
                "stats",
                "explicits",
                "implicits",
                "affixes",
                "properties",
                "requirements",
                "description",
                "notes",
                "text");

            string line = "- ";
            if (slotLabel.Length > 0)
            {
                line += $"**{slotLabel}:** ";
            }

            line += nameText.Length > 0 ? nameText : "Item";
            if (IsTruthy(rarity))
            {
                line += $" [{DisplayValue(rarity)}]";
            }

            string levelText = FormatLevel(level);
            if (levelText.Length > 0)
            {
                line += $" ({levelText})";
            }

            lines.Add(line);
            if (mods is not null)
            {
                lines.AddRange(GearDetailLines(mods, "  "));
            }

            return;
        }

        lines.Add($"- {DisplayValue(element)}");
    }

    private static List<string> FormatGearSection(JsonElement build)
    {
        JsonElement? data = LookupFirst(
            build,
            "inventorySlots",
            "inventory_slots",
            "equipment",
            "gear",
            "items",
            "gearSlots",
            "gear_slots",
            "inventory",
            "itemSets",
            "item_sets");
        if (data is null)
        {
            return [];
        }

        var lines = new List<string>();
        if (data.Value.ValueKind == JsonValueKind.Object)
        {
            JsonElement? nested = LookupFirst(data, "items", "entries", "slots", "equipment");
            if (nested is not null
                && nested.Value.ValueKind is JsonValueKind.Array or JsonValueKind.Object)
            {
                RenderGearEntry(nested, lines);
            }
            else
            {
                foreach (JsonProperty property in data.Value.EnumerateObject())
                {
                    if (NormKey(property.Name) is "name" or "title" or "label" or "description"
                        or "source" or "url" or "link")
                    {
                        continue;
                    }

                    RenderGearEntry(property.Value, lines, property.Name);
                }
            }
        }
        else
        {
            RenderGearEntry(data, lines);
        }

        return lines;
    }

    private static bool LooksLikeBuildObject(JsonElement data)
    {
        if (data.ValueKind != JsonValueKind.Object)
        {
            return false;
        }

        var keys = new HashSet<string>(StringComparer.Ordinal);
        foreach (JsonProperty property in data.EnumerateObject())
        {
            keys.Add(NormKey(property.Name));
        }

        if (keys.Overlaps(BuildStructKeys))
        {
            return true;
        }

        if ((keys.Contains("buildname") || keys.Contains("guidename"))
            && keys.Overlaps(BuildMetaKeys))
        {
            return true;
        }

        if (keys.Contains("ascendancy"))
        {
            return true;
        }

        if ((keys.Contains("characterclass") || keys.Contains("class"))
            && (keys.Contains("name")
                || keys.Contains("title")
                || keys.Contains("description")
                || keys.Contains("skills")
                || keys.Contains("equipment")
                || keys.Contains("gear")
                || keys.Contains("link")))
        {
            return true;
        }

        return keys.Contains("name")
            && (keys.Contains("author")
                || keys.Contains("link")
                || keys.Contains("url")
                || keys.Contains("description")
                || keys.Contains("variant")
                || keys.Contains("level"));
    }

    private static List<JsonElement> CollectBuildObjects(JsonElement data)
    {
        var result = new List<JsonElement>();
        if (data.ValueKind == JsonValueKind.Array)
        {
            foreach (JsonElement item in data.EnumerateArray())
            {
                result.AddRange(CollectBuildObjects(item));
            }

            return result;
        }

        if (data.ValueKind != JsonValueKind.Object)
        {
            return result;
        }

        foreach (string listKey in new[] { "builds", "variants", "phases" })
        {
            JsonElement? nestedList = Lookup(data, listKey);
            if (nestedList is not null && nestedList.Value.ValueKind == JsonValueKind.Array)
            {
                var collected = new List<JsonElement>();
                foreach (JsonElement item in nestedList.Value.EnumerateArray())
                {
                    collected.AddRange(CollectBuildObjects(item));
                }

                if (collected.Count > 0)
                {
                    return collected;
                }
            }
        }

        foreach (string wrapper in new[]
        {
            "build",
            "buildData",
            "build_data",
            "data",
            "payload",
            "result",
            "guide",
        })
        {
            JsonElement? inner = Lookup(data, wrapper);
            if (inner is not null && inner.Value.ValueKind == JsonValueKind.Object)
            {
                List<JsonElement> collected = CollectBuildObjects(inner.Value);
                if (collected.Count > 0)
                {
                    return collected;
                }
            }
        }

        if (LooksLikeBuildObject(data))
        {
            return [data];
        }

        return result;
    }

    private static string ExtractBuildName(JsonElement build)
    {
        JsonElement? name = LookupFirst(
            build,
            "name",
            "buildName",
            "build_name",
            "guideName",
            "guide_name",
            "title");
        if (name is not null)
        {
            string text = GuidePrompts.StripAuthorSuffix(DisplayValue(name));
            if (text.Length > 0)
            {
                return text;
            }
        }

        return "";
    }

    private static List<string> FormatBuildMetadata(JsonElement build)
    {
        var lines = new List<string>();
        JsonElement? ascendancy = LookupFirst(build, "ascendancy", "ascendancyName", "ascendancy_name");
        JsonElement? classValue = LookupFirst(build, "class", "characterClass", "character_class", "className");
        if (classValue is not null)
        {
            lines.Add($"- **Class:** {DisplayValue(classValue)}");
        }

        if (ascendancy is not null)
        {
            lines.Add($"- **Ascendancy:** {DisplayValue(ascendancy)}");
        }

        JsonElement? author = LookupFirst(build, "author", "authors", "createdBy", "created_by");
        if (author is not null)
        {
            lines.Add($"- **Author:** {DisplayValue(author)}");
        }

        JsonElement? link = LookupFirst(
            build,
            "link",
            "url",
            "sourceUrl",
            "source_url",
            "guideUrl",
            "guide_url");
        if (link is not null)
        {
            lines.Add($"- **Guide URL:** {DisplayValue(link)}");
        }

        JsonElement? league = LookupFirst(build, "league");
        if (league is not null)
        {
            lines.Add($"- **League:** {DisplayValue(league)}");
        }

        JsonElement? level = LookupFirst(build, "level", "levelRange", "level_range");
        string levelText = level is not null ? FormatLevel(level) : "";
        if (levelText.Length > 0)
        {
            lines.Add($"- **Level:** {levelText}");
        }

        return lines;
    }

    private static string FormatSingleBuild(JsonElement build)
    {
        string name = ExtractBuildName(build);
        if (name.Length == 0)
        {
            name = "Imported Build";
        }

        var lines = new List<string> { $"## Active Build: {name}", "" };
        List<string> metadata = FormatBuildMetadata(build);
        if (metadata.Count > 0)
        {
            lines.AddRange(metadata);
            lines.Add("");
        }

        JsonElement? description = LookupFirst(build, "description", "summary", "overview");
        if (description is not null)
        {
            string descText = DisplayValue(description);
            if (descText.Length > 0)
            {
                lines.Add("### Build Overview");
                lines.Add(descText);
                lines.Add("");
            }
        }

        List<string> skillLines = FormatSkillSection(build);
        lines.Add("### Skill & Support Progression");
        if (skillLines.Count > 0)
        {
            lines.AddRange(skillLines);
        }
        else
        {
            lines.Add("- Not specified");
        }

        lines.Add("");
        List<string> passiveLines = FormatPassiveSection(build);
        if (passiveLines.Count > 0)
        {
            lines.Add("### Passives");
            lines.AddRange(passiveLines);
            lines.Add("");
        }

        List<string> gearLines = FormatGearSection(build);
        lines.Add("### Gear & Mod Priorities");
        if (gearLines.Count > 0)
        {
            lines.AddRange(gearLines);
        }
        else
        {
            lines.Add("- Not specified");
        }

        return string.Join("\n", lines).TrimEnd();
    }

    [GeneratedRegex(@"[^a-z0-9]+", RegexOptions.CultureInvariant)]
    private static partial Regex NonAlphanumericRegex();

    [GeneratedRegex(@"<(?:rgb\([^)]*\)|[a-zA-Z]+)>", RegexOptions.CultureInvariant)]
    private static partial Regex GameMarkupRegex();

    [GeneratedRegex(@"\s+", RegexOptions.CultureInvariant)]
    private static partial Regex WhitespaceRegex();

    [GeneratedRegex(@"(?<=[a-z0-9])(?=[A-Z])", RegexOptions.CultureInvariant)]
    private static partial Regex CamelSplitRegex();
}
