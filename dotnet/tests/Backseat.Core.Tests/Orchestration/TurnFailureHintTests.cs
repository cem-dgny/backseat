using Backseat.Core.Contracts;
using Backseat.Core.Llm;
using Xunit;

namespace Backseat.Core.Tests.Orchestration;

public sealed class TurnFailureHintTests
{
    [Theory]
    [InlineData("codex", "Codex")]
    [InlineData("claude", "Claude")]
    [InlineData("agy", "agy")]
    [InlineData("gemini_api", "Gemini")]
    [InlineData("local", "Ollama")]
    public async Task Turn_failure_hint_matches_active_provider(string provider, string expectedMarker)
    {
        AppConfig cfg = new();
        cfg.Llm.Provider = provider;
        var sink = new FakeSink();
        var llm = new FailingLlm { ErrorMessage = "provider failed" };
        var h = new OrchestratorHarness(cfg: cfg, llm: llm, eventSink: sink);
        try
        {
            h.Orch.MarkReady();
            Assert.True(await h.Orch.SubmitTextTurnAsync("fail", false));
            await h.Orch.WaitForTurnIdleAsync();

            UiErrorInfo? error = Assert.Single(sink.Errors);
            Assert.NotNull(error);
            Assert.Equal("turn_failed", error!.Code);
            Assert.Equal(LlmRecoveryHints.ForTurnFailure(provider), error.Hint);
            Assert.Contains(expectedMarker, error.Hint, StringComparison.Ordinal);
            if (!string.Equals(provider, "agy", StringComparison.Ordinal))
            {
                Assert.DoesNotContain("agy", error.Hint, StringComparison.OrdinalIgnoreCase);
            }
        }
        finally
        {
            await h.Orch.CloseAsync();
        }
    }
}
