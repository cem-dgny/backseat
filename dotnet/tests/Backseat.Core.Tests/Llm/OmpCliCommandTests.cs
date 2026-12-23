using Backseat.Core.Contracts;
using Backseat.Core.Llm;
using Xunit;

namespace Backseat.Core.Tests.Llm;

public sealed class OmpCliCommandTests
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
        string sessionDir = @"C:\work\omp-sessions";

        List<string> command = OmpCliCommand.Build(
            cfg,
            "User question: hi",
            [@"C:\work\shot_1.png", @"C:\work\shot_2.jpg"],
            sessionId,
            sessionDir,
            resume: false,
            systemPrompt: "SYSTEM PROMPT");

        Assert.Equal(
            [
                "omp",
                "-p",
                "--mode",
                "json",
                "--model",
                "opencode-go/deepseek-v4.1-flash",
                "--thinking",
                "off",
                "--system-prompt",
                "SYSTEM PROMPT",
                "--no-extensions",
                "--no-skills",
                "--no-rules",
                "--no-context-files",
                "--no-lsp",
                "--no-tools",
                "--tools",
                "read,bash,grep,glob,web_search",
                "--auto-approve",
                "--session-dir",
                sessionDir,
                "--session-id",
                sessionId,
                @"@C:\work\shot_1.png",
                @"@C:\work\shot_2.jpg",
                "User question: hi",
            ],
            command);
    }

    [Fact]
    public void Build_uses_resume_flag_on_later_turns()
    {
        var cfg = new LlmConfig { Model = "opencode-go/glm-5.4", Effort = "" };
        const string sessionId = "11111111-2222-4333-8444-555555555555";

        List<string> command = OmpCliCommand.Build(
            cfg,
            "second",
            [],
            sessionId,
            @"C:\work\omp-sessions",
            resume: true,
            systemPrompt: "SYS");

        Assert.DoesNotContain("--session-id", command);
        int resumeIndex = command.IndexOf("-r");
        Assert.True(resumeIndex > 0);
        Assert.Equal(sessionId, command[resumeIndex + 1]);
        Assert.DoesNotContain("--thinking", command);
        Assert.Equal("second", command[^1]);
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
        Assert.Equal(expected, OmpCliCommand.MapThinking(effort));
    }

    [Fact]
    public void Build_omits_empty_model_and_prefixes_dash_prompts()
    {
        var cfg = new LlmConfig { Model = "  ", Effort = "" };

        List<string> command = OmpCliCommand.Build(
            cfg,
            "-print this",
            [],
            "11111111-2222-4333-8444-555555555555",
            @"C:\work\omp-sessions",
            resume: false,
            systemPrompt: "SYS");

        Assert.DoesNotContain("--model", command);
        Assert.DoesNotContain("--thinking", command);
        Assert.Equal("\n-print this", command[^1]);
        Assert.StartsWith("\n", command[^1]);
    }

    [Fact]
    public void NewSessionId_returns_unique_lowercase_guids()
    {
        string first = OmpCliCommand.NewSessionId();
        string second = OmpCliCommand.NewSessionId();

        Assert.True(Guid.TryParse(first, out Guid parsed));
        Assert.Equal(first.ToLowerInvariant(), first);
        Assert.Equal(parsed.ToString("D"), first);
        Assert.NotEqual(first, second);
    }
}
