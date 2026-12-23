using System.Diagnostics;
using System.Text;
using System.Text.Json;
using Backseat.Core.Contracts;
using Backseat.Core.Llm;
using Backseat.Core.Tests.Infrastructure;
using Xunit;

namespace Backseat.Core.Tests.Llm;

[Collection("AgyBackend")]
public sealed class AgyBackendProtocolTests
{
    [Fact]
    public async Task Two_turn_continuity_uses_one_warm_subprocess()
    {
        using var temp = new TempDirectory();
        string logPath = temp.Combine("agy.log");
        await using AgyBackend backend = new(
            new LlmConfig { TurnTimeoutSeconds = 10 },
            cmdOverride: AgyTestSupport.FakeAgyCommand("normal", logPath),
            workdir: temp.Combine("work"));
        await backend.StartAsync(AgyTestSupport.TestProfile());

        string out1 = await AgyTestSupport.AskAsync(backend, AgyTestSupport.Voice("first question"));
        Assert.Equal("Hello 1 world", out1);
        Assert.StartsWith("conv-", backend.ConversationId);

        string out2 = await AgyTestSupport.AskAsync(backend, AgyTestSupport.Voice("second question"));
        Assert.Equal("Hello 2 world", out2);
        Assert.Equal(2, backend.TurnCount);

        List<JsonElement> entries = AgyTestSupport.ReadLog(logPath);
        Assert.Equal(2, entries.Count);
        int firstPid = entries[0].GetProperty("pid").GetInt32();
        Assert.Equal(firstPid, entries[1].GetProperty("pid").GetInt32());
        foreach (JsonElement entry in entries)
        {
            JsonElement request = entry.GetProperty("request");
            Assert.Equal("user", request.GetProperty("event").GetString());
            JsonElement message = request.GetProperty("message");
            Assert.Equal(
                ["content"],
                message.EnumerateObject().Select(prop => prop.Name).ToArray());
        }

        string content1 = entries[0].GetProperty("content").GetString()!;
        string content2 = entries[1].GetProperty("content").GetString()!;
        Assert.StartsWith(
            "[SYSTEM INSTRUCTIONS]\nSYSTEM PROMPT\n[/SYSTEM INSTRUCTIONS]\n\n",
            content1);
        Assert.DoesNotContain("[SYSTEM INSTRUCTIONS]", content2);
        Assert.EndsWith("User question: first question", content1);
        Assert.EndsWith("User question: second question", content2);
    }

    [Fact]
    public async Task Images_are_written_referenced_and_cleaned_after_turn()
    {
        using var temp = new TempDirectory();
        string logPath = temp.Combine("agy.log");
        string workdir = temp.Combine("work");
        await using AgyBackend backend = new(
            new LlmConfig { TurnTimeoutSeconds = 10 },
            cmdOverride: AgyTestSupport.FakeAgyCommand("check_images", logPath),
            workdir: workdir);
        CapturedImage[] images =
        [
            new(Encoding.UTF8.GetBytes("png-bytes"), "image/png", 0, 0, 0, 0),
            new(Encoding.UTF8.GetBytes("jpeg-data"), "image/jpeg", 0, 0, 0, 0),
            new(Encoding.UTF8.GetBytes("webp-data"), "image/webp", 0, 0, 0, 0),
        ];
        await backend.StartAsync(AgyTestSupport.TestProfile());

        string output = await AgyTestSupport.AskAsync(
            backend,
            new CopilotRequest("what is this?", PttMode.Vision, images, [], string.Empty));

        Assert.Equal("exists:9,exists:9,exists:9", output);
        JsonElement entry = Assert.Single(AgyTestSupport.ReadLog(logPath));
        string content = entry.GetProperty("content").GetString()!;
        Assert.Contains("Inspect the screenshot file(s) using read_file before answering:", content);
        Assert.EndsWith("User question: what is this?", content);
        string[] paths = content
            .Split('\n')
            .Where(line => line.StartsWith("- ", StringComparison.Ordinal))
            .Select(line => line[2..].Trim())
            .ToArray();
        Assert.Equal(3, paths.Length);
        Assert.EndsWith(".png", paths[0]);
        Assert.EndsWith(".jpg", paths[1]);
        Assert.EndsWith(".webp", paths[2]);
        string resolvedWorkdir = Path.GetFullPath(workdir);
        Assert.All(paths, path =>
        {
            Assert.True(Path.IsPathFullyQualified(path));
            Assert.Equal(resolvedWorkdir, Path.GetDirectoryName(path));
            Assert.StartsWith("shot_", Path.GetFileName(path));
        });
        Assert.Empty(Directory.GetFiles(workdir, "shot_*"));
    }

    [Fact]
    public async Task Clipboard_prompt_handles_single_and_multiple_items()
    {
        using var temp = new TempDirectory();
        string logPath = temp.Combine("agy.log");
        await using AgyBackend backend = new(
            new LlmConfig { TurnTimeoutSeconds = 10 },
            cmdOverride: AgyTestSupport.FakeAgyCommand("normal", logPath),
            workdir: temp.Combine("work"));
        await backend.StartAsync(AgyTestSupport.TestProfile());

        _ = await AgyTestSupport.AskAsync(
            backend,
            new CopilotRequest("is this good?", PttMode.Clipboard, [], ["RARE BOOTS"], string.Empty));
        _ = await AgyTestSupport.AskAsync(
            backend,
            new CopilotRequest("compare these", PttMode.Clipboard, [], ["ITEM A", "ITEM B"], string.Empty));

        List<JsonElement> entries = AgyTestSupport.ReadLog(logPath);
        string single = entries[0].GetProperty("content").GetString()!;
        string multi = entries[1].GetProperty("content").GetString()!;
        Assert.Contains("--- Clipboard ---\nRARE BOOTS\n", single);
        Assert.Contains("--- Clipboard Item 1 ---\nITEM A\n", multi);
        Assert.Contains("--- Clipboard Item 2 ---\nITEM B\n", multi);
        Assert.DoesNotContain("--- Clipboard ---", multi);
    }

    [Fact]
    public async Task Result_response_fallback_is_used_when_no_deltas_arrive()
    {
        using var temp = new TempDirectory();
        string logPath = temp.Combine("agy.log");
        await using AgyBackend backend = new(
            new LlmConfig { TurnTimeoutSeconds = 10 },
            cmdOverride: AgyTestSupport.FakeAgyCommand("normal", logPath),
            workdir: temp.Combine("work"));
        await backend.StartAsync(AgyTestSupport.TestProfile());

        string output = await AgyTestSupport.AskAsync(backend, AgyTestSupport.Voice("NO_DELTAS please"));

        Assert.Equal("fallback-1", output);
    }

    [Fact]
    public async Task Error_result_raises_and_keeps_warm_process_alive()
    {
        using var temp = new TempDirectory();
        string logPath = temp.Combine("agy.log");
        await using AgyBackend backend = new(
            new LlmConfig { TurnTimeoutSeconds = 10 },
            cmdOverride: AgyTestSupport.FakeAgyCommand("error", logPath),
            workdir: temp.Combine("work"));
        await backend.StartAsync(AgyTestSupport.TestProfile());

        InvalidOperationException error = await Assert.ThrowsAsync<InvalidOperationException>(
            () => AgyTestSupport.AskAsync(backend, AgyTestSupport.Voice("fail")));

        Assert.Contains("boom", error.Message);
        Assert.Equal(1, backend.TurnCount);
        Assert.True(backend.IsRunning);
    }

    [Fact]
    public async Task Cancel_mid_stream_terminates_and_next_turn_respawns_with_system_prompt()
    {
        using var temp = new TempDirectory();
        string logPath = temp.Combine("agy.log");
        await using AgyBackend backend = new(
            new LlmConfig { TurnTimeoutSeconds = 10 },
            cmdOverride: AgyTestSupport.FakeAgyCommand("slow", logPath),
            workdir: temp.Combine("work"));
        await backend.StartAsync(AgyTestSupport.TestProfile());

        using var cts = new CancellationTokenSource();
        await using IAsyncEnumerator<string> enumerator = backend
            .AskStreamAsync(AgyTestSupport.Voice("slow question"), cts.Token)
            .GetAsyncEnumerator();
        Assert.True(await enumerator.MoveNextAsync());
        Assert.Equal("first ", enumerator.Current);

        cts.Cancel();
        Assert.False(await enumerator.MoveNextAsync());
        Assert.False(backend.IsRunning);

        string output = await AgyTestSupport.AskAsync(backend, AgyTestSupport.Voice("AFTER_CANCEL"));
        Assert.Equal("Hello 1 world", output);
        List<JsonElement> entries = AgyTestSupport.ReadLog(logPath);
        string lastContent = entries[^1].GetProperty("content").GetString()!;
        Assert.Contains("[SYSTEM INSTRUCTIONS]", lastContent);
    }

    [Fact]
    public async Task Cancel_before_send_keeps_warm_session()
    {
        using var temp = new TempDirectory();
        string logPath = temp.Combine("agy.log");
        await using AgyBackend backend = new(
            new LlmConfig { TurnTimeoutSeconds = 10 },
            cmdOverride: AgyTestSupport.FakeAgyCommand("normal", logPath),
            workdir: temp.Combine("work"));
        await backend.StartAsync(AgyTestSupport.TestProfile());
        Assert.Equal("Hello 1 world", await AgyTestSupport.AskAsync(backend, AgyTestSupport.Voice("first")));

        using var cts = new CancellationTokenSource();
        cts.Cancel();
        string cancelled = await AgyTestSupport.AskAsync(backend, AgyTestSupport.Voice("never sent"), cts.Token);

        Assert.Equal("", cancelled);
        Assert.True(backend.IsRunning);
        Assert.Equal("Hello 2 world", await AgyTestSupport.AskAsync(backend, AgyTestSupport.Voice("second")));
        List<JsonElement> entries = AgyTestSupport.ReadLog(logPath);
        Assert.Equal(2, entries.Count);
        Assert.Equal(entries[0].GetProperty("pid").GetInt32(), entries[1].GetProperty("pid").GetInt32());
    }

    [Fact]
    public async Task Turn_timeout_reports_stderr_and_cleans_images()
    {
        using var temp = new TempDirectory();
        string logPath = temp.Combine("agy.log");
        string workdir = temp.Combine("work");
        await using AgyBackend backend = new(
            new LlmConfig { TurnTimeoutSeconds = 1 },
            cmdOverride: AgyTestSupport.FakeAgyCommand("hang", logPath),
            workdir: workdir);
        await backend.StartAsync(AgyTestSupport.TestProfile());
        var request = new CopilotRequest(
            "hello?",
            PttMode.Vision,
            [new CapturedImage(Encoding.UTF8.GetBytes("png"), "image/png", 0, 0, 0, 0)],
            [],
            string.Empty);

        InvalidOperationException error = await Assert.ThrowsAsync<InvalidOperationException>(
            () => AgyTestSupport.AskAsync(backend, request));

        Assert.Contains("timed out", error.Message);
        Assert.Contains("model quota exceeded", error.Message);
        Assert.False(backend.IsRunning);
        Assert.Empty(Directory.GetFiles(workdir, "shot_*"));
    }

    [Fact]
    public async Task Startup_flag_rejection_surfaces_stderr_when_input_pipe_closes()
    {
        using var temp = new TempDirectory();
        string logPath = temp.Combine("agy.log");
        await using AgyBackend backend = new(
            new LlmConfig { TurnTimeoutSeconds = 10 },
            cmdOverride: AgyTestSupport.FakeAgyCommand("reject_input", logPath),
            workdir: temp.Combine("work"));
        await backend.StartAsync(AgyTestSupport.TestProfile());

        string oversized = new('x', 256 * 1024);
        IOException error = await Assert.ThrowsAsync<IOException>(
            () => AgyTestSupport.AskAsync(backend, AgyTestSupport.Voice(oversized)));

        Assert.Contains("invalid model selection", error.Message, StringComparison.Ordinal);
        Assert.Contains("conflicts with --effort=low", error.Message, StringComparison.Ordinal);
        Assert.Contains("agy stderr:", error.Message, StringComparison.Ordinal);
        Assert.False(backend.IsRunning);
    }

    [Fact]
    public async Task Stderr_flood_and_large_stdout_lines_do_not_desync_protocol()
    {
        using var temp = new TempDirectory();
        string logPath = temp.Combine("agy.log");
        await using AgyBackend floodBackend = new(
            new LlmConfig { TurnTimeoutSeconds = 10 },
            cmdOverride: AgyTestSupport.FakeAgyCommand("stderr_flood", logPath),
            workdir: temp.Combine("flood-work"));
        await floodBackend.StartAsync(AgyTestSupport.TestProfile());
        Assert.Equal("Hello 1 world", await AgyTestSupport.AskAsync(floodBackend, AgyTestSupport.Voice("first")));
        Assert.Equal("Hello 2 world", await AgyTestSupport.AskAsync(floodBackend, AgyTestSupport.Voice("second")));

        await using AgyBackend bigLineBackend = new(
            new LlmConfig { TurnTimeoutSeconds = 10 },
            cmdOverride: AgyTestSupport.FakeAgyCommand("big_line", temp.Combine("big.log")),
            workdir: temp.Combine("big-work"),
            streamLimit: 4096);
        await bigLineBackend.StartAsync(AgyTestSupport.TestProfile());
        Assert.Equal("Hello 1 world", await AgyTestSupport.AskAsync(bigLineBackend, AgyTestSupport.Voice("first")));
        Assert.Equal("Hello 2 world", await AgyTestSupport.AskAsync(bigLineBackend, AgyTestSupport.Voice("second")));
    }

    [Fact]
    public async Task Max_turns_recycles_reloads_prompt_file_and_invokes_callback()
    {
        using var temp = new TempDirectory();
        string logPath = temp.Combine("agy.log");
        string promptPath = temp.WriteFile("poe2.md", "BUILD V1");
        var profile = new GameProfile("poe2", "PoE2") { PromptFile = promptPath };
        var recycles = new List<string>();
        await using AgyBackend backend = new(
            new LlmConfig { TurnTimeoutSeconds = 10, MaxTurns = 2, IdleResetSeconds = 0 },
            cmdOverride: AgyTestSupport.FakeAgyCommand("normal", logPath),
            workdir: temp.Combine("work"),
            onRecycle: recycles.Add);
        await backend.StartAsync(profile);

        Assert.Equal("Hello 1 world", await AgyTestSupport.AskAsync(backend, AgyTestSupport.Voice("turn 1")));
        Assert.Equal("Hello 2 world", await AgyTestSupport.AskAsync(backend, AgyTestSupport.Voice("turn 2")));

        File.WriteAllText(promptPath, "BUILD V2");
        Assert.Equal("Hello 1 world", await AgyTestSupport.AskAsync(backend, AgyTestSupport.Voice("turn 3")));

        Assert.Equal(["reached max_turns=2"], recycles);
        Assert.Equal(1, backend.TurnCount);
        List<JsonElement> entries = AgyTestSupport.ReadLog(logPath);
        Assert.Equal(3, entries.Count);
        Assert.Equal(entries[0].GetProperty("pid").GetInt32(), entries[1].GetProperty("pid").GetInt32());
        Assert.NotEqual(entries[1].GetProperty("pid").GetInt32(), entries[2].GetProperty("pid").GetInt32());
        Assert.Contains("BUILD V1", entries[0].GetProperty("content").GetString());
        Assert.DoesNotContain("[SYSTEM INSTRUCTIONS]", entries[1].GetProperty("content").GetString());
        Assert.Contains("BUILD V2", entries[2].GetProperty("content").GetString());
    }

    [Fact]
    public async Task Idle_reset_recycles_session()
    {
        using var temp = new TempDirectory();
        string logPath = temp.Combine("agy.log");
        var clock = new FakeClock { MonotonicSeconds = 100.0 };
        var recycles = new List<string>();
        await using AgyBackend backend = new(
            new LlmConfig { TurnTimeoutSeconds = 10, MaxTurns = 0, IdleResetSeconds = 60 },
            cmdOverride: AgyTestSupport.FakeAgyCommand("normal", logPath),
            workdir: temp.Combine("work"),
            onRecycle: recycles.Add,
            clock: clock);
        await backend.StartAsync(AgyTestSupport.TestProfile());

        Assert.Equal("Hello 1 world", await AgyTestSupport.AskAsync(backend, AgyTestSupport.Voice("first")));
        clock.Advance(30.0);
        Assert.Equal("Hello 2 world", await AgyTestSupport.AskAsync(backend, AgyTestSupport.Voice("still warm")));
        clock.Advance(61.0);
        Assert.Equal("Hello 1 world", await AgyTestSupport.AskAsync(backend, AgyTestSupport.Voice("after idle")));

        Assert.Equal(["idle for >= 60s"], recycles);
        List<JsonElement> entries = AgyTestSupport.ReadLog(logPath);
        Assert.Equal(entries[0].GetProperty("pid").GetInt32(), entries[1].GetProperty("pid").GetInt32());
        Assert.NotEqual(entries[1].GetProperty("pid").GetInt32(), entries[2].GetProperty("pid").GetInt32());
        Assert.Contains("[SYSTEM INSTRUCTIONS]", entries[2].GetProperty("content").GetString());
    }

    [Fact]
    public async Task Memory_prompt_parts_are_sent_only_on_turn_zero_and_cleaned_on_close()
    {
        using var temp = new TempDirectory();
        string logPath = temp.Combine("agy.log");
        var setup = new FakeSessionSetup
        {
            SessionId = "s-abc123def456",
            Parts =
            [
                "[CHARACTER MEMORY rev 2, updated 2026-12-15 21:04]",
                "Character: Witch, Lich, level 42",
                "[/CHARACTER MEMORY]",
                "[BACKSEAT MEMORY TOOLS]",
                "run helper or never read memory",
                "[/BACKSEAT MEMORY TOOLS]",
            ],
        };
        await using AgyBackend backend = new(
            new LlmConfig { TurnTimeoutSeconds = 10 },
            cmdOverride: AgyTestSupport.FakeAgyCommand("normal", logPath),
            workdir: temp.Combine("work"),
            sessionSetup: setup);
        await backend.StartAsync(AgyTestSupport.TestProfile());

        Assert.Equal("s-abc123def456", backend.SessionId);
        Assert.Equal("Hello 1 world", await AgyTestSupport.AskAsync(backend, AgyTestSupport.Voice("first")));
        Assert.Equal("Hello 2 world", await AgyTestSupport.AskAsync(backend, AgyTestSupport.Voice("second")));

        Assert.Equal(1, setup.PromptCalls);
        List<JsonElement> entries = AgyTestSupport.ReadLog(logPath);
        string content1 = entries[0].GetProperty("content").GetString()!;
        string content2 = entries[1].GetProperty("content").GetString()!;
        string systemBlock = content1.Split("[/SYSTEM INSTRUCTIONS]", 2)[0];
        Assert.StartsWith(
            "[SYSTEM INSTRUCTIONS]\nSYSTEM PROMPT\n\n[CHARACTER MEMORY rev 2",
            systemBlock);
        Assert.Contains("[BACKSEAT MEMORY TOOLS]", systemBlock);
        Assert.DoesNotContain("[SYSTEM INSTRUCTIONS]", content2);
        Assert.DoesNotContain("[CHARACTER MEMORY", content2);
        Assert.DoesNotContain("[BACKSEAT MEMORY TOOLS]", content2);

        await backend.CloseAsync();
        Assert.Equal(["s-abc123def456"], setup.Closed);
        Assert.Null(backend.SessionId);
    }

    [Fact]
    public async Task Setup_failure_degrades_to_plain_voice_turn()
    {
        using var temp = new TempDirectory();
        string logPath = temp.Combine("agy.log");
        string workdir = temp.Combine("work");
        var error = new InvalidOperationException("staging disk full");
        var setup = new FakeSessionSetup
        {
            Parts = ["SHOULD NOT APPEAR"],
            Fail = error,
        };
        var setupErrors = new List<Exception>();
        await using AgyBackend backend = new(
            new LlmConfig { TurnTimeoutSeconds = 10 },
            cmdOverride: AgyTestSupport.FakeAgyCommand("normal", logPath),
            workdir: workdir,
            sessionSetup: setup,
            onSetupError: setupErrors.Add);
        await backend.StartAsync(AgyTestSupport.TestProfile());

        Assert.Null(backend.SessionId);
        Assert.True(backend.SetupFailed);
        Assert.Equal([error], setupErrors);
        Assert.Equal("Hello 1 world", await AgyTestSupport.AskAsync(backend, AgyTestSupport.Voice("hello")));
        Assert.Equal(0, setup.PromptCalls);

        JsonElement entry = Assert.Single(AgyTestSupport.ReadLog(logPath));
        string content = entry.GetProperty("content").GetString()!;
        Assert.StartsWith(
            "[SYSTEM INSTRUCTIONS]\nSYSTEM PROMPT\n[/SYSTEM INSTRUCTIONS]\n\n",
            content);
        Assert.DoesNotContain("SHOULD NOT APPEAR", content);
        Assert.DoesNotContain("--settings", entry.GetProperty("cmdline").GetString());
    }

    [Fact]
    public async Task Plan_extra_args_and_extra_env_reach_child()
    {
        using var temp = new TempDirectory();
        string logPath = temp.Combine("agy.log");
        var setup = new FakeSessionSetup
        {
            ExtraArgs = ["--settings", "s.json"],
            ExtraEnv = { ["BACKSEAT_TEST_ENV"] = "probe-1" },
        };
        await using AgyBackend backend = new(
            new LlmConfig { TurnTimeoutSeconds = 10 },
            cmdOverride: AgyTestSupport.FakeAgyCommand("normal", logPath),
            workdir: temp.Combine("work"),
            sessionSetup: setup);
        await backend.StartAsync(AgyTestSupport.TestProfile());
        _ = await AgyTestSupport.AskAsync(backend, AgyTestSupport.Voice("hi"));

        JsonElement entry = Assert.Single(AgyTestSupport.ReadLog(logPath));
        Assert.Equal("probe-1", entry.GetProperty("env_probe").GetString());
        Assert.Contains("--settings", entry.GetProperty("cmdline").GetString());
        Assert.Contains("s.json", entry.GetProperty("cmdline").GetString());
    }

    [Fact]
    public async Task Tool_call_count_and_usage_are_captured_per_turn()
    {
        using var temp = new TempDirectory();
        string logPath = temp.Combine("agy.log");
        await using AgyBackend backend = new(
            new LlmConfig { TurnTimeoutSeconds = 10 },
            cmdOverride: AgyTestSupport.FakeAgyCommand("tools", logPath),
            workdir: temp.Combine("work"));
        await backend.StartAsync(AgyTestSupport.TestProfile());

        Assert.Equal("Saved ", await AgyTestSupport.AskAsync(backend, AgyTestSupport.Voice("TWO tools please")));
        Assert.Equal(2, backend.LastToolCallCount);
        Assert.NotNull(backend.LastUsage);
        Assert.Equal(20, backend.LastUsage!["input_tokens"]);
        Assert.Equal(4, backend.LastUsage["output_tokens"]);
        Assert.Equal(24, backend.LastUsage["total_tokens"]);

        Assert.Equal("Saved ", await AgyTestSupport.AskAsync(backend, AgyTestSupport.Voice("no tools")));
        Assert.Equal(0, backend.LastToolCallCount);
        Assert.Equal(5, backend.LastUsage!["input_tokens"]);
        Assert.Equal(4, backend.LastUsage["output_tokens"]);
        Assert.Equal(9, backend.LastUsage["total_tokens"]);
    }

    [Fact]
    public void Process_start_info_uses_hidden_console_not_create_no_window()
    {
        using var temp = new TempDirectory();
        string workdir = temp.Combine("work");
        ProcessStartInfo psi = AgyBackend.CreateStartInfo(
            ["agy.exe", "--input-format", "stream-json"],
            workdir,
            new Dictionary<string, string> { ["BACKSEAT_TEST_ENV"] = "1" });

        Assert.False(psi.UseShellExecute);
        Assert.False(psi.CreateNoWindow);
        Assert.Equal(ProcessWindowStyle.Hidden, psi.WindowStyle);
        Assert.True(psi.RedirectStandardInput);
        Assert.True(psi.RedirectStandardOutput);
        Assert.True(psi.RedirectStandardError);
        Assert.Equal("agy.exe", psi.FileName);
        Assert.Equal(workdir, psi.WorkingDirectory);
        Assert.Equal(["--input-format", "stream-json"], psi.ArgumentList.ToArray());
        Assert.Equal("1", psi.Environment["BACKSEAT_TEST_ENV"]);
    }

    [Fact]
    public async Task Start_sweeps_stale_screenshots_only()
    {
        using var temp = new TempDirectory();
        string logPath = temp.Combine("agy.log");
        string workdir = temp.CreateDirectory("work");
        string stale = Path.Combine(workdir, "shot_deadbeef_0.png");
        string fresh = Path.Combine(workdir, "shot_cafebabe_0.png");
        string unrelated = Path.Combine(workdir, "notes.txt");
        File.WriteAllText(stale, "old");
        File.WriteAllText(fresh, "new");
        File.WriteAllText(unrelated, "keep");
        File.SetLastWriteTimeUtc(stale, DateTime.UtcNow.AddHours(-1));

        await using AgyBackend backend = new(
            new LlmConfig { TurnTimeoutSeconds = 10 },
            cmdOverride: AgyTestSupport.FakeAgyCommand("normal", logPath),
            workdir: workdir);
        await backend.StartAsync(AgyTestSupport.TestProfile());

        Assert.False(File.Exists(stale));
        Assert.True(File.Exists(fresh));
        Assert.True(File.Exists(unrelated));
    }
}
