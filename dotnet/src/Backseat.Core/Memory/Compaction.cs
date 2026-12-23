using System.Globalization;
using System.Text;
using System.Text.Json.Nodes;
using Backseat.Core.Contracts;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;

namespace Backseat.Core.Memory;

/// <summary>
/// Session compaction request loading and handoff acceptance.
/// Mirrors Python memory/compaction.py.
/// </summary>
public static class Compaction
{
    public const string CompactPrewarmPrompt =
        "[BACKSEAT SESSION SEED]\n"
        + "Do not call any tools. Do not address the player. Reply with exactly: OK\n"
        + "[/BACKSEAT SESSION SEED]";

    public const string StartMarker = "<!-- backseat:compaction-request:start -->";
    public const string EndMarker = "<!-- backseat:compaction-request:end -->";

    private const int MaxFlushFacts = 5;
    private const int MaxFlushJournalEntries = 5;

    private static readonly ILogger Logger = NullLogger.Instance;

    public static string ExtractCompactionRequest(string text)
    {
        ArgumentNullException.ThrowIfNull(text);
        int start = text.IndexOf(StartMarker, StringComparison.Ordinal);
        if (start < 0)
        {
            throw new InvalidOperationException(
                "session-compact/SKILL.md is missing the compaction request start marker");
        }

        int contentStart = start + StartMarker.Length;
        int end = text.IndexOf(EndMarker, contentStart, StringComparison.Ordinal);
        if (end < 0)
        {
            throw new InvalidOperationException(
                "session-compact/SKILL.md is missing the compaction request end marker");
        }

        return text[contentStart..end].Trim();
    }

    public static string LoadCompactionRequest()
    {
        string text = EmbeddedSkills.ReadText(EmbeddedSkills.SessionCompact)
            .Replace("\r\n", "\n", StringComparison.Ordinal)
            .Replace("\r", "\n", StringComparison.Ordinal);
        return ExtractCompactionRequest(text);
    }

    public static Func<string, ApplyResult> BuildCompactionAcceptor(
        IMemoryService memory,
        string profileKey,
        CompactionReason reason,
        int turns,
        string? character = null,
        string buildGuideText = "",
        ILogger? logger = null)
    {
        ArgumentNullException.ThrowIfNull(memory);
        return BuildCore(memory, profileKey, reason, turns, character, buildGuideText, logger);
    }

    public static Func<string, ApplyResult> BuildCompactionAcceptor(
        IMemoryService memory,
        GameProfile profile,
        CompactionReason reason,
        int turns,
        string? character = null,
        ILogger? logger = null)
    {
        ArgumentNullException.ThrowIfNull(memory);
        ArgumentNullException.ThrowIfNull(profile);
        return BuildCore(
            memory,
            profile.Key,
            reason,
            turns,
            character,
            profile.EffectiveSystemPrompt(),
            logger);
    }

    public static string CharacterMemoryText(IMemoryService memory, string profileKey)
    {
        ArgumentNullException.ThrowIfNull(memory);
        IReadOnlyList<string> parts = memory.RenderPromptParts(profileKey);
        var selected = new List<string>();
        foreach (string part in parts)
        {
            if (!string.IsNullOrEmpty(part)
                && !part.TrimStart().StartsWith("[SESSION HANDOFF", StringComparison.Ordinal))
            {
                selected.Add(part);
            }
        }

        return string.Join("\n\n", selected);
    }

    private static Func<string, ApplyResult> BuildCore(
        IMemoryService memory,
        string profileKey,
        CompactionReason reason,
        int turnsSummarized,
        string? character,
        string buildGuideText,
        ILogger? logger)
    {
        ILogger log = logger ?? Logger;
        return replyText =>
        {
            string characterMemoryText = CharacterMemoryText(memory, profileKey);
            CompactionFlushPayload payload = HandoffCodec.ParseCompactionReply(
                replyText,
                profileKey,
                createdAt: null,
                turnsSummarized: turnsSummarized,
                reason: reason,
                character: character ?? "",
                characterMemory: null,
                characterMemoryText: characterMemoryText,
                buildGuideText: buildGuideText);
            Handoff validated = HandoffCodec.ValidateHandoff(payload.Handoff);
            ApplyResult handoffResult = memory.WriteHandoff(
                profileKey,
                validated,
                MemoryOrigin.Compaction);
            log.LogInformation(
                "Compaction handoff accepted for profile '{ProfileKey}' ({Turns} turns summarized)",
                profileKey,
                turnsSummarized);
            GraduateMemoryFacts(memory, profileKey, payload.MemoryFacts, log);
            GraduateJournalEntries(memory, profileKey, payload.JournalEntries, log);
            return handoffResult;
        };
    }

    private static void GraduateMemoryFacts(
        IMemoryService memory,
        string profileKey,
        IReadOnlyList<string> candidates,
        ILogger log)
    {
        if (candidates.Count == 0)
        {
            return;
        }

        IReadOnlyList<MemoryFactLine> existing;
        try
        {
            existing = memory.GetMemoryFacts(profileKey);
        }
        catch (Exception ex)
        {
            log.LogWarning(
                ex,
                "Could not read MEMORY.md before compaction flush for profile '{ProfileKey}'",
                profileKey);
            existing = [];
        }

        var seen = new HashSet<string>(
            existing.Select(fact => fact.Text.Trim()),
            StringComparer.OrdinalIgnoreCase);
        var accepted = new List<string>();
        int lines = existing.Count;
        int bytes = Encoding.UTF8.GetByteCount(MemoryFileStore.SerializeFacts(existing));
        string date = DateTimeOffset.UtcNow.UtcDateTime.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
        int lineOverheadBytes = Encoding.UTF8.GetByteCount($"- {date} ") + 1;

        for (int index = 0; index < candidates.Count; index++)
        {
            if (index >= MaxFlushFacts)
            {
                log.LogDebug(
                    "Skipping compaction memory fact beyond the {Cap} item cap for profile '{ProfileKey}'",
                    MaxFlushFacts,
                    profileKey);
                continue;
            }

            string normalized;
            try
            {
                normalized = MemoryGuardrails.ValidateFactText(candidates[index], "memory_facts");
            }
            catch (MemoryOpError ex)
            {
                log.LogWarning(
                    "Skipping invalid compaction memory fact for profile '{ProfileKey}': {Reason}",
                    profileKey,
                    ex.Message);
                continue;
            }

            if (!seen.Add(normalized))
            {
                log.LogDebug(
                    "Skipping duplicate compaction memory fact for profile '{ProfileKey}'",
                    profileKey);
                continue;
            }

            int lineBytes = lineOverheadBytes + Encoding.UTF8.GetByteCount(normalized);
            if (lines + 1 > MemoryGuardrails.MaxMemoryLines
                || bytes + lineBytes > MemoryGuardrails.MaxMemoryBytes)
            {
                log.LogWarning(
                    "Skipping compaction memory fact for profile '{ProfileKey}' because MEMORY.md caps would be exceeded",
                    profileKey);
                continue;
            }

            accepted.Add(normalized);
            lines++;
            bytes += lineBytes;
        }

        if (accepted.Count == 0)
        {
            return;
        }

        var ops = new List<JsonObject>(accepted.Count);
        foreach (string fact in accepted)
        {
            ops.Add(new JsonObject
            {
                ["op"] = "memory.add",
                ["fact"] = fact,
            });
        }

        try
        {
            memory.Apply(
                profileKey,
                new OpsRequest { Ops = ops, Reason = "compaction memory flush" },
                MemoryOrigin.Compaction);
        }
        catch (Exception ex)
        {
            log.LogWarning(
                ex,
                "Could not persist compaction memory facts for profile '{ProfileKey}'",
                profileKey);
        }
    }

    private static void GraduateJournalEntries(
        IMemoryService memory,
        string profileKey,
        IReadOnlyList<string> candidates,
        ILogger log)
    {
        if (candidates.Count == 0)
        {
            return;
        }

        string date = DateTimeOffset.UtcNow.UtcDateTime.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
        string month = date[..7];
        string existingRaw = "";
        try
        {
            existingRaw = memory.ReadMemoryFile(profileKey, $"journal/{month}.md") ?? "";
        }
        catch (MemoryOpError)
        {
            existingRaw = "";
        }
        catch (Exception ex)
        {
            log.LogDebug(
                ex,
                "Could not read journal before compaction flush for profile '{ProfileKey}'",
                profileKey);
            existingRaw = "";
        }

        string[] existingLines = existingRaw
            .Replace("\r\n", "\n", StringComparison.Ordinal)
            .Replace('\r', '\n')
            .Split('\n')
            .Select(line => line.Trim())
            .Where(line => line.Length > 0)
            .ToArray();
        var existingSet = new HashSet<string>(existingLines, StringComparer.Ordinal);
        var accepted = new List<string>();
        int entries = existingLines.Length;
        int bytes = Encoding.UTF8.GetByteCount(existingRaw);
        var seen = new HashSet<string>(StringComparer.Ordinal);

        for (int index = 0; index < candidates.Count; index++)
        {
            if (index >= MaxFlushJournalEntries)
            {
                log.LogDebug(
                    "Skipping compaction journal entry beyond the {Cap} item cap for profile '{ProfileKey}'",
                    MaxFlushJournalEntries,
                    profileKey);
                continue;
            }

            string normalized;
            try
            {
                normalized = MemoryGuardrails.ValidateFactText(candidates[index], "journal_entries");
            }
            catch (MemoryOpError ex)
            {
                log.LogWarning(
                    "Skipping invalid compaction journal entry for profile '{ProfileKey}': {Reason}",
                    profileKey,
                    ex.Message);
                continue;
            }

            string line = $"- {date} {normalized}";
            if (existingSet.Contains(line) || !seen.Add(line))
            {
                log.LogDebug(
                    "Skipping duplicate compaction journal entry for profile '{ProfileKey}'",
                    profileKey);
                continue;
            }

            int lineBytes = Encoding.UTF8.GetByteCount(line) + 1;
            if (entries + 1 > MemoryGuardrails.MaxJournalEntriesPerMonth
                || bytes + lineBytes > MemoryGuardrails.MaxJournalBytes)
            {
                log.LogWarning(
                    "Skipping compaction journal entry for profile '{ProfileKey}' because journal caps would be exceeded",
                    profileKey);
                continue;
            }

            accepted.Add(normalized);
            entries++;
            bytes += lineBytes;
        }

        if (accepted.Count == 0)
        {
            return;
        }

        var ops = new List<JsonObject>(accepted.Count);
        foreach (string entry in accepted)
        {
            ops.Add(new JsonObject
            {
                ["op"] = "memory.journal_add",
                ["entry"] = entry,
            });
        }

        try
        {
            memory.Apply(
                profileKey,
                new OpsRequest { Ops = ops, Reason = "compaction journal flush" },
                MemoryOrigin.Compaction);
        }
        catch (Exception ex)
        {
            log.LogWarning(
                ex,
                "Could not persist compaction journal entries for profile '{ProfileKey}'",
                profileKey);
        }
    }
}
