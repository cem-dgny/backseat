using System.Text;
using System.Text.Json;
using Backseat.Core.Contracts;
using Backseat.Core.Llm;
using Backseat.Core.Tests.Infrastructure;
using Xunit;

namespace Backseat.Core.Tests.Llm;

[Collection("AgyBackend")]
public sealed class CodexRolloutUsageTests
{
    private const string ThreadId = "01a2cb6c-9e96-7372-aac9-5e10558acf1b";

    [Fact]
    public void TryReadLatest_returns_newest_token_count_and_exact_window()
    {
        using var temp = new TempDirectory();
        string home = temp.Combine("codex-home");
        string path = WriteRollout(
            home,
            ThreadId,
            """
            {"timestamp":"2026-12-31T09:00:00.000Z","type":"event_msg","payload":{"type":"token_count","info":{"last_token_usage":{"input_tokens":1000,"cached_input_tokens":100,"output_tokens":20,"reasoning_output_tokens":5},"model_context_window":999999}}}
            """,
            """
            {"timestamp":"2026-12-31T09:00:05.000Z","type":"event_msg","payload":{"type":"token_count","info":null}}
            """,
            """
            {"timestamp":"2026-12-31T09:00:10.000Z","type":"event_msg","payload":{"type":"token_count","info":{"total_token_usage":{"input_tokens":1090000,"output_tokens":900},"last_token_usage":{"input_tokens":58700,"cached_input_tokens":11520,"output_tokens":100,"reasoning_output_tokens":7},"last_usage_includes_reasoning":true,"model_context_window":475000}}}
            """);

        CodexRolloutUsageSample? sample = CodexRolloutUsage.TryReadLatest(home, ThreadId, "gpt-6.2-sol");

        Assert.NotNull(sample);
        ContextUsageInfo context = sample!.Context;
        Assert.Equal(58_700, context.InputTokens);
        Assert.Equal(100, context.OutputTokens);
        Assert.Equal(11_520, context.CacheReadTokens);
        Assert.Equal(7, context.ThinkingTokens);
        Assert.Equal(58_800, context.TotalTokens);
        Assert.Equal(475_000, context.ContextWindowTokens);
        Assert.False(context.IsEstimatedWindow);
        Assert.Equal("gpt-6.2-sol", context.Model);
        Assert.Equal(58_700, sample.Usage!["input_tokens"]);
        Assert.Equal(100, sample.Usage["output_tokens"]);
        Assert.True(File.Exists(path));
    }

    [Fact]
    public void TryReadLatest_dynamic_window_overrides_static_lookup_and_falls_back_when_missing()
    {
        using var temp = new TempDirectory();
        string home = temp.Combine("codex-home");
        WriteRollout(
            home,
            ThreadId,
            """
            {"type":"event_msg","payload":{"type":"token_count","info":{"last_token_usage":{"input_tokens":40000,"output_tokens":50},"model_context_window":410000}}}
            """);

        CodexRolloutUsageSample? exact = CodexRolloutUsage.TryReadLatest(home, ThreadId, "gpt-6.2-sol");

        Assert.NotNull(exact);
        Assert.Equal(410_000, exact!.Context.ContextWindowTokens);
        Assert.False(exact.Context.IsEstimatedWindow);

        string otherThread = "01a2cb6c-9e96-7372-aac9-5e10558acf1c";
        WriteRollout(
            home,
            otherThread,
            """
            {"type":"event_msg","payload":{"type":"token_count","info":{"last_token_usage":{"input_tokens":40000,"output_tokens":50}}}}
            """);

        CodexRolloutUsageSample? estimated = CodexRolloutUsage.TryReadLatest(home, otherThread, "gpt-6.2-sol");

        Assert.NotNull(estimated);
        Assert.Equal(475_000, estimated!.Context.ContextWindowTokens);
        Assert.True(estimated.Context.IsEstimatedWindow);
    }

    [Fact]
    public void TryReadLatest_returns_null_for_missing_malformed_or_unusable_rollouts()
    {
        using var temp = new TempDirectory();
        string home = temp.Combine("codex-home");
        Assert.Null(CodexRolloutUsage.TryReadLatest(home, ThreadId, "gpt-6.2-sol"));

        WriteRollout(
            home,
            ThreadId,
            "not json at all",
            """
            {"type":"event_msg","payload":{"type":"token_count","info":{"last_token_usage":{}}}}
            """,
            """
            {"type":"event_msg","payload":{"type":"token_count","info":{"last_token_usage":{"input_tokens":10},"model_context_window":0}}}
            """);

        CodexRolloutUsageSample? sample = CodexRolloutUsage.TryReadLatest(home, ThreadId, "unknown-model");

        Assert.NotNull(sample);
        Assert.Equal(10, sample!.Context.InputTokens);
        Assert.Null(sample.Context.ContextWindowTokens);
        Assert.False(sample.Context.IsEstimatedWindow);
        Assert.Null(CodexRolloutUsage.TryReadLatest(home, "..\\escape", "gpt-6.2-sol"));
    }

    [Fact]
    public async Task Backend_uses_rollout_last_token_usage_instead_of_cumulative_turn_completed()
    {
        using var temp = new TempDirectory();
        string home = temp.Combine("codex-home");
        FakeCliScript fake = FakeCliTestSupport.Create(temp, "codex", "codex", "normal");
        var setup = new FakeSessionSetup();
        setup.ExtraEnv["BACKSEAT_TEST_CODEX_THREAD_ID"] = ThreadId;
        WriteRollout(
            home,
            ThreadId,
            """
            {"type":"event_msg","payload":{"type":"token_count","info":{"last_token_usage":{"input_tokens":58700,"cached_input_tokens":11520,"output_tokens":100,"reasoning_output_tokens":7},"model_context_window":475000}}}
            """);
        await using var backend = new CodexCliBackend(
            new LlmConfig { Model = "gpt-6.2-sol", TurnTimeoutSeconds = 10 },
            workdir: temp.Combine("work"),
            sessionSetup: setup,
            binaryPath: fake.CmdPath,
            codexHome: home);
        await backend.StartAsync(AgyTestSupport.TestProfile());

        Assert.Equal("Hello world", await FakeCliTestSupport.AskAsync(backend, FakeCliTestSupport.Voice("first")));

        ContextUsageInfo usage = Assert.IsType<ContextUsageInfo>(backend.LastContextUsage);
        Assert.Equal(58_700, usage.InputTokens);
        Assert.Equal(100, usage.OutputTokens);
        Assert.Equal(58_800, usage.TotalTokens);
        Assert.Equal(475_000, usage.ContextWindowTokens);
        Assert.False(usage.IsEstimatedWindow);
        Assert.Equal(58_700, backend.LastUsage!["input_tokens"]);
        Assert.Equal("gpt-6.2-sol", usage.Model);
    }

    [Fact]
    public async Task Backend_falls_back_to_turn_completed_when_rollout_is_missing()
    {
        using var temp = new TempDirectory();
        FakeCliScript fake = FakeCliTestSupport.Create(temp, "codex", "codex", "normal");
        var setup = new FakeSessionSetup();
        setup.ExtraEnv["BACKSEAT_TEST_CODEX_THREAD_ID"] = ThreadId;
        await using var backend = new CodexCliBackend(
            new LlmConfig { Model = "gpt-6.2-sol", TurnTimeoutSeconds = 10 },
            workdir: temp.Combine("work"),
            sessionSetup: setup,
            binaryPath: fake.CmdPath,
            codexHome: temp.Combine("missing-codex-home"));
        await backend.StartAsync(AgyTestSupport.TestProfile());

        Assert.Equal("Hello world", await FakeCliTestSupport.AskAsync(backend, FakeCliTestSupport.Voice("first")));

        ContextUsageInfo usage = Assert.IsType<ContextUsageInfo>(backend.LastContextUsage);
        Assert.Equal(100, usage.InputTokens);
        Assert.Equal(20, usage.OutputTokens);
        Assert.Equal(120, usage.TotalTokens);
        Assert.Equal(475_000, usage.ContextWindowTokens);
        Assert.True(usage.IsEstimatedWindow);
        Assert.Equal(100, backend.LastUsage!["input_tokens"]);
    }

    private static string WriteRollout(string codexHome, string threadId, params string[] lines)
    {
        string directory = Path.Combine(codexHome, "sessions", "2026", "12", "31");
        Directory.CreateDirectory(directory);
        string path = Path.Combine(directory, $"rollout-2026-12-31T02-27-03-{threadId}.jsonl");
        var builder = new StringBuilder();
        builder.AppendLine("""{"timestamp":"2026-12-31T09:27:03.000Z","type":"session_meta","payload":{"id":"placeholder"}}""");
        foreach (string line in lines)
        {
            builder.AppendLine(line);
        }

        File.WriteAllText(path, builder.ToString(), new UTF8Encoding(encoderShouldEmitUTF8Identifier: false));
        return path;
    }
}
