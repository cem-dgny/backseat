using Backseat.Core.Contracts;
using Backseat.Core.Llm;
using Xunit;

namespace Backseat.Core.Tests.Llm;

public sealed class ModelContextWindowsRetargetTests
{
    private static ContextUsageInfo Usage(
        string model,
        long? window,
        bool estimated,
        long input = 10_000,
        long output = 2_000,
        long cacheRead = 3_000,
        long cacheCreation = 4_000,
        long thinking = 5_000,
        long total = 24_000) => new()
    {
        InputTokens = input,
        OutputTokens = output,
        CacheReadTokens = cacheRead,
        CacheCreationTokens = cacheCreation,
        ThinkingTokens = thinking,
        TotalTokens = total,
        ContextWindowTokens = window,
        IsEstimatedWindow = estimated,
        Model = model,
    };

    [Fact]
    public void Retarget_null_usage_stays_null()
    {
        Assert.Null(ModelContextWindows.Retarget(null, "gemini-4-neon-low"));
        Assert.Null(ModelContextWindows.Retarget(null, null));
    }

    [Fact]
    public void Retarget_changed_model_recomputes_estimate_and_copies_token_counts()
    {
        ContextUsageInfo usage = Usage("gemini-4-neon-low", 1_032_192, estimated: false);

        ContextUsageInfo retargeted = Assert.IsType<ContextUsageInfo>(
            ModelContextWindows.Retarget(usage, "claude-sonnet-5-5-high"));

        Assert.Equal("claude-sonnet-5-5-high", retargeted.Model);
        Assert.Equal(200_000, retargeted.ContextWindowTokens);
        Assert.True(retargeted.IsEstimatedWindow);
        Assert.Equal(10_000, retargeted.InputTokens);
        Assert.Equal(2_000, retargeted.OutputTokens);
        Assert.Equal(3_000, retargeted.CacheReadTokens);
        Assert.Equal(4_000, retargeted.CacheCreationTokens);
        Assert.Equal(5_000, retargeted.ThinkingTokens);
        Assert.Equal(24_000, retargeted.TotalTokens);
        Assert.NotSame(usage, retargeted);
    }

    [Fact]
    public void Retarget_gemini_estimate_uses_documented_window()
    {
        ContextUsageInfo usage = Usage("claude-sonnet-5-5-high", 200_000, estimated: true);

        ContextUsageInfo retargeted = Assert.IsType<ContextUsageInfo>(
            ModelContextWindows.Retarget(usage, "  gemini-4-hydrogen-high  "));

        Assert.Equal("gemini-4-hydrogen-high", retargeted.Model);
        Assert.Equal(1_048_576, retargeted.ContextWindowTokens);
        Assert.True(retargeted.IsEstimatedWindow);
        Assert.Equal(24_000, retargeted.TotalTokens);
    }

    [Fact]
    public void Retarget_unknown_model_clears_window_and_estimate_flag()
    {
        ContextUsageInfo usage = Usage("gemini-4-neon-low", 1_000_000, estimated: true);

        ContextUsageInfo retargeted = Assert.IsType<ContextUsageInfo>(
            ModelContextWindows.Retarget(usage, "mystery-model-x"));

        Assert.Equal("mystery-model-x", retargeted.Model);
        Assert.Null(retargeted.ContextWindowTokens);
        Assert.False(retargeted.IsEstimatedWindow);
        Assert.Equal(10_000, retargeted.InputTokens);
        Assert.Equal(24_000, retargeted.TotalTokens);
    }

    [Fact]
    public void Retarget_empty_model_clears_window_and_estimate_flag()
    {
        ContextUsageInfo usage = Usage("gemini-4-neon-low", 1_048_576, estimated: true);

        ContextUsageInfo retargeted = Assert.IsType<ContextUsageInfo>(
            ModelContextWindows.Retarget(usage, null));

        Assert.Equal("", retargeted.Model);
        Assert.Null(retargeted.ContextWindowTokens);
        Assert.False(retargeted.IsEstimatedWindow);
        Assert.Equal(24_000, retargeted.TotalTokens);
    }

    [Fact]
    public void Retarget_same_model_preserves_exact_window_and_estimated_flag()
    {
        ContextUsageInfo usage = Usage("claude-sonnet-5-5-high", 123_456, estimated: false);

        ContextUsageInfo retargeted = Assert.IsType<ContextUsageInfo>(
            ModelContextWindows.Retarget(usage, "  CLAUDE-sonnet-5-5-high  "));

        Assert.Equal("CLAUDE-sonnet-5-5-high", retargeted.Model);
        Assert.Equal(123_456, retargeted.ContextWindowTokens);
        Assert.False(retargeted.IsEstimatedWindow);
        Assert.Equal(10_000, retargeted.InputTokens);
        Assert.Equal(24_000, retargeted.TotalTokens);
        Assert.NotSame(usage, retargeted);
    }

    [Fact]
    public void Retarget_same_unknown_model_preserves_window_and_estimated_flag()
    {
        ContextUsageInfo usage = Usage("custom-model", 64_000, estimated: true);

        ContextUsageInfo retargeted = Assert.IsType<ContextUsageInfo>(
            ModelContextWindows.Retarget(usage, "custom-model"));

        Assert.Equal("custom-model", retargeted.Model);
        Assert.Equal(64_000, retargeted.ContextWindowTokens);
        Assert.True(retargeted.IsEstimatedWindow);
    }

    [Theory]
    [InlineData("gemini-helium-low", 1_048_576)]
    [InlineData("gemini-helium-medium", 1_048_576)]
    [InlineData("gemini-helium-high", 1_048_576)]
    [InlineData("gemini-helium-xhigh", 1_048_576)]
    [InlineData("gemini-pro-orchestrator", 1_048_576)]
    [InlineData("gemini-pro-orchestrator-neon", 1_048_576)]
    [InlineData("gemini-5-pro", 1_048_576)]
    public void Lookup_includes_helium_orchestrator_and_future_gemini_models(string model, long expected)
    {
        Assert.Equal(expected, ModelContextWindows.Lookup(model));
    }

    [Theory]
    [InlineData("deepseek-v4.1-flash", 1_048_576)]
    [InlineData("opencode-go/deepseek-v4.1-flash", 1_048_576)]
    [InlineData("glm-5.4", 1_048_576)]
    [InlineData("opencode-go/glm-5.4", 1_048_576)]
    [InlineData("kimi-k3", 1_048_576)]
    [InlineData("opencode-go/kimi-k3", 1_048_576)]
    [InlineData("gemini-4-argon", 1_048_576)]
    [InlineData("opencode-go/gemini-4-argon", 1_048_576)]
    [InlineData("claude-haiku-5-5", 102_400)]
    [InlineData("opencode-go/claude-haiku-5-5", 102_400)]
    [InlineData("  OPENCODE-GO/CLAUDE-HAIKU-5-5  ", 102_400)]
    [InlineData("gpt-6.2-sol", 475_000)]
    public void Lookup_includes_multi_provider_curated_models(string model, long expected)
    {
        Assert.Equal(expected, ModelContextWindows.Lookup(model));
    }

    [Theory]
    [InlineData("gpt-5.4")]
    [InlineData("gpt-5.4-mini")]
    [InlineData("gpt-5.3-codex")]
    [InlineData("gpt-5.5")]
    [InlineData("gpt-6-luna")]
    public void Lookup_leaves_codex_and_unlisted_models_unknown(string model)
    {
        Assert.Null(ModelContextWindows.Lookup(model));
    }

    [Fact]
    public void Retarget_omp_model_uses_documented_estimate_and_marks_estimated()
    {
        ContextUsageInfo usage = Usage("gemini-4-neon-low", 1_048_576, estimated: false);

        ContextUsageInfo retargeted = Assert.IsType<ContextUsageInfo>(
            ModelContextWindows.Retarget(usage, "opencode-go/deepseek-v4.1-flash"));

        Assert.Equal("opencode-go/deepseek-v4.1-flash", retargeted.Model);
        Assert.Equal(1_048_576, retargeted.ContextWindowTokens);
        Assert.True(retargeted.IsEstimatedWindow);
        Assert.Equal(24_000, retargeted.TotalTokens);
    }

    [Fact]
    public void Retarget_claude_haiku_omp_model_uses_100k_before_generic_claude()
    {
        ContextUsageInfo usage = Usage("deepseek-v4.1-flash", 1_048_576, estimated: true);

        ContextUsageInfo retargeted = Assert.IsType<ContextUsageInfo>(
            ModelContextWindows.Retarget(usage, "opencode-go/claude-haiku-5-5"));

        Assert.Equal("opencode-go/claude-haiku-5-5", retargeted.Model);
        Assert.Equal(102_400, retargeted.ContextWindowTokens);
        Assert.True(retargeted.IsEstimatedWindow);
        Assert.Equal(24_000, retargeted.TotalTokens);
    }

    [Fact]
    public void Retarget_unknown_codex_model_clears_window_and_preserves_tokens()
    {
        ContextUsageInfo usage = Usage("claude-opus-5-5", 200_000, estimated: true);

        ContextUsageInfo retargeted = Assert.IsType<ContextUsageInfo>(
            ModelContextWindows.Retarget(usage, "gpt-5.4"));

        Assert.Equal("gpt-5.4", retargeted.Model);
        Assert.Null(retargeted.ContextWindowTokens);
        Assert.False(retargeted.IsEstimatedWindow);
        Assert.Equal(10_000, retargeted.InputTokens);
        Assert.Equal(2_000, retargeted.OutputTokens);
        Assert.Equal(3_000, retargeted.CacheReadTokens);
        Assert.Equal(4_000, retargeted.CacheCreationTokens);
        Assert.Equal(5_000, retargeted.ThinkingTokens);
        Assert.Equal(24_000, retargeted.TotalTokens);
        Assert.NotSame(usage, retargeted);
    }
}
