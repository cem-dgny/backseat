using Backseat.Core.Contracts;
using Backseat.Core.Llm;
using Backseat.Core.Tests.Infrastructure;
using Xunit;

namespace Backseat.Core.Tests.Llm;

[Collection("AgyBackend")]
public sealed class AgyModelReloadTests
{
    private static int IndexOf(List<string> args, string flag)
    {
        int index = args.IndexOf(flag);
        Assert.True(index >= 0, $"Expected '{flag}' in: {string.Join(' ', args)}");
        Assert.True(index + 1 < args.Count, $"Missing value after '{flag}'");
        return index + 1;
    }

    [Fact]
    public void BuildCommand_reads_mutated_model_and_effort_dynamically()
    {
        var cfg = new LlmConfig
        {
            AgyBinary = "agy",
            Model = "gemini-4-neon-low",
            Effort = "",
        };
        var backend = new AgyBackend(cfg);

        List<string> initial = backend.BuildCommand();
        Assert.Equal("gemini-4-neon-low", initial[IndexOf(initial, "--model")]);
        Assert.DoesNotContain("--effort", initial);

        cfg.Model = "claude-opus-5-5";
        cfg.Effort = "high";
        List<string> updated = backend.BuildCommand();
        Assert.Equal("claude-opus-5-5", updated[IndexOf(updated, "--model")]);
        Assert.Equal("high", updated[IndexOf(updated, "--effort")]);

        cfg.Effort = "";
        List<string> cleared = backend.BuildCommand();
        Assert.Equal("claude-opus-5-5", cleared[IndexOf(cleared, "--model")]);
        Assert.DoesNotContain("--effort", cleared);
    }

    [Theory]
    [InlineData("gemini-4-neon-low")]
    [InlineData("gemini-4-neon-medium")]
    [InlineData("gemini-4-neon-high")]
    [InlineData("gemini-4-neon-xhigh")]
    [InlineData("gemini-4-neon-none")]
    [InlineData("gemini-4-neon-max")]
    [InlineData("gemini-helium-xhigh")]
    [InlineData("claude-opus-5-5-medium")]
    [InlineData("GEMINI-4-NEON-HIGH")]
    public void BuildCommand_omits_effort_when_model_has_effort_suffix(string model)
    {
        var cfg = new LlmConfig
        {
            AgyBinary = "agy",
            Model = model,
            Effort = "low",
        };
        var backend = new AgyBackend(cfg);

        List<string> cmd = backend.BuildCommand();

        Assert.Equal(model, cmd[IndexOf(cmd, "--model")]);
        Assert.DoesNotContain("--effort", cmd);
    }

    [Fact]
    public async Task ResetAsync_clears_last_context_usage_and_spawns_fresh_process()
    {
        using var temp = new TempDirectory();
        string logPath = temp.Combine("agy-" + Guid.NewGuid().ToString("N") + ".log");
        var cfg = new LlmConfig
        {
            TurnTimeoutSeconds = 10,
            Model = "gemini-4-neon-low",
            Effort = "",
        };
        await using var backend = new AgyBackend(
            cfg,
            cmdOverride: AgyTestSupport.FakeAgyCommand("context_matrix", logPath),
            workdir: temp.Combine("work"));
        await backend.StartAsync(AgyTestSupport.TestProfile());

        Assert.Equal("", await AgyTestSupport.AskAsync(backend, AgyTestSupport.Voice("CASE_SNAKE_ALL")));
        Assert.NotNull(backend.LastContextUsage);
        Assert.Equal(1, backend.TurnCount);
        List<System.Text.Json.JsonElement> before = AgyTestSupport.ReadLog(logPath);
        int firstPid = Assert.Single(before).GetProperty("pid").GetInt32();

        cfg.Model = "claude-sonnet-5-5";
        cfg.Effort = "high";
        await backend.ResetAsync(AgyTestSupport.TestProfile());

        Assert.Null(backend.LastContextUsage);
        Assert.Equal(0, backend.TurnCount);

        Assert.Equal("", await AgyTestSupport.AskAsync(backend, AgyTestSupport.Voice("CASE_NO_USAGE")));
        List<System.Text.Json.JsonElement> after = AgyTestSupport.ReadLog(logPath);
        Assert.Equal(2, after.Count);
        Assert.NotEqual(firstPid, after[1].GetProperty("pid").GetInt32());
        Assert.Equal(1, backend.TurnCount);
    }
}
