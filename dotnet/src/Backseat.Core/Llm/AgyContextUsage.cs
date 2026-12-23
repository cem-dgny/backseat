using System.Text.Json;
using Backseat.Core.Contracts;

namespace Backseat.Core.Llm;

/// <summary>
/// Parses token usage and context-window metadata from an <c>agy</c> result event.
/// </summary>
internal static class AgyContextUsage
{
    private static readonly string[] InputAliases =
    [
        "input_tokens",
        "inputTokens",
    ];

    private static readonly string[] OutputAliases =
    [
        "output_tokens",
        "outputTokens",
    ];

    private static readonly string[] CacheReadAliases =
    [
        "cache_read_tokens",
        "cache_read_input_tokens",
        "cacheReadTokens",
        "cacheReadInputTokens",
    ];

    private static readonly string[] CacheCreationAliases =
    [
        "cache_creation_tokens",
        "cache_creation_input_tokens",
        "cacheCreationTokens",
        "cacheCreationInputTokens",
    ];

    private static readonly string[] ThinkingAliases =
    [
        "thinking_tokens",
        "thinkingTokens",
    ];

    private static readonly string[] TotalAliases =
    [
        "total_tokens",
        "totalTokens",
    ];

    private static readonly string[] ContextWindowAliases =
    [
        "contextWindow",
        "context_window",
        "context_window_tokens",
        "contextWindowTokens",
    ];

    public static ContextUsageInfo? FromResult(JsonElement result, string fallbackModel)
    {
        if (result.ValueKind != JsonValueKind.Object)
        {
            return null;
        }

        JsonElement? usage = TryGetObject(result, "usage");
        JsonElement? modelUsage = TryGetObject(result, "modelUsage");

        bool hasTokens = false;
        TokenFields fields = default;
        if (usage is { } usageObject)
        {
            fields = ReadFields(usageObject, out hasTokens);
        }

        if (!hasTokens && modelUsage is { } modelUsageObject)
        {
            hasTokens = SumModelUsage(modelUsageObject, out fields);
        }

        bool hasExactWindow = TryFindExactWindow(
            result,
            usage,
            modelUsage,
            fallbackModel,
            out long exactWindow,
            out string? exactWindowModel);
        if (!hasTokens && !hasExactWindow)
        {
            return null;
        }

        string model = SelectModel(result, modelUsage, fallbackModel, exactWindowModel);
        long? contextWindow;
        bool isEstimatedWindow;
        if (hasExactWindow)
        {
            contextWindow = exactWindow;
            isEstimatedWindow = false;
        }
        else
        {
            contextWindow = ModelContextWindows.Lookup(model);
            isEstimatedWindow = contextWindow.HasValue;
        }

        long total = fields.HasTotal
            ? fields.Total
            : fields.Input + fields.Output + fields.CacheRead + fields.CacheCreation;
        return new ContextUsageInfo
        {
            InputTokens = fields.Input,
            OutputTokens = fields.Output,
            CacheReadTokens = fields.CacheRead,
            CacheCreationTokens = fields.CacheCreation,
            ThinkingTokens = fields.Thinking,
            TotalTokens = total,
            ContextWindowTokens = contextWindow,
            IsEstimatedWindow = isEstimatedWindow,
            Model = model,
        };
    }

    private static JsonElement? TryGetObject(JsonElement parent, string name)
    {
        if (parent.TryGetProperty(name, out JsonElement value)
            && value.ValueKind == JsonValueKind.Object)
        {
            return value;
        }

        return null;
    }

    private static TokenFields ReadFields(JsonElement usage, out bool hasAny)
    {
        bool any = false;
        long input = ReadField(usage, InputAliases, ref any);
        long output = ReadField(usage, OutputAliases, ref any);
        long cacheRead = ReadField(usage, CacheReadAliases, ref any);
        long cacheCreation = ReadField(usage, CacheCreationAliases, ref any);
        long thinking = ReadField(usage, ThinkingAliases, ref any);
        bool hasTotal = TryReadAlias(usage, TotalAliases, out long total);
        if (hasTotal)
        {
            any = true;
        }

        hasAny = any;
        return new TokenFields(input, output, cacheRead, cacheCreation, thinking, total, hasTotal);
    }

    private static long ReadField(JsonElement usage, string[] aliases, ref bool any)
    {
        if (TryReadAlias(usage, aliases, out long value))
        {
            any = true;
            return value;
        }

        return 0;
    }

    private static bool TryReadAlias(JsonElement usage, string[] aliases, out long value)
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

            value = ClampToken(number);
            return true;
        }

        value = 0;
        return false;
    }

    private static bool SumModelUsage(JsonElement modelUsage, out TokenFields fields)
    {
        bool any = false;
        long input = 0;
        long output = 0;
        long cacheRead = 0;
        long cacheCreation = 0;
        long thinking = 0;
        long total = 0;
        bool hasTotal = false;

        foreach (JsonProperty property in modelUsage.EnumerateObject())
        {
            if (property.Value.ValueKind != JsonValueKind.Object)
            {
                continue;
            }

            TokenFields entry = ReadFields(property.Value, out bool entryHasAny);
            if (!entryHasAny)
            {
                continue;
            }

            any = true;
            input += entry.Input;
            output += entry.Output;
            cacheRead += entry.CacheRead;
            cacheCreation += entry.CacheCreation;
            thinking += entry.Thinking;
            if (entry.HasTotal)
            {
                hasTotal = true;
                total += entry.Total;
            }
        }

        fields = new TokenFields(input, output, cacheRead, cacheCreation, thinking, total, hasTotal);
        return any;
    }

    private static bool TryFindExactWindow(
        JsonElement result,
        JsonElement? usage,
        JsonElement? modelUsage,
        string fallbackModel,
        out long window,
        out string? modelName)
    {
        modelName = null;
        if (TryReadPositiveAlias(result, ContextWindowAliases, out window))
        {
            return true;
        }

        if (usage is { } usageObject
            && TryReadPositiveAlias(usageObject, ContextWindowAliases, out window))
        {
            return true;
        }

        if (modelUsage is { } modelUsageObject)
        {
            string fallback = (fallbackModel ?? string.Empty).Trim();
            foreach (JsonProperty property in modelUsageObject.EnumerateObject())
            {
                if (property.Value.ValueKind == JsonValueKind.Object
                    && string.Equals(property.Name, fallback, StringComparison.OrdinalIgnoreCase)
                    && TryReadPositiveAlias(property.Value, ContextWindowAliases, out window))
                {
                    modelName = property.Name;
                    return true;
                }
            }

            foreach (JsonProperty property in modelUsageObject.EnumerateObject())
            {
                if (property.Value.ValueKind == JsonValueKind.Object
                    && TryReadPositiveAlias(property.Value, ContextWindowAliases, out window))
                {
                    modelName = property.Name;
                    return true;
                }
            }
        }

        window = 0;
        return false;
    }

    private static bool TryReadPositiveAlias(JsonElement parent, string[] aliases, out long value)
    {
        foreach (string alias in aliases)
        {
            if (!parent.TryGetProperty(alias, out JsonElement element)
                || element.ValueKind != JsonValueKind.Number
                || !element.TryGetDouble(out double number)
                || !double.IsFinite(number)
                || number <= 0.0)
            {
                continue;
            }

            long tokens = ClampToken(number);
            if (tokens > 0)
            {
                value = tokens;
                return true;
            }
        }

        value = 0;
        return false;
    }

    private static string SelectModel(
        JsonElement result,
        JsonElement? modelUsage,
        string fallbackModel,
        string? exactWindowModel)
    {
        if (result.TryGetProperty("model", out JsonElement modelElement)
            && modelElement.ValueKind == JsonValueKind.String)
        {
            return (modelElement.GetString() ?? string.Empty).Trim();
        }

        if (modelUsage is { } modelUsageObject)
        {
            string? name = SelectModelUsageName(modelUsageObject, fallbackModel, exactWindowModel);
            if (name is not null)
            {
                return name.Trim();
            }
        }

        return (fallbackModel ?? string.Empty).Trim();
    }

    private static string? SelectModelUsageName(
        JsonElement modelUsage,
        string fallbackModel,
        string? exactWindowModel)
    {
        string fallback = (fallbackModel ?? string.Empty).Trim();
        string? first = null;
        foreach (JsonProperty property in modelUsage.EnumerateObject())
        {
            if (property.Value.ValueKind != JsonValueKind.Object)
            {
                continue;
            }

            if (string.Equals(property.Name, fallback, StringComparison.OrdinalIgnoreCase))
            {
                return property.Name;
            }

            first ??= property.Name;
        }

        if (!string.IsNullOrWhiteSpace(exactWindowModel))
        {
            return exactWindowModel;
        }

        return first;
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

    private readonly record struct TokenFields(
        long Input,
        long Output,
        long CacheRead,
        long CacheCreation,
        long Thinking,
        long Total,
        bool HasTotal);
}
