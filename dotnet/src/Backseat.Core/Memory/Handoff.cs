using System.Diagnostics.CodeAnalysis;
using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using Backseat.Core.Contracts;

namespace Backseat.Core.Memory;

[SuppressMessage(
    "Design",
    "CA1032:Implement standard exception constructors",
    Justification = "Handoff parse and validation failures always carry a reason.")]
public sealed class HandoffRejected : Exception
{
    public HandoffRejected(string reason)
        : base(reason)
    {
        Reason = reason;
    }

    public string Reason { get; }
}

public sealed record CompactionFlushPayload(
    Handoff Handoff,
    IReadOnlyList<string> MemoryFacts,
    IReadOnlyList<string> JournalEntries);

/// <summary>
/// Strict Markdown handoff codec, compaction reply parser, staleness check,
/// and prompt seed renderer. Mirrors Python memory/handoff.py.
/// </summary>
public static partial class HandoffCodec
{
    private const int BodyBudget = 1000;
    private const int ItemMaxChars = 140;
    private const int MaxCurrentGoal = 2;
    private const int MaxRecentDecisions = 5;
    private const int MaxOpenQuestions = 3;
    private const int MaxActiveWarnings = 3;

    private static readonly (string Attr, string Heading)[] Sections =
    [
        ("current_goal", "## Current Goal"),
        ("recent_decisions", "## Recent Decisions"),
        ("open_questions", "## Open Questions"),
        ("active_warnings", "## Active Warnings"),
    ];

    [GeneratedRegex(
        @"^<!-- backseat-handoff v1 profile=(\S+) created=(\S+) turns=(\d+) reason=(manual|voice|turn_limit|idle) character=(\S*) -->$",
        RegexOptions.CultureInvariant)]
    private static partial Regex HeaderRegex();

    [GeneratedRegex(
        @"\A\d{4}-\d{2}-\d{2}(?:[T ]\d{2}:\d{2}(?::\d{2}(?:[.,]\d{1,7})?)?(?:Z|[+-]\d{2}:?\d{2})?)?\z",
        RegexOptions.CultureInvariant)]
    private static partial Regex IsoTimestampRegex();

    public static string UtcNowIso(DateTimeOffset? now = null)
    {
        DateTimeOffset moment = (now ?? DateTimeOffset.UtcNow).ToUniversalTime();
        return moment.ToString("yyyy-MM-ddTHH:mm:ssZ", CultureInfo.InvariantCulture);
    }

    public static Handoff ValidateHandoff(Handoff handoff)
    {
        if (handoff is null)
        {
            throw new HandoffRejected("Handoff profile is required");
        }

        string profile = (handoff.Profile ?? "").Trim();
        if (profile.Length == 0)
        {
            throw new HandoffRejected("Handoff profile is required");
        }

        string createdAt = (handoff.CreatedAt ?? "").Trim();
        if (!TryParseIso(createdAt, out _))
        {
            throw new HandoffRejected("Handoff created_at must be an ISO 8601 timestamp");
        }

        if (!IsValidReason(handoff.Reason))
        {
            throw new HandoffRejected("Invalid handoff reason");
        }

        if (handoff.TurnsSummarized < 0)
        {
            throw new HandoffRejected("turns_summarized must be non-negative");
        }

        string characterRaw = handoff.Character ?? "";
        if (Normalization.HasControlCharacters(characterRaw))
        {
            throw new HandoffRejected("Handoff character must be single-line");
        }

        string character = string.Join(' ', Normalization.SplitWhitespace(characterRaw));

        List<string> goals = NormalizeItems(handoff.CurrentGoal, "current_goal", MaxCurrentGoal);
        List<string> decisions = NormalizeItems(
            handoff.RecentDecisions,
            "recent_decisions",
            MaxRecentDecisions);
        List<string> questions = NormalizeItems(
            handoff.OpenQuestions,
            "open_questions",
            MaxOpenQuestions);
        List<string> warnings = NormalizeItems(
            handoff.ActiveWarnings,
            "active_warnings",
            MaxActiveWarnings);

        var result = new Handoff
        {
            Profile = profile,
            CreatedAt = createdAt,
            TurnsSummarized = handoff.TurnsSummarized,
            Reason = handoff.Reason,
            Character = character,
            CurrentGoal = goals,
            RecentDecisions = decisions,
            OpenQuestions = questions,
            ActiveWarnings = warnings,
            Stale = false,
        };

        if (Normalization.RuneLength(BodyText(result)) > BodyBudget)
        {
            throw new HandoffRejected("Handoff body exceeds 1000 characters");
        }

        return result;
    }

    public static string RenderHandoffMarkdown(Handoff handoff)
    {
        string header =
            "<!-- backseat-handoff v1 "
            + $"profile={handoff.Profile} "
            + $"created={handoff.CreatedAt} "
            + $"turns={handoff.TurnsSummarized.ToString(CultureInfo.InvariantCulture)} "
            + $"reason={handoff.Reason.ToWire()} "
            + $"character={HeaderCharacter(handoff.Character)} -->";
        var lines = new List<string> { header };
        foreach ((string attr, string heading) in Sections)
        {
            lines.Add(heading);
            IReadOnlyList<string> items = GetSection(handoff, attr);
            if (items.Count > 0)
            {
                foreach (string item in items)
                {
                    lines.Add($"- {item}");
                }
            }
            else
            {
                lines.Add("- None");
            }
        }

        return string.Join("\n", lines) + "\n";
    }

    public static Handoff ParseHandoffMarkdown(string? text)
    {
        if (text is null)
        {
            throw new HandoffRejected("Handoff file must be text");
        }

        string normalized = text.Replace("\r\n", "\n", StringComparison.Ordinal)
            .Replace("\r", "\n", StringComparison.Ordinal)
            .TrimEnd('\n');
        string[] lines = normalized.Split('\n');
        Match headerMatch = HeaderRegex().Match(lines[0]);
        if (!headerMatch.Success)
        {
            throw new HandoffRejected("Invalid handoff header comment");
        }

        string profile = headerMatch.Groups[1].Value;
        string createdAt = headerMatch.Groups[2].Value;
        string turnsRaw = headerMatch.Groups[3].Value;
        string reasonRaw = headerMatch.Groups[4].Value;
        string character = headerMatch.Groups[5].Value;
        if (!TryParseIso(createdAt, out _))
        {
            throw new HandoffRejected("Invalid handoff created_at timestamp");
        }

        if (!int.TryParse(turnsRaw, NumberStyles.None, CultureInfo.InvariantCulture, out int turns))
        {
            throw new HandoffRejected("Invalid handoff turn count");
        }

        if (!ContractEnumMaps.TryParseCompactionReason(reasonRaw, out CompactionReason reason))
        {
            throw new HandoffRejected("Invalid handoff reason");
        }

        int idx = 1;
        var sections = new Dictionary<string, List<string>>(StringComparer.Ordinal);
        foreach ((string attr, string heading) in Sections)
        {
            if (idx >= lines.Length || !string.Equals(lines[idx], heading, StringComparison.Ordinal))
            {
                throw new HandoffRejected($"Invalid handoff: expected {heading}");
            }

            idx++;
            var sectionLines = new List<string>();
            while (idx < lines.Length
                   && !lines[idx].StartsWith("## ", StringComparison.Ordinal))
            {
                sectionLines.Add(lines[idx]);
                idx++;
            }

            if (sectionLines.Count == 0)
            {
                throw new HandoffRejected($"Handoff section {heading} has no content");
            }

            if (sectionLines.Count == 1
                && string.Equals(sectionLines[0], "- None", StringComparison.Ordinal))
            {
                sections[attr] = [];
                continue;
            }

            if (sectionLines.Any(line => string.Equals(line, "- None", StringComparison.Ordinal)))
            {
                throw new HandoffRejected($"Handoff section {heading} mixes None with bullets");
            }

            var items = new List<string>();
            foreach (string line in sectionLines)
            {
                if (!line.StartsWith("- ", StringComparison.Ordinal))
                {
                    throw new HandoffRejected(
                        $"Invalid handoff line in {heading}: expected '- ' bullet");
                }

                items.Add(NormalizeItem(line[2..], attr));
            }

            int limit = SectionLimit(attr);
            if (items.Count > limit)
            {
                throw new HandoffRejected($"{attr} must contain at most {limit} items");
            }

            sections[attr] = items;
        }

        if (idx != lines.Length)
        {
            throw new HandoffRejected("Unexpected content after handoff sections");
        }

        return new Handoff
        {
            Profile = profile,
            CreatedAt = createdAt,
            TurnsSummarized = turns,
            Reason = reason,
            Character = character,
            CurrentGoal = sections["current_goal"],
            RecentDecisions = sections["recent_decisions"],
            OpenQuestions = sections["open_questions"],
            ActiveWarnings = sections["active_warnings"],
        };
    }

    public static CompactionFlushPayload ParseCompactionReply(
        string? reply,
        string profile = "",
        string? createdAt = null,
        int turnsSummarized = 0,
        CompactionReason reason = CompactionReason.Manual,
        string character = "",
        JsonObject? characterMemory = null,
        string characterMemoryText = "",
        string buildGuideText = "")
    {
        if (reply is null)
        {
            throw new HandoffRejected("Reply must be text");
        }

        string text = reply.Trim();
        if (text.StartsWith("```", StringComparison.Ordinal))
        {
            List<string> fenceLines = text
                .Replace("\r\n", "\n", StringComparison.Ordinal)
                .Replace("\r", "\n", StringComparison.Ordinal)
                .Split('\n')
                .ToList();
            if (fenceLines.Count > 0 && fenceLines[0].StartsWith("```", StringComparison.Ordinal))
            {
                fenceLines.RemoveAt(0);
            }

            if (fenceLines.Count > 0
                && fenceLines[^1].Trim().StartsWith("```", StringComparison.Ordinal))
            {
                fenceLines.RemoveAt(fenceLines.Count - 1);
            }

            text = string.Join("\n", fenceLines).Trim();
        }

        int start = text.IndexOf('{');
        int end = text.LastIndexOf('}');
        if (start < 0 || end < start)
        {
            throw new HandoffRejected("Reply does not contain a JSON object");
        }

        JsonNode? parsedNode;
        try
        {
            parsedNode = JsonNode.Parse(text[start..(end + 1)]);
        }
        catch (JsonException ex)
        {
            throw new HandoffRejected($"Reply is not valid JSON: {ex.Message}");
        }

        if (parsedNode is not JsonObject parsed)
        {
            throw new HandoffRejected(
                "Reply must be a JSON object with the four handoff keys and optional memory_facts and journal_entries");
        }

        string[] expectedKeys = ["current_goal", "recent_decisions", "open_questions", "active_warnings"];
        var allowedKeys = new HashSet<string>(expectedKeys, StringComparer.Ordinal)
        {
            "memory_facts",
            "journal_entries",
        };
        if (expectedKeys.Any(key => !parsed.ContainsKey(key))
            || parsed.Any(pair => !allowedKeys.Contains(pair.Key)))
        {
            throw new HandoffRejected(
                "Reply must be a JSON object with the four handoff keys and optional memory_facts and journal_entries");
        }

        List<string> memoryFacts = ParseOptionalStringList(parsed, "memory_facts");
        List<string> journalEntries = ParseOptionalStringList(parsed, "journal_entries");

        var lists = new Dictionary<string, List<string>>(StringComparer.Ordinal);
        foreach ((string attr, _) in Sections)
        {
            if (!parsed.TryGetPropertyValue(attr, out JsonNode? valueNode) || valueNode is not JsonArray array)
            {
                throw new HandoffRejected($"{attr} must be a list of strings");
            }

            var normalizedItems = new List<string>();
            foreach (JsonNode? item in array)
            {
                if (!JsonHelpers.TryGetString(item, out string? itemText) || itemText is null)
                {
                    throw new HandoffRejected($"{attr} items must be strings");
                }

                normalizedItems.Add(NormalizeItem(itemText, attr));
            }

            normalizedItems = normalizedItems.Take(SectionLimit(attr)).ToList();
            lists[attr] = normalizedItems;
        }

        var references = new HashSet<string>(
            DedupeLines(characterMemory, characterMemoryText, buildGuideText),
            StringComparer.Ordinal);
        foreach ((string attr, _) in Sections)
        {
            lists[attr] = lists[attr]
                .Where(item => !references.Contains(Normalization.NormalizeKey(item)))
                .ToList();
        }

        Handoff BuildHandoff(
            List<string> goals,
            List<string> decisions,
            List<string> questions,
            List<string> warnings) => new()
        {
            Profile = profile,
            CreatedAt = string.IsNullOrEmpty(createdAt) ? UtcNowIso() : createdAt,
            TurnsSummarized = turnsSummarized,
            Reason = reason,
            Character = character,
            CurrentGoal = goals,
            RecentDecisions = decisions,
            OpenQuestions = questions,
            ActiveWarnings = warnings,
        };

        List<string> currentGoal = lists["current_goal"];
        List<string> recentDecisions = lists["recent_decisions"];
        List<string> openQuestions = lists["open_questions"];
        List<string> activeWarnings = lists["active_warnings"];
        Handoff handoff = BuildHandoff(currentGoal, recentDecisions, openQuestions, activeWarnings);

        foreach (string attr in new[] { "open_questions", "recent_decisions", "active_warnings" })
        {
            while (Normalization.RuneLength(BodyText(handoff)) > BodyBudget
                   && GetSection(handoff, attr).Count > 0)
            {
                switch (attr)
                {
                    case "open_questions":
                        openQuestions = openQuestions.Take(openQuestions.Count - 1).ToList();
                        break;
                    case "recent_decisions":
                        recentDecisions = recentDecisions.Take(recentDecisions.Count - 1).ToList();
                        break;
                    default:
                        activeWarnings = activeWarnings.Take(activeWarnings.Count - 1).ToList();
                        break;
                }

                handoff = BuildHandoff(currentGoal, recentDecisions, openQuestions, activeWarnings);
            }
        }

        if (Normalization.RuneLength(BodyText(handoff)) > BodyBudget)
        {
            throw new HandoffRejected("Handoff body exceeds 1000 characters");
        }

        return new CompactionFlushPayload(handoff, memoryFacts, journalEntries);
    }

    public static Handoff ParseHandoffReply(
        string? reply,
        string profile,
        string? createdAt = null,
        int turnsSummarized = 0,
        CompactionReason reason = CompactionReason.Manual,
        string character = "",
        JsonObject? characterMemory = null,
        string characterMemoryText = "",
        string buildGuideText = "")
    {
        return ParseCompactionReply(
            reply,
            profile,
            createdAt,
            turnsSummarized,
            reason,
            character,
            characterMemory,
            characterMemoryText,
            buildGuideText).Handoff;
    }

    private static List<string> ParseOptionalStringList(JsonObject parsed, string key)
    {
        var items = new List<string>();
        if (!parsed.TryGetPropertyValue(key, out JsonNode? node) || node is null)
        {
            return items;
        }

        if (node is not JsonArray array)
        {
            throw new HandoffRejected($"{key} must be a list of strings");
        }

        foreach (JsonNode? item in array)
        {
            if (JsonHelpers.TryGetString(item, out string? text) && text is not null)
            {
                items.Add(text);
            }
        }

        return items;
    }

    public static bool IsHandoffStale(
        Handoff handoff,
        DateTimeOffset? now = null,
        int maxAgeHours = 72,
        string liveCharacter = "")
    {
        if (!TryParseIso(handoff.CreatedAt, out DateTimeOffset created))
        {
            return true;
        }

        DateTimeOffset moment = (now ?? DateTimeOffset.UtcNow).ToUniversalTime();
        if (moment - created > TimeSpan.FromHours(maxAgeHours))
        {
            return true;
        }

        string stored = (handoff.Character ?? "").Trim();
        string live = (liveCharacter ?? "").Trim();
        return stored.Length > 0
            && live.Length > 0
            && !string.Equals(
                Normalization.CaseFold(stored),
                Normalization.CaseFold(live),
                StringComparison.Ordinal);
    }

    public static string RenderHandoffSeed(
        Handoff handoff,
        DateTimeOffset? now = null,
        int maxAgeHours = 72,
        string liveCharacter = "")
    {
        if (IsHandoffStale(handoff, now, maxAgeHours, liveCharacter))
        {
            return "";
        }

        TryParseIso(handoff.CreatedAt, out DateTimeOffset created);
        DateTimeOffset moment = (now ?? DateTimeOffset.UtcNow).ToUniversalTime();
        var lines = new List<string>
        {
            $"[SESSION HANDOFF from {RelativeAge(created, moment)}, after {handoff.TurnsSummarized.ToString(CultureInfo.InvariantCulture)} turns]",
        };
        if (handoff.CurrentGoal.Count > 0)
        {
            lines.Add($"Current goal: {string.Join("; ", handoff.CurrentGoal)}");
        }

        if (handoff.RecentDecisions.Count > 0)
        {
            lines.Add($"Recent decisions: {string.Join("; ", handoff.RecentDecisions)}");
        }

        if (handoff.OpenQuestions.Count > 0)
        {
            lines.Add($"Open questions: {string.Join("; ", handoff.OpenQuestions)}");
        }

        if (handoff.ActiveWarnings.Count > 0)
        {
            lines.Add($"Active warnings: {string.Join("; ", handoff.ActiveWarnings)}");
        }

        lines.Add(
            "This is context from your previous session with this player. "
            + "Do not read it back unless asked.");
        lines.Add("[/SESSION HANDOFF]");
        return string.Join("\n", lines);
    }

    private static bool IsValidReason(CompactionReason reason) =>
        reason is CompactionReason.Manual
            or CompactionReason.Voice
            or CompactionReason.TurnLimit
            or CompactionReason.Idle;

    private static int SectionLimit(string attr) => attr switch
    {
        "current_goal" => MaxCurrentGoal,
        "recent_decisions" => MaxRecentDecisions,
        "open_questions" => MaxOpenQuestions,
        "active_warnings" => MaxActiveWarnings,
        _ => throw new ArgumentOutOfRangeException(nameof(attr)),
    };

    private static IReadOnlyList<string> GetSection(Handoff handoff, string attr) => attr switch
    {
        "current_goal" => handoff.CurrentGoal,
        "recent_decisions" => handoff.RecentDecisions,
        "open_questions" => handoff.OpenQuestions,
        "active_warnings" => handoff.ActiveWarnings,
        _ => throw new ArgumentOutOfRangeException(nameof(attr)),
    };

    private static List<string> NormalizeItems(
        IReadOnlyList<string>? values,
        string field,
        int limit)
    {
        var items = new List<string>();
        if (values is not null)
        {
            foreach (string value in values)
            {
                if (value is null)
                {
                    throw new HandoffRejected($"{field} items must be strings");
                }

                items.Add(NormalizeItem(value, field));
            }
        }

        if (items.Count > limit)
        {
            throw new HandoffRejected($"{field} must contain at most {limit} items");
        }

        return items;
    }

    private static string NormalizeItem(string? value, string field)
    {
        if (value is null)
        {
            throw new HandoffRejected($"{field} items must be strings");
        }

        string normalized = NormalizeItemRaw(value, field);
        return normalized;
    }

    private static string NormalizeItemRaw(string value, string field)
    {
        string decomposed = value.Normalize(System.Text.NormalizationForm.FormC);
        if (Normalization.HasControlCharacters(decomposed))
        {
            throw new HandoffRejected($"{field} items must be single-line plain text");
        }

        string normalized = string.Join(
            ' ',
            decomposed.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));
        int length = Normalization.RuneLength(normalized);
        if (length < 1 || length > ItemMaxChars)
        {
            throw new HandoffRejected(
                $"{field} items must be 1 to {ItemMaxChars} characters");
        }

        if (Normalization.HasReservedPromptMarkers(normalized))
        {
            throw new HandoffRejected($"{field} items contain a reserved prompt marker");
        }

        return normalized;
    }

    private static string BodyText(Handoff handoff)
    {
        var parts = new List<string>();
        foreach ((string attr, string heading) in Sections)
        {
            IReadOnlyList<string> items = GetSection(handoff, attr);
            parts.Add(heading);
            if (items.Count > 0)
            {
                foreach (string item in items)
                {
                    parts.Add($"- {item}");
                }
            }
            else
            {
                parts.Add("- None");
            }
        }

        return string.Join("\n", parts);
    }

    private static IEnumerable<string> DedupeLines(
        JsonObject? characterMemory,
        string characterMemoryText,
        string buildGuideText)
    {
        var blobs = new List<string>();
        if (characterMemory is not null)
        {
            string rendered = MemoryRender.RenderCharacterMemory(characterMemory);
            if (rendered.Length > 0)
            {
                blobs.Add(rendered);
            }
        }

        if (!string.IsNullOrEmpty(characterMemoryText))
        {
            blobs.Add(characterMemoryText);
        }

        if (!string.IsNullOrEmpty(buildGuideText))
        {
            blobs.Add(buildGuideText);
        }

        var lines = new List<string>();
        foreach (string blob in blobs)
        {
            string normalizedText = blob.Replace("\r\n", "\n", StringComparison.Ordinal)
                .Replace("\r", "\n", StringComparison.Ordinal);
            foreach (string raw in normalizedText.Split('\n'))
            {
                string normalized = Normalization.NormalizeKey(raw);
                if (normalized.Length > 0)
                {
                    lines.Add(normalized);
                }
            }
        }

        return lines;
    }

    private static string HeaderCharacter(string? value)
    {
        if (string.IsNullOrEmpty(value))
        {
            return "";
        }

        return string.Join('_', Normalization.SplitWhitespace(value));
    }

    private static bool TryParseIso(string? value, out DateTimeOffset parsed)
    {
        parsed = default;
        string text = (value ?? "").Trim();
        if (text.Length == 0 || !IsoTimestampRegex().IsMatch(text))
        {
            return false;
        }

        if (text.EndsWith('Z'))
        {
            text = string.Concat(text.AsSpan(0, text.Length - 1), "+00:00");
        }

        return DateTimeOffset.TryParse(
            text,
            CultureInfo.InvariantCulture,
            DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal,
            out parsed);
    }

    private static string RelativeAge(DateTimeOffset created, DateTimeOffset now)
    {
        double seconds = Math.Max(0.0, (now - created).TotalSeconds);
        long minutes = (long)Math.Floor(seconds / 60.0);
        if (minutes < 1)
        {
            return "just now";
        }

        if (minutes < 60)
        {
            return $"{minutes.ToString(CultureInfo.InvariantCulture)} minute{(minutes == 1 ? "" : "s")} ago";
        }

        long hours = minutes / 60;
        if (hours < 24)
        {
            return $"{hours.ToString(CultureInfo.InvariantCulture)} hour{(hours == 1 ? "" : "s")} ago";
        }

        long days = hours / 24;
        return $"{days.ToString(CultureInfo.InvariantCulture)} day{(days == 1 ? "" : "s")} ago";
    }
}
