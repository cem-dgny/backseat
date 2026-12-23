using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Backseat.Core.Contracts;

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
