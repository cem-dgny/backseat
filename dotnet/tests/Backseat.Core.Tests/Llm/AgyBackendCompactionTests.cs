using System.Text.Json;
using Backseat.Core.Contracts;
using Backseat.Core.Llm;
using Backseat.Core.Tests.Infrastructure;
using Xunit;

namespace Backseat.Core.Tests.Llm;

[Collection("AgyBackend")]
public sealed class AgyBackendCompactionTests
{
    private const string CompactReply =
        "{\"current_goal\":[\"Finish Act 3\"],\"recent_decisions\":[\"Dropped Volcano\"],\"open_questions\":[],\"active_warnings\":[]}";

    [Fact]
    public void Load_compaction_request_extracts_marker_block()
    {
        string request = AgyCommand.LoadCompactionRequest();
        Assert.StartsWith("[BACKSEAT COMPACTION REQUEST]", request);
        Assert.EndsWith("[/BACKSEAT COMPACTION REQUEST]", request);
        Assert.Contains("\"current_goal\":[]", request);
        Assert.Equal(
            AgyCommand.CompactPrewarmPrompt,
            "[BACKSEAT SESSION SEED]\nDo not call any tools. Do not address the player. Reply with exactly: OK\n[/BACKSEAT SESSION SEED]");
    }

    [Fact]
    public async Task Compact_happy_path_without_prewarm_respawns_fresh_session()
    {
        using var temp = new TempDirectory();
        string logPath = temp.Combine("agy.log");
        await using AgyBackend backend = new(
            new LlmConfig { TurnTimeoutSeconds = 10, CompactPrewarm = false },
            cmdOverride: AgyTestSupport.FakeAgyCommand("normal", logPath),
            workdir: temp.Combine("work"));
        await backend.StartAsync(AgyTestSupport.TestProfile());
        Assert.Equal("Hello 1 world", await AgyTestSupport.AskAsync(backend, AgyTestSupport.Voice("first question")));
        Assert.Equal(1, backend.TurnCount);
        int firstPid = AgyTestSupport.ReadLog(logPath)[0].GetProperty("pid").GetInt32();

        var replies = new List<string>();
        CompactResult result = await backend.CompactAsync(
            AgyCommand.LoadCompactionRequest(),
            reply => { replies.Add(reply); return new ApplyResult(); },
            CancellationToken.None,
            5.0);

        Assert.Equal(new CompactResult("done", "", false), result);
        Assert.Equal([CompactReply], replies);
        Assert.Equal(0, backend.TurnCount);

        Assert.Equal("Hello 1 world", await AgyTestSupport.AskAsync(backend, AgyTestSupport.Voice("fresh question")));
        List<JsonElement> entries = AgyTestSupport.ReadLog(logPath);
        JsonElement freshEntry = entries[^1];
        Assert.NotEqual(firstPid, freshEntry.GetProperty("pid").GetInt32());
        string content = freshEntry.GetProperty("content").GetString()!;
        Assert.Contains("[SYSTEM INSTRUCTIONS]", content);
        Assert.EndsWith("User question: fresh question", content);
        Assert.Equal(1, backend.TurnCount);
    }

    [Fact]
    public async Task Compact_uses_result_response_fallback_without_deltas()
    {
        using var temp = new TempDirectory();
        string logPath = temp.Combine("agy.log");
        await using AgyBackend backend = new(
            new LlmConfig { TurnTimeoutSeconds = 10, CompactPrewarm = false },
            cmdOverride: AgyTestSupport.FakeAgyCommand("no_deltas", logPath),
            workdir: temp.Combine("work"));
        await backend.StartAsync(AgyTestSupport.TestProfile());
        Assert.Equal("Hello 1 world", await AgyTestSupport.AskAsync(backend, AgyTestSupport.Voice("first question")));

        var replies = new List<string>();
        CompactResult result = await backend.CompactAsync(
            AgyCommand.LoadCompactionRequest(),
            reply => { replies.Add(reply); return new ApplyResult(); },
            CancellationToken.None,
            5.0);

        Assert.Equal("done", result.Outcome);
        Assert.False(result.Prewarmed);
        Assert.Equal([CompactReply], replies);
    }

    [Fact]
    public async Task Compact_with_prewarm_seeds_turn_zero_and_keeps_same_process()
    {
        using var temp = new TempDirectory();
        string logPath = temp.Combine("agy.log");
        await using AgyBackend backend = new(
            new LlmConfig { TurnTimeoutSeconds = 10, CompactPrewarm = true },
            cmdOverride: AgyTestSupport.FakeAgyCommand("normal", logPath),
            workdir: temp.Combine("work"));
        await backend.StartAsync(AgyTestSupport.TestProfile());
        Assert.Equal("Hello 1 world", await AgyTestSupport.AskAsync(backend, AgyTestSupport.Voice("first question")));
        int firstPid = AgyTestSupport.ReadLog(logPath)[0].GetProperty("pid").GetInt32();

        var replies = new List<string>();
        CompactResult result = await backend.CompactAsync(
            AgyCommand.LoadCompactionRequest(),
            reply => { replies.Add(reply); return new ApplyResult(); },
            CancellationToken.None,
            5.0);

        Assert.Equal(new CompactResult("done", "", true), result);
        Assert.Equal([CompactReply], replies);
        Assert.Equal(0, backend.TurnCount);

        JsonElement seedEntry = await AgyTestSupport.WaitForLogAsync(
            logPath,
            entry => entry.GetProperty("content").GetString()!.Contains("[BACKSEAT SESSION SEED]", StringComparison.Ordinal));
        int seedPid = seedEntry.GetProperty("pid").GetInt32();
        Assert.NotEqual(firstPid, seedPid);
        string seedContent = seedEntry.GetProperty("content").GetString()!;
        Assert.Contains("[SYSTEM INSTRUCTIONS]", seedContent);
        Assert.Contains("[BACKSEAT SESSION SEED]", seedContent);
        Assert.EndsWith("[/BACKSEAT SESSION SEED]", seedContent);

        Assert.Equal("Hello 1 world", await AgyTestSupport.AskAsync(backend, AgyTestSupport.Voice("fresh question")));
        List<JsonElement> entries = AgyTestSupport.ReadLog(logPath);
        JsonElement freshEntry = entries[^1];
        Assert.Equal(seedPid, freshEntry.GetProperty("pid").GetInt32());
        string freshContent = freshEntry.GetProperty("content").GetString()!;
        Assert.DoesNotContain("[SYSTEM INSTRUCTIONS]", freshContent);
        Assert.EndsWith("User question: fresh question", freshContent);
        Assert.Equal(1, backend.TurnCount);
    }

    [Fact]
    public async Task Compact_cancel_during_summary_terminates_and_skips_accept()
    {
        using var temp = new TempDirectory();
        string logPath = temp.Combine("agy.log");
        await using AgyBackend backend = new(
            new LlmConfig { TurnTimeoutSeconds = 10, CompactPrewarm = true },
            cmdOverride: AgyTestSupport.FakeAgyCommand("compact_cancel", logPath),
            workdir: temp.Combine("work"));
        await backend.StartAsync(AgyTestSupport.TestProfile());
        Assert.Equal("Hello 1 world", await AgyTestSupport.AskAsync(backend, AgyTestSupport.Voice("first question")));

        var replies = new List<string>();
        using var cts = new CancellationTokenSource();
        Task<CompactResult> task = backend.CompactAsync(
            AgyCommand.LoadCompactionRequest(),
            reply => { replies.Add(reply); return new ApplyResult(); },
            cts.Token,
            10.0);
        Task logTask = AgyTestSupport.WaitForLogAsync(
            logPath,
            entry => entry.GetProperty("content").GetString()!.Contains("[BACKSEAT COMPACTION REQUEST]", StringComparison.Ordinal));
        Task first = await Task.WhenAny(logTask, task);
        if (first == task)
        {
            CompactResult early = await task;
            Assert.Fail($"compact completed before request log: {early.Outcome} {early.Error}");
        }
        await logTask;
        cts.Cancel();
        CompactResult result = await task.WaitAsync(TimeSpan.FromSeconds(5));

        Assert.Equal("cancelled", result.Outcome);
        Assert.Empty(replies);
        Assert.False(backend.IsRunning);
    }

    [Fact]
    public async Task Compact_cancel_during_prewarm_respawns_clean_session()
    {
        using var temp = new TempDirectory();
        string logPath = temp.Combine("agy.log");
        await using AgyBackend backend = new(
            new LlmConfig { TurnTimeoutSeconds = 10, CompactPrewarm = true },
            cmdOverride: AgyTestSupport.FakeAgyCommand("prewarm_cancel", logPath),
            workdir: temp.Combine("work"));
        await backend.StartAsync(AgyTestSupport.TestProfile());
        Assert.Equal("Hello 1 world", await AgyTestSupport.AskAsync(backend, AgyTestSupport.Voice("first question")));
        int firstPid = AgyTestSupport.ReadLog(logPath)[0].GetProperty("pid").GetInt32();

        var replies = new List<string>();
        using var cts = new CancellationTokenSource();
        Task<CompactResult> task = backend.CompactAsync(
            AgyCommand.LoadCompactionRequest(),
            reply => { replies.Add(reply); return new ApplyResult(); },
            cts.Token,
            5.0);
        JsonElement seedEntry = await AgyTestSupport.WaitForLogAsync(
            logPath,
            entry => entry.GetProperty("content").GetString()!.Contains("[BACKSEAT SESSION SEED]", StringComparison.Ordinal));
        int seedPid = seedEntry.GetProperty("pid").GetInt32();
        Assert.Contains("[SYSTEM INSTRUCTIONS]", seedEntry.GetProperty("content").GetString());
        cts.Cancel();
        CompactResult result = await task.WaitAsync(TimeSpan.FromSeconds(5));

        Assert.Equal(new CompactResult("done", "", false), result);
        Assert.Equal([CompactReply], replies);
        Assert.Equal(0, backend.TurnCount);

        Assert.Equal("Hello 1 world", await AgyTestSupport.AskAsync(backend, AgyTestSupport.Voice("after prewarm cancel")));
        JsonElement freshEntry = AgyTestSupport.ReadLog(logPath)[^1];
        int freshPid = freshEntry.GetProperty("pid").GetInt32();
        Assert.NotEqual(firstPid, freshPid);
        Assert.NotEqual(seedPid, freshPid);
        string freshContent = freshEntry.GetProperty("content").GetString()!;
        Assert.Contains("[SYSTEM INSTRUCTIONS]", freshContent);
        Assert.DoesNotContain("[BACKSEAT SESSION SEED]", freshContent);
        Assert.EndsWith("User question: after prewarm cancel", freshContent);
    }

    [Fact]
    public async Task Compact_prewarm_error_still_returns_done_and_respawns_clean()
    {
        using var temp = new TempDirectory();
        string logPath = temp.Combine("agy.log");
        await using AgyBackend backend = new(
            new LlmConfig { TurnTimeoutSeconds = 10, CompactPrewarm = true },
            cmdOverride: AgyTestSupport.FakeAgyCommand("prewarm_error", logPath),
            workdir: temp.Combine("work"));
        await backend.StartAsync(AgyTestSupport.TestProfile());
        Assert.Equal("Hello 1 world", await AgyTestSupport.AskAsync(backend, AgyTestSupport.Voice("first question")));

        var replies = new List<string>();
        CompactResult result = await backend.CompactAsync(
            AgyCommand.LoadCompactionRequest(),
            reply => { replies.Add(reply); return new ApplyResult(); },
            CancellationToken.None,
            5.0);

        Assert.Equal(new CompactResult("done", "", false), result);
        Assert.Equal([CompactReply], replies);
        Assert.Equal(0, backend.TurnCount);

        Assert.Equal("Hello 1 world", await AgyTestSupport.AskAsync(backend, AgyTestSupport.Voice("after prewarm error")));
        string freshContent = AgyTestSupport.ReadLog(logPath)[^1].GetProperty("content").GetString()!;
        Assert.Contains("[SYSTEM INSTRUCTIONS]", freshContent);
    }

    [Fact]
    public async Task Compact_slow_reply_within_timeout_succeeds()
    {
        using var temp = new TempDirectory();
        string logPath = temp.Combine("agy.log");
        await using AgyBackend backend = new(
            new LlmConfig { TurnTimeoutSeconds = 10, CompactPrewarm = false },
            cmdOverride: AgyTestSupport.FakeAgyCommand("compact_slow", logPath),
            workdir: temp.Combine("work"));
        await backend.StartAsync(AgyTestSupport.TestProfile());
        Assert.Equal("Hello 1 world", await AgyTestSupport.AskAsync(backend, AgyTestSupport.Voice("first question")));

        var replies = new List<string>();
        CompactResult result = await backend.CompactAsync(
            AgyCommand.LoadCompactionRequest(),
            reply => { replies.Add(reply); return new ApplyResult(); },
            CancellationToken.None,
            5.0);

        Assert.Equal("done", result.Outcome);
        Assert.Equal([CompactReply], replies);
        Assert.Equal(0, backend.TurnCount);
    }

    [Fact]
    public async Task Compact_timeout_after_partial_output_keeps_process_for_retry()
    {
        using var temp = new TempDirectory();
        string logPath = temp.Combine("agy.log");
        await using AgyBackend backend = new(
            new LlmConfig { TurnTimeoutSeconds = 10, CompactPrewarm = false },
            cmdOverride: AgyTestSupport.FakeAgyCommand("compact_partial_late", logPath),
            workdir: temp.Combine("work"));
        await backend.StartAsync(AgyTestSupport.TestProfile());
        Assert.Equal("Hello 1 world", await AgyTestSupport.AskAsync(backend, AgyTestSupport.Voice("first question")));
        int warmPid = AgyTestSupport.ReadLog(logPath)[0].GetProperty("pid").GetInt32();

        var replies = new List<string>();
        CompactResult timedOut = await backend.CompactAsync(
            AgyCommand.LoadCompactionRequest(),
            reply => { replies.Add(reply); return new ApplyResult(); },
            CancellationToken.None,
            0.1);

        Assert.Equal("failed", timedOut.Outcome);
        Assert.Contains("agy compaction timed out after 0.1s", timedOut.Error, StringComparison.Ordinal);
        Assert.Empty(replies);
        Assert.True(backend.IsRunning);
        Assert.Equal(warmPid, AgyTestSupport.ReadLog(logPath)[^1].GetProperty("pid").GetInt32());

        CompactResult retried = await backend.CompactAsync(
            AgyCommand.LoadCompactionRequest(),
            reply => { replies.Add(reply); return new ApplyResult(); },
            CancellationToken.None,
            5.0);

        Assert.Equal("done", retried.Outcome);
        Assert.Equal([CompactReply], replies);
        Assert.Equal(0, backend.TurnCount);
    }

    [Fact]
    public async Task Compact_timeout_keeps_warm_process_alive()
    {
        using var temp = new TempDirectory();
        string logPath = temp.Combine("agy.log");
        await using AgyBackend backend = new(
            new LlmConfig { TurnTimeoutSeconds = 10, CompactPrewarm = false },
            cmdOverride: AgyTestSupport.FakeAgyCommand("compact_timeout", logPath),
            workdir: temp.Combine("work"));
        await backend.StartAsync(AgyTestSupport.TestProfile());
        Assert.Equal("Hello 1 world", await AgyTestSupport.AskAsync(backend, AgyTestSupport.Voice("first question")));
        int warmPid = AgyTestSupport.ReadLog(logPath)[0].GetProperty("pid").GetInt32();

        var replies = new List<string>();
        CompactResult result = await backend.CompactAsync(
            AgyCommand.LoadCompactionRequest(),
            reply => { replies.Add(reply); return new ApplyResult(); },
            CancellationToken.None,
            0.2);

        Assert.Equal("failed", result.Outcome);
        Assert.Contains("timed out", result.Error);
        Assert.Empty(replies);
        Assert.True(backend.IsRunning);
        Assert.Equal(1, backend.TurnCount);

        Assert.Equal("Hello 2 world", await AgyTestSupport.AskAsync(backend, AgyTestSupport.Voice("conversation continues")));
        Assert.Equal(warmPid, AgyTestSupport.ReadLog(logPath)[^1].GetProperty("pid").GetInt32());
        Assert.Equal(2, backend.TurnCount);
    }

    [Fact]
    public async Task Compact_timeout_discards_late_reply_before_next_turn()
    {
        using var temp = new TempDirectory();
        string logPath = temp.Combine("agy.log");
        await using AgyBackend backend = new(
            new LlmConfig { TurnTimeoutSeconds = 10, CompactPrewarm = false },
            cmdOverride: AgyTestSupport.FakeAgyCommand("compact_late", logPath),
            workdir: temp.Combine("work"));
        await backend.StartAsync(AgyTestSupport.TestProfile());
        Assert.Equal("Hello 1 world", await AgyTestSupport.AskAsync(backend, AgyTestSupport.Voice("first question")));
        int warmPid = AgyTestSupport.ReadLog(logPath)[0].GetProperty("pid").GetInt32();

        var replies = new List<string>();
        CompactResult result = await backend.CompactAsync(
            AgyCommand.LoadCompactionRequest(),
            reply => { replies.Add(reply); return new ApplyResult(); },
            CancellationToken.None,
            0.1);

        Assert.Equal("failed", result.Outcome);
        Assert.Contains("timed out", result.Error);
        Assert.Empty(replies);

        Assert.Equal("Hello 2 world", await AgyTestSupport.AskAsync(backend, AgyTestSupport.Voice("after timeout")));
        Assert.Equal(warmPid, AgyTestSupport.ReadLog(logPath)[^1].GetProperty("pid").GetInt32());
        Assert.Equal(2, backend.TurnCount);
    }

    [Fact]
    public async Task Compact_timeout_with_partial_output_respawns_clean()
    {
        using var temp = new TempDirectory();
        string logPath = temp.Combine("agy.log");
        await using AgyBackend backend = new(
            new LlmConfig { TurnTimeoutSeconds = 10, CompactPrewarm = false },
            cmdOverride: AgyTestSupport.FakeAgyCommand("compact_partial_hang", logPath),
            workdir: temp.Combine("work"));
        await backend.StartAsync(AgyTestSupport.TestProfile());
        Assert.Equal("Hello 1 world", await AgyTestSupport.AskAsync(backend, AgyTestSupport.Voice("first question")));
        int firstPid = AgyTestSupport.ReadLog(logPath)[0].GetProperty("pid").GetInt32();

        var replies = new List<string>();
        CompactResult result = await backend.CompactAsync(
            AgyCommand.LoadCompactionRequest(),
            reply => { replies.Add(reply); return new ApplyResult(); },
            CancellationToken.None,
            0.3);

        Assert.Equal("failed", result.Outcome);
        Assert.Contains("agy compaction timed out after 0.3s", result.Error, StringComparison.Ordinal);
        Assert.Empty(replies);
        Assert.True(backend.IsRunning);

        Assert.Equal("Hello 1 world", await AgyTestSupport.AskAsync(backend, AgyTestSupport.Voice("fresh session")));
        JsonElement freshEntry = AgyTestSupport.ReadLog(logPath)[^1];
        Assert.NotEqual(firstPid, freshEntry.GetProperty("pid").GetInt32());
        Assert.Contains("[SYSTEM INSTRUCTIONS]", freshEntry.GetProperty("content").GetString());
    }

    [Fact]
    public async Task Compact_error_result_and_accept_failure_keep_warm_process_alive()
    {
        using var temp = new TempDirectory();
        string logPath = temp.Combine("agy.log");
        await using AgyBackend backend = new(
            new LlmConfig { TurnTimeoutSeconds = 10, CompactPrewarm = false },
            cmdOverride: AgyTestSupport.FakeAgyCommand("compact_error", logPath),
            workdir: temp.Combine("work"));
        await backend.StartAsync(AgyTestSupport.TestProfile());
        Assert.Equal("Hello 1 world", await AgyTestSupport.AskAsync(backend, AgyTestSupport.Voice("first question")));
        int warmPid = AgyTestSupport.ReadLog(logPath)[0].GetProperty("pid").GetInt32();

        var replies = new List<string>();
        CompactResult errorResult = await backend.CompactAsync(
            AgyCommand.LoadCompactionRequest(),
            reply => { replies.Add(reply); return new ApplyResult(); },
            CancellationToken.None,
            5.0);

        Assert.Equal("failed", errorResult.Outcome);
        Assert.Contains("compact boom", errorResult.Error);
        Assert.Empty(replies);
        Assert.True(backend.IsRunning);
        Assert.Equal("Hello 2 world", await AgyTestSupport.AskAsync(backend, AgyTestSupport.Voice("conversation continues")));
        Assert.Equal(warmPid, AgyTestSupport.ReadLog(logPath)[^1].GetProperty("pid").GetInt32());
        Assert.Equal(2, backend.TurnCount);

        using var temp2 = new TempDirectory();
        string logPath2 = temp2.Combine("agy.log");
        await using AgyBackend normalBackend = new(
            new LlmConfig { TurnTimeoutSeconds = 10, CompactPrewarm = false },
            cmdOverride: AgyTestSupport.FakeAgyCommand("normal", logPath2),
            workdir: temp2.Combine("work"));
        await normalBackend.StartAsync(AgyTestSupport.TestProfile());
        Assert.Equal("Hello 1 world", await AgyTestSupport.AskAsync(normalBackend, AgyTestSupport.Voice("first question")));
        int normalPid = AgyTestSupport.ReadLog(logPath2)[0].GetProperty("pid").GetInt32();

        CompactResult acceptError = await normalBackend.CompactAsync(
            AgyCommand.LoadCompactionRequest(),
            _ => throw new MemoryOpError("io_error", "disk locked"),
            CancellationToken.None,
            5.0);

        Assert.Equal("failed", acceptError.Outcome);
        Assert.Equal("disk locked", acceptError.Error);
        Assert.True(normalBackend.IsRunning);
        Assert.Equal("Hello 2 world", await AgyTestSupport.AskAsync(normalBackend, AgyTestSupport.Voice("conversation continues")));
        Assert.Equal(normalPid, AgyTestSupport.ReadLog(logPath2)[^1].GetProperty("pid").GetInt32());
        Assert.Equal(2, normalBackend.TurnCount);
    }

    [Fact]
    public async Task Compact_is_skipped_when_stopped_or_with_no_turns_and_cancel_keeps_session()
    {
        using var temp = new TempDirectory();
        string logPath = temp.Combine("agy.log");
        await using AgyBackend backend = new(
            new LlmConfig { TurnTimeoutSeconds = 10, CompactPrewarm = false },
            cmdOverride: AgyTestSupport.FakeAgyCommand("normal", logPath),
            workdir: temp.Combine("work"));

        var replies = new List<string>();
        CompactResult stopped = await backend.CompactAsync(
            AgyCommand.LoadCompactionRequest(),
            reply => { replies.Add(reply); return new ApplyResult(); },
            CancellationToken.None,
            5.0);
        Assert.Equal("skipped", stopped.Outcome);
        Assert.Empty(replies);

        await backend.StartAsync(AgyTestSupport.TestProfile());
        CompactResult noTurns = await backend.CompactAsync(
            AgyCommand.LoadCompactionRequest(),
            reply => { replies.Add(reply); return new ApplyResult(); },
            CancellationToken.None,
            5.0);
        Assert.Equal("skipped", noTurns.Outcome);
        Assert.Empty(replies);
        Assert.True(backend.IsRunning);

        Assert.Equal("Hello 1 world", await AgyTestSupport.AskAsync(backend, AgyTestSupport.Voice("first question")));
        int warmPid = AgyTestSupport.ReadLog(logPath)[0].GetProperty("pid").GetInt32();
        using var cts = new CancellationTokenSource();
        cts.Cancel();
        CompactResult cancelled = await backend.CompactAsync(
            AgyCommand.LoadCompactionRequest(),
            reply => { replies.Add(reply); return new ApplyResult(); },
            cts.Token,
            5.0);
        Assert.Equal("cancelled", cancelled.Outcome);
        Assert.Empty(replies);
        Assert.True(backend.IsRunning);
        Assert.Single(AgyTestSupport.ReadLog(logPath));
        _ = warmPid;
    }

    [Fact]
    public async Task On_recycle_fires_at_max_turns_during_ask()
    {
        using var temp = new TempDirectory();
        string logPath = temp.Combine("agy.log");
        var recycles = new List<string>();
        await using AgyBackend backend = new(
            new LlmConfig { TurnTimeoutSeconds = 10, MaxTurns = 1, IdleResetSeconds = 0 },
            cmdOverride: AgyTestSupport.FakeAgyCommand("normal", logPath),
            workdir: temp.Combine("work"),
            onRecycle: recycles.Add);
        await backend.StartAsync(AgyTestSupport.TestProfile());

        Assert.Equal("Hello 1 world", await AgyTestSupport.AskAsync(backend, AgyTestSupport.Voice("turn 1")));
        Assert.Equal(1, backend.TurnCount);
        int firstPid = AgyTestSupport.ReadLog(logPath)[0].GetProperty("pid").GetInt32();
        Assert.Equal("Hello 1 world", await AgyTestSupport.AskAsync(backend, AgyTestSupport.Voice("turn 2")));

        Assert.Equal(["reached max_turns=1"], recycles);
        Assert.Equal(1, backend.TurnCount);
        List<JsonElement> entries = AgyTestSupport.ReadLog(logPath);
        Assert.NotEqual(firstPid, entries[^1].GetProperty("pid").GetInt32());
        Assert.Contains("[SYSTEM INSTRUCTIONS]", entries[^1].GetProperty("content").GetString());
    }
}
