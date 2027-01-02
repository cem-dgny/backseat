using System.Text.Json;
using Backseat.Core.Contracts;

namespace Backseat.Core.Llm;

/// <summary>
/// Shared read-only token/context parser for Claude, Codex, and pi CLI JSON
/// output. Mirrors <see cref="AgyContextUsage"/> conventions.
/// </summary>
internal static class CliContextUsage
{
    private static readonly string[] InputAliases = ["input_tokens", "inputTokens"];
    private static readonly string[] OutputAliases = ["output_tokens", "outputTokens"];
    private static readonly string[] ClaudeCacheReadAliases =
        ["cache_read_input_tokens", "cacheReadInputTokens"];
    private static readonly string[] ClaudeCacheCreationAliases =
        ["cache_creation_input_tokens", "cacheCreationInputTokens"];
    private static readonly string[] ThinkingAliases = ["thinking_tokens", "thinkingTokens"];
    private static readonly string[] ContextWindowAliases =
        ["contextWindow", "context_window", "context_window_tokens", "contextWindowTokens"];

    private static readonly string[] PiInputAliases = ["input", "input_tokens", "inputTokens"];
    private static readonly string[] PiOutputAliases = ["output", "output_tokens", "outputTokens"];
    private static readonly string[] PiCacheReadAliases =
        ["cacheRead", "cache_read", "cache_read_tokens", "cacheReadTokens", "cache_read_input_tokens"];
    private static readonly string[] PiCacheWriteAliases =
        ["cacheWrite", "cache_write", "cache_write_tokens", "cacheWriteTokens", "cache_creation_input_tokens"];
    private static readonly string[] PiReasoningAliases =
        ["reasoningTokens", "reasoning_tokens", "thinking_tokens", "thinkingTokens"];
    private static readonly string[] TotalAliases = ["totalTokens", "total_tokens"];

    private static readonly string[] CodexInputAliases = ["input_tokens", "inputTokens"];
    private static readonly string[] CodexOutputAliases = ["output_tokens", "outputTokens"];
    private static readonly string[] CodexCachedAliases = ["cached_input_tokens", "cachedInputTokens"];
    private static readonly string[] CodexReasoningAliases =
        ["reasoning_output_tokens", "reasoningOutputTokens"];
    private static readonly string[] CodexContextWindowAliases =
    [
        "model_context_window",
        "modelContextWindow",
        "context_window",
        "contextWindow",
        "context_window_tokens",
        "contextWindowTokens",
    ];

    public static ContextUsageInfo? FromClaudeResult(JsonElement result, string fallbackModel)
        => FromClaudeResult(result, fallbackModel, reportedModel: null);

    public static ContextUsageInfo? FromClaudeResult(
        JsonElement result,
        string fallbackModel,
        string? reportedModel)
    {
        if (result.ValueKind != JsonValueKind.Object)
        {
            return null;
        }

        JsonElement? usage = TryGetObject(result, "usage", out JsonElement usageValue)
            ? usageValue
            : null;
        JsonElement? modelUsage = TryGetObject(result, "modelUsage", out JsonElement modelUsageValue)
            ? modelUsageValue
            : null;

        bool hasTokens = false;
        long input = 0;
        long output = 0;
        long cacheRead = 0;
        long cacheCreation = 0;
        long thinking = 0;
        if (usage is { } usageObject)
        {
            hasTokens = ReadClaudeUsageFields(
                usageObject,
                out input,
                out output,
                out cacheRead,
                out cacheCreation,
                out thinking);
        }

        if (!hasTokens && modelUsage is { } modelUsageObject)
        {
            hasTokens = SumClaudeModelUsage(
                modelUsageObject,
                out input,
                out output,
                out cacheRead,
                out cacheCreation,
                out thinking);
        }

        string resultModel = (GetString(result, "model") ?? string.Empty).Trim();
        string reported = (reportedModel ?? string.Empty).Trim();
        string configured = (fallbackModel ?? string.Empty).Trim();
        string firstModelUsageKey = FirstModelUsageKey(modelUsage);

        bool hasExactWindow = TryFindClaudeWindow(
            result,
            usage,
            modelUsage,
            reported,
            resultModel,
            configured,
            out long exactWindow);

        string lookupModel = reported.Length > 0
            ? reported
            : resultModel.Length > 0
                ? resultModel
                : firstModelUsageKey.Length > 0
                    ? firstModelUsageKey
                    : configured;
        long? contextWindow;
        bool isEstimatedWindow;
        if (hasExactWindow)
        {
            contextWindow = exactWindow;
            isEstimatedWindow = false;
        }
        else
        {
            contextWindow = ModelContextWindows.Lookup(lookupModel);
            if (contextWindow is null && configured.Length > 0)
            {
                contextWindow = ModelContextWindows.Lookup(configured);
            }

            if (contextWindow is null && firstModelUsageKey.Length > 0)
            {
                contextWindow = ModelContextWindows.Lookup(firstModelUsageKey);
            }

            isEstimatedWindow = contextWindow.HasValue;
        }

        if (!hasTokens && !hasExactWindow)
        {
            return null;
        }

        string model = configured.Length > 0
            ? configured
            : lookupModel.Length > 0
                ? lookupModel
                : resultModel;

        return new ContextUsageInfo
        {
            InputTokens = input,
            OutputTokens = output,
            CacheReadTokens = cacheRead,
            CacheCreationTokens = cacheCreation,
            ThinkingTokens = thinking,
            TotalTokens = input + output + cacheRead + cacheCreation,
            ContextWindowTokens = contextWindow,
            IsEstimatedWindow = isEstimatedWindow,
            Model = model,
        };
    }

    public static ContextUsageInfo? FromPiAssistant(JsonElement message, string fallbackModel)
    {
        if (message.ValueKind != JsonValueKind.Object)
        {
            return null;
        }

        string? role = GetString(message, "role");
        if (!string.IsNullOrEmpty(role)
            && !string.Equals(role, "assistant", StringComparison.OrdinalIgnoreCase))
        {
            return null;
        }

        JsonElement? usage = TryGetObject(message, "usage", out JsonElement usageValue)
            ? usageValue
            : null;
        if (usage is not { } usageObject)
        {
            return null;
        }

        bool hasTokens = ReadPiUsageFields(
            usageObject,
            out long input,
            out long output,
            out long cacheRead,
            out long cacheWrite,
            out long reasoning,
            out long total,
            out bool hasTotal);
        if (!hasTokens)
        {
            return null;
        }

        string configured = (fallbackModel ?? string.Empty).Trim();
        string cliModel = (GetString(message, "model") ?? string.Empty).Trim();
        string provider = (GetString(message, "provider") ?? string.Empty).Trim();
        string reported = cliModel;
        if (reported.Length > 0
            && provider.Length > 0
            && !reported.Contains('/', StringComparison.Ordinal))
        {
            reported = $"{provider}/{reported}";
        }

        string model = configured.Length > 0 ? configured : reported;
        long? contextWindow = ModelContextWindows.Lookup(model);
        if (contextWindow is null && reported.Length > 0)
        {
            contextWindow = ModelContextWindows.Lookup(reported);
        }

        if (contextWindow is null && cliModel.Length > 0)
        {
            contextWindow = ModelContextWindows.Lookup(cliModel);
        }

        long totalTokens = hasTotal && total > 0
            ? total
            : input + output + cacheRead + cacheWrite;

        return new ContextUsageInfo
        {
            InputTokens = input,
            OutputTokens = output,
            CacheReadTokens = cacheRead,
            CacheCreationTokens = cacheWrite,
            ThinkingTokens = reasoning,
            TotalTokens = totalTokens,
            ContextWindowTokens = contextWindow,
            IsEstimatedWindow = contextWindow.HasValue,
            Model = model,
        };
    }

    public static ContextUsageInfo? FromCodexTurnCompleted(JsonElement turnCompleted, string fallbackModel)
    {
        if (turnCompleted.ValueKind != JsonValueKind.Object)
        {
            return null;
        }

        JsonElement? usage = TryGetObject(turnCompleted, "usage", out JsonElement usageValue)
            ? usageValue
            : null;
        if (usage is not { } usageObject)

        {
            return null;
        }

        bool any = false;
        long input = ReadField(usageObject, CodexInputAliases, ref any);
        long output = ReadField(usageObject, CodexOutputAliases, ref any);
        long cached = ReadField(usageObject, CodexCachedAliases, ref any);
        long reasoning = ReadField(usageObject, CodexReasoningAliases, ref any);
        if (!any)
        {
            return null;
        }

        string model = (fallbackModel ?? string.Empty).Trim();
        long? contextWindow = ModelContextWindows.Lookup(model);
        return new ContextUsageInfo
        {
            InputTokens = input,
            OutputTokens = output,
            CacheReadTokens = cached,
            CacheCreationTokens = 0,
            ThinkingTokens = reasoning,
            TotalTokens = input + output,
            ContextWindowTokens = contextWindow,
            IsEstimatedWindow = contextWindow.HasValue,
            Model = model,
        };
    }

    /// <summary>
    /// Parses the newest rollout token_count info. Codex reports per-turn
    /// window occupancy through last_token_usage plus model_context_window,
    /// unlike the thread-cumulative turn.completed usage payload.
    /// </summary>
    public static ContextUsageInfo? FromCodexTokenCountInfo(
        JsonElement info,
        string fallbackModel,
        out IReadOnlyDictionary<string, long>? rawUsage)
    {
        rawUsage = null;
        if (info.ValueKind != JsonValueKind.Object)
        {
            return null;
        }

        if (!TryGetObject(info, "last_token_usage", out JsonElement last)
            && !TryGetObject(info, "lastTokenUsage", out last))
        {
            return null;
        }

        bool any = false;
        long input = ReadField(last, CodexInputAliases, ref any);
        long output = ReadField(last, CodexOutputAliases, ref any);
        long cached = ReadField(last, CodexCachedAliases, ref any);
        long reasoning = ReadField(last, CodexReasoningAliases, ref any);
        if (!any)
        {
            return null;
        }

        rawUsage = ReadRawUsage(last);
        string model = (fallbackModel ?? string.Empty).Trim();
        bool hasExactWindow = TryReadPositiveAlias(info, CodexContextWindowAliases, out long exactWindow);
        long? contextWindow = hasExactWindow ? exactWindow : ModelContextWindows.Lookup(model);
        return new ContextUsageInfo
        {
            InputTokens = input,
            OutputTokens = output,
            CacheReadTokens = cached,
            CacheCreationTokens = 0,
            ThinkingTokens = reasoning,
            TotalTokens = input + output,
            ContextWindowTokens = contextWindow,
            IsEstimatedWindow = !hasExactWindow && contextWindow.HasValue,
            Model = model,
        };
    }

    /// <summary>
    /// Captures raw numeric top-level usage fields for <c>LastUsage</c>.
    /// </summary>
    public static IReadOnlyDictionary<string, long>? ReadRawUsage(JsonElement? usage)
    {
        if (usage is not { ValueKind: JsonValueKind.Object } usageObject)
        {
            return null;
        }

        var captured = new Dictionary<string, long>(StringComparer.Ordinal);
        foreach (JsonProperty property in usageObject.EnumerateObject())
        {
            if (property.Value.ValueKind == JsonValueKind.Number
                && property.Value.TryGetDouble(out double number)
                && double.IsFinite(number))
            {
                captured[property.Name] = ClampToken(number);
            }
        }

        return captured.Count > 0 ? captured : null;
    }

    private static bool ReadClaudeUsageFields(
        JsonElement usage,
        out long input,
        out long output,
        out long cacheRead,
        out long cacheCreation,
        out long thinking)
    {
        bool any = false;
        input = ReadField(usage, InputAliases, ref any);
        output = ReadField(usage, OutputAliases, ref any);
        cacheRead = ReadField(usage, ClaudeCacheReadAliases, ref any);
        cacheCreation = ReadField(usage, ClaudeCacheCreationAliases, ref any);

        thinking = 0;
        if (TryGetObject(usage, "output_tokens_details", out JsonElement details))
        {
            thinking = ReadField(details, ThinkingAliases, ref any);
        }

        if (thinking == 0 && TryReadAlias(usage, ThinkingAliases, out double flatThinking))
        {
            any = true;
            thinking = ClampToken(flatThinking);
        }

        return any;
    }

    private static bool SumClaudeModelUsage(
        JsonElement modelUsage,
        out long input,
        out long output,
        out long cacheRead,
        out long cacheCreation,
        out long thinking)
    {
        bool any = false;
        input = 0;
        output = 0;
        cacheRead = 0;
        cacheCreation = 0;
        thinking = 0;
        foreach (JsonProperty property in modelUsage.EnumerateObject())
        {
            if (property.Value.ValueKind != JsonValueKind.Object)
            {
                continue;
            }

            if (!ReadClaudeUsageFields(
                    property.Value,
                    out long entryInput,
                    out long entryOutput,
                    out long entryCacheRead,
                    out long entryCacheCreation,
                    out long entryThinking))
            {
                continue;
            }

            any = true;
            input += entryInput;
            output += entryOutput;
            cacheRead += entryCacheRead;
            cacheCreation += entryCacheCreation;
            thinking += entryThinking;
        }

        return any;
    }

    private static bool TryFindClaudeWindow(
        JsonElement result,
        JsonElement? usage,
        JsonElement? modelUsage,
        string reportedModel,
        string resultModel,
        string configuredModel,
        out long window)
    {
        string[] preferredModels = [reportedModel, resultModel, configuredModel];
        if (modelUsage is { } modelUsageObject)
        {
            foreach (string preferred in preferredModels)
            {
                if (preferred.Length > 0
                    && TryGetModelUsageEntry(modelUsageObject, preferred, out JsonElement entry)
                    && TryReadPositiveAlias(entry, ContextWindowAliases, out window))
                {
                    return true;
                }
            }

            foreach (JsonProperty property in modelUsageObject.EnumerateObject())
            {
                if (property.Value.ValueKind == JsonValueKind.Object
                    && TryReadPositiveAlias(property.Value, ContextWindowAliases, out window))
                {
                    return true;
                }
            }
        }

        if (TryReadPositiveAlias(result, ContextWindowAliases, out window))
        {
            return true;
        }

        if (usage is { } usageObject
            && TryReadPositiveAlias(usageObject, ContextWindowAliases, out window))
        {
            return true;
        }

        window = 0;
        return false;
    }

    private static bool TryGetModelUsageEntry(
        JsonElement modelUsage,
        string model,
        out JsonElement entry)
    {
        foreach (JsonProperty property in modelUsage.EnumerateObject())
        {
            if (property.Value.ValueKind == JsonValueKind.Object
                && string.Equals(property.Name, model, StringComparison.OrdinalIgnoreCase))
            {
                entry = property.Value;
                return true;
            }
        }

        entry = default;
        return false;
    }

    private static string FirstModelUsageKey(JsonElement? modelUsage)
    {
        if (modelUsage is not { } modelUsageObject)
        {
            return string.Empty;
        }

        foreach (JsonProperty property in modelUsageObject.EnumerateObject())
        {
            if (property.Value.ValueKind == JsonValueKind.Object)
            {
                return property.Name;
            }
        }

        return string.Empty;
    }

    private static bool ReadPiUsageFields(
        JsonElement usage,
        out long input,
        out long output,
        out long cacheRead,
        out long cacheWrite,
        out long reasoning,
        out long total,
        out bool hasTotal)
    {
        bool any = false;
        input = ReadField(usage, PiInputAliases, ref any);
        output = ReadField(usage, PiOutputAliases, ref any);
        cacheRead = ReadField(usage, PiCacheReadAliases, ref any);
        cacheWrite = ReadField(usage, PiCacheWriteAliases, ref any);
        reasoning = ReadField(usage, PiReasoningAliases, ref any);
        hasTotal = TryReadAlias(usage, TotalAliases, out double totalValue);
        total = hasTotal ? ClampToken(totalValue) : 0;
        if (hasTotal)
        {
            any = true;
        }

        return any;
    }

    private static long ReadField(JsonElement usage, string[] aliases, ref bool any)
    {
        if (TryReadAlias(usage, aliases, out double value))
        {
            any = true;
            return ClampToken(value);
        }

        return 0;
    }

    private static bool TryReadAlias(JsonElement usage, string[] aliases, out double value)
    {
        foreach (string alias in aliases)
        {
            if (!usage.TryGetProperty(alias, out JsonElement element)
                || element.ValueKind != JsonValueKind.Number
                || !element.TryGetDouble(out double number)
                || !double.IsFinite(number))
            {
                continue;
            }

            value = number;
            return true;
        }

        value = 0;
        return false;
    }

    private static bool TryReadPositiveAlias(JsonElement parent, string[] aliases, out long value)
    {
        if (TryReadAlias(parent, aliases, out double number) && number > 0.0)
        {
            value = ClampToken(number);
            return value > 0;
        }

        value = 0;
        return false;
    }

    private static bool TryGetObject(JsonElement parent, string name, out JsonElement value)
    {
        if (parent.ValueKind == JsonValueKind.Object
            && parent.TryGetProperty(name, out value)
            && value.ValueKind == JsonValueKind.Object)
        {
            return true;
        }

        value = default;
        return false;
    }

    private static string? GetString(JsonElement element, string property)
    {
        if (element.ValueKind == JsonValueKind.Object
            && element.TryGetProperty(property, out JsonElement value)
            && value.ValueKind == JsonValueKind.String)
        {
            return value.GetString();
        }

        return null;
    }

    private static long ClampToken(double number)
    {
        if (!double.IsFinite(number) || number <= 0.0)
        {
            return 0;
        }

        double truncated = Math.Truncate(number);
        if (truncated >= long.MaxValue)
        {
            return long.MaxValue;
        }

        return (long)truncated;
    }
}
