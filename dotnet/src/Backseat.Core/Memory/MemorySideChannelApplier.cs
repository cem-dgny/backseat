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
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(memoryService);
        ArgumentException.ThrowIfNullOrWhiteSpace(profileKey);
        ct.ThrowIfCancellationRequested();
        _ = turnId;
        return Task.FromResult(ApplyCaptured(memoryService, profileKey, sessionId, rawPayloads));
    }

    private static SideChannelApplyResult ApplyCaptured(
        IMemoryService memoryService,
        string profileKey,
        string? sessionId,
        IReadOnlyList<string>? rawPayloads)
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
            };
        }
    }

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
        };
}
