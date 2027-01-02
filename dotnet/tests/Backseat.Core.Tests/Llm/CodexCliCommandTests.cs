using Backseat.Core.Contracts;
using Backseat.Core.Llm;
using Xunit;

namespace Backseat.Core.Tests.Llm;

public sealed class CodexCliCommandTests
{
    [Fact]
    public void Build_new_session_emits_verified_flags_images_and_prompt()
    {
        var cfg = new LlmConfig { Model = "gpt-5.4", Effort = "high" };
        string[] images = [@"C:\work\shot_1.png", @"C:\work\shot_2.webp"];

        List<string> command = CodexCliCommand.Build(
            cfg,
            "User question: hi",
            images,
            threadId: null,
            includeSystemInstructions: true);

        Assert.Equal(
            [
                "codex",
                "exec",
                "--json",
                "--skip-git-repo-check",
                "--web-search",
                "live",
                "--sandbox",
                "read-only",
                "--ignore-user-config",
                "-m",
                "gpt-5.4",
                "-c",
                "model_reasoning_effort=\"high\"",
                "-i",
                @"C:\work\shot_1.png",
                "-i",
                @"C:\work\shot_2.webp",
            ],
            command);
        Assert.DoesNotContain("resume", command);
        Assert.DoesNotContain("--ephemeral", command);
        Assert.DoesNotContain("--", command);
    }

    [Fact]
    public void Build_resume_places_thread_after_exec_resume()
    {
        var cfg = new LlmConfig { Model = "gpt-5.4", Effort = "" };

        List<string> command = CodexCliCommand.Build(
            cfg,
            "User question: next",
            [],
            threadId: "thread-123",
            includeSystemInstructions: false);

        Assert.Equal("codex", command[0]);
        Assert.Equal("exec", command[1]);
        Assert.Equal("resume", command[2]);
        Assert.Equal("thread-123", command[3]);
        Assert.Contains("--json", command);
        Assert.Contains("--skip-git-repo-check", command);
        Assert.DoesNotContain("--sandbox", command);
        Assert.DoesNotContain("-s", command);
        Assert.Equal("sandbox_mode=\"read-only\"", command[command.IndexOf("-c") + 1]);
        Assert.Contains("--ignore-user-config", command);
        Assert.DoesNotContain("-i", command);
        Assert.DoesNotContain("--ephemeral", command);
        Assert.DoesNotContain("--", command);
        Assert.DoesNotContain("User question: next", command);
    }

    [Fact]
    public void Build_resume_only_emits_flags_accepted_by_codex_exec_resume_help()
    {
        // Verified against `codex exec resume --help` on codex-cli 0.180.0.
        var cfg = new LlmConfig { Model = "gpt-6.3-astra", Effort = "high" };

        List<string> command = CodexCliCommand.Build(
            cfg,
            "User question: next",
            [@"C:\work\shot_1.png"],
            threadId: "thread-123",
            includeSystemInstructions: false,
            mcpEndpointUrl: "http://127.0.0.1:9999/mcp",
            mcpBearerToken: "token",
            mcpSessionId: "session-1");

        Assert.Equal("codex", command[0]);
        Assert.Equal("exec", command[1]);
        Assert.Equal("resume", command[2]);
        Assert.Equal("thread-123", command[3]);
        Assert.DoesNotContain("--sandbox", command);
        Assert.DoesNotContain("-s", command);
        Assert.Equal("sandbox_mode=\"read-only\"", command[command.IndexOf("-c") + 1]);

        HashSet<string> supportedValueFlags =
        [
            "-c",
            "--config",
            "-m",
            "--model",
            "-i",
            "--image",
            "-o",
            "--output-last-message",
            "--output-schema",
            "--web-search",
            "--approvals-reviewer",
            "--enable",
            "--disable",
            "--reasoning-summary",
            "--verbosity",
            "--effort",
            "--remote",
            "--remote-auth-token-env",
            "--thread-source",
            "--cyber-access-program",
        ];
        HashSet<string> supportedBoolFlags =
        [
            "--last",
            "--all",
            "--cloud",
            "--strict-config",
            "--dangerously-bypass-approvals-and-sandbox",
            "--dangerously-bypass-hook-trust",
            "--skip-git-repo-check",
            "--trust",
            "--ephemeral",
            "--ignore-user-config",
            "--ignore-rules",
            "--json",
        ];

        for (int index = 4; index < command.Count; index++)
        {
            string token = command[index];
            if (supportedValueFlags.Contains(token))
            {
                index++;
                Assert.True(index < command.Count, $"Missing value for {token}");
                continue;
            }

            if (token.StartsWith("--", StringComparison.Ordinal)
                && token.Contains('='))
            {
                string name = token[..token.IndexOf('=')];
                Assert.Contains(name, supportedValueFlags);
                continue;
            }

            Assert.Contains(token, supportedBoolFlags);
        }

        Assert.Contains("--json", command);
        Assert.Contains("--skip-git-repo-check", command);
        Assert.Contains("--ignore-user-config", command);
        Assert.Contains("-m", command);
        Assert.Equal("gpt-6.3-astra", command[command.IndexOf("-m") + 1]);
        Assert.Contains("model_reasoning_effort=\"high\"", command);
        Assert.Contains("-i", command);
        Assert.Contains("mcp_servers.backseat.url=\"http://127.0.0.1:9999/mcp\"", command);
    }

    [Theory]
    [InlineData(null, null)]
    [InlineData("", null)]
    [InlineData("   ", null)]
    [InlineData("none", null)]
    [InlineData("NONE", null)]
    [InlineData("low", "low")]
    [InlineData(" Medium ", "medium")]
    [InlineData("high", "high")]
    [InlineData("xhigh", "xhigh")]
    [InlineData("max", "max")]
    [InlineData("unknown", null)]
    public void MapEffort_maps_supported_levels_and_omits_none(string? effort, string? expected)
    {
        Assert.Equal(expected, CodexCliCommand.MapEffort(effort));
    }

    [Fact]
    public void Build_omits_model_when_empty_and_delivers_prompt_via_stdin_marker()
    {
        var cfg = new LlmConfig { Model = "   ", Effort = "none" };

        List<string> command = CodexCliCommand.Build(
            cfg,
            "-leading dash",
            [],
            threadId: "  ",
            includeSystemInstructions: false);

        Assert.DoesNotContain("-m", command);
        Assert.DoesNotContain("-c", command);
        Assert.DoesNotContain("resume", command);
        Assert.DoesNotContain("--", command);
        Assert.DoesNotContain("-leading dash", command);
    }

    [Fact]
    public void Build_enables_native_live_web_search_for_new_and_resumed_sessions()
    {
        var cfg = new LlmConfig { Model = "gpt-6.2-sol" };

        List<string> fresh = CodexCliCommand.Build(cfg, "q", [], threadId: null, includeSystemInstructions: true);
        List<string> resumed = CodexCliCommand.Build(cfg, "q", [], threadId: "thread-1", includeSystemInstructions: false);

        foreach (List<string> command in new[] { fresh, resumed })
        {
            int index = command.IndexOf("--web-search");
            Assert.True(index >= 0, "Expected --web-search flag.");
            Assert.Equal("live", command[index + 1]);
        }
    }

    [Fact]
    public void Build_mcp_config_auto_approves_only_read_only_backseat_tools_and_prompts_by_default()
    {
        var cfg = new LlmConfig { Model = "gpt-6.2-sol" };

        List<string> command = CodexCliCommand.Build(
            cfg,
            "q",
            [],
            threadId: null,
            includeSystemInstructions: true,
            mcpEndpointUrl: "http://127.0.0.1:9999/mcp",
            mcpBearerToken: "token",
            mcpSessionId: "session-1");

        var configs = new List<string>();
        for (int index = 0; index < command.Count - 1; index++)
        {
            if (command[index] == "-c")
            {
                configs.Add(command[index + 1]);
            }
        }

        Assert.Contains("mcp_servers.backseat.default_tools_approval_mode=\"prompt\"", configs);
        foreach (string tool in new[]
        {
            "backseat_memory_list",
            "backseat_memory_read",
            "backseat_memory_search",
            "backseat_memory_history",
            "backseat_character_show",
        })
        {
            Assert.Contains(
                $"mcp_servers.backseat.tools.{tool}.approval_mode=\"approve\"",
                configs);
        }

        foreach (string mutatingTool in new[]
        {
            "backseat_memory_apply",
            "backseat_memory_undo",
            "backseat_session_compact",
            "backseat_soul_update",
            "backseat_soul_undo",
            "backseat_mutate_skill_support",
        })
        {
            Assert.DoesNotContain(configs, item => item.Contains(mutatingTool, StringComparison.Ordinal));
        }

        List<string> withoutMcp = CodexCliCommand.Build(
            cfg,
            "q",
            [],
            threadId: null,
            includeSystemInstructions: true);
        Assert.DoesNotContain(withoutMcp, item => item.Contains("mcp_servers.backseat", StringComparison.Ordinal));
    }

    [Fact]
    public void Build_keeps_huge_prompt_and_system_instructions_off_the_command_line()
    {
        var cfg = new LlmConfig { Model = "gpt-6.2-sol", Effort = "high" };
        string hugePrompt = new string('P', 45_000);

        List<string> command = CodexCliCommand.Build(
            cfg,
            hugePrompt,
            [],
            threadId: "thread-large",
            includeSystemInstructions: true);

        string joined = string.Join(" ", command);
        Assert.True(joined.Length < 4096, $"Command line was {joined.Length} chars.");
        Assert.DoesNotContain("-", command);
        Assert.DoesNotContain(hugePrompt, joined);
        Assert.DoesNotContain("PPPPP", joined);
    }
}
