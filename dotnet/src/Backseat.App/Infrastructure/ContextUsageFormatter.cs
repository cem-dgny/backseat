using System.Globalization;
using Backseat.Core.Contracts;

namespace Backseat.App.Infrastructure;

public enum ContextUsageBand
{
    Normal,
    Warning,
    Critical,
}

public static class ContextUsageFormatter
{
    public static string FormatTokens(long tokens)
    {
        long clamped = Math.Max(0, tokens);
        if (clamped < 1000)
        {
            return clamped.ToString(CultureInfo.InvariantCulture);
        }

        if (clamped < 1_000_000)
        {
            long tenths = (clamped + 50) / 100;
            if (tenths >= 10_000)
            {
                return "1M";
            }

            long whole = tenths / 10;
            long fraction = tenths % 10;
            return fraction == 0
                ? whole.ToString(CultureInfo.InvariantCulture) + "k"
                : $"{whole.ToString(CultureInfo.InvariantCulture)}.{fraction.ToString(CultureInfo.InvariantCulture)}k";
        }

        double millions = Math.Round(clamped / 1_000_000.0, 1, MidpointRounding.AwayFromZero);
        return millions.ToString("0.#", CultureInfo.InvariantCulture) + "M";
    }

    public static int Percent(ContextUsageInfo? usage)
    {
        if (usage?.ContextWindowTokens is not long window || window <= 0)
        {
            return 0;
        }

        double raw = Math.Floor(usage.TotalTokens * 100.0 / window);
        if (!double.IsFinite(raw))
        {
            return raw < 0 ? 0 : 100;
        }

        return (int)Math.Clamp(raw, 0, 100);
    }

    public static ContextUsageBand Band(ContextUsageInfo? usage)
    {
        if (usage?.ContextWindowTokens is not long window || window <= 0)
        {
            return ContextUsageBand.Normal;
        }

        double ratio = usage.TotalTokens / (double)window;
        if (ratio < 0.75)
        {
            return ContextUsageBand.Normal;
        }

        if (ratio < 0.90)
        {
            return ContextUsageBand.Warning;
        }

        return ContextUsageBand.Critical;
    }

    public static string FormatCompanion(ContextUsageInfo? usage)
    {
        if (usage is null)
        {
            return "No usage yet";
        }

        if (usage.ContextWindowTokens is long window && window > 0)
        {
            return $"{FormatTokens(usage.TotalTokens)} / {FormatTokens(window)} ({Percent(usage)}%)";
        }

        return $"{FormatTokens(usage.TotalTokens)} tokens";
    }

    public static string FormatHeader(ContextUsageInfo? usage)
    {
        if (usage is null)
        {
            return string.Empty;
        }

        if (usage.ContextWindowTokens is long window && window > 0)
        {
            return $"{FormatTokens(usage.TotalTokens)} \u00b7 {Percent(usage)}%";
        }

        return $"{FormatTokens(usage.TotalTokens)} ctx";
    }

    public static string FormatTooltip(ContextUsageInfo? usage)
    {
        if (usage is null)
        {
            return "No token usage yet";
        }

        string window = usage.ContextWindowTokens is long value && value > 0
            ? FormatTokens(value)
            : "Unknown";
        return string.Join(
            Environment.NewLine,
            $"Input: {FormatTokens(usage.InputTokens)}",
            $"Output: {FormatTokens(usage.OutputTokens)}",
            $"Cache read: {FormatTokens(usage.CacheReadTokens)}",
            $"Window: {window}");
    }
}
