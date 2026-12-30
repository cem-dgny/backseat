using Backseat.Core.Contracts;
using Backseat.Core.Llm;
using Xunit;

namespace Backseat.Core.Tests.Llm;

public sealed class PiCliCommandTests
{
    [Fact]
    public void Build_emits_verified_flags_for_first_turn_with_images()
    {
        var cfg = new LlmConfig
        {
            Model = "opencode-go/deepseek-v4.1-flash",
            Effort = "none",
        };
        string sessionId = "11111111-2222-4333-8444-555555555555";
        string sessionDir = @"C:\work\pi-sessions";

        List<string> command = PiCliCommand.Build(
            cfg,
            "User question: hi",
            [@"C:\work\shot_1.png", @"C:\work\shot_2.jpg"],
            sessionId,
            sessionDir,
            systemPrompt: @"C:\work\.backseat\pi-system-1.md",
            mcpEnabled: false,
            toolsEnabled: false);

        Assert.Equal(
            [
                "pi",
                "-p",
                "--mode",
                "json",
                "--model",
                "opencode-go/deepseek-v4.1-flash",
                "--thinking",
                "off",
                "--system-prompt",
                @"C:\work\.backseat\pi-system-1.md",
                "--no-extensions",
                "--no-skills",
                "--no-prompt-templates",
                "--no-themes",
                "--no-context-files",
                "--no-mcp",
                "--no-tools",
                "--session-dir",
                sessionDir,
                "--session-id",
                sessionId,
                "--",
                @"@C:\work\shot_1.png",
                @"@C:\work\shot_2.jpg",
                "User question: hi",
            ],
            command);
    }

    [Fact]
    public void Build_always_reuses_session_id_and_allows_shell_tools_without_mcp()
    {
        var cfg = new LlmConfig { Model = "opencode-go/glm-5.4", Effort = "" };
        const string sessionId = "11111111-2222-4333-8444-555555555555";

        List<string> command = PiCliCommand.Build(
            cfg,
            "second",
            [],
            sessionId,
            @"C:\work\pi-sessions",
            systemPrompt: "SYS",
            mcpEnabled: false,
            toolsEnabled: true);

        Assert.DoesNotContain("-r", command);
        Assert.Equal(1, command.Count(item => item == "--session-id"));
        Assert.Equal(sessionId, command[command.IndexOf("--session-id") + 1]);
        Assert.DoesNotContain("--thinking", command);
        int toolsIndex = command.IndexOf("--tools");
        Assert.True(toolsIndex > 0);
        Assert.Equal("read,bash,powershell,grep,find,ls", command[toolsIndex + 1]);
        Assert.Contains("--no-mcp", command);
        Assert.DoesNotContain("--no-tools", command);
        Assert.Equal("--", command[^2]);
        Assert.Equal("second", command[^1]);
    }

    [Fact]
    public void Build_isolates_mcp_with_builtin_extension_approval_and_backseat_tool_allowlist()
    {
        var cfg = new LlmConfig { Model = "opencode-go/deepseek-v4.1-flash", Effort = "high" };
        const string sessionId = "11111111-2222-4333-8444-555555555555";

        List<string> command = PiCliCommand.Build(
            cfg,
            "hi",
            [],
            sessionId,
            @"C:\work\pi-sessions",
            systemPrompt: "SYS",
            mcpEnabled: true);

        int extensionIndex = command.IndexOf("-e");
        Assert.True(extensionIndex > 0);
        Assert.Equal("builtin:mcp", command[extensionIndex + 1]);
        Assert.Contains("--approve", command);
        Assert.DoesNotContain("--no-mcp", command);
        Assert.DoesNotContain("--no-tools", command);
        int toolsIndex = command.IndexOf("--tools");
        Assert.True(toolsIndex > 0);
        Assert.Equal(
            "read,bash,powershell,grep,find,ls,mcp__backseat__*",
            command[toolsIndex + 1]);
        Assert.Equal("high", command[command.IndexOf("--thinking") + 1]);
        Assert.Equal(sessionId, command[command.IndexOf("--session-id") + 1]);
        Assert.Equal("hi", command[^1]);
        Assert.DoesNotContain("--auto-approve", command);
        Assert.DoesNotContain("--only-mcp", command);
        Assert.DoesNotContain("--no-rules", command);
        Assert.DoesNotContain("--no-lsp", command);
    }

    [Theory]
    [InlineData(null, null)]
    [InlineData("", null)]
    [InlineData("   ", null)]
    [InlineData("none", "off")]
    [InlineData("NONE", "off")]
    [InlineData("low", "low")]
    [InlineData(" medium ", "medium")]
    [InlineData("high", "high")]
    [InlineData("xhigh", "xhigh")]
    [InlineData("max", "max")]
    [InlineData("unknown", null)]
    public void MapThinking_maps_effort_and_maps_none_to_off(string? effort, string? expected)
    {
        Assert.Equal(expected, PiCliCommand.MapThinking(effort));
    }

    [Fact]
    public void Build_omits_empty_model_and_prefixes_dash_prompts()
    {
        var cfg = new LlmConfig { Model = "  ", Effort = "" };

        List<string> command = PiCliCommand.Build(
            cfg,
            "-print this",
            [],
            "11111111-2222-4333-8444-555555555555",
            @"C:\work\pi-sessions",
            systemPrompt: "SYS");

        Assert.DoesNotContain("--model", command);
        Assert.DoesNotContain("--thinking", command);
        Assert.Equal("\n-print this", command[^1]);
        Assert.StartsWith("\n", command[^1]);
    }

    [Fact]
    public void NewSessionId_returns_unique_lowercase_guids()
    {
        string first = PiCliCommand.NewSessionId();
        string second = PiCliCommand.NewSessionId();

        Assert.True(Guid.TryParse(first, out Guid parsed));
        Assert.Equal(first.ToLowerInvariant(), first);
        Assert.Equal(parsed.ToString("D"), first);
        Assert.NotEqual(first, second);
    }
}
