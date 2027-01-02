using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using Backseat.Core.Contracts;
using Backseat.Core.Llm;
using Backseat.Core.Tests.Infrastructure;
using Xunit;

namespace Backseat.Core.Tests.Llm;

[Collection("AgyBackend")]
public sealed class ClaudeCliBackendTests
{
    private static LlmConfig Config(
        string model = "sonnet",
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

    private static ClaudeCliBackend Create(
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

    private static string StagedPromptPath(JsonElement entry)
    {
        string[] argv = Argv(entry);
        int index = Array.IndexOf(argv, "--system-prompt-file");
        string? path = index >= 0 && index + 1 < argv.Length ? argv[index + 1] : null;
        if (path is null)
        {
            string raw = entry.GetProperty("raw").GetString() ?? string.Empty;
            Match match = Regex.Match(
                raw,
                @"--system-prompt-file""?\s+(?:""([^""]+)""|(\S+))");
            Assert.True(match.Success, "Missing --system-prompt-file argument in argv or raw command line.");
            path = match.Groups[1].Success ? match.Groups[1].Value : match.Groups[2].Value;
        }

        Assert.True(Path.IsPathFullyQualified(path));
        Assert.Equal(".backseat", Path.GetFileName(Path.GetDirectoryName(path)));
        Assert.Matches(@"^claude-system-prompt-[0-9a-f]{32}\.md$", Path.GetFileName(path));
        return path;
    }

    private static string[] StagedPromptFiles(string workdir)
    {
        string stagedDir = Path.Combine(workdir, ".backseat");
        return Directory.Exists(stagedDir)
            ? Directory.GetFiles(stagedDir, "claude-system-prompt-*.md")
            : [];
    }

    [Fact]
    public async Task Two_turn_warm_session_streams_deltas_once_and_parses_usage()
    {
        using var temp = new TempDirectory();
        FakeCliScript fake = FakeCliTestSupport.Create(temp, "claude", "claude", "normal");
        await using ClaudeCliBackend backend = Create(temp, fake, Config(model: "sonnet"));
        await backend.StartAsync(AgyTestSupport.TestProfile());

        string first = await FakeCliTestSupport.AskAsync(backend, FakeCliTestSupport.Voice("first question"));

        Assert.Equal("Hello 1 world", first);
        Assert.Equal(1, backend.TurnCount);
        Assert.Equal(0, backend.LastToolCallCount);
        Assert.StartsWith("sess-", backend.ConversationId);
        Assert.NotNull(backend.LastUsage);
        Assert.Equal(100, backend.LastUsage!["input_tokens"]);
        Assert.Equal(20, backend.LastUsage!["output_tokens"]);
        Assert.Equal(30, backend.LastUsage!["cache_read_input_tokens"]);
        Assert.Equal(5, backend.LastUsage!["cache_creation_input_tokens"]);

        ContextUsageInfo usage = Assert.IsType<ContextUsageInfo>(backend.LastContextUsage);
        Assert.Equal(100, usage.InputTokens);
        Assert.Equal(20, usage.OutputTokens);
        Assert.Equal(30, usage.CacheReadTokens);
        Assert.Equal(5, usage.CacheCreationTokens);
        Assert.Equal(7, usage.ThinkingTokens);
        Assert.Equal(155, usage.TotalTokens);
        Assert.Equal(200000, usage.ContextWindowTokens);
        Assert.False(usage.IsEstimatedWindow);
        Assert.Equal("sonnet", usage.Model);

        string second = await FakeCliTestSupport.AskAsync(backend, FakeCliTestSupport.Voice("second question"));

        Assert.Equal("Hello 2 world", second);
        Assert.Equal(2, backend.TurnCount);

        List<JsonElement> entries = fake.ReadLog();
        Assert.Equal(2, entries.Count);
        Assert.Equal(
            entries[0].GetProperty("pid").GetInt32(),
            entries[1].GetProperty("pid").GetInt32());
        Assert.Contains("User question: first question", entries[0].GetProperty("content").GetString());
        Assert.Contains("User question: second question", entries[1].GetProperty("content").GetString());

        string argv = string.Join(
            "\n",
            entries[0].GetProperty("argv").EnumerateArray().Select(item => item.GetString()));
        Assert.Contains("--input-format", argv);
        Assert.Contains("stream-json", argv);
        Assert.Contains("--output-format", argv);
        Assert.Contains("--verbose", argv);
        Assert.Contains("--include-partial-messages", argv);
        Assert.Contains("--no-session-persistence", argv);
        Assert.Contains("--safe-mode", argv);
        Assert.Contains("--permission-mode", argv);
        Assert.Contains("bypassPermissions", argv);
        Assert.Contains("--tools", argv);
        Assert.Contains("Read,Bash,WebSearch", argv);
        Assert.Contains("--disallowedTools", argv);
        Assert.Contains("Write,Edit,NotebookEdit", argv);
        Assert.Contains("--system-prompt-file", argv);
        Assert.DoesNotContain("--system-prompt\n", argv + "\n");
        Assert.DoesNotContain("SYSTEM PROMPT", argv);
        string stagedPromptPath = StagedPromptPath(entries[0]);
        Assert.Equal(
            Path.Combine(Path.GetFullPath(backend.Workdir), ".backseat"),
            Path.GetDirectoryName(stagedPromptPath));
        Assert.Contains(stagedPromptPath, argv);
        Assert.Contains("SYSTEM PROMPT", File.ReadAllText(stagedPromptPath), StringComparison.Ordinal);
        Assert.Contains("--model", argv);
        Assert.Contains("sonnet", argv);
        Assert.DoesNotContain("--bare", argv);
        Assert.DoesNotContain("--resume", argv);
        Assert.DoesNotContain("--session-id", argv);

        JsonElement env = entries[0].GetProperty("env");
        Assert.Equal(
            "1",
            env.GetProperty("CLAUDE_CODE_DISABLE_NONESSENTIAL_TRAFFIC").GetString());
    }

    [Fact]
    public async Task Spawn_args_deny_direct_file_edit_tools_and_keep_bash_for_memory_shim()
    {
        using var temp = new TempDirectory();
        FakeCliScript fake = FakeCliTestSupport.Create(temp, "claude", "claude", "normal");
        await using ClaudeCliBackend backend = Create(temp, fake);
        await backend.StartAsync(AgyTestSupport.TestProfile());

        Assert.Equal("Hello 1 world", await FakeCliTestSupport.AskAsync(backend, FakeCliTestSupport.Voice("first")));

        string[] argv = Assert.Single(fake.ReadLog())
            .GetProperty("argv")
            .EnumerateArray()
            .Select(item => item.GetString() ?? string.Empty)
            .ToArray();
        int disallowed = Array.IndexOf(argv, "--disallowedTools");
        Assert.True(disallowed >= 0);
        string[] deniedTools = argv[disallowed + 1].Split(',', StringSplitOptions.RemoveEmptyEntries);
        Assert.Equal(["Write", "Edit", "NotebookEdit"], deniedTools);
        int tools = Array.IndexOf(argv, "--tools");
        Assert.True(tools >= 0);
        Assert.Equal("Read,Bash,WebSearch", argv[tools + 1]);
        Assert.Contains("--strict-mcp-config", argv);
        Assert.DoesNotContain("--mcp-config", argv);
        Assert.DoesNotContain(argv, item => item.StartsWith("--settings", StringComparison.Ordinal));
    }

    [Fact]
    public async Task CliSessionSetup_passes_strict_mcp_config_and_staged_mcp_config_path()
    {
        using var temp = new TempDirectory();
        string memCli = temp.WriteFile("backseat-mem.cmd", "@echo off\r\n");
        var cliSetup = new CliSessionSetup(
            new FakeMemoryService(),
            () => "http://127.0.0.1:9999",
            "mem-token-xyz",
            new MemoryConfig { Enabled = true },
            memCli);
        FakeCliScript fake = FakeCliTestSupport.Create(temp, "claude", "claude", "normal");
        string workdir = temp.Combine("work");
        await using var backend = new ClaudeCliBackend(
            Config(),
            workdir: workdir,
            sessionSetup: cliSetup,
            binaryPath: fake.CmdPath);

        await backend.StartAsync(AgyTestSupport.TestProfile());
        string stagingId = Assert.IsType<string>(backend.SessionId);
        string expectedMcpConfig = Path.GetFullPath(
            Path.Combine(workdir, ".backseat", $"mcp-config-{stagingId}.json"));
        Assert.True(File.Exists(expectedMcpConfig));

        Assert.Equal(
            "Hello 1 world",
            await FakeCliTestSupport.AskAsync(backend, FakeCliTestSupport.Voice("mcp")));

        string[] argv = Assert.Single(fake.ReadLog())
            .GetProperty("argv")
            .EnumerateArray()
            .Select(item => item.GetString() ?? string.Empty)
            .ToArray();
        Assert.Contains("--safe-mode", argv);
        Assert.Contains("--strict-mcp-config", argv);
        int mcpIndex = Array.IndexOf(argv, "--mcp-config");
        Assert.True(mcpIndex >= 0);
        Assert.Equal(expectedMcpConfig, argv[mcpIndex + 1]);
        int tools = Array.IndexOf(argv, "--tools");
        Assert.True(tools >= 0);
        Assert.Equal("Read,Bash,WebSearch", argv[tools + 1]);
        int disallowed = Array.IndexOf(argv, "--disallowedTools");
        Assert.True(disallowed >= 0);
        Assert.Equal("Write,Edit,NotebookEdit", argv[disallowed + 1]);
        Assert.DoesNotContain(argv, item => item.Contains("mem-token-xyz", StringComparison.Ordinal));
    }

    [Fact]
    public async Task Spaced_cmd_path_launches_with_arguments_intact()
    {
        using var temp = new TempDirectory();
        FakeCliScript fake = FakeCliTestSupport.Create(
            temp,
            "claude spaced",
            "claude",
            "normal",
            subdir: "dir with spaces");
        Assert.Contains(" ", fake.CmdPath, StringComparison.Ordinal);
        await using ClaudeCliBackend backend = Create(temp, fake);
        await backend.StartAsync(AgyTestSupport.TestProfile());

        string output = await FakeCliTestSupport.AskAsync(backend, FakeCliTestSupport.Voice("spaced question"));

        Assert.Equal("Hello 1 world", output);
        JsonElement entry = Assert.Single(fake.ReadLog());
        Assert.Contains("User question: spaced question", entry.GetProperty("content").GetString());
        string argv = string.Join(
            "\n",
            entry.GetProperty("argv").EnumerateArray().Select(item => item.GetString()));
        Assert.Contains("--system-prompt-file", argv);
        Assert.DoesNotContain("SYSTEM PROMPT", argv);
        Assert.Contains("--model", argv);
        Assert.Contains("sonnet", argv);
    }

    [Fact]
    public async Task Assistant_fallback_without_partial_deltas_is_not_duplicated()
    {
        using var temp = new TempDirectory();
        FakeCliScript fake = FakeCliTestSupport.Create(temp, "claude", "claude", "assistant_only");
        await using ClaudeCliBackend backend = Create(temp, fake);
        await backend.StartAsync(AgyTestSupport.TestProfile());

        string output = await FakeCliTestSupport.AskAsync(backend, FakeCliTestSupport.Voice("fallback"));

        Assert.Equal("Assistant fallback text", output);
        Assert.Equal(1, backend.TurnCount);
        Assert.NotNull(backend.LastContextUsage);
        Assert.Equal(155, backend.LastContextUsage!.TotalTokens);
    }

    [Fact]
    public async Task Usage_window_falls_back_to_estimated_lookup_using_init_model()
    {
        using var temp = new TempDirectory();
        FakeCliScript fake = FakeCliTestSupport.Create(temp, "claude", "claude", "no_window");
        await using ClaudeCliBackend backend = Create(temp, fake, Config(model: "sonnet"));
        await backend.StartAsync(AgyTestSupport.TestProfile());

        string output = await FakeCliTestSupport.AskAsync(backend, FakeCliTestSupport.Voice("window"));

        Assert.Equal("no window", output);
        ContextUsageInfo usage = Assert.IsType<ContextUsageInfo>(backend.LastContextUsage);
        Assert.Equal(200000, usage.ContextWindowTokens);
        Assert.True(usage.IsEstimatedWindow);
        Assert.Equal("sonnet", usage.Model);
    }

    [Fact]
    public async Task Tool_use_blocks_are_counted_without_duplicating_streamed_text()
    {
        using var temp = new TempDirectory();
        FakeCliScript fake = FakeCliTestSupport.Create(temp, "claude", "claude", "tools");
        await using ClaudeCliBackend backend = Create(temp, fake);
        await backend.StartAsync(AgyTestSupport.TestProfile());

        string output = await FakeCliTestSupport.AskAsync(backend, FakeCliTestSupport.Voice("tools"));

        Assert.Equal("tool answer", output);
        Assert.Equal(2, backend.LastToolCallCount);
    }

    [Fact]
    public async Task Error_result_throws_kills_process_and_next_turn_respawns()
    {
        using var temp = new TempDirectory();
        FakeCliScript fake = FakeCliTestSupport.Create(temp, "claude", "claude", "error_once");
        await using ClaudeCliBackend backend = Create(temp, fake);
        await backend.StartAsync(AgyTestSupport.TestProfile());

        InvalidOperationException error = await Assert.ThrowsAsync<InvalidOperationException>(
            () => FakeCliTestSupport.AskAsync(backend, FakeCliTestSupport.Voice("first")));

        Assert.Contains("claude returned error:", error.Message);
        Assert.Contains("Claude Code can't use your Claude subscription", error.Message);
        Assert.False(backend.IsRunning);
        Assert.Null(backend.LastContextUsage);
        Assert.Null(backend.LastUsage);
        Assert.Equal(0, backend.TurnCount);

        string retry = await FakeCliTestSupport.AskAsync(backend, FakeCliTestSupport.Voice("retry"));

        Assert.Equal("Hello 1 world", retry);
        Assert.True(backend.IsRunning);
        Assert.Equal(1, backend.TurnCount);
        List<JsonElement> entries = fake.ReadLog();
        Assert.Equal(2, entries.Count);
        Assert.NotEqual(
            entries[0].GetProperty("pid").GetInt32(),
            entries[1].GetProperty("pid").GetInt32());
    }

    [Fact]
    public async Task Error_after_first_turn_kills_process_clears_usage_and_respawns_clean()
    {
        using var temp = new TempDirectory();
        FakeCliScript fake = FakeCliTestSupport.Create(temp, "claude", "claude", "error_after_first");
        await using ClaudeCliBackend backend = Create(temp, fake);
        await backend.StartAsync(AgyTestSupport.TestProfile());
        Assert.Equal("Hello 1 world", await FakeCliTestSupport.AskAsync(backend, FakeCliTestSupport.Voice("first")));
        int firstPid = fake.ReadLog()[0].GetProperty("pid").GetInt32();

        InvalidOperationException error = await Assert.ThrowsAsync<InvalidOperationException>(
            () => FakeCliTestSupport.AskAsync(backend, FakeCliTestSupport.Voice("second")));

        Assert.Contains("second turn failed", error.Message);
        Assert.False(backend.IsRunning);
        Assert.Null(backend.LastContextUsage);
        Assert.Null(backend.LastUsage);
        Assert.Equal(1, backend.TurnCount);

        string fresh = await FakeCliTestSupport.AskAsync(backend, FakeCliTestSupport.Voice("third"));

        Assert.Equal("Hello 1 world", fresh);
        Assert.Equal(1, backend.TurnCount);
        List<JsonElement> entries = fake.ReadLog();
        Assert.Equal(3, entries.Count);
        Assert.NotEqual(firstPid, entries[2].GetProperty("pid").GetInt32());
    }

    [Fact]
    public async Task Compact_status_error_terminates_process_and_next_turn_respawns()
    {
        using var temp = new TempDirectory();
        FakeCliScript fake = FakeCliTestSupport.Create(temp, "claude", "claude", "error_after_first");
        await using ClaudeCliBackend backend = Create(temp, fake, Config(compactPrewarm: false));
        await backend.StartAsync(AgyTestSupport.TestProfile());
        Assert.Equal("Hello 1 world", await FakeCliTestSupport.AskAsync(backend, FakeCliTestSupport.Voice("first")));
        List<JsonElement> entries = fake.ReadLog();
        Assert.Single(entries);
        int firstPid = entries[0].GetProperty("pid").GetInt32();
        Assert.True(backend.IsRunning);

        CompactResult result = await backend.CompactAsync(
            "COMPACT REQUEST",
            _ => new ApplyResult(),
            CancellationToken.None,
            5.0);

        Assert.Equal("failed", result.Outcome);
        Assert.Contains("second turn failed", result.Error);
        Assert.False(backend.IsRunning);
        Assert.Null(backend.LastContextUsage);
        Assert.Null(backend.LastUsage);

        Assert.Equal("Hello 1 world", await FakeCliTestSupport.AskAsync(backend, FakeCliTestSupport.Voice("fresh turn")));
        Assert.True(backend.IsRunning);
        entries = fake.ReadLog();
        Assert.Equal(3, entries.Count);
        Assert.Equal("COMPACT REQUEST", entries[1].GetProperty("content").GetString());
        Assert.NotEqual(firstPid, entries[2].GetProperty("pid").GetInt32());
        Assert.Contains("User question: fresh turn", entries[2].GetProperty("content").GetString());
    }

    [Fact]
    public async Task Reset_terminates_process_closes_old_session_and_stages_new_session()
    {
        using var temp = new TempDirectory();
        FakeCliScript fake = FakeCliTestSupport.Create(
            temp,
            "claude",
            "claude",
            "normal",
            rawParentCommand: true);
        var setup = new FakeSessionSetup { Parts = ["MEMORY PART"] };
        setup.SessionIds.Enqueue("s-one");
        setup.SessionIds.Enqueue("s-two");
        setup.ExtraEnv["BACKSEAT_TEST_ENV"] = "plan-env";
        await using ClaudeCliBackend backend = Create(temp, fake, sessionSetup: setup);
        var profile = AgyTestSupport.TestProfile();

        await backend.StartAsync(profile);

        Assert.Equal("s-one", backend.SessionId);
        Assert.Single(setup.Spawns);
        Assert.Equal(Path.GetFullPath(backend.Workdir), setup.Spawns[0].Workdir);

        Assert.Equal("Hello 1 world", await FakeCliTestSupport.AskAsync(backend, FakeCliTestSupport.Voice("first")));
        List<JsonElement> entries = fake.ReadLog();
        int firstPid = entries[0].GetProperty("pid").GetInt32();
        Assert.Equal(
            "plan-env",
            entries[0].GetProperty("env").GetProperty("BACKSEAT_TEST_ENV").GetString());
        string raw = entries[0].GetProperty("raw").GetString()!;
        Assert.Contains("--system-prompt-file", raw);
        Assert.DoesNotContain("SYSTEM PROMPT", raw, StringComparison.Ordinal);
        Assert.DoesNotContain("MEMORY PART", raw, StringComparison.Ordinal);
        string stagedPromptPath = StagedPromptPath(entries[0]);
        Assert.Equal(
            Path.Combine(Path.GetFullPath(backend.Workdir), ".backseat"),
            Path.GetDirectoryName(stagedPromptPath));
        string stagedPrompt = File.ReadAllText(stagedPromptPath);
        Assert.Contains("SYSTEM PROMPT", stagedPrompt, StringComparison.Ordinal);
        Assert.Contains("MEMORY PART", stagedPrompt, StringComparison.Ordinal);
        Assert.True(setup.PromptCalls >= 1);

        await backend.ResetAsync(profile);

        Assert.Equal("s-two", backend.SessionId);
        Assert.Equal(["s-one"], setup.Closed);
        Assert.Equal(0, backend.TurnCount);
        Assert.Null(backend.LastContextUsage);
        Assert.Null(backend.LastUsage);
        Assert.Equal(2, setup.Spawns.Count);
        Assert.True(backend.IsRunning);

        Assert.Equal("Hello 1 world", await FakeCliTestSupport.AskAsync(backend, FakeCliTestSupport.Voice("second")));
        entries = fake.ReadLog();
        Assert.Equal(2, entries.Count);
        Assert.NotEqual(firstPid, entries[1].GetProperty("pid").GetInt32());
        string raw2 = entries[1].GetProperty("raw").GetString()!;
        Assert.Contains("--system-prompt-file", raw2);
        Assert.DoesNotContain("MEMORY PART", raw2, StringComparison.Ordinal);
        string stagedPromptPath2 = StagedPromptPath(entries[1]);
        Assert.NotEqual(stagedPromptPath, stagedPromptPath2);
        Assert.False(File.Exists(stagedPromptPath));
        Assert.Contains("MEMORY PART", File.ReadAllText(stagedPromptPath2), StringComparison.Ordinal);
        Assert.Equal(
            "plan-env",
            entries[1].GetProperty("env").GetProperty("BACKSEAT_TEST_ENV").GetString());

        await backend.CloseAsync();
        Assert.Equal(["s-one", "s-two"], setup.Closed);
        Assert.False(backend.IsRunning);
        Assert.False(File.Exists(stagedPromptPath2));
        Assert.Empty(StagedPromptFiles(backend.Workdir));

        await backend.CloseAsync();
        Assert.Equal(["s-one", "s-two"], setup.Closed);
    }

    [Fact]
    public async Task CliSessionSetup_env_shim_and_prompt_reach_fake_cli_and_clean_up()
    {
        using var temp = new TempDirectory();
        string memCli = temp.WriteFile("backseat-mem.cmd", "@echo off\r\n");
        var memory = new FakeMemoryService();
        var cliSetup = new CliSessionSetup(
            memory,
            () => "http://127.0.0.1:9999",
            "mem-token-xyz",
            new MemoryConfig { Enabled = true },
            memCli);
        FakeCliScript fake = FakeCliTestSupport.Create(
            temp,
            "claude",
            "claude",
            "normal",
            rawParentCommand: true);
        string workdir = temp.Combine("work");
        await using var backend = new ClaudeCliBackend(
            Config(),
            workdir: workdir,
            sessionSetup: cliSetup,
            binaryPath: fake.CmdPath);
        var profile = AgyTestSupport.TestProfile();

        await backend.StartAsync(profile);

        string stagingId = Assert.IsType<string>(backend.SessionId);
        string shim = Path.GetFullPath(Path.Combine(
            workdir,
            ".backseat",
            "bin",
            $"backseat-mem-{stagingId}.cmd"));
        Assert.True(File.Exists(shim));

        Assert.Equal("Hello 1 world", await FakeCliTestSupport.AskAsync(backend, FakeCliTestSupport.Voice("memory")));
        JsonElement entry = Assert.Single(fake.ReadLog());
        JsonElement env = entry.GetProperty("env");
        Assert.Equal(profile.Key, env.GetProperty("BACKSEAT_PROFILE").GetString());
        Assert.Equal(stagingId, env.GetProperty("BACKSEAT_SESSION_ID").GetString());
        Assert.Equal("http://127.0.0.1:9999", env.GetProperty("BACKSEAT_MEM_URL").GetString());
        Assert.Equal("mem-token-xyz", env.GetProperty("BACKSEAT_MEM_TOKEN").GetString());
        Assert.Equal(shim, env.GetProperty("BACKSEAT_MEM_SHIM").GetString());
        Assert.Equal(
            Path.GetFullPath(Path.Combine(workdir, ".backseat", "inbox")),
            env.GetProperty("BACKSEAT_INBOX").GetString());
        Assert.Contains(shim, env.GetProperty("BACKSEAT_MEM_SHELL_HINT").GetString());

        string raw = entry.GetProperty("raw").GetString()!;
        Assert.Contains("--system-prompt-file", raw);
        Assert.DoesNotContain("SYSTEM PROMPT", raw, StringComparison.Ordinal);
        string stagedPromptPath = StagedPromptPath(entry);
        Assert.Equal(
            Path.Combine(Path.GetFullPath(workdir), ".backseat"),
            Path.GetDirectoryName(stagedPromptPath));
        string stagedPrompt = File.ReadAllText(stagedPromptPath);
        Assert.Contains("SYSTEM PROMPT", stagedPrompt, StringComparison.Ordinal);
        Assert.Contains("Memory tool shim invocation on Windows:", stagedPrompt, StringComparison.Ordinal);
        Assert.Contains(shim, stagedPrompt, StringComparison.Ordinal);
        Assert.Contains("[CHARACTER MEMORY", stagedPrompt, StringComparison.Ordinal);

        await backend.CloseAsync();
        Assert.False(File.Exists(shim));
        Assert.False(File.Exists(stagedPromptPath));
        Assert.Empty(StagedPromptFiles(workdir));
    }

    [Fact]
    public async Task Images_are_staged_referenced_cleaned_and_stale_shots_swept()
    {
        using var temp = new TempDirectory();
        FakeCliScript fake = FakeCliTestSupport.Create(temp, "claude", "claude", "normal");
        string workdir = temp.Combine("work");
        Directory.CreateDirectory(workdir);
        string stale = Path.Combine(workdir, "shot_stale_0.png");
        string fresh = Path.Combine(workdir, "shot_fresh_0.png");
        File.WriteAllBytes(stale, [1, 2, 3]);
        File.WriteAllBytes(fresh, [4, 5, 6]);
        File.SetLastWriteTimeUtc(stale, DateTime.UtcNow.AddSeconds(-300));
        File.SetLastWriteTimeUtc(fresh, DateTime.UtcNow);

        await using ClaudeCliBackend backend = new(
            Config(),
            workdir: workdir,
            binaryPath: fake.CmdPath);
        await backend.StartAsync(AgyTestSupport.TestProfile());

        Assert.False(File.Exists(stale));
        Assert.True(File.Exists(fresh));

        CapturedImage[] images =
        [
            new(Encoding.UTF8.GetBytes("png-bytes"), "image/png", 0, 0, 0, 0),
            new(Encoding.UTF8.GetBytes("jpeg-data"), "image/jpeg", 0, 0, 0, 0),
            new(Encoding.UTF8.GetBytes("webp-data"), "image/webp", 0, 0, 0, 0),
        ];

        string output = await FakeCliTestSupport.AskAsync(
            backend,
            FakeCliTestSupport.Vision("what is this?", images));

        Assert.Equal("Hello 1 world", output);
        JsonElement entry = Assert.Single(fake.ReadLog());
        string content = entry.GetProperty("content").GetString()!;
        Assert.Contains("Inspect the screenshot file(s) using the Read tool before answering:", content);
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
            Assert.False(File.Exists(path));
        });
        Assert.Equal(
            new[] { fresh },
            Directory.GetFiles(workdir, "shot_*"));
        File.Delete(fresh);
    }

    [Fact]
    public async Task Clipboard_and_extra_context_are_formatted_in_user_content()
    {
        using var temp = new TempDirectory();
        FakeCliScript fake = FakeCliTestSupport.Create(temp, "claude", "claude", "normal");
        await using ClaudeCliBackend backend = Create(temp, fake);
        await backend.StartAsync(AgyTestSupport.TestProfile());

        await FakeCliTestSupport.AskAsync(
            backend,
            new CopilotRequest("is this good?", PttMode.Clipboard, [], ["RARE BOOTS"], "  EXTRA CONTEXT  "));
        await FakeCliTestSupport.AskAsync(
            backend,
            new CopilotRequest("compare these", PttMode.Clipboard, [], ["ITEM A", "ITEM B"], string.Empty));

        List<JsonElement> entries = fake.ReadLog();
        string single = entries[0].GetProperty("content").GetString()!;
        string multi = entries[1].GetProperty("content").GetString()!;
        Assert.Contains("--- Clipboard ---\nRARE BOOTS\n", single);
        Assert.Contains("EXTRA CONTEXT", single);
        Assert.DoesNotContain("  EXTRA CONTEXT  ", single);
        Assert.Contains("--- Clipboard Item 1 ---\nITEM A\n", multi);
        Assert.Contains("--- Clipboard Item 2 ---\nITEM B\n", multi);
        Assert.DoesNotContain("--- Clipboard ---", multi);
    }

    [Fact]
    public async Task Timeout_reports_stderr_and_kills_process()
    {
        using var temp = new TempDirectory();
        FakeCliScript fake = FakeCliTestSupport.Create(temp, "claude", "claude", "hang");
        await using ClaudeCliBackend backend = Create(temp, fake, Config(timeoutSeconds: 1));
        await backend.StartAsync(AgyTestSupport.TestProfile());

        InvalidOperationException error = await Assert.ThrowsAsync<InvalidOperationException>(
            () => FakeCliTestSupport.AskAsync(backend, FakeCliTestSupport.Voice("hang")));

        Assert.Contains("claude turn timed out after 1s", error.Message);
        Assert.Contains("claude hang stderr", error.Message);
        Assert.False(backend.IsRunning);
        Assert.Null(backend.LastContextUsage);
        Assert.Null(backend.LastUsage);
    }

    [Fact]
    public async Task Stderr_tail_is_bounded_and_included_in_early_exit_error()
    {
        using var temp = new TempDirectory();
        FakeCliScript fake = FakeCliTestSupport.Create(temp, "claude", "claude", "stderr_exit");
        await using ClaudeCliBackend backend = Create(temp, fake);
        await backend.StartAsync(AgyTestSupport.TestProfile());

        InvalidOperationException error = await Assert.ThrowsAsync<InvalidOperationException>(
            () => FakeCliTestSupport.AskAsync(backend, FakeCliTestSupport.Voice("exit")));

        Assert.Contains("claude exited before result event (exit 0)", error.Message);
        Assert.Contains("stderr line 45", error.Message);
        Assert.Contains("stderr line 41", error.Message);
        Assert.DoesNotContain("stderr line 1 |", error.Message);
        Assert.False(backend.IsRunning);
    }

    [Fact]
    public async Task Cancel_mid_stream_ends_stream_kills_process_and_next_turn_respawns()
    {
        using var temp = new TempDirectory();
        FakeCliScript fake = FakeCliTestSupport.Create(temp, "claude", "claude", "slow_once");
        await using ClaudeCliBackend backend = Create(temp, fake);
        await backend.StartAsync(AgyTestSupport.TestProfile());

        using var cts = new CancellationTokenSource();
        await using IAsyncEnumerator<string> enumerator = backend
            .AskStreamAsync(FakeCliTestSupport.Voice("slow question"), cts.Token)
            .GetAsyncEnumerator();
        Assert.True(await enumerator.MoveNextAsync());
        Assert.Equal("first ", enumerator.Current);

        cts.Cancel();
        Assert.False(await enumerator.MoveNextAsync());
        Assert.False(backend.IsRunning);
        Assert.Null(backend.LastContextUsage);

        string next = await FakeCliTestSupport.AskAsync(backend, FakeCliTestSupport.Voice("after cancel"));

        Assert.Equal("Hello 1 world", next);
        Assert.Equal(1, backend.TurnCount);
        Assert.True(backend.IsRunning);
    }

    [Fact]
    public async Task Close_is_lock_free_and_kills_hung_turn_process()
    {
        using var temp = new TempDirectory();
        FakeCliScript fake = FakeCliTestSupport.Create(temp, "claude", "claude", "hang");
        await using ClaudeCliBackend backend = Create(temp, fake, Config(timeoutSeconds: 10));
        await backend.StartAsync(AgyTestSupport.TestProfile());

        Task<string> askTask = FakeCliTestSupport.AskAsync(backend, FakeCliTestSupport.Voice("hang question"));
        await fake.WaitForLogAsync(entry => entry.GetProperty("content").GetString()!.Contains("hang question"));

        await backend.CloseAsync().WaitAsync(TimeSpan.FromSeconds(5));
        await Assert.ThrowsAnyAsync<Exception>(() => askTask.WaitAsync(TimeSpan.FromSeconds(5)));
        Assert.False(backend.IsRunning);
    }

    [Fact]
    public async Task Compact_skipped_before_turns_and_cancelled_when_cancelled()
    {
        using var temp = new TempDirectory();
        FakeCliScript fake = FakeCliTestSupport.Create(temp, "claude", "claude", "normal");
        await using ClaudeCliBackend backend = Create(temp, fake);
        await backend.StartAsync(AgyTestSupport.TestProfile());

        CompactResult skipped = await backend.CompactAsync(
            "COMPACT",
            _ => new ApplyResult(),
            CancellationToken.None,
            5.0);
        Assert.Equal("skipped", skipped.Outcome);

        await FakeCliTestSupport.AskAsync(backend, FakeCliTestSupport.Voice("first"));

        using var cts = new CancellationTokenSource();
        cts.Cancel();
        CompactResult canceled = await backend.CompactAsync(
            "COMPACT",
            _ => new ApplyResult(),
            cts.Token,
            5.0);
        Assert.Equal("cancelled", canceled.Outcome);
    }

    [Fact]
    public async Task Compact_done_calls_accept_resets_and_respawns_fresh_session()
    {
        using var temp = new TempDirectory();
        FakeCliScript fake = FakeCliTestSupport.Create(temp, "claude", "claude", "normal");
        await using ClaudeCliBackend backend = Create(temp, fake, Config(compactPrewarm: false));
        await backend.StartAsync(AgyTestSupport.TestProfile());
        Assert.Equal("Hello 1 world", await FakeCliTestSupport.AskAsync(backend, FakeCliTestSupport.Voice("first")));
        int firstPid = fake.ReadLog()[0].GetProperty("pid").GetInt32();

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
        Assert.Equal(["Hello 2 world"], replies);
        Assert.Equal(0, backend.TurnCount);
        Assert.Null(backend.LastContextUsage);
        Assert.True(backend.IsRunning);

        Assert.Equal("Hello 1 world", await FakeCliTestSupport.AskAsync(backend, FakeCliTestSupport.Voice("fresh question")));
        List<JsonElement> entries = fake.ReadLog();
        Assert.Equal(3, entries.Count);
        Assert.Equal("COMPACT REQUEST", entries[1].GetProperty("content").GetString());
        Assert.NotEqual(firstPid, entries[2].GetProperty("pid").GetInt32());
        Assert.Contains("User question: fresh question", entries[2].GetProperty("content").GetString());
        Assert.Equal(1, backend.TurnCount);
    }

    [Fact]
    public async Task Compact_with_prewarm_seeds_fresh_session_and_keeps_process_warm()
    {
        using var temp = new TempDirectory();
        FakeCliScript fake = FakeCliTestSupport.Create(temp, "claude", "claude", "normal");
        await using ClaudeCliBackend backend = Create(temp, fake, Config(compactPrewarm: true));
        await backend.StartAsync(AgyTestSupport.TestProfile());
        Assert.Equal("Hello 1 world", await FakeCliTestSupport.AskAsync(backend, FakeCliTestSupport.Voice("first")));
        int firstPid = fake.ReadLog()[0].GetProperty("pid").GetInt32();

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
        Assert.Equal(["Hello 2 world"], replies);
        Assert.Equal(0, backend.TurnCount);

        List<JsonElement> entries = fake.ReadLog();
        Assert.Equal(3, entries.Count);
        int prewarmPid = entries[2].GetProperty("pid").GetInt32();
        Assert.NotEqual(firstPid, prewarmPid);
        Assert.Equal(
            AgyProtocol.CompactPrewarmPrompt,
            entries[2].GetProperty("content").GetString());

        Assert.Equal("Hello 2 world", await FakeCliTestSupport.AskAsync(backend, FakeCliTestSupport.Voice("after prewarm")));
        entries = fake.ReadLog();
        Assert.Equal(4, entries.Count);
        Assert.Equal(prewarmPid, entries[3].GetProperty("pid").GetInt32());
        Assert.Contains("User question: after prewarm", entries[3].GetProperty("content").GetString());
    }

    [Fact]
    public async Task Compact_timeout_fails_kills_process_and_clears_usage()
    {
        using var temp = new TempDirectory();
        FakeCliScript fake = FakeCliTestSupport.Create(temp, "claude", "claude", "hang_after_first");
        await using ClaudeCliBackend backend = Create(temp, fake, Config(compactPrewarm: false));
        await backend.StartAsync(AgyTestSupport.TestProfile());
        Assert.Equal("Hello 1 world", await FakeCliTestSupport.AskAsync(backend, FakeCliTestSupport.Voice("first")));

        var replies = new List<string>();
        CompactResult result = await backend.CompactAsync(
            "COMPACT REQUEST",
            reply =>
            {
                replies.Add(reply);
                return new ApplyResult();
            },
            CancellationToken.None,
            1.0);

        Assert.Equal("failed", result.Outcome);
        Assert.Contains("claude compaction timed out after 1s", result.Error);
        Assert.Empty(replies);
        Assert.False(backend.IsRunning);
        Assert.Null(backend.LastContextUsage);
        Assert.Null(backend.LastUsage);
    }

    [Fact]
    public async Task Compact_accept_failure_returns_failed_without_resetting()
    {
        using var temp = new TempDirectory();
        FakeCliScript fake = FakeCliTestSupport.Create(temp, "claude", "claude", "normal");
        await using ClaudeCliBackend backend = Create(temp, fake, Config(compactPrewarm: false));
        await backend.StartAsync(AgyTestSupport.TestProfile());
        Assert.Equal("Hello 1 world", await FakeCliTestSupport.AskAsync(backend, FakeCliTestSupport.Voice("first")));

        CompactResult result = await backend.CompactAsync(
            "COMPACT REQUEST",
            _ => throw new InvalidOperationException("accept boom"),
            CancellationToken.None,
            5.0);

        Assert.Equal("failed", result.Outcome);
        Assert.Equal("accept boom", result.Error);
        Assert.Equal(1, backend.TurnCount);
        Assert.True(backend.IsRunning);
    }

    [Fact]
    public async Task Start_reports_spawn_failure_and_close_is_idempotent()
    {
        using var temp = new TempDirectory();
        string missing = temp.Combine("missing", "claude.exe");
        string workdir = temp.Combine("work");
        await using var backend = new ClaudeCliBackend(
            Config(),
            workdir: workdir,
            binaryPath: missing);

        InvalidOperationException error = await Assert.ThrowsAsync<InvalidOperationException>(
            () => backend.StartAsync(AgyTestSupport.TestProfile()));

        Assert.Contains($"Failed to launch claude ('{missing}'):", error.Message);
        Assert.False(backend.IsRunning);
        Assert.Empty(StagedPromptFiles(workdir));
        await backend.CloseAsync();
        await backend.CloseAsync();
        Assert.False(backend.IsRunning);
        Assert.Empty(StagedPromptFiles(workdir));
    }

    [Fact]
    public async Task Staged_system_prompt_paths_are_unique_per_spawn_and_instance()
    {
        using var temp = new TempDirectory();
        FakeCliScript fake = FakeCliTestSupport.Create(temp, "claude", "claude", "normal");
        string workdir = temp.Combine("work");
        var profileA = new GameProfile("test", "Test Game") { SystemPrompt = "PROMPT A" };
        var profileB = new GameProfile("test", "Test Game") { SystemPrompt = "PROMPT B" };
        await using var backendA = new ClaudeCliBackend(
            Config(),
            workdir: workdir,
            binaryPath: fake.CmdPath);
        await using var backendB = new ClaudeCliBackend(
            Config(),
            workdir: workdir,
            binaryPath: fake.CmdPath);

        await backendA.StartAsync(profileA);
        await backendB.StartAsync(profileB);
        Assert.Equal("Hello 1 world", await FakeCliTestSupport.AskAsync(backendA, FakeCliTestSupport.Voice("from a")));
        Assert.Equal("Hello 1 world", await FakeCliTestSupport.AskAsync(backendB, FakeCliTestSupport.Voice("from b")));

        List<JsonElement> entries = fake.ReadLog();
        Assert.Equal(2, entries.Count);
        string pathA = StagedPromptPath(entries[0]);
        string pathB = StagedPromptPath(entries[1]);
        Assert.NotEqual(pathA, pathB);
        Assert.Equal(2, StagedPromptFiles(workdir).Length);
        Assert.Contains("PROMPT A", File.ReadAllText(pathA), StringComparison.Ordinal);
        Assert.Contains("PROMPT B", File.ReadAllText(pathB), StringComparison.Ordinal);

        await backendA.ResetAsync(profileA);
        Assert.Equal("Hello 1 world", await FakeCliTestSupport.AskAsync(backendA, FakeCliTestSupport.Voice("after reset")));
        entries = fake.ReadLog();
        Assert.Equal(3, entries.Count);
        string pathA2 = StagedPromptPath(entries[2]);
        Assert.NotEqual(pathA, pathA2);
        Assert.NotEqual(pathB, pathA2);
        Assert.False(File.Exists(pathA));
        Assert.True(File.Exists(pathB));
        Assert.True(File.Exists(pathA2));

        await backendA.CloseAsync();
        Assert.False(File.Exists(pathA2));
        Assert.True(File.Exists(pathB));
        await backendB.CloseAsync();
        Assert.False(File.Exists(pathB));
        Assert.Empty(StagedPromptFiles(workdir));
    }

    [Fact]
    public async Task Staged_system_prompt_file_is_deleted_on_turn_cancel()
    {
        using var temp = new TempDirectory();
        string workdir = temp.Combine("work");
        FakeCliScript fake = FakeCliTestSupport.Create(temp, "claude", "claude", "slow_once");
        await using ClaudeCliBackend backend = new(
            Config(),
            workdir: workdir,
            binaryPath: fake.CmdPath);
        await backend.StartAsync(AgyTestSupport.TestProfile());

        using var cts = new CancellationTokenSource();
        await using IAsyncEnumerator<string> enumerator = backend
            .AskStreamAsync(FakeCliTestSupport.Voice("slow question"), cts.Token)
            .GetAsyncEnumerator();
        Assert.True(await enumerator.MoveNextAsync());
        string stagedPath = StagedPromptPath(Assert.Single(fake.ReadLog()));
        Assert.True(File.Exists(stagedPath));

        cts.Cancel();
        Assert.False(await enumerator.MoveNextAsync());

        Assert.False(backend.IsRunning);
        Assert.False(File.Exists(stagedPath));
        Assert.Empty(StagedPromptFiles(workdir));
    }

    [Fact]
    public async Task Staged_system_prompt_file_is_deleted_on_turn_timeout()
    {
        using var temp = new TempDirectory();
        string workdir = temp.Combine("work");
        FakeCliScript fake = FakeCliTestSupport.Create(temp, "claude", "claude", "hang");
        await using ClaudeCliBackend backend = new(
            Config(timeoutSeconds: 1),
            workdir: workdir,
            binaryPath: fake.CmdPath);
        await backend.StartAsync(AgyTestSupport.TestProfile());

        InvalidOperationException error = await Assert.ThrowsAsync<InvalidOperationException>(
            () => FakeCliTestSupport.AskAsync(backend, FakeCliTestSupport.Voice("hang question")));

        Assert.Contains("claude turn timed out after 1s", error.Message);
        string stagedPath = StagedPromptPath(Assert.Single(fake.ReadLog()));
        Assert.False(backend.IsRunning);
        Assert.False(File.Exists(stagedPath));
        Assert.Empty(StagedPromptFiles(workdir));
    }

    [Fact]
    public async Task Staged_system_prompt_file_is_deleted_on_close()
    {
        using var temp = new TempDirectory();
        string workdir = temp.Combine("work");
        FakeCliScript fake = FakeCliTestSupport.Create(temp, "claude", "claude", "normal");
        await using ClaudeCliBackend backend = new(
            Config(),
            workdir: workdir,
            binaryPath: fake.CmdPath);
        await backend.StartAsync(AgyTestSupport.TestProfile());
        Assert.Equal(
            "Hello 1 world",
            await FakeCliTestSupport.AskAsync(backend, FakeCliTestSupport.Voice("close question")));
        string stagedPath = StagedPromptPath(Assert.Single(fake.ReadLog()));
        Assert.True(File.Exists(stagedPath));

        await backend.CloseAsync();

        Assert.False(backend.IsRunning);
        Assert.False(File.Exists(stagedPath));
        Assert.Empty(StagedPromptFiles(workdir));
    }
}
