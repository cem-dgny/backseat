using Backseat.App.Infrastructure;
using Backseat.Core.Contracts;
using Xunit;

namespace Backseat.App.Tests.Ui;

public sealed class ContextUsageFormatterTests
{
    private static ContextUsageInfo Usage(
        long total,
        long? window,
        long input = 0,
        long output = 0,
        long cacheRead = 0) => new()
        {
            InputTokens = input,
            OutputTokens = output,
            CacheReadTokens = cacheRead,
            CacheCreationTokens = 0,
            ThinkingTokens = 0,
            TotalTokens = total,
            ContextWindowTokens = window,
            IsEstimatedWindow = window is not null,
            Model = "gemini-4-neon-low",
        };

    [Theory]
    [InlineData(0, "0")]
    [InlineData(12, "12")]
    [InlineData(950, "950")]
    [InlineData(999, "999")]
    [InlineData(1000, "1k")]
    [InlineData(14200, "14.2k")]
    [InlineData(999500, "999.5k")]
    [InlineData(999949, "999.9k")]
    [InlineData(999950, "1M")]
    [InlineData(999999, "1M")]
    [InlineData(1000000, "1M")]
    [InlineData(1048576, "1M")]
    [InlineData(1050000, "1.1M")]
    [InlineData(14200000, "14.2M")]
    [InlineData(-5, "0")]
    public void FormatTokens_uses_compact_invariant_units(long tokens, string expected)
    {
        Assert.Equal(expected, ContextUsageFormatter.FormatTokens(tokens));
    }

    [Theory]
    [InlineData(999_950, "1M")]
    [InlineData(999_999, "1M")]
    public void FormatTokens_promotes_rounded_thousands_to_one_million(long tokens, string expected)
    {
        string formatted = ContextUsageFormatter.FormatTokens(tokens);
        Assert.Equal(expected, formatted);
        Assert.DoesNotContain("1000k", formatted, StringComparison.Ordinal);
    }

    [Fact]
    public void Percent_floors_clamps_and_returns_zero_when_window_unknown()
    {
        Assert.Equal(0, ContextUsageFormatter.Percent(null));
        Assert.Equal(0, ContextUsageFormatter.Percent(Usage(14200, null)));
        Assert.Equal(0, ContextUsageFormatter.Percent(Usage(14200, 0)));
        Assert.Equal(0, ContextUsageFormatter.Percent(Usage(14200, -100)));
        Assert.Equal(1, ContextUsageFormatter.Percent(Usage(14200, 1_000_000)));
        Assert.Equal(99, ContextUsageFormatter.Percent(Usage(999_999, 1_000_000)));
        Assert.Equal(100, ContextUsageFormatter.Percent(Usage(2_000_000, 1_000_000)));
        Assert.Equal(0, ContextUsageFormatter.Percent(Usage(-500, 1_000_000)));
        Assert.Equal(50, ContextUsageFormatter.Percent(Usage(500, 1000)));
    }

    [Fact]
    public void Band_uses_normal_warning_critical_boundaries()
    {
        Assert.Equal(ContextUsageBand.Normal, ContextUsageFormatter.Band(null));
        Assert.Equal(ContextUsageBand.Normal, ContextUsageFormatter.Band(Usage(90_000, null)));
        Assert.Equal(ContextUsageBand.Normal, ContextUsageFormatter.Band(Usage(90_000, 0)));
        Assert.Equal(ContextUsageBand.Normal, ContextUsageFormatter.Band(Usage(74_999, 100_000)));
        Assert.Equal(ContextUsageBand.Warning, ContextUsageFormatter.Band(Usage(75_000, 100_000)));
        Assert.Equal(ContextUsageBand.Warning, ContextUsageFormatter.Band(Usage(89_999, 100_000)));
        Assert.Equal(ContextUsageBand.Critical, ContextUsageFormatter.Band(Usage(90_000, 100_000)));
        Assert.Equal(ContextUsageBand.Critical, ContextUsageFormatter.Band(Usage(150_000, 100_000)));
    }

    [Fact]
    public void FormatCompanion_shows_percent_only_when_window_is_known()
    {
        Assert.Equal("No usage yet", ContextUsageFormatter.FormatCompanion(null));
        Assert.Equal("14.2k / 1M (1%)", ContextUsageFormatter.FormatCompanion(Usage(14200, 1_000_000)));
        Assert.Equal("0 / 1M (0%)", ContextUsageFormatter.FormatCompanion(Usage(0, 1_000_000)));
        Assert.Equal("14.2k tokens", ContextUsageFormatter.FormatCompanion(Usage(14200, null)));
        Assert.Equal("14.2k tokens", ContextUsageFormatter.FormatCompanion(Usage(14200, 0)));
    }

    [Fact]
    public void FormatHeader_shows_compact_bullet_or_ctx_fallback()
    {
        Assert.Equal(string.Empty, ContextUsageFormatter.FormatHeader(null));
        Assert.Equal("14.2k \u00b7 1%", ContextUsageFormatter.FormatHeader(Usage(14200, 1_000_000)));
        Assert.Equal("14.2k ctx", ContextUsageFormatter.FormatHeader(Usage(14200, null)));
        Assert.Equal("14.2k ctx", ContextUsageFormatter.FormatHeader(Usage(14200, 0)));
    }

    [Fact]
    public void FormatTooltip_renders_exact_four_lines_and_unknown_window()
    {
        Assert.Equal("No token usage yet", ContextUsageFormatter.FormatTooltip(null));

        ContextUsageInfo known = Usage(14200, 1_000_000, input: 12000, output: 2200, cacheRead: 500);
        string[] lines = ContextUsageFormatter.FormatTooltip(known)
            .Split(Environment.NewLine, StringSplitOptions.None);
        Assert.Equal(
            [
                "Input: 12k",
                "Output: 2.2k",
                "Cache read: 500",
                "Window: 1M",
            ],
            lines);

        ContextUsageInfo unknown = Usage(14200, null, input: 12000, output: 2200, cacheRead: 0);
        Assert.Equal(
            [
                "Input: 12k",
                "Output: 2.2k",
                "Cache read: 0",
                "Window: Unknown",
            ],
            ContextUsageFormatter.FormatTooltip(unknown).Split(Environment.NewLine, StringSplitOptions.None));
        Assert.DoesNotContain("\u2014", ContextUsageFormatter.FormatTooltip(known));
    }
}
