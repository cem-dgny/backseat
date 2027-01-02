using System.Text.Json;
using Backseat.Core.Contracts;
using Backseat.Core.Llm;
using Xunit;

namespace Backseat.Core.Tests.Llm;

public sealed class ClaudeCliCommandTests
{
    [Fact]
    public void Build_emits_verified_stream_json_flags_in_order()
    {
        var cfg = new LlmConfig { Model = "sonnet", Effort = "HIGH" };

        List<string> command = ClaudeCliCommand.Build(cfg, "SYSTEM PROMPT");

        Assert.Equal(
            [
                "claude",
                "-p",
                "--input-format",
                "stream-json",
                "--output-format",
                "stream-json",
                "--verbose",
                "--include-partial-messages",
                "--no-session-persistence",
                "--safe-mode",
                "--permission-mode",
                "bypassPermissions",
                "--tools",
                "Read,Bash,WebSearch",
                "--disallowedTools",
                "Write,Edit,NotebookEdit",
                "--system-prompt",
                "SYSTEM PROMPT",
                "--model",
                "sonnet",
                "--effort",
                "high",
            ],
            command);
        Assert.DoesNotContain("--bare", command);
        Assert.DoesNotContain("--resume", command);
        Assert.DoesNotContain("--session-id", command);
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
        Assert.Equal(expected, ClaudeCliCommand.MapEffort(effort));
    }

    [Fact]
    public void Build_omits_model_and_effort_when_empty_or_none()
    {
        var cfg = new LlmConfig { Model = "   ", Effort = "none" };

        List<string> command = ClaudeCliCommand.Build(cfg, "SYS");

        Assert.DoesNotContain("--model", command);
        Assert.DoesNotContain("--effort", command);
        Assert.Contains("--system-prompt", command);
        Assert.Equal("SYS", command[command.IndexOf("--system-prompt") + 1]);
    }

    [Fact]
    public void Build_can_reference_a_staged_system_prompt_file()
    {
        var cfg = new LlmConfig { Model = "sonnet", Effort = "" };
        string staged = @"C:\work\.backseat\claude-system-prompt.md";

        List<string> command = ClaudeCliCommand.Build(
            cfg,
            staged,
            strictMcpConfig: true,
            systemPromptIsFile: true);

        int index = command.IndexOf("--system-prompt-file");
        Assert.True(index >= 0);
        Assert.Equal(staged, command[index + 1]);
        Assert.DoesNotContain("--system-prompt", command);
    }

    [Fact]
    public void BuildUserPayload_matches_exact_stream_json_shape()
    {
        string payload = ClaudeCliCommand.BuildUserPayload("hello");

        Assert.Equal(
            "{\"type\":\"user\",\"message\":{\"role\":\"user\",\"content\":[{\"type\":\"text\",\"text\":\"hello\"}]}}\n",
            payload);
    }

    [Fact]
    public void BuildUserPayload_escapes_quotes_and_newlines_and_round_trips()
    {
        string content = "line one\n\"quoted\"\\slash";
        string payload = ClaudeCliCommand.BuildUserPayload(content);

        Assert.EndsWith("\n", payload);
        using JsonDocument doc = JsonDocument.Parse(payload);
        JsonElement root = doc.RootElement;
        Assert.Equal("user", root.GetProperty("type").GetString());
        JsonElement message = root.GetProperty("message");
        Assert.Equal("user", message.GetProperty("role").GetString());
        JsonElement block = message.GetProperty("content")[0];
        Assert.Equal("text", block.GetProperty("type").GetString());
        Assert.Equal(content, block.GetProperty("text").GetString());
    }
}
