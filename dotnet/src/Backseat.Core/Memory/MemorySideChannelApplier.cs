using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Backseat.Core.Contracts;
using Backseat.Core.Rpc;

namespace Backseat.Core.Memory;

public enum SideChannelApplyStatus
{
    None,
    Applied,
    NoOp,
    NeedsConfirmation,
    Rejected,
    ParseError,
}

public sealed record SideChannelApplyResult
{
    public SideChannelApplyStatus Status { get; init; }

    public int BlocksCount { get; init; }

    public int OpsCount { get; init; }

    public int? Revision { get; init; }

    public string? Summary { get; init; }

    public string? ErrorCode { get; init; }

    public string? ErrorMessage { get; init; }

    public string? PendingContextNote { get; init; }
}

/// <summary>
/// Parses captured &lt;backseat-mem&gt; JSON payloads and applies the merged ops as one
/// atomic, guardrailed agent revision through <see cref="IMemoryService.Apply"/>.
/// </summary>
public static class MemorySideChannelApplier
{
    public const int MaxPayloadBytes = MemSchema.MaxPayloadBytes;
    public const string DefaultReason = "Auto-captured from conversation";

    private const int MaxReasonChars = 500;
    private const int MaxMessageChars = 300;
    private const string RenderedError = "Rejected by memory guardrails";
    private const string SoulUpdateOp = "soul.update";
    private const string NotSavedPrefix = "[BACKSEAT MEMORY NOT SAVED";

    /// <summary>
    /// Splits captured side-channel payloads into Soul structured updates and
    /// remaining memory payloads without validating either against its store.
    /// Payloads that cannot be split safely are passed through untouched so the
    /// existing memory schema reports the original error.
    /// </summary>
    public static (
        IReadOnlyList<string> MemoryPayloads,
        IReadOnlyList<SoulUpdateRequest> SoulUpdates,
        IReadOnlyList<string> ParseErrors) PartitionCapturedPayloads(
        IReadOnlyList<string> rawPayloads)
    {
        var memoryPayloads = new List<string>();
        var soulUpdates = new List<SoulUpdateRequest>();
        var parseErrors = new List<string>();
        if (rawPayloads is null || rawPayloads.Count == 0)
        {
            return (memoryPayloads, soulUpdates, parseErrors);
        }

        foreach (string payload in rawPayloads)
        {
            if (string.IsNullOrWhiteSpace(payload))
            {
                memoryPayloads.Add(payload ?? string.Empty);
                continue;
            }

            JsonNode? node;
            try
            {
                node = JsonNode.Parse(payload);
            }
            catch (JsonException)
            {
                memoryPayloads.Add(payload);
                continue;
            }
            catch (ArgumentException)
            {
                memoryPayloads.Add(payload);
                continue;
            }

            if (node is JsonArray array)
            {
                SplitOpArray(
                    array,
                    envelopeReason: null,
                    out JsonArray remaining,
                    out List<SoulUpdateRequest> extracted,
                    parseErrors);
                soulUpdates.AddRange(extracted);
                if (remaining.Count == array.Count && extracted.Count == 0)
                {
                    memoryPayloads.Add(payload);
                }
                else if (remaining.Count > 0)
                {
                    memoryPayloads.Add(MemoryJson.Serialize(remaining));
                }

                continue;
            }

            if (node is not JsonObject envelope)
            {
                memoryPayloads.Add(payload);
                continue;
            }

            if (TryGetSoulUpdateOpName(envelope) && !envelope.ContainsKey("ops"))
            {
                TryExtractSoulUpdate(envelope, envelopeReason: null, soulUpdates, parseErrors);
                continue;
            }

            if (!envelope.TryGetPropertyValue("ops", out JsonNode? opsNode)
                || opsNode is not JsonArray opsArray)
            {
                memoryPayloads.Add(payload);
                continue;
            }

            string? envelopeReason = null;
            if (envelope.TryGetPropertyValue("reason", out JsonNode? reasonNode)
                && reasonNode is JsonValue reasonValue
                && reasonValue.TryGetValue<string>(out string? parsedReason))
            {
                envelopeReason = parsedReason.Trim();
            }

            SplitOpArray(
                opsArray,
                envelopeReason,
                out JsonArray remainingOps,
                out List<SoulUpdateRequest> envelopeSouls,
                parseErrors);
            soulUpdates.AddRange(envelopeSouls);
            if (remainingOps.Count == opsArray.Count && envelopeSouls.Count == 0)
            {
                memoryPayloads.Add(payload);
            }
            else if (remainingOps.Count > 0)
            {
                var rebuilt = (JsonObject)envelope.DeepClone();
                rebuilt["ops"] = remainingOps;
                memoryPayloads.Add(MemoryJson.Serialize(rebuilt));
            }
        }

        return (memoryPayloads, soulUpdates, parseErrors);
    }

    private static void SplitOpArray(
        JsonArray source,
        string? envelopeReason,
        out JsonArray remaining,
        out List<SoulUpdateRequest> extracted,
        List<string> parseErrors)
    {
        remaining = new JsonArray();
        extracted = [];
        for (int index = 0; index < source.Count; index++)
        {
            JsonNode? item = source[index];
            if (item is not JsonObject op)
            {
                remaining.Add(item?.DeepClone());
                continue;
            }

            if (!TryGetSoulUpdateOpName(op))
            {
                remaining.Add(op.DeepClone());
                continue;
            }

            TryExtractSoulUpdate(op, envelopeReason, extracted, parseErrors);
        }
    }

    private static void TryExtractSoulUpdate(
        JsonObject op,
        string? envelopeReason,
        List<SoulUpdateRequest> target,
        List<string> parseErrors)
    {
        try
        {
            SoulUpdateRequest request = MemoryRpcApp.ParseSoulUpdateRequest(op);
            if (request.Reason is null && !string.IsNullOrWhiteSpace(envelopeReason))
            {
                request = request with { Reason = envelopeReason };
            }

            target.Add(request);
        }
        catch (MemoryOpError error)
        {
            parseErrors.Add(SanitizeMessage(error.Message));
        }
    }

    private static bool TryGetSoulUpdateOpName(JsonObject obj)
    {
        return obj.TryGetPropertyValue("op", out JsonNode? opNode)
            && opNode is JsonValue opValue
            && opValue.TryGetValue<string>(out string? opName)
            && string.Equals(opName, SoulUpdateOp, StringComparison.Ordinal);
    }

    /// <summary>
    /// Parses and merges all captured payloads, then applies them atomically with
    /// <c>Confirm = false</c> and <c>DryRun = false</c> as an agent-origin change.
    /// Never throws for malformed payloads or memory validation failures.
    /// </summary>
    /// <remarks>
    /// <see cref="IMemoryService.Apply"/> has no turn_id parameter; the active turn
    /// registered through <see cref="IMemoryService.BeginTurn"/> supplies TurnId.
    /// </remarks>
    public static Task<SideChannelApplyResult> ApplyCapturedAsync(
        IMemoryService memoryService,
        string profileKey,
        string? sessionId,
        string? turnId,
        IReadOnlyList<string> rawPayloads,
        CancellationToken ct = default,
        IReadOnlyList<JsonObject>? alreadyAppliedOps = null)
    {
        ArgumentNullException.ThrowIfNull(memoryService);
        ArgumentException.ThrowIfNullOrWhiteSpace(profileKey);
        ct.ThrowIfCancellationRequested();
        _ = turnId;
        return Task.FromResult(
            ApplyCaptured(memoryService, profileKey, sessionId, rawPayloads, alreadyAppliedOps));
    }

    private static SideChannelApplyResult ApplyCaptured(
        IMemoryService memoryService,
        string profileKey,
        string? sessionId,
        IReadOnlyList<string>? rawPayloads,
        IReadOnlyList<JsonObject>? alreadyAppliedOps)
    {
        if (rawPayloads is null || rawPayloads.Count == 0)
        {
            return new SideChannelApplyResult { Status = SideChannelApplyStatus.None };
        }

        int blocksCount = rawPayloads.Count;
        long totalBytes = 0;
        foreach (string? payload in rawPayloads)
        {
            if (!string.IsNullOrEmpty(payload))
            {
                totalBytes += Encoding.UTF8.GetByteCount(payload);
                if (totalBytes > MaxPayloadBytes)
                {
                    return ParseFailure(
                        blocksCount,
                        MemoryErrorCodes.PayloadTooLarge,
                        "Captured memory payload exceeds the 64 KiB limit");
                }
            }
        }

        var mergedOps = new List<JsonObject>();
        var reasons = new List<string>();
        foreach (string? payload in rawPayloads)
        {
            if (string.IsNullOrWhiteSpace(payload))
            {
                return ParseFailure(
                    blocksCount,
                    MemoryErrorCodes.InvalidJson,
                    "Captured memory payload is empty");
            }

            JsonNode? node;
            try
            {
                node = JsonNode.Parse(payload);
            }
            catch (JsonException)
            {
                return ParseFailure(
                    blocksCount,
                    MemoryErrorCodes.InvalidJson,
                    "Captured memory payload is not valid JSON");
            }
            catch (ArgumentException)
            {
                return ParseFailure(
                    blocksCount,
                    MemoryErrorCodes.InvalidJson,
                    "Captured memory payload is not valid JSON");
            }

            if (node is JsonArray array)
            {
                if (!TryAppendOps(array, mergedOps, out string? arrayError))
                {
                    return ParseFailure(blocksCount, MemoryErrorCodes.ValidationError, arrayError!);
                }

                reasons.Add(DefaultReason);
                continue;
            }

            if (node is not JsonObject envelope)
            {
                return ParseFailure(
                    blocksCount,
                    MemoryErrorCodes.ValidationError,
                    "payload must be an object with an ops list or a JSON array of ops");
            }

            if (!envelope.TryGetPropertyValue("ops", out JsonNode? opsNode) || opsNode is not JsonArray opsArray)
            {
                return ParseFailure(
                    blocksCount,
                    MemoryErrorCodes.ValidationError,
                    "payload must be an object with an ops list or a JSON array of ops");
            }

            string reason = "";
            if (envelope.TryGetPropertyValue("reason", out JsonNode? reasonNode) && reasonNode is not null)
            {
                if (!JsonHelpers.TryGetString(reasonNode, out string? reasonText) || reasonText is null)
                {
                    return ParseFailure(
                        blocksCount,
                        MemoryErrorCodes.ValidationError,
                        "reason must be a string");
                }

                reason = reasonText.Trim();
            }

            if (!TryAppendOps(opsArray, mergedOps, out string? opsError))
            {
                return ParseFailure(blocksCount, MemoryErrorCodes.ValidationError, opsError!);
            }

            if (reason.Length > 0)
            {
                reasons.Add(reason);
            }
        }

        mergedOps = FilterAlreadyAppliedOps(mergedOps, alreadyAppliedOps);
        mergedOps = FilterMissingStructuredTargets(memoryService, profileKey, mergedOps);
        if (mergedOps.Count == 0)
        {
            return new SideChannelApplyResult
            {
                Status = SideChannelApplyStatus.NoOp,
                BlocksCount = blocksCount,
                OpsCount = 0,
            };
        }

        string mergedReason = string.Join("; ", reasons);
        if (Normalization.RuneLength(mergedReason) > MaxReasonChars)
        {
            mergedReason = Normalization.TakeRunes(mergedReason, MaxReasonChars);
        }

        var request = new OpsRequest
        {
            Ops = mergedOps,
            Reason = mergedReason,
            Confirm = false,
            DryRun = false,
        };

        try
        {
            ApplyResult result = memoryService.Apply(profileKey, request, MemoryOrigin.Agent, sessionId);
            if (result.NoOp)
            {
                return new SideChannelApplyResult
                {
                    Status = SideChannelApplyStatus.NoOp,
                    BlocksCount = blocksCount,
                    OpsCount = mergedOps.Count,
                    Summary = result.Summary,
                };
            }

            return new SideChannelApplyResult
            {
                Status = SideChannelApplyStatus.Applied,
                BlocksCount = blocksCount,
                OpsCount = mergedOps.Count,
                Revision = result.Rev,
                Summary = result.Summary,
            };
        }
        catch (MemoryOpError error)
        {
            string message = SanitizeMessage(error.Message);
            if (error.Code == MemoryErrorCodes.NeedsConfirmation)
            {
                return new SideChannelApplyResult
                {
                    Status = SideChannelApplyStatus.NeedsConfirmation,
                    BlocksCount = blocksCount,
                    OpsCount = mergedOps.Count,
                    Summary = message,
                    ErrorCode = error.Code,
                    ErrorMessage = message,
                    PendingContextNote = $"[BACKSEAT MEMORY HELD: {message}; ask the player to confirm before retrying]",
                };
            }

            return new SideChannelApplyResult
            {
                Status = SideChannelApplyStatus.Rejected,
                BlocksCount = blocksCount,
                OpsCount = mergedOps.Count,
                ErrorCode = error.Code,
                ErrorMessage = message,
                PendingContextNote = BuildRejectionNote(error.Code, message),
            };
        }
    }

    /// <summary>
    /// Builds the next-turn prompt note used when a side-channel op was rejected
    /// so the model never claims the failed write succeeded.
    /// </summary>
    public static string BuildRejectionNote(string? code, string? message)
    {
        string safeCode = string.IsNullOrWhiteSpace(code) ? "rejected" : code.Trim();
        string safeMessage = BuildProvenance.SanitizeUntrustedDisplay(
            string.IsNullOrWhiteSpace(message) ? "Memory update was rejected" : message,
            MaxMessageChars);
        if (safeMessage.Length == 0)
        {
            safeMessage = "Memory update was rejected";
        }

        return $"{NotSavedPrefix} ({safeCode}): {safeMessage}. Tell the player it was not saved and do not claim it succeeded.]";
    }

    private static List<JsonObject> FilterMissingStructuredTargets(
        IMemoryService memoryService,
        string profileKey,
        List<JsonObject> ops)
    {
        if (ops.Count == 0)
        {
            return ops;
        }

        MemoryView view;
        try
        {
            view = memoryService.View(profileKey);
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            return ops;
        }

        var goals = view.Goals
            .Select(goal => new StructuredEntry(goal.Id.Trim(), Normalization.NormalizeKey(goal.Text)))
            .ToList();
        var notes = view.Notes
            .Select(note => new StructuredEntry(note.Id.Trim(), Normalization.NormalizeKey(note.Text)))
            .ToList();
        bool dynamicGoalAdd = false;
        bool dynamicNoteAdd = false;
        var filtered = new List<JsonObject>(ops.Count);
        foreach (JsonObject op in ops)
        {
            if (!TryGetOpName(op, out string opName))
            {
                filtered.Add(op);
                continue;
            }

            if (opName is "goals.add" or "notes.add")
            {
                bool isNoteAdd = opName == "notes.add";
                string? explicitId = TryGetTrimmedField(op, "id");
                string addedTextKey = TryGetTextKey(op);
                List<StructuredEntry> target = isNoteAdd ? notes : goals;
                bool duplicateText = addedTextKey.Length > 0
                    && target.Any(entry => string.Equals(entry.TextKey, addedTextKey, StringComparison.Ordinal));
                if (!duplicateText)
                {
                    if (explicitId is null)
                    {
                        if (isNoteAdd)
                        {
                            dynamicNoteAdd = true;
                        }
                        else
                        {
                            dynamicGoalAdd = true;
                        }
                    }

                    target.Add(new StructuredEntry(explicitId ?? "", addedTextKey));
                }

                filtered.Add(op);
                continue;
            }

            if (opName is not ("goals.done" or "goals.remove" or "notes.remove"))
            {
                filtered.Add(op);
                continue;
            }

            // Leave malformed or extra-key payloads to normal schema validation.
            if (op.Count != 2)
            {
                filtered.Add(op);
                continue;
            }

            bool notesTarget = opName == "notes.remove";
            bool isRemoval = opName is "goals.remove" or "notes.remove";
            List<StructuredEntry> entries = notesTarget ? notes : goals;
            string? id = TryGetTrimmedField(op, "id");
            if (id is not null)
            {
                int matchIndex = entries.FindIndex(entry =>
                    entry.Id.Length > 0
                    && string.Equals(entry.Id, id, StringComparison.Ordinal));
                if (matchIndex < 0)
                {
                    bool dynamicAdd = notesTarget ? dynamicNoteAdd : dynamicGoalAdd;
                    if (dynamicAdd)
                    {
                        // A dynamic add may generate an ID only known at apply time;
                        // keep the follow-up intact rather than dropping a valid op.
                        filtered.Add(op);
                    }

                    continue;
                }

                filtered.Add(op);
                if (isRemoval)
                {
                    entries.RemoveAt(matchIndex);
                }

                continue;
            }

            string textKey = TryGetTextKey(op);
            if (textKey.Length == 0)
            {
                filtered.Add(op);
                continue;
            }

            int textIndex = entries.FindIndex(entry =>
                string.Equals(entry.TextKey, textKey, StringComparison.Ordinal));
            if (textIndex < 0)
            {
                continue;
            }

            filtered.Add(op);
            if (isRemoval)
            {
                entries.RemoveAt(textIndex);
            }
        }

        return filtered;
    }

    private static List<JsonObject> FilterAlreadyAppliedOps(
        List<JsonObject> ops,
        IReadOnlyList<JsonObject>? alreadyAppliedOps)
    {
        if (ops.Count == 0 || alreadyAppliedOps is null || alreadyAppliedOps.Count == 0)
        {
            return ops;
        }

        var filtered = new List<JsonObject>(ops.Count);
        foreach (JsonObject op in ops)
        {
            if (!alreadyAppliedOps.Any(applied => OpsMatch(op, applied)))
            {
                filtered.Add(op);
            }
        }

        return filtered;
    }

    private static bool OpsMatch(JsonObject candidate, JsonObject applied)
    {
        if (!TryGetOpName(candidate, out string candidateOp)
            || !TryGetOpName(applied, out string appliedOp)
            || !string.Equals(candidateOp, appliedOp, StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }

        if (string.Equals(candidateOp, SkillSupportMutations.OpName, StringComparison.OrdinalIgnoreCase))
        {
            string candidateSkill = GetNormalizedField(candidate, "skill");
            string appliedSkill = GetNormalizedField(applied, "skill");
            bool skillMatches = string.Equals(candidateSkill, appliedSkill, StringComparison.Ordinal)
                || candidateSkill.Length == 0
                || appliedSkill.Length == 0;
            return string.Equals(
                    GetNormalizedField(candidate, "action"),
                    GetNormalizedField(applied, "action"),
                    StringComparison.Ordinal)
                && skillMatches
                && string.Equals(
                    GetNormalizedField(candidate, "support"),
                    GetNormalizedField(applied, "support"),
                    StringComparison.Ordinal)
                && string.Equals(
                    GetNormalizedField(candidate, "replacement"),
                    GetNormalizedField(applied, "replacement"),
                    StringComparison.Ordinal);
        }

        return JsonNode.DeepEquals(WithoutReason(candidate), WithoutReason(applied));
    }

    private static string GetNormalizedField(JsonObject op, string name)
    {
        if (!op.TryGetPropertyValue(name, out JsonNode? node)
            || !JsonHelpers.TryGetString(node, out string? value)
            || value is null)
        {
            return "";
        }

        return Normalization.NormalizeKey(value);
    }

    private static JsonObject WithoutReason(JsonObject op)
    {
        var clone = (JsonObject)op.DeepClone();
        clone.Remove("reason");
        return clone;
    }

    private static bool TryGetOpName(JsonObject op, out string opName)
    {
        opName = "";
        if (!op.TryGetPropertyValue("op", out JsonNode? opNode)
            || !JsonHelpers.TryGetString(opNode, out string? parsed)
            || string.IsNullOrEmpty(parsed))
        {
            return false;
        }

        opName = parsed;
        return true;
    }

    private static string? TryGetTrimmedField(JsonObject op, string name)
    {
        if (!op.TryGetPropertyValue(name, out JsonNode? node)
            || !JsonHelpers.TryGetString(node, out string? text)
            || string.IsNullOrWhiteSpace(text))
        {
            return null;
        }

        return text.Trim();
    }

    private static string TryGetTextKey(JsonObject op)
    {
        if (!op.TryGetPropertyValue("text", out JsonNode? node)
            || !JsonHelpers.TryGetString(node, out string? text)
            || string.IsNullOrWhiteSpace(text))
        {
            return "";
        }

        return Normalization.NormalizeKey(text);
    }

    private sealed record StructuredEntry(string Id, string TextKey);

    private static bool TryAppendOps(JsonArray array, List<JsonObject> target, out string? error)
    {
        for (int index = 0; index < array.Count; index++)
        {
            if (array[index] is not JsonObject op)
            {
                error = $"ops[{index}] must be an object";
                return false;
            }

            target.Add((JsonObject)op.DeepClone());
        }

        error = null;
        return true;
    }

    private static string SanitizeMessage(string? message)
    {
        string text = string.IsNullOrWhiteSpace(message)
            ? "Memory update was rejected"
            : message.Trim();
        if (MemoryGuardrails.ContainsSecret(text))
        {
            return RenderedError;
        }

        return Normalization.RuneLength(text) > MaxMessageChars
            ? Normalization.TakeRunes(text, MaxMessageChars)
            : text;
    }

    private static SideChannelApplyResult ParseFailure(int blocksCount, string code, string message) =>
        new()
        {
            Status = SideChannelApplyStatus.ParseError,
            BlocksCount = blocksCount,
            OpsCount = 0,
            ErrorCode = code,
            ErrorMessage = message,
            PendingContextNote = BuildRejectionNote(code, message),
        };
}
