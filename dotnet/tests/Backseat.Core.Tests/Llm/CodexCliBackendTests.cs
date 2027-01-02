using System.Text;
using System.Text.Json;
using Backseat.Core.Contracts;
using Backseat.Core.Llm;
using Backseat.Core.Tests.Infrastructure;
using Xunit;

namespace Backseat.Core.Tests.Llm;

[Collection("AgyBackend")]
public sealed class CodexCliBackendTests
{
    private static LlmConfig Config(
        string model = "gpt-4.1",
        string effort = "",
        int timeoutSeconds = 10,
        bool compactPrewarm = false)
        => new()
        {
            Model = model,
            Effort = effort,
            TurnTimeoutSeconds = timeoutSeconds,
            CompactPrewarm = compactPrewarm,
        };

    private static CodexCliBackend Create(
        TempDirectory temp,
        FakeCliScript fake,
        LlmConfig? cfg = null,
        string workSubdir = "work",
        IAgySessionSetup? sessionSetup = null)
        => new(
            cfg ?? Config(),
            workdir: temp.Combine(workSubdir),
            sessionSetup: sessionSetup,
            binaryPath: fake.CmdPath);

    private static string[] Argv(JsonElement entry)
        => entry.GetProperty("argv")
            .EnumerateArray()
            .Select(item => item.GetString() ?? string.Empty)
            .ToArray();

    [Fact]
    public async Task Two_turns_resume_thread_and_parse_usage()
    {
        using var temp = new TempDirectory();
        FakeCliScript fake = FakeCliTestSupport.Create(temp, "codex", "codex", "normal");
        await using CodexCliBackend backend = Create(temp, fake);
        await backend.StartAsync(AgyTestSupport.TestProfile());

        string first = await FakeCliTestSupport.AskAsync(backend, FakeCliTestSupport.Voice("first question"));

        Assert.Equal("Hello world", first);
        Assert.Equal(1, backend.TurnCount);
        Assert.StartsWith("thread-", backend.ConversationId);
        Assert.Equal(0, backend.LastToolCallCount);
        Assert.NotNull(backend.LastUsage);
        Assert.Equal(100, backend.LastUsage!["input_tokens"]);
        Assert.Equal(10, backend.LastUsage!["cached_input_tokens"]);
        Assert.Equal(20, backend.LastUsage!["output_tokens"]);
        Assert.Equal(7, backend.LastUsage!["reasoning_output_tokens"]);

        ContextUsageInfo usage = Assert.IsType<ContextUsageInfo>(backend.LastContextUsage);
        Assert.Equal(100, usage.InputTokens);
        Assert.Equal(20, usage.OutputTokens);
        Assert.Equal(10, usage.CacheReadTokens);
        Assert.Equal(0, usage.CacheCreationTokens);
        Assert.Equal(7, usage.ThinkingTokens);
        Assert.Equal(120, usage.TotalTokens);
        Assert.Equal(1047576, usage.ContextWindowTokens);
        Assert.True(usage.IsEstimatedWindow);
        Assert.Equal("gpt-4.1", usage.Model);

        List<JsonElement> entries = fake.ReadLog();
        Assert.Single(entries);
        string[] argv = Argv(entries[0]);
        Assert.Equal("exec", argv[0]);
        Assert.Contains("--json", argv);
        Assert.Contains("--skip-git-repo-check", argv);
        Assert.Contains("--sandbox", argv);
        Assert.Equal("read-only", argv[argv.ToList().IndexOf("--sandbox") + 1]);
        Assert.Contains("--ignore-user-config", argv);
        Assert.Contains("-m", argv);
        Assert.Equal("gpt-4.1", argv[argv.ToList().IndexOf("-m") + 1]);
        Assert.DoesNotContain("-c", argv);
        Assert.DoesNotContain("resume", argv);
        Assert.DoesNotContain("--ephemeral", argv);
        Assert.DoesNotContain("--", argv);
        string firstStdin = entries[0].GetProperty("stdin").GetString()!;
        Assert.Contains("[SYSTEM INSTRUCTIONS]", firstStdin, StringComparison.Ordinal);
        Assert.Contains("User question: first question", firstStdin, StringComparison.Ordinal);

        string second = await FakeCliTestSupport.AskAsync(backend, FakeCliTestSupport.Voice("second question"));

        Assert.Equal("Hello world", second);
        Assert.Equal(2, backend.TurnCount);
        entries = fake.ReadLog();
        Assert.Equal(2, entries.Count);
        Assert.NotEqual(
            entries[0].GetProperty("pid").GetInt32(),
            entries[1].GetProperty("pid").GetInt32());
        string[] secondArgv = Argv(entries[1]);
        Assert.Equal("exec", secondArgv[0]);
        Assert.Equal("resume", secondArgv[1]);
        Assert.Equal(backend.ConversationId, secondArgv[2]);
        Assert.Contains("--json", secondArgv);
        Assert.Contains("--skip-git-repo-check", secondArgv);
        Assert.Contains("--ignore-user-config", secondArgv);
        Assert.DoesNotContain("--sandbox", secondArgv);
        Assert.DoesNotContain("-s", secondArgv);
        Assert.Equal("sandbox_mode=\"read-only\"", secondArgv[Array.IndexOf(secondArgv, "-c") + 1]);
        Assert.DoesNotContain("--ephemeral", secondArgv);
        Assert.DoesNotContain("--", secondArgv);
        Assert.DoesNotContain("User question: second question", string.Join(" ", secondArgv));
        Assert.Equal("User question: second question", entries[1].GetProperty("stdin").GetString());
    }

    [Fact]
    public async Task First_turn_includes_system_instructions_and_memory_while_second_turn_does_not()
    {
        using var temp = new TempDirectory();
        FakeCliScript fake = FakeCliTestSupport.Create(
            temp,
            "codex",
            "codex",
            "normal",
            rawParentCommand: true);
        var setup = new FakeSessionSetup { Parts = ["MEMORY PART"] };
        setup.SessionIds.Enqueue("codex-stag-1");
        setup.ExtraEnv["BACKSEAT_TEST_ENV"] = "codex-env";
        await using CodexCliBackend backend = Create(temp, fake, sessionSetup: setup);
        var profile = AgyTestSupport.TestProfile();
        await backend.StartAsync(profile);

        Assert.True(setup.PromptCalls >= 1);
        Assert.Equal([Path.GetFullPath(backend.Workdir)], setup.Spawns.Select(item => item.Workdir).ToArray());

        Assert.Equal("Hello world", await FakeCliTestSupport.AskAsync(backend, FakeCliTestSupport.Voice("first")));
        List<JsonElement> entries = fake.ReadLog();
        JsonElement first = Assert.Single(entries);
        Assert.Equal("codex-env", first.GetProperty("env").GetProperty("BACKSEAT_TEST_ENV").GetString());
        string raw1 = first.GetProperty("raw").GetString()!;
        string stdin1 = first.GetProperty("stdin").GetString()!;
        Assert.Contains("[SYSTEM INSTRUCTIONS]", stdin1, StringComparison.Ordinal);
        Assert.Contains("SYSTEM PROMPT", stdin1, StringComparison.Ordinal);
        Assert.Contains("MEMORY PART", stdin1, StringComparison.Ordinal);
        Assert.Contains("User question: first", stdin1, StringComparison.Ordinal);
        Assert.DoesNotContain("[SYSTEM INSTRUCTIONS]", raw1, StringComparison.Ordinal);
        Assert.DoesNotContain("SYSTEM PROMPT", raw1, StringComparison.Ordinal);
        Assert.DoesNotContain("MEMORY PART", raw1, StringComparison.Ordinal);
        Assert.DoesNotContain("User question: first", raw1, StringComparison.Ordinal);
        Assert.Contains("codex", raw1);
        Assert.Contains("--skip-git-repo-check", raw1);
        Assert.Contains("--sandbox", raw1);
        Assert.Contains("read-only", raw1);
        Assert.Contains("--ignore-user-config", raw1);
        Assert.DoesNotContain("--ephemeral", raw1);

        string threadId = Assert.IsType<string>(backend.ConversationId);
        Assert.Equal("Hello world", await FakeCliTestSupport.AskAsync(backend, FakeCliTestSupport.Voice("second")));
        entries = fake.ReadLog();
        Assert.Equal(2, entries.Count);
        string raw2 = entries[1].GetProperty("raw").GetString()!;
        Assert.DoesNotContain("[SYSTEM INSTRUCTIONS]", raw2);
        Assert.DoesNotContain("MEMORY PART", raw2);
        Assert.DoesNotContain("User question: second", raw2, StringComparison.Ordinal);
        Assert.Contains("resume", raw2);
        Assert.Contains(threadId, raw2);
        Assert.Equal(
            "User question: second",
            entries[1].GetProperty("stdin").GetString());
        Assert.Equal(
            "codex-env",
            entries[1].GetProperty("env").GetProperty("BACKSEAT_TEST_ENV").GetString());
    }

    [Fact]
    public async Task Prompt_includes_images_clipboard_extra_context_and_user_question()
    {
        using var temp = new TempDirectory();
        FakeCliScript fake = FakeCliTestSupport.Create(
            temp,
            "codex",
            "codex",
            "normal",
            rawParentCommand: true);
        await using CodexCliBackend backend = Create(temp, fake);
        await backend.StartAsync(AgyTestSupport.TestProfile());
        var image = new CapturedImage(Encoding.UTF8.GetBytes("png"), "image/png", 0, 0, 0, 0);
        var request = new CopilotRequest(
            "what is this?",
            PttMode.Vision,
            [image],
            ["BOOTS"],
            "EXTRA CONTEXT");

        Assert.Equal("Hello world", await FakeCliTestSupport.AskAsync(backend, request));

        JsonElement entry = Assert.Single(fake.ReadLog());
        string stdin = entry.GetProperty("stdin").GetString()!;
        string raw = entry.GetProperty("raw").GetString()!;
        Assert.Contains(
            "Inspect the screenshot file(s) attached as images or at these paths before answering:",
            stdin);
        Assert.Contains("shot_", stdin);
        Assert.Contains(".png", stdin);
        Assert.Contains("--- Clipboard ---", stdin);
        Assert.Contains("BOOTS", stdin);
        Assert.Contains("EXTRA CONTEXT", stdin);
        Assert.Contains("User question: what is this?", stdin);
        Assert.DoesNotContain("BOOTS", raw, StringComparison.Ordinal);
        Assert.DoesNotContain("EXTRA CONTEXT", raw, StringComparison.Ordinal);
        Assert.Empty(Directory.GetFiles(backend.Workdir, "shot_*"));
    }

    [Fact]
    public async Task Images_are_attached_with_repeated_i_flags_and_cleaned()
    {
        using var temp = new TempDirectory();
        FakeCliScript fake = FakeCliTestSupport.Create(temp, "codex", "codex", "normal");
        string workdir = temp.Combine("work");
        Directory.CreateDirectory(workdir);
        string stale = Path.Combine(workdir, "shot_stale_0.png");
        File.WriteAllBytes(stale, [1, 2, 3]);
        File.SetLastWriteTimeUtc(stale, DateTime.UtcNow.AddSeconds(-300));

        await using CodexCliBackend backend = new(
            Config(),
            workdir: workdir,
            binaryPath: fake.CmdPath);
        await backend.StartAsync(AgyTestSupport.TestProfile());
        Assert.False(File.Exists(stale));

        CapturedImage[] images =
        [
            new(Encoding.UTF8.GetBytes("png"), "image/png", 0, 0, 0, 0),
            new(Encoding.UTF8.GetBytes("jpeg"), "image/jpeg", 0, 0, 0, 0),
            new(Encoding.UTF8.GetBytes("webp"), "image/webp", 0, 0, 0, 0),
        ];

        Assert.Equal(
            "Hello world",
            await FakeCliTestSupport.AskAsync(backend, FakeCliTestSupport.Vision("what is this?", images)));

        JsonElement entry = Assert.Single(fake.ReadLog());
        JsonElement probe = entry.GetProperty("images");
        Assert.Equal(3, probe.GetArrayLength());
        foreach (JsonElement item in probe.EnumerateArray())
        {
            Assert.True(item.GetProperty("exists").GetBoolean());
            Assert.StartsWith(Path.GetFullPath(workdir), item.GetProperty("arg").GetString());
        }

        string[] argv = Argv(entry);
        Assert.Equal(3, argv.Count(arg => arg == "-i"));
        Assert.Empty(Directory.GetFiles(workdir, "shot_*"));
    }

    [Fact]
    public async Task Delta_completion_text_only_and_tools_are_parsed_without_duplication()
    {
        using var temp = new TempDirectory();
        FakeCliScript deltaFake = FakeCliTestSupport.Create(temp, "codex", "codex", "delta_mode");
        await using CodexCliBackend deltaBackend = Create(temp, deltaFake, Config(), "delta");
        await deltaBackend.StartAsync(AgyTestSupport.TestProfile());
        Assert.Equal("Hello world", await FakeCliTestSupport.AskAsync(deltaBackend, FakeCliTestSupport.Voice("q")));

        FakeCliScript completedFake = FakeCliTestSupport.Create(temp, "codex", "codex", "text_only_completed");
        await using CodexCliBackend completedBackend = Create(temp, completedFake, Config(), "completed");
        await completedBackend.StartAsync(AgyTestSupport.TestProfile());
        Assert.Equal("Codex answer", await FakeCliTestSupport.AskAsync(completedBackend, FakeCliTestSupport.Voice("q")));

        FakeCliScript toolsFake = FakeCliTestSupport.Create(temp, "codex", "codex", "tools");
        await using CodexCliBackend toolsBackend = Create(temp, toolsFake, Config(), "tools");
        await toolsBackend.StartAsync(AgyTestSupport.TestProfile());
        Assert.Equal("Hello world", await FakeCliTestSupport.AskAsync(toolsBackend, FakeCliTestSupport.Voice("q")));
        Assert.Equal(2, toolsBackend.LastToolCallCount);
    }

    [Fact]
    public async Task Turn_failed_throws_clears_thread_and_next_turn_starts_new_thread()
    {
        using var temp = new TempDirectory();
        FakeCliScript fake = FakeCliTestSupport.Create(temp, "codex", "codex", "turn_failed_once");
        await using CodexCliBackend backend = Create(temp, fake);
        await backend.StartAsync(AgyTestSupport.TestProfile());

        InvalidOperationException error = await Assert.ThrowsAsync<InvalidOperationException>(
            () => FakeCliTestSupport.AskAsync(backend, FakeCliTestSupport.Voice("first")));

        Assert.Contains("codex returned error: codex failed hard", error.Message);
        Assert.Equal(0, backend.TurnCount);
        Assert.Null(backend.ConversationId);
        Assert.Null(backend.LastContextUsage);
        Assert.Null(backend.LastUsage);

        Assert.Equal("Hello world", await FakeCliTestSupport.AskAsync(backend, FakeCliTestSupport.Voice("retry")));
        Assert.Equal(1, backend.TurnCount);
        Assert.StartsWith("thread-", backend.ConversationId);
        List<JsonElement> entries = fake.ReadLog();
        Assert.Equal(2, entries.Count);
        Assert.NotEqual(
            entries[0].GetProperty("pid").GetInt32(),
            entries[1].GetProperty("pid").GetInt32());
        Assert.DoesNotContain("resume", Argv(entries[1]));
    }

    [Fact]
    public async Task Failed_second_turn_resets_thread_and_third_turn_reincludes_system_instructions()
    {
        using var temp = new TempDirectory();
        FakeCliScript fake = FakeCliTestSupport.Create(temp, "codex", "codex", "turn_failed_once");
        File.WriteAllText(fake.LogPath + ".faildone", "1");
        await using CodexCliBackend backend = Create(temp, fake);
        await backend.StartAsync(AgyTestSupport.TestProfile());

        Assert.Equal("Hello world", await FakeCliTestSupport.AskAsync(backend, FakeCliTestSupport.Voice("first")));
        Assert.Equal(1, backend.TurnCount);
        Assert.NotNull(backend.ConversationId);

        File.Delete(fake.LogPath + ".faildone");
        InvalidOperationException error = await Assert.ThrowsAsync<InvalidOperationException>(
            () => FakeCliTestSupport.AskAsync(backend, FakeCliTestSupport.Voice("second")));
        Assert.Contains("codex returned error: codex failed hard", error.Message);
        Assert.Equal(0, backend.TurnCount);
        Assert.Null(backend.ConversationId);

        Assert.Equal("Hello world", await FakeCliTestSupport.AskAsync(backend, FakeCliTestSupport.Voice("third")));
        Assert.Equal(1, backend.TurnCount);
        List<JsonElement> entries = fake.ReadLog();
        Assert.Equal(3, entries.Count);
        string[] thirdArgv = Argv(entries[2]);
        Assert.DoesNotContain("resume", thirdArgv);
        Assert.DoesNotContain("--", thirdArgv);
        Assert.DoesNotContain("User question: third", string.Join(" ", thirdArgv));
        string thirdStdin = entries[2].GetProperty("stdin").GetString()!;
        Assert.Contains("[SYSTEM INSTRUCTIONS]", thirdStdin, StringComparison.Ordinal);
        Assert.Contains("User question: third", thirdStdin, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Error_event_followed_by_turn_completed_does_not_fail_turn()
    {
        using var temp = new TempDirectory();
        FakeCliScript fake = FakeCliTestSupport.Create(temp, "codex", "codex", "error_then_success");
        await using CodexCliBackend backend = Create(temp, fake);
        await backend.StartAsync(AgyTestSupport.TestProfile());

        Assert.Equal("Hello world", await FakeCliTestSupport.AskAsync(backend, FakeCliTestSupport.Voice("q")));
        Assert.Equal(1, backend.TurnCount);
        Assert.NotNull(backend.LastContextUsage);
    }

    [Fact]
    public async Task Nonzero_exit_before_turn_completed_includes_stderr()
    {
        using var temp = new TempDirectory();
        FakeCliScript fake = FakeCliTestSupport.Create(temp, "codex", "codex", "nonzero_exit");
        await using CodexCliBackend backend = Create(temp, fake);
        await backend.StartAsync(AgyTestSupport.TestProfile());

        InvalidOperationException error = await Assert.ThrowsAsync<InvalidOperationException>(
            () => FakeCliTestSupport.AskAsync(backend, FakeCliTestSupport.Voice("q")));

        Assert.Contains("codex exited before turn.completed (exit 3)", error.Message);
        Assert.Contains("codex fatal failure", error.Message);
        Assert.Equal(0, backend.TurnCount);
        Assert.Null(backend.ConversationId);
        Assert.Null(backend.LastContextUsage);
    }

    [Fact]
    public async Task Memory_env_prompt_and_reset_close_staging_are_wired()
    {
        using var temp = new TempDirectory();
        FakeCliScript fake = FakeCliTestSupport.Create(
            temp,
            "codex",
            "codex",
            "normal",
            rawParentCommand: true);
        var setup = new FakeSessionSetup { Parts = ["MEMORY PART"] };
        setup.SessionIds.Enqueue("codex-s1");
        setup.SessionIds.Enqueue("codex-s2");
        setup.ExtraEnv["BACKSEAT_TEST_ENV"] = "codex-env";
        await using CodexCliBackend backend = Create(temp, fake, sessionSetup: setup);
        var profile = AgyTestSupport.TestProfile();

        await backend.StartAsync(profile);
        Assert.Equal("codex-s1", backend.SessionId);

        Assert.Equal("Hello world", await FakeCliTestSupport.AskAsync(backend, FakeCliTestSupport.Voice("first")));
        List<JsonElement> entries = fake.ReadLog();
        JsonElement first = Assert.Single(entries);
        Assert.Equal("codex-env", first.GetProperty("env").GetProperty("BACKSEAT_TEST_ENV").GetString());
        Assert.Contains("MEMORY PART", first.GetProperty("stdin").GetString()!);

        await backend.ResetAsync(profile);

        Assert.Equal("codex-s2", backend.SessionId);
        Assert.Equal(["codex-s1"], setup.Closed);
        Assert.Equal(2, setup.Spawns.Count);
        Assert.Equal(0, backend.TurnCount);
        Assert.Null(backend.ConversationId);
        Assert.Null(backend.LastContextUsage);

        Assert.Equal("Hello world", await FakeCliTestSupport.AskAsync(backend, FakeCliTestSupport.Voice("second")));
        entries = fake.ReadLog();
        Assert.Equal(2, entries.Count);
        string stdin2 = entries[1].GetProperty("stdin").GetString()!;
        Assert.Contains("[SYSTEM INSTRUCTIONS]", stdin2, StringComparison.Ordinal);
        Assert.Contains("MEMORY PART", stdin2, StringComparison.Ordinal);
        Assert.Equal("codex-env", entries[1].GetProperty("env").GetProperty("BACKSEAT_TEST_ENV").GetString());

        await backend.CloseAsync();
        Assert.Equal(["codex-s1", "codex-s2"], setup.Closed);
        Assert.False(backend.IsRunning);
        await backend.CloseAsync();
        Assert.Equal(["codex-s1", "codex-s2"], setup.Closed);
    }

    [Fact]
    public async Task CliSessionSetup_registers_loopback_mcp_server_and_keeps_bearer_token_off_argv()
    {
        using var temp = new TempDirectory();
        string memCli = temp.WriteFile("backseat-mem.cmd", "@echo off\r\n");
        var cliSetup = new CliSessionSetup(
            new FakeMemoryService(),
            () => "http://127.0.0.1:9999",
            "mem-token-xyz",
            new MemoryConfig { Enabled = true },
            memCli);
        FakeCliScript fake = FakeCliTestSupport.Create(temp, "codex", "codex", "normal");
        string workdir = temp.Combine("work");
        await using var backend = new CodexCliBackend(
            Config(),
            workdir: workdir,
            sessionSetup: cliSetup,
            binaryPath: fake.CmdPath);

        await backend.StartAsync(AgyTestSupport.TestProfile());
        string stagingId = Assert.IsType<string>(backend.SessionId);

        Assert.Equal(
            "Hello world",
            await FakeCliTestSupport.AskAsync(backend, FakeCliTestSupport.Voice("mcp")));

        JsonElement entry = Assert.Single(fake.ReadLog());
        string[] argv = Argv(entry);
        Assert.Contains("--skip-git-repo-check", argv);
        Assert.Contains("--sandbox", argv);
        Assert.Equal("read-only", argv[Array.IndexOf(argv, "--sandbox") + 1]);
        Assert.Contains("--ignore-user-config", argv);

        var configs = new List<string>();
        for (int i = 0; i < argv.Length - 1; i++)
        {
            if (argv[i] == "-c")
            {
                configs.Add(argv[i + 1]);
            }
        }

        Assert.Contains("mcp_servers.backseat.url=\"http://127.0.0.1:9999/mcp\"", configs);
        Assert.Contains("mcp_servers.backseat.bearer_token_env_var=\"BACKSEAT_MEM_TOKEN\"", configs);
        Assert.Contains(
            "mcp_servers.backseat.env_http_headers={\"X-Backseat-Session-Id\"=\"BACKSEAT_SESSION_ID\"}",
            configs);
        Assert.Contains("mcp_servers.backseat.default_tools_approval_mode=\"prompt\"", configs);
        Assert.Contains(
            "mcp_servers.backseat.tools.backseat_memory_search.approval_mode=\"approve\"",
            configs);
        Assert.Contains(
            "mcp_servers.backseat.tools.backseat_character_show.approval_mode=\"approve\"",
            configs);
        Assert.DoesNotContain(argv, item => item.Contains("mem-token-xyz", StringComparison.Ordinal));
        Assert.DoesNotContain(
            "mem-token-xyz",
            entry.GetProperty("raw").GetString() ?? string.Empty,
            StringComparison.Ordinal);

        JsonElement env = entry.GetProperty("env");
        Assert.Equal("mem-token-xyz", env.GetProperty("BACKSEAT_MEM_TOKEN").GetString());
        Assert.Equal(stagingId, env.GetProperty("BACKSEAT_SESSION_ID").GetString());
    }

    [Fact]
    public async Task Timeout_reports_error_and_clears_state()
    {
        using var temp = new TempDirectory();
        FakeCliScript fake = FakeCliTestSupport.Create(temp, "codex", "codex", "hang");
        await using CodexCliBackend backend = Create(temp, fake, Config(timeoutSeconds: 1));
        await backend.StartAsync(AgyTestSupport.TestProfile());

        InvalidOperationException error = await Assert.ThrowsAsync<InvalidOperationException>(
            () => FakeCliTestSupport.AskAsync(backend, FakeCliTestSupport.Voice("hang")));

        Assert.Contains("codex turn timed out after 1s", error.Message);
        Assert.Equal(0, backend.TurnCount);
        Assert.Null(backend.LastContextUsage);
        Assert.Null(backend.LastUsage);
    }

    [Fact]
    public async Task Cancel_mid_stream_ends_without_exception_and_clears_usage()
    {
        using var temp = new TempDirectory();
        FakeCliScript fake = FakeCliTestSupport.Create(temp, "codex", "codex", "slow");
        await using CodexCliBackend backend = Create(temp, fake);
        await backend.StartAsync(AgyTestSupport.TestProfile());
        using var cts = new CancellationTokenSource();

        await using IAsyncEnumerator<string> enumerator = backend
            .AskStreamAsync(FakeCliTestSupport.Voice("slow"), cts.Token)
            .GetAsyncEnumerator();
        Assert.True(await enumerator.MoveNextAsync());
        Assert.Equal("first ", enumerator.Current);

        cts.Cancel();
        Assert.False(await enumerator.MoveNextAsync());
        Assert.Equal(0, backend.TurnCount);
        Assert.Null(backend.LastContextUsage);
        Assert.Null(backend.LastUsage);
    }

    [Fact]
    public async Task Close_is_lock_free_and_kills_hung_process()
    {
        using var temp = new TempDirectory();
        FakeCliScript fake = FakeCliTestSupport.Create(temp, "codex", "codex", "hang");
        await using CodexCliBackend backend = Create(temp, fake, Config(timeoutSeconds: 10));
        await backend.StartAsync(AgyTestSupport.TestProfile());

        Task<string> askTask = FakeCliTestSupport.AskAsync(backend, FakeCliTestSupport.Voice("hang question"));
        await fake.WaitForLogAsync(_ => true);

        await backend.CloseAsync().WaitAsync(TimeSpan.FromSeconds(5));
        await Assert.ThrowsAnyAsync<Exception>(() => askTask.WaitAsync(TimeSpan.FromSeconds(5)));
        Assert.False(backend.IsRunning);
    }

    [Fact]
    public async Task Compact_skipped_before_turns_and_cancelled_when_cancelled()
    {
        using var temp = new TempDirectory();
        FakeCliScript fake = FakeCliTestSupport.Create(temp, "codex", "codex", "normal");
        await using CodexCliBackend backend = Create(temp, fake);
        await backend.StartAsync(AgyTestSupport.TestProfile());

        CompactResult skipped = await backend.CompactAsync(
            "COMPACT REQUEST",
            _ => new ApplyResult(),
            CancellationToken.None,
            5.0);
        Assert.Equal("skipped", skipped.Outcome);

        await FakeCliTestSupport.AskAsync(backend, FakeCliTestSupport.Voice("first"));
        using var cts = new CancellationTokenSource();
        cts.Cancel();
        CompactResult cancelled = await backend.CompactAsync(
            "COMPACT REQUEST",
            _ => new ApplyResult(),
            cts.Token,
            5.0);
        Assert.Equal("cancelled", cancelled.Outcome);
    }

    [Fact]
    public async Task Compact_done_resumes_old_thread_then_resets_to_new_thread()
    {
        using var temp = new TempDirectory();
        FakeCliScript fake = FakeCliTestSupport.Create(temp, "codex", "codex", "normal");
        await using CodexCliBackend backend = Create(temp, fake, Config(compactPrewarm: false));
        await backend.StartAsync(AgyTestSupport.TestProfile());
        Assert.Equal("Hello world", await FakeCliTestSupport.AskAsync(backend, FakeCliTestSupport.Voice("first")));
        string oldThread = Assert.IsType<string>(backend.ConversationId);

        var replies = new List<string>();
        CompactResult result = await backend.CompactAsync(
            "COMPACT REQUEST",
            reply =>
            {
                replies.Add(reply);
                return new ApplyResult();
            },
            CancellationToken.None,
            5.0);

        Assert.Equal(new CompactResult("done", "", false), result);
        Assert.Equal(["Hello world"], replies);
        Assert.Equal(0, backend.TurnCount);
        Assert.Null(backend.ConversationId);
        Assert.Null(backend.LastContextUsage);

        List<JsonElement> entries = fake.ReadLog();
        Assert.Equal(2, entries.Count);
        string[] compactArgv = Argv(entries[1]);
        Assert.Equal("exec", compactArgv[0]);
        Assert.Equal("resume", compactArgv[1]);
        Assert.Equal(oldThread, compactArgv[2]);
        Assert.DoesNotContain("--sandbox", compactArgv);
        Assert.Equal("sandbox_mode=\"read-only\"", compactArgv[Array.IndexOf(compactArgv, "-c") + 1]);
        Assert.DoesNotContain("--", compactArgv);
        Assert.DoesNotContain("COMPACT REQUEST", string.Join(" ", compactArgv));
        Assert.Equal("COMPACT REQUEST", entries[1].GetProperty("stdin").GetString());
        Assert.DoesNotContain(
            "COMPACT REQUEST",
            entries[1].GetProperty("raw").GetString(),
            StringComparison.Ordinal);

        Assert.Equal("Hello world", await FakeCliTestSupport.AskAsync(backend, FakeCliTestSupport.Voice("after")));
        Assert.Equal(1, backend.TurnCount);
        string newThread = Assert.IsType<string>(backend.ConversationId);
        Assert.NotEqual(oldThread, newThread);
        entries = fake.ReadLog();
        Assert.Equal(3, entries.Count);
        Assert.DoesNotContain("resume", Argv(entries[2]));
    }

    [Fact]
    public async Task Compact_prewarm_resumes_new_thread_on_next_turn()
    {
        using var temp = new TempDirectory();
        FakeCliScript fake = FakeCliTestSupport.Create(temp, "codex", "codex", "normal");
        await using CodexCliBackend backend = Create(temp, fake, Config(compactPrewarm: true));
        await backend.StartAsync(AgyTestSupport.TestProfile());
        Assert.Equal("Hello world", await FakeCliTestSupport.AskAsync(backend, FakeCliTestSupport.Voice("first")));
        string oldThread = Assert.IsType<string>(backend.ConversationId);

        var replies = new List<string>();
        CompactResult result = await backend.CompactAsync(
            "COMPACT REQUEST",
            reply =>
            {
                replies.Add(reply);
                return new ApplyResult();
            },
            CancellationToken.None,
            5.0);

        Assert.Equal(new CompactResult("done", "", true), result);
        Assert.Equal(["Hello world"], replies);
        Assert.Equal(0, backend.TurnCount);
        string prewarmThread = Assert.IsType<string>(backend.ConversationId);
        Assert.NotEqual(oldThread, prewarmThread);

        List<JsonElement> entries = fake.ReadLog();
        Assert.Equal(3, entries.Count);
        Assert.DoesNotContain("resume", Argv(entries[2]));

        Assert.Equal("Hello world", await FakeCliTestSupport.AskAsync(backend, FakeCliTestSupport.Voice("after prewarm")));
        Assert.Equal(1, backend.TurnCount);
        entries = fake.ReadLog();
        Assert.Equal(4, entries.Count);
        string[] nextArgv = Argv(entries[3]);
        Assert.Equal("resume", nextArgv[1]);
        Assert.Equal(prewarmThread, nextArgv[2]);
    }

    [Fact]
    public async Task Compact_error_and_accept_failure_return_failed()
    {
        using var temp = new TempDirectory();
        FakeCliScript fake = FakeCliTestSupport.Create(temp, "codex", "codex", "normal");
        await using CodexCliBackend backend = Create(temp, fake, Config(compactPrewarm: false));
        await backend.StartAsync(AgyTestSupport.TestProfile());
        Assert.Equal("Hello world", await FakeCliTestSupport.AskAsync(backend, FakeCliTestSupport.Voice("first")));
        string oldThread = Assert.IsType<string>(backend.ConversationId);

        CompactResult acceptFailed = await backend.CompactAsync(
            "COMPACT REQUEST",
            _ => throw new InvalidOperationException("accept boom"),
            CancellationToken.None,
            5.0);

        Assert.Equal("failed", acceptFailed.Outcome);
        Assert.Equal("accept boom", acceptFailed.Error);
        Assert.Equal(1, backend.TurnCount);
        Assert.Equal(oldThread, backend.ConversationId);

        using var temp2 = new TempDirectory();
        FakeCliScript fake2 = FakeCliTestSupport.Create(temp2, "codex", "codex", "compact_error");
        await using CodexCliBackend backend2 = Create(temp2, fake2, Config(compactPrewarm: false));
        await backend2.StartAsync(AgyTestSupport.TestProfile());
        Assert.Equal("Hello world", await FakeCliTestSupport.AskAsync(backend2, FakeCliTestSupport.Voice("first")));

        var replies = new List<string>();
        CompactResult failed = await backend2.CompactAsync(
            "COMPACT REQUEST",
            reply =>
            {
                replies.Add(reply);
                return new ApplyResult();
            },
            CancellationToken.None,
            5.0);

        Assert.Equal("failed", failed.Outcome);
        Assert.Contains("codex returned error: compaction failed", failed.Error);
        Assert.Empty(replies);
        Assert.Equal(0, backend2.TurnCount);
        Assert.Null(backend2.LastContextUsage);
    }

    [Fact]
    public async Task Unsupported_model_with_configured_model_retries_once_without_m()
    {
        using var temp = new TempDirectory();
        FakeCliScript fake = FakeCliTestSupport.Create(temp, "codex", "codex", "model_unsupported_retry");
        await using CodexCliBackend backend = Create(temp, fake, Config(model: "gpt-5.4"));
        await backend.StartAsync(AgyTestSupport.TestProfile());

        Assert.Equal("Hello world", await FakeCliTestSupport.AskAsync(backend, FakeCliTestSupport.Voice("hello")));
        Assert.Equal(1, backend.TurnCount);
        Assert.StartsWith("thread-", backend.ConversationId);

        List<JsonElement> entries = fake.ReadLog();
        Assert.Equal(2, entries.Count);
        string[] firstArgv = Argv(entries[0]);
        Assert.Contains("-m", firstArgv);
        Assert.Equal("gpt-5.4", firstArgv[Array.IndexOf(firstArgv, "-m") + 1]);
        string[] retryArgv = Argv(entries[1]);
        Assert.DoesNotContain("-m", retryArgv);
        Assert.Contains("--sandbox", retryArgv);
        Assert.Equal("read-only", retryArgv[Array.IndexOf(retryArgv, "--sandbox") + 1]);
        Assert.Contains("--json", retryArgv);
        Assert.DoesNotContain("--", retryArgv);
        Assert.DoesNotContain("User question: hello", string.Join(" ", retryArgv));
        Assert.Contains(
            "User question: hello",
            entries[1].GetProperty("stdin").GetString(),
            StringComparison.Ordinal);
    }

    [Fact]
    public async Task Unsupported_model_retry_on_resumed_turn_keeps_thread_and_continuity()
    {
        using var temp = new TempDirectory();
        FakeCliScript fake = FakeCliTestSupport.Create(temp, "codex", "codex", "model_unsupported_on_resume");
        await using CodexCliBackend backend = Create(temp, fake, Config(model: "gpt-5.4"));
        await backend.StartAsync(AgyTestSupport.TestProfile());

        Assert.Equal("Hello world", await FakeCliTestSupport.AskAsync(backend, FakeCliTestSupport.Voice("first")));
        string threadId = Assert.IsType<string>(backend.ConversationId);
        Assert.Equal(1, backend.TurnCount);

        Assert.Equal("Hello world", await FakeCliTestSupport.AskAsync(backend, FakeCliTestSupport.Voice("second")));
        Assert.Equal(2, backend.TurnCount);
        Assert.Equal(threadId, backend.ConversationId);

        List<JsonElement> entries = fake.ReadLog();
        Assert.Equal(3, entries.Count);
        string[] retryArgv = Argv(entries[2]);
        Assert.Equal("resume", retryArgv[1]);
        Assert.Equal(threadId, retryArgv[2]);
        Assert.DoesNotContain("-m", retryArgv);
        Assert.DoesNotContain("--sandbox", retryArgv);
        Assert.DoesNotContain("--", retryArgv);
        Assert.DoesNotContain("User question: second", string.Join(" ", retryArgv));
        Assert.Equal("User question: second", entries[2].GetProperty("stdin").GetString());
    }

    [Fact]
    public async Task Unsupported_model_retry_failure_returns_friendly_actionable_message()
    {
        using var temp = new TempDirectory();
        FakeCliScript fake = FakeCliTestSupport.Create(temp, "codex", "codex", "model_unsupported_always");
        await using CodexCliBackend backend = Create(temp, fake, Config(model: "gpt-5.4"));
        await backend.StartAsync(AgyTestSupport.TestProfile());

        InvalidOperationException error = await Assert.ThrowsAsync<InvalidOperationException>(
            () => FakeCliTestSupport.AskAsync(backend, FakeCliTestSupport.Voice("hello")));

        Assert.Equal(
            "The configured Codex model is not available on this account. Pick another model in Settings -> AI & Model.",
            error.Message);
        Assert.Equal(0, backend.TurnCount);
        Assert.Null(backend.ConversationId);
        Assert.Equal(2, fake.ReadLog().Count);
    }

    [Fact]
    public async Task Unsupported_model_error_event_also_retries_once_without_m()
    {
        using var temp = new TempDirectory();
        FakeCliScript fake = FakeCliTestSupport.Create(temp, "codex", "codex", "model_unsupported_error_event");
        await using CodexCliBackend backend = Create(temp, fake, Config(model: "gpt-5.4"));
        await backend.StartAsync(AgyTestSupport.TestProfile());

        Assert.Equal("Hello world", await FakeCliTestSupport.AskAsync(backend, FakeCliTestSupport.Voice("hello")));
        Assert.Equal(1, backend.TurnCount);
        List<JsonElement> entries = fake.ReadLog();
        Assert.Equal(2, entries.Count);
        Assert.Contains("-m", Argv(entries[0]));
        Assert.DoesNotContain("-m", Argv(entries[1]));
    }

    [Fact]
    public async Task Unsupported_model_without_configured_model_returns_friendly_message_without_retry()
    {
        using var temp = new TempDirectory();
        FakeCliScript fake = FakeCliTestSupport.Create(temp, "codex", "codex", "model_unsupported_always");
        await using CodexCliBackend backend = Create(temp, fake, Config(model: ""));
        await backend.StartAsync(AgyTestSupport.TestProfile());

        InvalidOperationException error = await Assert.ThrowsAsync<InvalidOperationException>(
            () => FakeCliTestSupport.AskAsync(backend, FakeCliTestSupport.Voice("hello")));

        Assert.Equal(
            "The configured Codex model is not available on this account. Pick another model in Settings -> AI & Model.",
            error.Message);
        List<JsonElement> entries = fake.ReadLog();
        JsonElement entry = Assert.Single(entries);
        Assert.DoesNotContain("-m", Argv(entry));
    }

    [Fact]
    public async Task Unicode_apostrophe_output_is_decoded_without_mojibake()
    {
        using var temp = new TempDirectory();
        FakeCliScript fake = FakeCliTestSupport.Create(temp, "codex", "codex", "unicode_apostrophe");
        await using CodexCliBackend backend = Create(temp, fake, Config(model: "gpt-6.3-astra"));
        await backend.StartAsync(AgyTestSupport.TestProfile());

        string reply = await FakeCliTestSupport.AskAsync(backend, FakeCliTestSupport.Voice("hello"));

        Assert.Equal("I don\u2019t have any record of that.", reply);
        Assert.Contains("don\u2019t have", reply, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Large_prompt_and_system_instructions_stay_off_command_line_and_reach_stdin()
    {
        using var temp = new TempDirectory();
        FakeCliScript fake = FakeCliTestSupport.Create(
            temp,
            "codex",
            "codex",
            "normal",
            rawParentCommand: true);
        string hugeSystem = "SYSTEM_START" + new string('S', 45_000) + "SYSTEM_END";
        string hugeContext = new string('C', 45_000);
        var setup = new FakeSessionSetup { Parts = [hugeSystem] };
        setup.SessionIds.Enqueue("codex-large");
        await using CodexCliBackend backend = Create(temp, fake, sessionSetup: setup);
        await backend.StartAsync(AgyTestSupport.TestProfile());
        var request = new CopilotRequest("huge?", PttMode.Voice, [], [], hugeContext);

        Assert.Equal("Hello world", await FakeCliTestSupport.AskAsync(backend, request));

        JsonElement entry = Assert.Single(fake.ReadLog());
        string raw = entry.GetProperty("raw").GetString() ?? string.Empty;
        string stdin = entry.GetProperty("stdin").GetString() ?? string.Empty;
        Assert.True(raw.Length < 8191, $"Parent command line was {raw.Length} chars.");
        Assert.True(raw.Length < 32_767, $"Parent command line exceeded the Windows limit: {raw.Length}.");
        Assert.DoesNotContain("SYSTEM_START", raw, StringComparison.Ordinal);
        Assert.DoesNotContain("CCCCCCCCCC", raw, StringComparison.Ordinal);
        Assert.DoesNotContain("User question: huge?", raw, StringComparison.Ordinal);
        Assert.Contains("SYSTEM_START", stdin, StringComparison.Ordinal);
        Assert.Contains("SYSTEM_END", stdin, StringComparison.Ordinal);
        Assert.Contains(hugeContext, stdin, StringComparison.Ordinal);
        Assert.Contains("User question: huge?", stdin, StringComparison.Ordinal);
        Assert.True(stdin.Length > 90_000, $"stdin was {stdin.Length} chars.");
    }

    [Fact]
    public async Task Start_fails_fast_when_binary_missing()
    {
        using var temp = new TempDirectory();
        string missing = temp.Combine("missing", "codex.exe");
        await using var backend = new CodexCliBackend(
            Config(),
            workdir: temp.Combine("work"),
            binaryPath: missing);

        InvalidOperationException error = await Assert.ThrowsAsync<InvalidOperationException>(
            () => backend.StartAsync(AgyTestSupport.TestProfile()));

        Assert.Equal($"Failed to launch codex ('{missing}'): executable not found", error.Message);
        Assert.False(backend.IsRunning);
        await backend.CloseAsync();
        await backend.CloseAsync();
    }

    [Fact]
    public async Task Commentary_and_partial_phases_are_suppressed_and_custom_tool_calls_counted()
    {
        using var temp = new TempDirectory();
        FakeCliScript fake = FakeCliTestSupport.Create(temp, "codex", "codex", "commentary_final");
        await using CodexCliBackend backend = Create(temp, fake);
        await backend.StartAsync(AgyTestSupport.TestProfile());

        Assert.Equal("Final answer.", await FakeCliTestSupport.AskAsync(backend, FakeCliTestSupport.Voice("q")));
        Assert.Equal(1, backend.LastToolCallCount);
    }

    [Fact]
    public async Task Suppressed_commentary_id_stays_suppressed_when_later_events_omit_phase()
    {
        using var temp = new TempDirectory();
        FakeCliScript fake = FakeCliTestSupport.Create(temp, "codex", "codex", "commentary_suppressed_update");
        await using CodexCliBackend backend = Create(temp, fake);
        await backend.StartAsync(AgyTestSupport.TestProfile());

        Assert.Equal("Final answer.", await FakeCliTestSupport.AskAsync(backend, FakeCliTestSupport.Voice("q")));
    }

    [Fact]
    public async Task Legacy_agent_message_without_phase_still_emits()
    {
        using var temp = new TempDirectory();
        FakeCliScript fake = FakeCliTestSupport.Create(temp, "codex", "codex", "text_only_completed");
        await using CodexCliBackend backend = Create(temp, fake);
        await backend.StartAsync(AgyTestSupport.TestProfile());

        Assert.Equal("Codex answer", await FakeCliTestSupport.AskAsync(backend, FakeCliTestSupport.Voice("q")));
    }

    [Fact]
    public async Task Distinct_visible_final_items_are_separated()
    {
        using var temp = new TempDirectory();
        FakeCliScript fake = FakeCliTestSupport.Create(temp, "codex", "codex", "two_final_items");
        await using CodexCliBackend backend = Create(temp, fake);
        await backend.StartAsync(AgyTestSupport.TestProfile());

        Assert.Equal(
            "First message.\n\nSecond message.",
            await FakeCliTestSupport.AskAsync(backend, FakeCliTestSupport.Voice("q")));
    }
}
