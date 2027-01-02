using Backseat.Core.Llm;
using Xunit;

namespace Backseat.Core.Tests.Llm;

public sealed class LlmRecoveryHintsTests
{
    [Theory]
    [InlineData("codex", "Check Codex sign-in or retry your question.", "Codex")]
    [InlineData("claude", "Check Claude sign-in or retry your question.", "Claude")]
    [InlineData("agy", "Check agy sign-in or retry your question.", "agy")]
    [InlineData("gemini_api", "Check your Gemini API key in Settings -> AI & Model, then retry your question.", "Gemini")]
    [InlineData("local", "Start Ollama or LM Studio and check your Local server URL in Settings -> AI & Model, then retry.", "Ollama")]
    [InlineData("pi", "Check pi sign-in or retry your question.", "pi")]
    public void ForTurnFailure_is_provider_aware(
        string provider,
        string expected,
        string expectedMarker)
    {
        string hint = LlmRecoveryHints.ForTurnFailure(provider);

        Assert.Equal(expected, hint);
        Assert.Contains(expectedMarker, hint, StringComparison.Ordinal);
        if (!string.Equals(provider, "agy", StringComparison.Ordinal))
        {
            Assert.DoesNotContain("agy", hint, StringComparison.OrdinalIgnoreCase);
        }
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("unknown-provider")]
    public void ForTurnFailure_falls_back_to_a_generic_hint_without_agy(string? provider)
    {
        string hint = LlmRecoveryHints.ForTurnFailure(provider);

        Assert.Equal(LlmRecoveryHints.GenericTurnFailure, hint);
        Assert.DoesNotContain("agy", hint, StringComparison.OrdinalIgnoreCase);
    }

    [Theory]
    [InlineData("codex", "Codex")]
    [InlineData("claude", "Claude")]
    [InlineData("gemini_api", "Gemini")]
    [InlineData("local", "Ollama")]
    public void Reload_and_startup_hints_never_fall_back_to_agy(string provider, string expectedMarker)
    {
        string reload = LlmRecoveryHints.ForReloadFailure(provider);
        string startup = LlmRecoveryHints.ForStartupFailure(provider);

        Assert.Contains(expectedMarker, reload, StringComparison.Ordinal);
        Assert.Contains(expectedMarker, startup, StringComparison.Ordinal);
        Assert.DoesNotContain("agy", reload, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("agy", startup, StringComparison.OrdinalIgnoreCase);
    }
}
