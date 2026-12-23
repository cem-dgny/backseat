using Backseat.Core.Contracts;
using Backseat.Core.Llm;
using Backseat.Core.Tests.Infrastructure;
using Xunit;

namespace Backseat.Core.Tests.Llm;

[Collection("AgyBackend")]
public sealed class AgyContextUsageTests
{
    private static async Task<AgyBackend> StartAsync(
        TempDirectory temp,
        LlmConfig? cfg = null,
        Action<string>? onRecycle = null,
        string mode = "context_matrix")
    {
        string logPath = temp.Combine("agy-" + Guid.NewGuid().ToString("N") + ".log");
        var backend = new AgyBackend(
            cfg ?? new LlmConfig { TurnTimeoutSeconds = 10 },
            cmdOverride: AgyTestSupport.FakeAgyCommand(mode, logPath),
            workdir: temp.Combine("work-" + Guid.NewGuid().ToString("N")),
            onRecycle: onRecycle);
        await backend.StartAsync(AgyTestSupport.TestProfile());
        return backend;
    }

    private static Task<string> AskAsync(AgyBackend backend, string marker)
        => AgyTestSupport.AskAsync(backend, AgyTestSupport.Voice(marker));

    [Theory]
    [InlineData("gemini-4-neon-low", 1048576L)]
    [InlineData("  GEMINI-4-PRO  ", 1048576L)]
    [InlineData("gemini-helium-low", 1048576L)]
    [InlineData("gemini-helium-xhigh", 1048576L)]
    [InlineData("gemini-pro-orchestrator", 1048576L)]
    [InlineData("gemini-pro-orchestrator-neon", 1048576L)]
    [InlineData("gemini-3-flash", 1048576L)]
    [InlineData("gemini-2.5-pro", 1048576L)]
    [InlineData("gemini-2.0-flash", 1048576L)]
    [InlineData("gemini-1.5-pro", 1048576L)]
    [InlineData("my-gemini-4-custom", 1048576L)]
    [InlineData("claude-sonnet-4", 200000L)]
    [InlineData("Claude-3-5-Sonnet", 200000L)]
    [InlineData("gpt-4.1", 1047576L)]
    [InlineData("gpt-4.1-mini", 1047576L)]
    [InlineData("gpt-4o-mini", 128000L)]
    [InlineData("gpt-4-turbo", 128000L)]
    [InlineData("gpt-4", 128000L)]
    [InlineData("gpt-3.5-turbo", 16385L)]
    [InlineData("o1", 200000L)]
    [InlineData("o1-mini", 200000L)]
    [InlineData("o3_deep", 200000L)]
    [InlineData("o4-mini", 200000L)]
    public void Model_context_window_lookup_table(string model, long expected)
    {
        Assert.Equal(expected, ModelContextWindows.Lookup(model));
    }

    [Theory]
    [InlineData("o1x")]
    [InlineData("o10")]
    [InlineData("o2")]
    [InlineData("o3x")]
    [InlineData("o4.1")]
    [InlineData("unknown-model")]
    [InlineData("")]
    [InlineData("   ")]
    public void Model_context_window_lookup_returns_null_for_unknown_models(string model)
    {
        Assert.Null(ModelContextWindows.Lookup(model));
    }

    [Fact]
    public void Model_context_window_lookup_returns_null_for_null()
    {
        Assert.Null(ModelContextWindows.Lookup(null));
    }

    [Fact]
    public async Task Parses_snake_case_usage_and_estimates_fallback_window()
    {
        using var temp = new TempDirectory();
        await using AgyBackend backend = await StartAsync(temp);

        Assert.Equal("", await AskAsync(backend, "CASE_SNAKE_ALL"));

        ContextUsageInfo usage = Assert.IsType<ContextUsageInfo>(backend.LastContextUsage);
        Assert.Equal(100, usage.InputTokens);
        Assert.Equal(20, usage.OutputTokens);
        Assert.Equal(30, usage.CacheReadTokens);
        Assert.Equal(5, usage.CacheCreationTokens);
        Assert.Equal(7, usage.ThinkingTokens);
        Assert.Equal(125, usage.TotalTokens);
        Assert.Equal(1048576, usage.ContextWindowTokens);
        Assert.True(usage.IsEstimatedWindow);
        Assert.Equal("gemini-4-neon-low", usage.Model);
        Assert.NotNull(backend.LastUsage);
        Assert.Equal(100, backend.LastUsage!["input_tokens"]);
    }

    [Fact]
    public async Task Parses_camel_case_aliases_and_computes_total_without_explicit_total()
    {
        using var temp = new TempDirectory();
        await using AgyBackend backend = await StartAsync(temp);

        Assert.Equal("", await AskAsync(backend, "CASE_ALIASES_NO_TOTAL"));

        ContextUsageInfo usage = Assert.IsType<ContextUsageInfo>(backend.LastContextUsage);
        Assert.Equal(1000, usage.InputTokens);
        Assert.Equal(200, usage.OutputTokens);
        Assert.Equal(300, usage.CacheReadTokens);
        Assert.Equal(40, usage.CacheCreationTokens);
        Assert.Equal(9, usage.ThinkingTokens);
        Assert.Equal(1540, usage.TotalTokens);
        Assert.Equal(200000, usage.ContextWindowTokens);
        Assert.True(usage.IsEstimatedWindow);
        Assert.Equal("claude-sonnet-4", usage.Model);
    }

    [Fact]
    public async Task Parses_camel_case_total_and_exact_context_window_and_truncates_numbers()
    {
        using var temp = new TempDirectory();
        await using AgyBackend backend = await StartAsync(temp);

        Assert.Equal("", await AskAsync(backend, "CASE_CAMEL_EXACT_WINDOW"));

        ContextUsageInfo usage = Assert.IsType<ContextUsageInfo>(backend.LastContextUsage);
        Assert.Equal(11, usage.InputTokens);
        Assert.Equal(4, usage.OutputTokens);
        Assert.Equal(1, usage.CacheReadTokens);
        Assert.Equal(2, usage.CacheCreationTokens);
        Assert.Equal(3, usage.ThinkingTokens);
        Assert.Equal(30, usage.TotalTokens);
        Assert.Equal(500000, usage.ContextWindowTokens);
        Assert.False(usage.IsEstimatedWindow);
        Assert.Equal("custom-model", usage.Model);
    }

    [Fact]
    public async Task Parses_all_exact_context_window_key_variants()
    {
        using var temp = new TempDirectory();
        await using AgyBackend backend = await StartAsync(temp);

        await AskAsync(backend, "CASE_CONTEXT_WINDOW_SNAKE");
        ContextUsageInfo snake = Assert.IsType<ContextUsageInfo>(backend.LastContextUsage);
        Assert.Equal(5, snake.InputTokens);
        Assert.Equal(1, snake.OutputTokens);
        Assert.Equal(6, snake.TotalTokens);
        Assert.Equal(123456, snake.ContextWindowTokens);
        Assert.False(snake.IsEstimatedWindow);
        Assert.Equal("gemini-4-neon-low", snake.Model);

        await AskAsync(backend, "CASE_USAGE_WINDOW_VARIANTS");
        ContextUsageInfo snakeTokens = Assert.IsType<ContextUsageInfo>(backend.LastContextUsage);
        Assert.Equal(222222, snakeTokens.ContextWindowTokens);
        Assert.False(snakeTokens.IsEstimatedWindow);
        Assert.Equal("unknown-model-x", snakeTokens.Model);

        await AskAsync(backend, "CASE_USAGE_CAMEL_WINDOW");
        ContextUsageInfo camelTokens = Assert.IsType<ContextUsageInfo>(backend.LastContextUsage);
        Assert.Equal(333333, camelTokens.ContextWindowTokens);
        Assert.False(camelTokens.IsEstimatedWindow);
        Assert.Equal("gemini-4-neon-low", camelTokens.Model);
    }

    [Fact]
    public async Task Parses_model_usage_by_summing_entries_and_prefers_matching_window()
    {
        using var temp = new TempDirectory();
        await using AgyBackend backend = await StartAsync(temp);

        await AskAsync(backend, "CASE_MODEL_USAGE_SUM");
        ContextUsageInfo summed = Assert.IsType<ContextUsageInfo>(backend.LastContextUsage);
        Assert.Equal(150, summed.InputTokens);
        Assert.Equal(15, summed.OutputTokens);
        Assert.Equal(20, summed.CacheReadTokens);
        Assert.Equal(4, summed.CacheCreationTokens);
        Assert.Equal(2, summed.ThinkingTokens);
        Assert.Equal(189, summed.TotalTokens);
        Assert.Equal(1048576, summed.ContextWindowTokens);
        Assert.False(summed.IsEstimatedWindow);
        Assert.Equal("gemini-4-neon-low", summed.Model);

        await AskAsync(backend, "CASE_MODEL_USAGE_FIRST_WINDOW");
        ContextUsageInfo first = Assert.IsType<ContextUsageInfo>(backend.LastContextUsage);
        Assert.Equal(11, first.InputTokens);
        Assert.Equal(6, first.OutputTokens);
        Assert.Equal(17, first.TotalTokens);
        Assert.Equal(400000, first.ContextWindowTokens);
        Assert.False(first.IsEstimatedWindow);
        Assert.Equal("claude-opus-4", first.Model);
    }

    [Fact]
    public async Task Parses_total_only_negative_clamping_window_only_and_unknown_model()
    {
        using var temp = new TempDirectory();
        await using AgyBackend backend = await StartAsync(temp);

        await AskAsync(backend, "CASE_USAGE_ONLY_TOTAL");
        ContextUsageInfo totalOnly = Assert.IsType<ContextUsageInfo>(backend.LastContextUsage);
        Assert.Equal(42, totalOnly.TotalTokens);
        Assert.Equal(0, totalOnly.InputTokens);
        Assert.Equal(0, totalOnly.OutputTokens);
        Assert.Equal(0, totalOnly.CacheReadTokens);
        Assert.Equal(0, totalOnly.CacheCreationTokens);
        Assert.Equal(0, totalOnly.ThinkingTokens);
        Assert.Equal(1048576, totalOnly.ContextWindowTokens);
        Assert.True(totalOnly.IsEstimatedWindow);

        await AskAsync(backend, "CASE_NEGATIVE_AND_ZERO");
        ContextUsageInfo clamped = Assert.IsType<ContextUsageInfo>(backend.LastContextUsage);
        Assert.Equal(0, clamped.InputTokens);
        Assert.Equal(0, clamped.OutputTokens);
        Assert.Equal(10, clamped.CacheReadTokens);
        Assert.Equal(10, clamped.TotalTokens);
        Assert.True(clamped.IsEstimatedWindow);

        await AskAsync(backend, "CASE_WINDOW_ONLY");
        ContextUsageInfo windowOnly = Assert.IsType<ContextUsageInfo>(backend.LastContextUsage);
        Assert.Equal(0, windowOnly.TotalTokens);
        Assert.Equal(64000, windowOnly.ContextWindowTokens);
        Assert.False(windowOnly.IsEstimatedWindow);
        Assert.Equal("custom-z", windowOnly.Model);

        await AskAsync(backend, "CASE_UNKNOWN_MODEL");
        ContextUsageInfo unknown = Assert.IsType<ContextUsageInfo>(backend.LastContextUsage);
        Assert.Equal(10, unknown.InputTokens);
        Assert.Equal(10, unknown.TotalTokens);
        Assert.Null(unknown.ContextWindowTokens);
        Assert.False(unknown.IsEstimatedWindow);
        Assert.Equal("mystery-model", unknown.Model);
    }

    [Fact]
    public async Task Missing_usage_and_non_object_result_leave_last_context_usage_unchanged()
    {
        using var temp = new TempDirectory();
        await using AgyBackend backend = await StartAsync(temp);

        await AskAsync(backend, "CASE_NO_USAGE");
        Assert.Null(backend.LastContextUsage);

        await AskAsync(backend, "CASE_SNAKE_ALL");
        ContextUsageInfo first = Assert.IsType<ContextUsageInfo>(backend.LastContextUsage);

        await AskAsync(backend, "CASE_NO_USAGE");
        Assert.Same(first, backend.LastContextUsage);

        await AskAsync(backend, "CASE_NON_OBJECT");
        Assert.Same(first, backend.LastContextUsage);

        await backend.StartAsync(AgyTestSupport.TestProfile());
        Assert.Null(backend.LastContextUsage);
        await AskAsync(backend, "CASE_NO_USAGE");
        Assert.Null(backend.LastContextUsage);
    }

    [Fact]
    public async Task Error_result_records_context_usage_before_throwing()
    {
        using var temp = new TempDirectory();
        await using AgyBackend backend = await StartAsync(temp);

        InvalidOperationException error = await Assert.ThrowsAsync<InvalidOperationException>(
            () => AskAsync(backend, "CASE_ERROR_USAGE"));

        Assert.Contains("boom", error.Message);
        ContextUsageInfo usage = Assert.IsType<ContextUsageInfo>(backend.LastContextUsage);
        Assert.Equal(10, usage.InputTokens);
        Assert.Equal(10, usage.TotalTokens);
        Assert.Equal(55555, usage.ContextWindowTokens);
        Assert.False(usage.IsEstimatedWindow);
    }

    [Fact]
    public async Task Start_clears_last_context_usage()
    {
        using var temp = new TempDirectory();
        await using AgyBackend backend = await StartAsync(temp);

        await AskAsync(backend, "CASE_SNAKE_ALL");
        Assert.NotNull(backend.LastContextUsage);

        await backend.StartAsync(AgyTestSupport.TestProfile());
        Assert.Null(backend.LastContextUsage);

        await AskAsync(backend, "CASE_SNAKE_ALL");
        Assert.NotNull(backend.LastContextUsage);
    }

    [Fact]
    public async Task Compaction_and_prewarm_leave_last_context_usage_unchanged()
    {
        using var temp = new TempDirectory();
        await using AgyBackend backend = await StartAsync(
            temp,
            new LlmConfig { TurnTimeoutSeconds = 10, CompactPrewarm = true });

        await AskAsync(backend, "CASE_SNAKE_ALL");
        ContextUsageInfo usage = Assert.IsType<ContextUsageInfo>(backend.LastContextUsage);

        var accepted = new List<string>();
        CompactResult result = await backend.CompactAsync(
            AgyCommand.LoadCompactionRequest(),
            reply =>
            {
                accepted.Add(reply);
                return new ApplyResult();
            },
            CancellationToken.None,
            5.0);

        Assert.Equal("done", result.Outcome);
        Assert.True(result.Prewarmed);
        Assert.Same(usage, backend.LastContextUsage);

        await AskAsync(backend, "CASE_NO_USAGE");
        Assert.Same(usage, backend.LastContextUsage);
    }

    [Fact]
    public async Task Recycle_clears_last_context_usage_before_next_turn()
    {
        using var temp = new TempDirectory();
        var recycles = new List<string>();
        await using AgyBackend backend = await StartAsync(
            temp,
            new LlmConfig
            {
                TurnTimeoutSeconds = 10,
                MaxTurns = 1,
                IdleResetSeconds = 0,
                CompactPrewarm = false,
            },
            recycles.Add);

        await AskAsync(backend, "CASE_SNAKE_ALL");
        Assert.NotNull(backend.LastContextUsage);

        await AskAsync(backend, "CASE_NO_USAGE");
        Assert.Null(backend.LastContextUsage);
        Assert.Equal(["reached max_turns=1"], recycles);
    }

    [Fact]
    public async Task Model_usage_exact_window_label_wins_over_helper_entry_with_tokens()
    {
        using var temp = new TempDirectory();
        await using AgyBackend backend = await StartAsync(temp);

        await AskAsync(backend, "CASE_MODEL_USAGE_EXACT_WINDOW_LABEL");

        ContextUsageInfo usage = Assert.IsType<ContextUsageInfo>(backend.LastContextUsage);
        Assert.Equal("primary-model", usage.Model);
        Assert.Equal(1048576, usage.ContextWindowTokens);
        Assert.False(usage.IsEstimatedWindow);
        Assert.Equal(5, usage.InputTokens);
        Assert.Equal(5, usage.TotalTokens);
    }

    [Fact]
    public async Task Cancelled_mid_turn_respawn_clears_last_context_usage()
    {
        using var temp = new TempDirectory();
        await using AgyBackend backend = await StartAsync(
            temp,
            new LlmConfig { TurnTimeoutSeconds = 10, CompactPrewarm = false });

        await AskAsync(backend, "CASE_SNAKE_ALL");
        Assert.NotNull(backend.LastContextUsage);

        using var cts = new CancellationTokenSource();
        await using IAsyncEnumerator<string> enumerator = backend
            .AskStreamAsync(AgyTestSupport.Voice("CASE_SLOW_HANG"), cts.Token)
            .GetAsyncEnumerator();
        Assert.True(await enumerator.MoveNextAsync());
        Assert.Equal("partial ", enumerator.Current);

        cts.Cancel();
        Assert.False(await enumerator.MoveNextAsync());
        Assert.False(backend.IsRunning);
        Assert.Null(backend.LastContextUsage);

        await AskAsync(backend, "CASE_NO_USAGE");
        Assert.Null(backend.LastContextUsage);
    }

    [Fact]
    public async Task Exited_process_respawn_clears_last_context_usage()
    {
        using var temp = new TempDirectory();
        await using AgyBackend backend = await StartAsync(
            temp,
            new LlmConfig { TurnTimeoutSeconds = 10, CompactPrewarm = false });

        await AskAsync(backend, "CASE_EXIT_AFTER");
        Assert.NotNull(backend.LastContextUsage);
        DateTime deadline = DateTime.UtcNow.AddSeconds(3);
        while (backend.IsRunning && DateTime.UtcNow < deadline)
        {
            await Task.Delay(20);
        }

        Assert.False(backend.IsRunning);

        await AskAsync(backend, "CASE_NO_USAGE");
        Assert.Null(backend.LastContextUsage);
    }
}
