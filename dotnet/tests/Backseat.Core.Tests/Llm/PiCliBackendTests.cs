using System.Diagnostics;
using System.Text;
using System.Text.Json;
using Backseat.Core.Contracts;
using Backseat.Core.Llm;
using Backseat.Core.Tests.Infrastructure;
using Xunit;

namespace Backseat.Core.Tests.Llm;

[Collection("AgyBackend")]
public sealed class PiCliBackendTests
{
    private const string DefaultModel = "opencode-go/deepseek-v4.1-flash";

    private static LlmConfig Config(
        string model = DefaultModel,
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

    private static PiCliBackend Create(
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
    public async Task Two_turns_reuse_session_id_and_parse_usage()
    {
        using var temp = new TempDirectory();
        FakeCliScript fake = FakeCliTestSupport.Create(temp, "pi", "pi", "normal");
        await using PiCliBackend backend = Create(temp, fake);
        await backend.StartAsync(AgyTestSupport.TestProfile());

        string conversationId = Assert.IsType<string>(backend.ConversationId);
        Assert.True(Guid.TryParse(conversationId, out _));
        Assert.Equal(conversationId.ToLowerInvariant(), conversationId);
        string sessionDir = Path.Combine(Path.GetFullPath(backend.Workdir), "pi-sessions");
        Assert.True(Directory.Exists(sessionDir));

        string first = await FakeCliTestSupport.AskAsync(backend, FakeCliTestSupport.Voice("first question"));

        Assert.Equal("Hello world", first);
        Assert.Equal(1, backend.TurnCount);
        Assert.Equal(conversationId, backend.ConversationId);
        Assert.NotNull(backend.LastUsage);
        Assert.Equal(100, backend.LastUsage!["input"]);
        Assert.Equal(20, backend.LastUsage!["output"]);
        Assert.Equal(10, backend.LastUsage!["cacheRead"]);
        Assert.Equal(5, backend.LastUsage!["cacheWrite"]);
        Assert.Equal(150, backend.LastUsage!["totalTokens"]);
        Assert.Equal(7, backend.LastUsage!["reasoningTokens"]);

        ContextUsageInfo usage = Assert.IsType<ContextUsageInfo>(backend.LastContextUsage);
        Assert.Equal(100, usage.InputTokens);
        Assert.Equal(20, usage.OutputTokens);
        Assert.Equal(10, usage.CacheReadTokens);
        Assert.Equal(5, usage.CacheCreationTokens);
        Assert.Equal(7, usage.ThinkingTokens);
        Assert.Equal(150, usage.TotalTokens);
        Assert.Equal(DefaultModel, usage.Model);

        List<JsonElement> entries = fake.ReadLog();
        Assert.Single(entries);
        string[] argv = Argv(entries[0]);
        Assert.Equal("-p", argv[0]);
        Assert.Contains("--mode", argv);
        Assert.Equal("json", argv[argv.ToList().IndexOf("--mode") + 1]);
        Assert.Contains("--model", argv);
        Assert.Equal(DefaultModel, argv[argv.ToList().IndexOf("--model") + 1]);
        Assert.Contains("--system-prompt", argv);
        string systemPromptPath = argv[argv.ToList().IndexOf("--system-prompt") + 1];
        Assert.Equal(Path.Combine(Path.GetFullPath(backend.Workdir), ".backseat", $"pi-system-{conversationId}.md"), systemPromptPath);
        Assert.Contains("SYSTEM PROMPT", File.ReadAllText(systemPromptPath), StringComparison.Ordinal);
        Assert.Contains("--no-extensions", argv);
        Assert.Contains("--no-skills", argv);
        Assert.Contains("--no-prompt-templates", argv);
        Assert.Contains("--no-themes", argv);
        Assert.Contains("--no-context-files", argv);
        Assert.Contains("--no-mcp", argv);
        Assert.Contains("--no-tools", argv);
        Assert.DoesNotContain("--tools", argv);
        Assert.DoesNotContain("--approve", argv);
        Assert.DoesNotContain("--auto-approve", argv);
        Assert.Contains("--session-dir", argv);
        Assert.Equal(sessionDir, argv[argv.ToList().IndexOf("--session-dir") + 1]);
        Assert.Contains("--session-id", argv);
        Assert.Equal(conversationId, argv[argv.ToList().IndexOf("--session-id") + 1]);
        Assert.DoesNotContain("-r", argv);
        Assert.DoesNotContain("--thinking", argv);
        Assert.Equal("--", argv[^2]);
        Assert.Equal("User question: first question", argv[^1]);

        string second = await FakeCliTestSupport.AskAsync(backend, FakeCliTestSupport.Voice("second question"));

        Assert.Equal("Hello world", second);
        Assert.Equal(2, backend.TurnCount);
        entries = fake.ReadLog();
        Assert.Equal(2, entries.Count);
        Assert.NotEqual(
            entries[0].GetProperty("pid").GetInt32(),
            entries[1].GetProperty("pid").GetInt32());
        string[] secondArgv = Argv(entries[1]);
        Assert.Contains("--session-id", secondArgv);
        Assert.Equal(conversationId, secondArgv[secondArgv.ToList().IndexOf("--session-id") + 1]);
        Assert.DoesNotContain("-r", secondArgv);
        Assert.Equal("User question: second question", secondArgv[^1]);
    }

    [Fact]
    public async Task Spawn_args_disable_mcp_and_tools_without_session_setup()
    {
        using var temp = new TempDirectory();
        FakeCliScript fake = FakeCliTestSupport.Create(temp, "pi", "pi", "normal");
        await using PiCliBackend backend = Create(temp, fake);
        await backend.StartAsync(AgyTestSupport.TestProfile());

        Assert.Equal("Hello world", await FakeCliTestSupport.AskAsync(backend, FakeCliTestSupport.Voice("first")));

        string[] argv = Argv(Assert.Single(fake.ReadLog()));
        Assert.Contains("--no-tools", argv);
        Assert.Contains("--no-mcp", argv);
        Assert.DoesNotContain("--tools", argv);
        Assert.DoesNotContain("-e", argv);
        Assert.DoesNotContain("--approve", argv);
        Assert.DoesNotContain("--only-mcp=backseat", argv);
        Assert.DoesNotContain(argv, item => item.StartsWith("--settings", StringComparison.Ordinal));
    }

    [Fact]
    public async Task CliSessionSetup_stages_pi_mcp_json_and_uses_builtin_mcp_with_tool_allowlist()
    {
        using var temp = new TempDirectory();
        string memCli = temp.WriteFile("backseat-mem.cmd", "@echo off\r\n");
        var cliSetup = new CliSessionSetup(
            new FakeMemoryService(),
            () => "http://127.0.0.1:9999",
            "mem-token-xyz",
            new MemoryConfig { Enabled = true },
            memCli);
        FakeCliScript fake = FakeCliTestSupport.Create(temp, "pi", "pi", "normal");
        string workdir = temp.Combine("work");
        await using var backend = new PiCliBackend(
            Config(),
            workdir: workdir,
            sessionSetup: cliSetup,
            binaryPath: fake.CmdPath);

        await backend.StartAsync(AgyTestSupport.TestProfile());

        string mcpJsonPath = Path.Combine(workdir, ".pi", "mcp.json");
        Assert.True(File.Exists(mcpJsonPath));
        string mcpJson = File.ReadAllText(mcpJsonPath);
        Assert.Contains("\"backseat\"", mcpJson);
        Assert.Contains("http://127.0.0.1:9999/mcp", mcpJson);
        Assert.Contains("Bearer ${BACKSEAT_MEM_TOKEN}", mcpJson);

        Assert.Equal(
            "Hello world",
            await FakeCliTestSupport.AskAsync(backend, FakeCliTestSupport.Voice("mcp")));

        string[] argv = Argv(Assert.Single(fake.ReadLog()));
        int extensionIndex = Array.IndexOf(argv, "-e");
        Assert.True(extensionIndex >= 0);
        Assert.Equal("builtin:mcp", argv[extensionIndex + 1]);
        Assert.Contains("--approve", argv);
        Assert.DoesNotContain("--no-mcp", argv);
        Assert.DoesNotContain("--no-tools", argv);
        Assert.Contains("--no-extensions", argv);
        Assert.Contains("--no-skills", argv);
        Assert.Contains("--no-prompt-templates", argv);
        Assert.Contains("--no-themes", argv);
        Assert.Contains("--no-context-files", argv);
        int toolsIndex = Array.IndexOf(argv, "--tools");
        Assert.True(toolsIndex >= 0);
        Assert.Equal("read,bash,powershell,grep,find,ls,mcp__backseat__*", argv[toolsIndex + 1]);
        Assert.DoesNotContain("edit", argv[toolsIndex + 1].Split(','));
        Assert.DoesNotContain("write", argv[toolsIndex + 1].Split(','));
        Assert.DoesNotContain("--auto-approve", argv);
        Assert.DoesNotContain(argv, item => item.Contains("mem-token-xyz", StringComparison.Ordinal));
    }

    [Fact]
    public async Task Tool_execution_events_increment_last_tool_call_count_and_reset_per_turn()
    {
        using var temp = new TempDirectory();
        string scriptPath = Path.Combine(temp.Root, "pi-tools.ps1");
        string cmdPath = Path.Combine(temp.Root, "pi-tools.cmd");
        File.WriteAllText(scriptPath, ToolEventScript);
        File.WriteAllText(
            cmdPath,
            "@echo off\r\npowershell.exe -NoProfile -NonInteractive -ExecutionPolicy Bypass "
                + $"-File \"{scriptPath}\" %*\r\n");

        await using var backend = new PiCliBackend(
            Config(),
            workdir: temp.Combine("work"),
            binaryPath: cmdPath);
        await backend.StartAsync(AgyTestSupport.TestProfile());

        Assert.Equal(
            "Hello world",
            await FakeCliTestSupport.AskAsync(backend, FakeCliTestSupport.Voice("TOOLS=2")));
        Assert.Equal(2, backend.LastToolCallCount);

        Assert.Equal(
            "Hello world",
            await FakeCliTestSupport.AskAsync(backend, FakeCliTestSupport.Voice("TOOLS=0")));
        Assert.Equal(0, backend.LastToolCallCount);

        Assert.Equal(
            "Hello world",
            await FakeCliTestSupport.AskAsync(backend, FakeCliTestSupport.Voice("TOOLS=1")));
        Assert.Equal(1, backend.LastToolCallCount);
    }

    [Fact]
    public async Task Effort_none_maps_to_thinking_off()
    {
        using var temp = new TempDirectory();
        FakeCliScript fake = FakeCliTestSupport.Create(temp, "pi", "pi", "normal");
        await using PiCliBackend backend = Create(temp, fake, Config(effort: "none"));
        await backend.StartAsync(AgyTestSupport.TestProfile());

        Assert.Equal("Hello world", await FakeCliTestSupport.AskAsync(backend, FakeCliTestSupport.Voice("hi")));

        string[] argv = Argv(Assert.Single(fake.ReadLog()));
        Assert.Contains("--thinking", argv);
        Assert.Equal("off", argv[argv.ToList().IndexOf("--thinking") + 1]);
    }

    [Fact]
    public async Task Fallback_text_and_estimated_window_from_configured_model()
    {
        using var temp = new TempDirectory();
        FakeCliScript fake = FakeCliTestSupport.Create(temp, "pi", "pi", "fallback");
        await using PiCliBackend backend = Create(temp, fake, Config(model: "claude-sonnet-4"));
        await backend.StartAsync(AgyTestSupport.TestProfile());

        string output = await FakeCliTestSupport.AskAsync(backend, FakeCliTestSupport.Voice("fallback"));

        Assert.Equal("Fallback pi", output);
        Assert.Equal(1, backend.TurnCount);
        ContextUsageInfo usage = Assert.IsType<ContextUsageInfo>(backend.LastContextUsage);
        Assert.Equal(100, usage.InputTokens);
        Assert.Equal(20, usage.OutputTokens);
        Assert.Equal(10, usage.CacheReadTokens);
        Assert.Equal(5, usage.CacheCreationTokens);
        Assert.Equal(7, usage.ThinkingTokens);
        Assert.Equal(150, usage.TotalTokens);
        Assert.Equal(200000, usage.ContextWindowTokens);
        Assert.True(usage.IsEstimatedWindow);
        Assert.Equal("claude-sonnet-4", usage.Model);
    }

    [Fact]
    public async Task Agent_end_messages_fallback_is_yielded_when_no_deltas()
    {
        using var temp = new TempDirectory();
        FakeCliScript fake = FakeCliTestSupport.Create(temp, "pi", "pi", "agent_end_only");
        await using PiCliBackend backend = Create(temp, fake);
        await backend.StartAsync(AgyTestSupport.TestProfile());

        string output = await FakeCliTestSupport.AskAsync(backend, FakeCliTestSupport.Voice("fallback"));

        Assert.Equal("Agent end fallback", output);
        Assert.Equal(1, backend.TurnCount);
    }

    [Fact]
    public async Task Missing_total_tokens_falls_back_to_sum_and_empty_config_uses_reported_model()
    {
        using var temp = new TempDirectory();
        FakeCliScript fake = FakeCliTestSupport.Create(temp, "pi", "pi", "no_total");
        await using PiCliBackend backend = Create(temp, fake, Config(model: "claude-sonnet-4"));
        await backend.StartAsync(AgyTestSupport.TestProfile());

        Assert.Equal("Hello world", await FakeCliTestSupport.AskAsync(backend, FakeCliTestSupport.Voice("sum")));
        ContextUsageInfo summed = Assert.IsType<ContextUsageInfo>(backend.LastContextUsage);
        Assert.Equal(135, summed.TotalTokens);
        Assert.Equal(135, summed.InputTokens + summed.OutputTokens + summed.CacheReadTokens + summed.CacheCreationTokens);

        using var temp2 = new TempDirectory();
        FakeCliScript fake2 = FakeCliTestSupport.Create(temp2, "pi", "pi", "fallback");
        await using PiCliBackend backend2 = Create(temp2, fake2, Config(model: ""));
        await backend2.StartAsync(AgyTestSupport.TestProfile());

        Assert.Equal("Fallback pi", await FakeCliTestSupport.AskAsync(backend2, FakeCliTestSupport.Voice("reported")));
        ContextUsageInfo reported = Assert.IsType<ContextUsageInfo>(backend2.LastContextUsage);
        Assert.Equal("opencode-go/deepseek-v4.1-flash", reported.Model);
    }

    [Theory]
    [InlineData("error_event", "pi returned error: pi exploded")]
    [InlineData("turn_end_error", "pi returned error: quota exceeded")]
    [InlineData("no_terminal", "pi exited before agent_settled (exit 0)")]
    [InlineData("nonzero_exit", "pi exited with code 3")]
    [InlineData("retry_failed", "pi returned error: retry boom")]
    [InlineData("retry_failed_final_error", "pi returned error: retry boom final")]
    [InlineData("aborted", "pi returned error: turn aborted")]
    public async Task Error_modes_throw_and_clear_usage(string mode, string expected)
    {
        using var temp = new TempDirectory();
        FakeCliScript fake = FakeCliTestSupport.Create(temp, "pi", "pi", mode);
        await using PiCliBackend backend = Create(temp, fake);
        await backend.StartAsync(AgyTestSupport.TestProfile());

        InvalidOperationException error = await Assert.ThrowsAsync<InvalidOperationException>(
            () => FakeCliTestSupport.AskAsync(backend, FakeCliTestSupport.Voice("fail")));

        Assert.Contains(expected, error.Message);
        if (mode == "nonzero_exit")
        {
            Assert.Contains("pi fatal failure", error.Message);
        }

        Assert.Equal(0, backend.TurnCount);
        Assert.Null(backend.LastContextUsage);
        Assert.Null(backend.LastUsage);
    }

    [Fact]
    public async Task Agent_end_does_not_terminate_early_and_retry_request_completes()
    {
        using var temp = new TempDirectory();
        FakeCliScript fake = FakeCliTestSupport.Create(temp, "pi", "pi", "retry_then_success");
        await using PiCliBackend backend = Create(temp, fake);
        await backend.StartAsync(AgyTestSupport.TestProfile());

        string output = await FakeCliTestSupport.AskAsync(backend, FakeCliTestSupport.Voice("retry"));

        Assert.Equal("Recovered", output);
        Assert.Equal(1, backend.TurnCount);
        Assert.NotNull(backend.LastContextUsage);
    }

    [Fact]
    public async Task Real_pi_retry_sequence_recovers_and_increments_turn_count()
    {
        using var temp = new TempDirectory();
        FakeCliScript fake = FakeCliTestSupport.Create(temp, "pi", "pi", "retry_real_success");
        await using PiCliBackend backend = Create(temp, fake);
        await backend.StartAsync(AgyTestSupport.TestProfile());

        string output = await FakeCliTestSupport.AskAsync(backend, FakeCliTestSupport.Voice("retry"));

        Assert.Equal("Recovered after retry", output);
        Assert.Equal(1, backend.TurnCount);
        Assert.NotNull(backend.LastContextUsage);
        Assert.NotNull(backend.LastUsage);
    }

    [Fact]
    public async Task Unsafe_session_event_id_is_ignored_and_staged_prompt_stays_in_workdir()
    {
        using var temp = new TempDirectory();
        FakeCliScript fake = FakeCliTestSupport.Create(temp, "pi", "pi", "malicious_session_id");
        await using PiCliBackend backend = Create(temp, fake);
        await backend.StartAsync(AgyTestSupport.TestProfile());
        string originalConversation = backend.ConversationId!;
        Assert.True(Guid.TryParse(originalConversation, out _));

        string output = await FakeCliTestSupport.AskAsync(backend, FakeCliTestSupport.Voice("hello"));

        Assert.Equal("Hello world", output);
        Assert.Equal(originalConversation, backend.ConversationId);
        Assert.DoesNotContain("..", backend.ConversationId!, StringComparison.Ordinal);
        JsonElement entry = Assert.Single(fake.ReadLog());
        string[] argv = Argv(entry);
        string stagedPath = argv[argv.ToList().IndexOf("--system-prompt") + 1];
        string stagedDir = Path.GetFullPath(Path.Combine(backend.Workdir, ".backseat"));
        string fullStagedPath = Path.GetFullPath(stagedPath);
        Assert.StartsWith(
            stagedDir + Path.DirectorySeparatorChar,
            fullStagedPath,
            StringComparison.OrdinalIgnoreCase);
        Assert.Equal(
            Path.Combine(stagedDir, $"pi-system-{originalConversation}.md"),
            fullStagedPath);
        Assert.True(File.Exists(fullStagedPath));
    }

    [Fact]
    public async Task Images_are_staged_as_at_args_visible_during_turn_and_cleaned()
    {
        using var temp = new TempDirectory();
        FakeCliScript fake = FakeCliTestSupport.Create(temp, "pi", "pi", "normal");
        string workdir = temp.Combine("work");
        Directory.CreateDirectory(workdir);
        string stale = Path.Combine(workdir, "shot_stale_0.png");
        File.WriteAllBytes(stale, [1, 2, 3]);
        File.SetLastWriteTimeUtc(stale, DateTime.UtcNow.AddSeconds(-300));

        await using PiCliBackend backend = new(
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

        string output = await FakeCliTestSupport.AskAsync(
            backend,
            FakeCliTestSupport.Vision("what is this?", images));

        Assert.Equal("Hello world", output);
        JsonElement entry = Assert.Single(fake.ReadLog());
        string[] argv = Argv(entry);
        string[] atArgs = argv.Where(arg => arg.StartsWith('@')).ToArray();
        Assert.Equal(3, atArgs.Length);
        Assert.EndsWith(".png", atArgs[0]);
        Assert.EndsWith(".jpg", atArgs[1]);
        Assert.EndsWith(".webp", atArgs[2]);
        JsonElement probe = entry.GetProperty("images");
        Assert.Equal(3, probe.GetArrayLength());
        foreach (JsonElement item in probe.EnumerateArray())
        {
            Assert.True(item.GetProperty("exists").GetBoolean());
            Assert.StartsWith("@", item.GetProperty("arg").GetString());
        }

        Assert.Empty(Directory.GetFiles(workdir, "shot_*"));
    }

    [Fact]
    public async Task Raw_command_line_contains_prompt_image_instructions()
    {
        using var temp = new TempDirectory();
        FakeCliScript fake = FakeCliTestSupport.Create(
            temp,
            "pi",
            "pi",
            "normal",
            rawParentCommand: true);
        await using PiCliBackend backend = Create(temp, fake);
        await backend.StartAsync(AgyTestSupport.TestProfile());
        var image = new CapturedImage(Encoding.UTF8.GetBytes("png"), "image/png", 0, 0, 0, 0);

        Assert.Equal(
            "Hello world",
            await FakeCliTestSupport.AskAsync(backend, FakeCliTestSupport.Vision("what is this?", image)));

        JsonElement entry = Assert.Single(fake.ReadLog());
        string raw = entry.GetProperty("raw").GetString()!;
        Assert.Contains("Inspect the screenshot image(s) attached with @path (also staged at):", raw);
        Assert.Contains("User question: what is this?", raw);
        Assert.Contains("@", raw);
        Assert.Empty(Directory.GetFiles(backend.Workdir, "shot_*"));
    }

    [Fact]
    public async Task Memory_env_system_prompt_and_reset_close_staging_are_wired()
    {
        using var temp = new TempDirectory();
        FakeCliScript fake = FakeCliTestSupport.Create(
            temp,
            "pi",
            "pi",
            "normal");
        var setup = new FakeSessionSetup { Parts = ["MEMORY PART"] };
        setup.SessionIds.Enqueue("pi-stag-1");
        setup.SessionIds.Enqueue("pi-stag-2");
        setup.ExtraEnv["BACKSEAT_TEST_ENV"] = "pi-env";
        await using PiCliBackend backend = Create(temp, fake, sessionSetup: setup);
        var profile = AgyTestSupport.TestProfile();

        await backend.StartAsync(profile);

        Assert.Equal("pi-stag-1", backend.SessionId);
        Assert.Equal([Path.GetFullPath(backend.Workdir)], setup.Spawns.Select(item => item.Workdir).ToArray());
        Assert.True(setup.PromptCalls >= 1);
        Assert.True(Guid.TryParse(backend.ConversationId, out _));

        Assert.Equal("Hello world", await FakeCliTestSupport.AskAsync(backend, FakeCliTestSupport.Voice("first")));
        List<JsonElement> entries = fake.ReadLog();
        JsonElement first = Assert.Single(entries);
        Assert.Equal("pi-env", first.GetProperty("env").GetProperty("BACKSEAT_TEST_ENV").GetString());
        string[] firstArgv = Argv(first);
        Assert.Contains("--system-prompt", firstArgv);
        string stagedPath = Path.Combine(
            Path.GetFullPath(backend.Workdir),
            ".backseat",
            $"pi-system-{backend.ConversationId}.md");
        Assert.Equal(stagedPath, firstArgv[firstArgv.ToList().IndexOf("--system-prompt") + 1]);
        Assert.True(File.Exists(stagedPath));
        string stagedPrompt = File.ReadAllText(stagedPath);
        Assert.Contains("SYSTEM PROMPT", stagedPrompt, StringComparison.Ordinal);
        Assert.Contains("MEMORY PART", stagedPrompt, StringComparison.Ordinal);

        string sessionDir = Path.Combine(Path.GetFullPath(backend.Workdir), "pi-sessions");
        string nestedDir = Path.Combine(sessionDir, "--cwd--");
        Directory.CreateDirectory(nestedDir);
        string oldConversation = backend.ConversationId!;
        string oldFile = Path.Combine(nestedDir, $"2026-01-01T00-00-00Z_{oldConversation}.jsonl");
        File.WriteAllText(oldFile, "{}\n");

        await backend.ResetAsync(profile);

        Assert.Equal("pi-stag-2", backend.SessionId);
        Assert.Equal(["pi-stag-1"], setup.Closed);
        Assert.False(File.Exists(oldFile));
        Assert.Equal(2, setup.Spawns.Count);
        Assert.Equal(0, backend.TurnCount);
        Assert.Null(backend.LastContextUsage);
        string newConversation = Assert.IsType<string>(backend.ConversationId);
        Assert.NotEqual(oldConversation, newConversation);

        Assert.Equal("Hello world", await FakeCliTestSupport.AskAsync(backend, FakeCliTestSupport.Voice("second")));
        entries = fake.ReadLog();
        Assert.Equal(2, entries.Count);
        string[] secondArgv = Argv(entries[1]);
        Assert.Contains("--session-id", secondArgv);
        Assert.Equal(newConversation, secondArgv[secondArgv.ToList().IndexOf("--session-id") + 1]);
        string secondStagedPath = secondArgv[secondArgv.ToList().IndexOf("--system-prompt") + 1];
        Assert.Contains($"pi-system-{newConversation}.md", secondStagedPath, StringComparison.Ordinal);
        Assert.Contains("MEMORY PART", File.ReadAllText(secondStagedPath), StringComparison.Ordinal);

        string currentConversation = backend.ConversationId!;
        Directory.CreateDirectory(nestedDir);
        string currentFile = Path.Combine(nestedDir, $"2026-01-02T00-00-00Z_{currentConversation}.jsonl");
        File.WriteAllText(currentFile, "{}\n");
        await backend.CloseAsync();

        Assert.Equal(["pi-stag-1", "pi-stag-2"], setup.Closed);
        Assert.False(File.Exists(currentFile));
        Assert.False(File.Exists(Path.Combine(backend.Workdir, ".backseat", $"pi-system-{currentConversation}.md")));
        Assert.False(backend.IsRunning);
        await backend.CloseAsync();
        Assert.Equal(["pi-stag-1", "pi-stag-2"], setup.Closed);
    }

    [Fact]
    public async Task Timeout_reports_error_and_clears_state()
    {
        using var temp = new TempDirectory();
        FakeCliScript fake = FakeCliTestSupport.Create(temp, "pi", "pi", "hang");
        await using PiCliBackend backend = Create(temp, fake, Config(timeoutSeconds: 1));
        await backend.StartAsync(AgyTestSupport.TestProfile());

        InvalidOperationException error = await Assert.ThrowsAsync<InvalidOperationException>(
            () => FakeCliTestSupport.AskAsync(backend, FakeCliTestSupport.Voice("hang")));

        Assert.Contains("pi turn timed out after 1s", error.Message);
        Assert.Equal(0, backend.TurnCount);
        Assert.Null(backend.LastContextUsage);
        Assert.Null(backend.LastUsage);
    }

    [Fact]
    public async Task Cancel_mid_stream_ends_without_exception_and_clears_usage()
    {
        using var temp = new TempDirectory();
        FakeCliScript fake = FakeCliTestSupport.Create(temp, "pi", "pi", "slow");
        await using PiCliBackend backend = Create(temp, fake);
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
        FakeCliScript fake = FakeCliTestSupport.Create(temp, "pi", "pi", "hang");
        await using PiCliBackend backend = Create(temp, fake, Config(timeoutSeconds: 10));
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
        FakeCliScript fake = FakeCliTestSupport.Create(temp, "pi", "pi", "normal");
        await using PiCliBackend backend = Create(temp, fake);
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
    public async Task Compact_done_accepts_reply_and_resets_to_new_conversation()
    {
        using var temp = new TempDirectory();
        FakeCliScript fake = FakeCliTestSupport.Create(temp, "pi", "pi", "normal");
        await using PiCliBackend backend = Create(temp, fake, Config(compactPrewarm: false));
        await backend.StartAsync(AgyTestSupport.TestProfile());
        Assert.Equal("Hello world", await FakeCliTestSupport.AskAsync(backend, FakeCliTestSupport.Voice("first")));
        string oldConversation = backend.ConversationId!;
        string sessionDir = Path.Combine(Path.GetFullPath(backend.Workdir), "pi-sessions");
        string oldFile = Path.Combine(sessionDir, $"2026-01-01T00-00-00Z_{oldConversation}.jsonl");
        File.WriteAllText(oldFile, "{}\n");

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
        Assert.Null(backend.LastContextUsage);
        Assert.False(File.Exists(oldFile));
        string newConversation = Assert.IsType<string>(backend.ConversationId);
        Assert.NotEqual(oldConversation, newConversation);

        List<JsonElement> entries = fake.ReadLog();
        Assert.Equal(2, entries.Count);
        string[] compactArgv = Argv(entries[1]);
        Assert.Contains("--session-id", compactArgv);
        Assert.Equal(oldConversation, compactArgv[compactArgv.ToList().IndexOf("--session-id") + 1]);
        Assert.DoesNotContain("-r", compactArgv);
        Assert.Contains("COMPACT REQUEST", compactArgv[^1]);

        Assert.Equal("Hello world", await FakeCliTestSupport.AskAsync(backend, FakeCliTestSupport.Voice("after")));
        entries = fake.ReadLog();
        Assert.Equal(3, entries.Count);
        string[] nextArgv = Argv(entries[2]);
        Assert.Contains("--session-id", nextArgv);
        Assert.Equal(newConversation, nextArgv[nextArgv.ToList().IndexOf("--session-id") + 1]);
        Assert.Equal(1, backend.TurnCount);
    }

    [Fact]
    public async Task Compact_prewarm_starts_new_conversation_and_next_turn_resumes_it()
    {
        using var temp = new TempDirectory();
        FakeCliScript fake = FakeCliTestSupport.Create(temp, "pi", "pi", "normal");
        await using PiCliBackend backend = Create(temp, fake, Config(compactPrewarm: true));
        await backend.StartAsync(AgyTestSupport.TestProfile());
        Assert.Equal("Hello world", await FakeCliTestSupport.AskAsync(backend, FakeCliTestSupport.Voice("first")));
        string oldConversation = backend.ConversationId!;
        string sessionDir = Path.Combine(Path.GetFullPath(backend.Workdir), "pi-sessions");
        string oldFile = Path.Combine(sessionDir, $"2026-01-01T00-00-00Z_{oldConversation}.jsonl");
        File.WriteAllText(oldFile, "{}\n");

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
        Assert.False(File.Exists(oldFile));
        string prewarmConversation = Assert.IsType<string>(backend.ConversationId);
        Assert.NotEqual(oldConversation, prewarmConversation);

        List<JsonElement> entries = fake.ReadLog();
        Assert.Equal(3, entries.Count);
        string[] prewarmArgv = Argv(entries[2]);
        Assert.Contains("--session-id", prewarmArgv);
        Assert.Equal(
            prewarmConversation,
            prewarmArgv[prewarmArgv.ToList().IndexOf("--session-id") + 1]);

        Assert.Equal("Hello world", await FakeCliTestSupport.AskAsync(backend, FakeCliTestSupport.Voice("after prewarm")));
        entries = fake.ReadLog();
        Assert.Equal(4, entries.Count);
        string[] nextArgv = Argv(entries[3]);
        Assert.Contains("--session-id", nextArgv);
        Assert.Equal(
            prewarmConversation,
            nextArgv[nextArgv.ToList().IndexOf("--session-id") + 1]);
        Assert.Equal(1, backend.TurnCount);
    }

    [Fact]
    public async Task Compact_error_and_accept_failure_return_failed()
    {
        using var temp = new TempDirectory();
        FakeCliScript fake = FakeCliTestSupport.Create(temp, "pi", "pi", "normal");
        await using PiCliBackend backend = Create(temp, fake, Config(compactPrewarm: false));
        await backend.StartAsync(AgyTestSupport.TestProfile());
        Assert.Equal("Hello world", await FakeCliTestSupport.AskAsync(backend, FakeCliTestSupport.Voice("first")));
        string oldConversation = backend.ConversationId!;

        CompactResult acceptFailed = await backend.CompactAsync(
            "COMPACT REQUEST",
            _ => throw new InvalidOperationException("accept boom"),
            CancellationToken.None,
            5.0);

        Assert.Equal("failed", acceptFailed.Outcome);
        Assert.Equal("accept boom", acceptFailed.Error);
        Assert.Equal(1, backend.TurnCount);
        Assert.Equal(oldConversation, backend.ConversationId);

        using var temp2 = new TempDirectory();
        FakeCliScript fake2 = FakeCliTestSupport.Create(temp2, "pi", "pi", "compact_error");
        await using PiCliBackend backend2 = Create(temp2, fake2, Config(compactPrewarm: false));
        await backend2.StartAsync(AgyTestSupport.TestProfile());
        Assert.Equal("Hello world", await FakeCliTestSupport.AskAsync(backend2, FakeCliTestSupport.Voice("first")));

        var replies = new List<string>();
        CompactResult errorResult = await backend2.CompactAsync(
            "COMPACT REQUEST",
            reply =>
            {
                replies.Add(reply);
                return new ApplyResult();
            },
            CancellationToken.None,
            5.0);

        Assert.Equal("failed", errorResult.Outcome);
        Assert.Contains("pi returned error: compaction failed", errorResult.Error);
        Assert.Empty(replies);
        Assert.Equal(1, backend2.TurnCount);
        Assert.Null(backend2.LastContextUsage);
    }

    private const string ToolEventScript = """
$ErrorActionPreference = 'Stop'
$utf8 = New-Object System.Text.UTF8Encoding($false)
[Console]::InputEncoding = $utf8
[Console]::OutputEncoding = $utf8
function Emit($obj) {
    $json = $obj | ConvertTo-Json -Compress -Depth 20
    [Console]::Out.WriteLine($json)
    [Console]::Out.Flush()
}
$joined = ($args -join ' ')
$count = 0
if ($joined -match 'TOOLS=(\d+)') { $count = [int]$Matches[1] }
$sessionId = '01a2895b-098b-732b-9072-39018328110b'
for ($i = 0; $i -lt $args.Count - 1; $i++) {
    if ($args[$i] -ceq '--session-id' -or $args[$i] -ceq '-r') { $sessionId = [string]$args[$i + 1] }
}
Emit ([ordered]@{ type = 'session'; version = 3; id = $sessionId; cwd = (Get-Location).Path })
Emit ([ordered]@{ type = 'agent_start' })
Emit ([ordered]@{ type = 'turn_start' })
for ($t = 1; $t -le $count; $t++) {
    Emit ([ordered]@{
        type = 'tool_execution_start'
        toolCallId = "call_$t"
        toolName = 'read'
        args = [ordered]@{}
    })
}
Emit ([ordered]@{ type = 'message_start'; message = [ordered]@{ role = 'assistant'; content = @() } })
Emit ([ordered]@{
    type = 'message_update'
    assistantMessageEvent = [ordered]@{ type = 'text_delta'; contentIndex = 0; delta = 'Hello world' }
})
$usageData = [ordered]@{
    input = 100
    output = 20
    cacheRead = 10
    cacheWrite = 5
    totalTokens = 150
    reasoningTokens = 7
}
$assistant = [ordered]@{
    role = 'assistant'
    model = 'deepseek-v4.1-flash'
    provider = 'opencode-go'
    content = @([ordered]@{ type = 'text'; text = 'Hello world' })
    usage = $usageData
    stopReason = 'stop'
}
Emit ([ordered]@{ type = 'message_end'; message = $assistant })
Emit ([ordered]@{ type = 'turn_end'; message = $assistant; toolResults = @() })
Emit ([ordered]@{ type = 'agent_end'; messages = @(); isTerminal = $true; yielded = $true })
Emit ([ordered]@{ type = 'agent_settled'; aborted = $false })
exit 0
""";

    [Fact]
    public async Task Start_fails_fast_when_binary_missing()
    {
        using var temp = new TempDirectory();
        string missing = temp.Combine("missing", "pi.exe");
        await using var backend = new PiCliBackend(
            Config(),
            workdir: temp.Combine("work"),
            binaryPath: missing);

        InvalidOperationException error = await Assert.ThrowsAsync<InvalidOperationException>(
            () => backend.StartAsync(AgyTestSupport.TestProfile()));

        Assert.Equal($"Failed to launch pi ('{missing}'): executable not found", error.Message);
        Assert.False(backend.IsRunning);
        await backend.CloseAsync();
        await backend.CloseAsync();
    }

    [Fact]
    public async Task Start_sweeps_nested_stale_session_files_and_stale_staged_system_prompts()
    {
        using var temp = new TempDirectory();
        FakeCliScript fake = FakeCliTestSupport.Create(temp, "pi", "pi", "normal");
        string workdir = temp.Combine("work");
        string sessionDir = Path.Combine(workdir, "pi-sessions");
        string nested = Path.Combine(sessionDir, "--cwd--", "child--");
        string stagedDir = Path.Combine(workdir, ".backseat");
        Directory.CreateDirectory(nested);
        Directory.CreateDirectory(stagedDir);
        string staleSession = Path.Combine(nested, "2026-01-01T00-00-00Z_stale.jsonl");
        string freshSession = Path.Combine(nested, "fresh.jsonl");
        string stalePrompt = Path.Combine(stagedDir, "pi-system-stale.md");
        File.WriteAllText(staleSession, "{}\n");
        File.WriteAllText(freshSession, "{}\n");
        File.WriteAllText(stalePrompt, "stale");
        DateTime old = DateTime.UtcNow.AddSeconds(-600);
        File.SetLastWriteTimeUtc(staleSession, old);
        File.SetLastWriteTimeUtc(stalePrompt, old);

        await using var backend = new PiCliBackend(
            Config(),
            workdir: workdir,
            binaryPath: fake.CmdPath);
        await backend.StartAsync(AgyTestSupport.TestProfile());

        Assert.False(File.Exists(staleSession));
        Assert.False(File.Exists(stalePrompt));
        Assert.True(File.Exists(freshSession));
    }

    [Fact]
    public async Task Session_sweep_does_not_follow_junction_reparse_points()
    {
        if (!OperatingSystem.IsWindows())
        {
            return;
        }

        using var temp = new TempDirectory();
        FakeCliScript fake = FakeCliTestSupport.Create(temp, "pi", "pi", "normal");
        string workdir = temp.Combine("work");
        string sessionDir = Path.Combine(workdir, "pi-sessions");
        string outsideDir = temp.Combine("outside");
        Directory.CreateDirectory(sessionDir);
        Directory.CreateDirectory(outsideDir);

        string outsideStale = Path.Combine(outsideDir, "2026-01-01T00-00-00Z_outside.jsonl");
        File.WriteAllText(outsideStale, "{}\n");
        DateTime old = DateTime.UtcNow.AddSeconds(-600);
        File.SetLastWriteTimeUtc(outsideStale, old);

        string junction = Path.Combine(sessionDir, "--escape--");
        Assert.True(
            TryCreateJunction(junction, outsideDir),
            "Could not create test directory junction.");
        try
        {
            string nested = Path.Combine(sessionDir, "--cwd--");
            Directory.CreateDirectory(nested);
            string staleNested = Path.Combine(nested, "2026-01-01T00-00-00Z_stale.jsonl");
            File.WriteAllText(staleNested, "{}\n");
            File.SetLastWriteTimeUtc(staleNested, old);

            await using var backend = new PiCliBackend(
                Config(),
                workdir: workdir,
                binaryPath: fake.CmdPath);
            await backend.StartAsync(AgyTestSupport.TestProfile());

            Assert.False(File.Exists(staleNested));
            Assert.True(File.Exists(outsideStale));
        }
        finally
        {
            TryDeleteJunction(junction);
        }
    }

    private static bool TryCreateJunction(string linkPath, string targetPath)
    {
        try
        {
            using Process? process = Process.Start(new ProcessStartInfo
            {
                FileName = "cmd.exe",
                Arguments = $"/c mklink /J \"{linkPath}\" \"{targetPath}\"",
                UseShellExecute = false,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                CreateNoWindow = true,
            });
            if (process is null)
            {
                return false;
            }

            process.WaitForExit(5000);
            return process.ExitCode == 0 && Directory.Exists(linkPath);
        }
        catch (Exception)
        {
            return false;
        }
    }

    private static void TryDeleteJunction(string linkPath)
    {
        try
        {
            if (Directory.Exists(linkPath))
            {
                Directory.Delete(linkPath, recursive: false);
            }
        }
        catch (Exception)
        {
            try
            {
                using Process? process = Process.Start(new ProcessStartInfo
                {
                    FileName = "cmd.exe",
                    Arguments = $"/c rmdir \"{linkPath}\"",
                    UseShellExecute = false,
                    RedirectStandardOutput = true,
                    RedirectStandardError = true,
                    CreateNoWindow = true,
                });
                process?.WaitForExit(5000);
            }
            catch (Exception)
            {
            }
        }
    }
}
