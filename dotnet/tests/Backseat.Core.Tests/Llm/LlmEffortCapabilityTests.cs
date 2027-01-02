using Backseat.Core.Llm;
using Xunit;

namespace Backseat.Core.Tests.Llm;

public sealed class LlmEffortCapabilityTests
{
    [Theory]
    [InlineData("agy", "gemini-pro-orchestrator", true)]
    [InlineData("agy", "gemini-pro-orchestrator-neon", true)]
    [InlineData("agy", "custom-model", true)]
    [InlineData("agy", "gemini-4-neon-low", false)]
    [InlineData("agy", "gemini-4-neon-high", false)]
    [InlineData("claude", "sonnet", true)]
    [InlineData("claude", "claude-opus-5-5-high", true)]
    [InlineData("codex", "", true)]
    [InlineData("codex", "gpt-6.3-astra", true)]
    [InlineData("pi", "opencode-go/deepseek-v4.1-flash", true)]
    [InlineData("openai", "gpt-5.4", true)]
    [InlineData("openai", "GPT-5.4-mini", true)]
    [InlineData("openai", "o1", true)]
    [InlineData("openai", "o3-mini", true)]
    [InlineData("openai", "o4-mini", true)]
    [InlineData("openai", "gpt-4o", false)]
    [InlineData("gemini", "gemini-2.5-pro", false)]
    [InlineData("openrouter", "google/gemini-2.5-flash", false)]
    [InlineData("local", "llama3.2:latest", false)]
    [InlineData("unknown-provider", "anything", false)]
    [InlineData("", "", true)]
    public void SupportsEffortSelection_matches_backend_capability_rules(
        string provider,
        string model,
        bool expected)
    {
        Assert.Equal(expected, LlmProviderCatalog.SupportsEffortSelection(provider, model));
    }

    [Theory]
    [InlineData("omp", "gemini-4-neon-low", true)]
    [InlineData("omp", "opencode-go/deepseek-v4.1-flash", true)]
    public void SupportsEffortSelection_normalizes_legacy_omp_to_pi(
        string provider,
        string model,
        bool expected)
    {
        Assert.Equal(expected, LlmProviderCatalog.SupportsEffortSelection(provider, model));
    }

    [Theory]
    [InlineData("gpt-5.4", true)]
    [InlineData("gpt-4o", false)]
    [InlineData("o3-mini", true)]
    [InlineData("", false)]
    public void IsOpenAiReasoningEffortModel_matches_reasoning_prefixes(string model, bool expected)
    {
        Assert.Equal(expected, LlmProviderCatalog.IsOpenAiReasoningEffortModel(model));
    }
}
