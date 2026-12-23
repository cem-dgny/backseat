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
                "--",
                "User question: hi",
            ],
            command);
        Assert.DoesNotContain("resume", command);
        Assert.DoesNotContain("--ephemeral", command);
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
        Assert.Equal("read-only", command[command.IndexOf("--sandbox") + 1]);
        Assert.Contains("--ignore-user-config", command);
        Assert.DoesNotContain("-c", command);
        Assert.DoesNotContain("-i", command);
        Assert.DoesNotContain("--ephemeral", command);
        Assert.Equal("--", command[^2]);
        Assert.Equal("User question: next", command[^1]);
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
    public void Build_omits_model_when_empty_and_prefixes_dash_prompt()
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
        Assert.Equal(" -leading dash", command[^1]);
    }
}
