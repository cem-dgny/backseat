using Backseat.Core.Contracts;

namespace Backseat.Core.Llm;

/// <summary>
/// Small documented context-window lookup table used only as a display estimate
/// when the backend does not report an exact window.
/// </summary>
public static class ModelContextWindows
{
    public static long? Lookup(string? model)
    {
        string value = (model ?? string.Empty).Trim().ToLowerInvariant();
        if (value.Length == 0)
        {
            return null;
        }

        if (value.Contains("claude-haiku-5-5", StringComparison.Ordinal))
        {
            return 102_400;
        }

        if (ContainsAny(
                value,
                "deepseek-v4.1-flash",
                "glm-5.4",
                "kimi-k3",
                "gemini-4-argon"))
        {
            return 1_048_576;
        }

        if (value.Contains("gemini-", StringComparison.Ordinal))
        {
            return 1_048_576;
        }

        if (value.Contains("claude", StringComparison.Ordinal))
        {
            return 200_000;
        }

        if (value.Contains("gpt-6.2-sol", StringComparison.Ordinal))
        {
            return 475_000;
        }

        if (value.Contains("gpt-4.1", StringComparison.Ordinal))
        {
            return 1_047_576;
        }

        if (ContainsAny(value, "gpt-4o", "gpt-4-turbo", "gpt-4"))
        {
            return 128_000;
        }

        if (value.Contains("gpt-3.5", StringComparison.Ordinal))
        {
            return 16_385;
        }

        if (IsOSeriesToken(value))
        {
            return 200_000;
        }

        return null;
    }

    public static ContextUsageInfo? Retarget(ContextUsageInfo? usage, string? model)
    {
        if (usage is null)
        {
            return null;
        }

        string nextModel = (model ?? string.Empty).Trim();
        if (string.Equals((usage.Model ?? string.Empty).Trim(), nextModel, StringComparison.OrdinalIgnoreCase))
        {
            return SnapshotRetargetClone(usage, nextModel, usage.ContextWindowTokens, usage.IsEstimatedWindow);
        }

        long? window = Lookup(nextModel);
        return SnapshotRetargetClone(usage, nextModel, window, window is not null);
    }

    private static ContextUsageInfo SnapshotRetargetClone(
        ContextUsageInfo usage,
        string model,
        long? window,
        bool estimated) => new()
    {
        InputTokens = usage.InputTokens,
        OutputTokens = usage.OutputTokens,
        CacheReadTokens = usage.CacheReadTokens,
        CacheCreationTokens = usage.CacheCreationTokens,
        ThinkingTokens = usage.ThinkingTokens,
        TotalTokens = usage.TotalTokens,
        ContextWindowTokens = window,
        IsEstimatedWindow = estimated,
        Model = model,
    };

    private static bool ContainsAny(string value, params string[] tokens)
    {
        foreach (string token in tokens)
        {
            if (value.Contains(token, StringComparison.Ordinal))
            {
                return true;
            }
        }

        return false;
    }

    private static bool IsOSeriesToken(string value)
    {
        if (value.Length < 2)
        {
            return false;
        }

        char prefix = value[0];
        char series = value[1];
        if (prefix != 'o' || series is not ('1' or '3' or '4'))
        {
            return false;
        }

        return value.Length == 2 || value[2] is '-' or '_';
    }
}
