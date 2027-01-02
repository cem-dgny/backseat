using System.Text.Json;
using Backseat.Core.Contracts;
using Backseat.Core.Llm;
using Backseat.Core.Tests.Infrastructure;
using Xunit;

namespace Backseat.Core.Tests.Llm;

[Collection("AgyBackend")]
public sealed class CodexCliGuidanceTests
{
    [Fact]
    public async Task First_turn_includes_native_search_guidance_budget_and_rewrites_search_web_name()
    {
        using var temp = new TempDirectory();
        FakeCliScript fake = FakeCliTestSupport.Create(temp, "codex", "codex", "normal");
        var setup = new FakeSessionSetup { Parts = ["Use `search_web` right away for patch notes."] };
        await using var backend = new CodexCliBackend(
            new LlmConfig { Model = "gpt-6.2-sol", TurnTimeoutSeconds = 10 },
            workdir: temp.Combine("work"),
            sessionSetup: setup,
            binaryPath: fake.CmdPath,
            codexHome: temp.Combine("codex-home"));
        await backend.StartAsync(AgyTestSupport.TestProfile());
        var request = new CopilotRequest(
            "what is the latest patch?",
            PttMode.Voice,
            [],
            [],
            "When doing online lookup via search_web, prefer trusted sites first.");

        Assert.Equal("Hello world", await FakeCliTestSupport.AskAsync(backend, request));

        JsonElement entry = Assert.Single(fake.ReadLog());
        string stdin = entry.GetProperty("stdin").GetString()!;
        Assert.Contains(CodexCliBackend.SearchToolGuidance, stdin, StringComparison.Ordinal);
        Assert.Contains("at most 2 web searches per turn", stdin, StringComparison.Ordinal);
        Assert.Contains("Use `web search` right away for patch notes.", stdin, StringComparison.Ordinal);
        Assert.Contains("online lookup via web search", stdin, StringComparison.Ordinal);
        Assert.DoesNotContain("search_web", stdin, StringComparison.Ordinal);
        string[] argv = entry.GetProperty("argv")
            .EnumerateArray()
            .Select(item => item.GetString() ?? string.Empty)
            .ToArray();
        int webSearchIndex = Array.IndexOf(argv, "--web-search");
        Assert.True(webSearchIndex >= 0);
        Assert.Equal("live", argv[webSearchIndex + 1]);
    }
}
