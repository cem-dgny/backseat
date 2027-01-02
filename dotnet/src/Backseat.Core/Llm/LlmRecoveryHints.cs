namespace Backseat.Core.Llm;

/// <summary>
/// Provider-aware recovery copy for LLM failures. Never assumes <c>agy</c>
/// when the active provider is another backend or unknown.
/// </summary>
public static class LlmRecoveryHints
{
    public const string GenericTurnFailure =
        "Check your AI provider sign-in or retry your question.";

    public const string GenericReloadFailure =
        "Check your AI provider sign-in, then retry or reset the session.";

    public const string GenericStartupFailure =
        "Check CUDA drivers, audio devices, and your AI provider sign-in.";

    public static string ForTurnFailure(string? provider)
    {
        string key = NormalizeProvider(provider);
        return key switch
        {
            LlmProviderCatalog.Codex => "Check Codex sign-in or retry your question.",
            LlmProviderCatalog.Claude => "Check Claude sign-in or retry your question.",
            LlmProviderCatalog.Agy => "Check agy sign-in or retry your question.",
            LlmProviderCatalog.Pi => "Check pi sign-in or retry your question.",
            LlmProviderCatalog.Gemini =>
                "Check your Gemini API key in Settings -> AI & Model, then retry your question.",
            LlmProviderCatalog.OpenAi =>
                "Check your OpenAI API key in Settings -> AI & Model, then retry your question.",
            LlmProviderCatalog.OpenRouter =>
                "Check your OpenRouter API key in Settings -> AI & Model, then retry your question.",
            LlmProviderCatalog.Local =>
                "Start Ollama or LM Studio and check your Local server URL in Settings -> AI & Model, then retry.",
            _ => GenericTurnFailure,
        };
    }

    public static string ForReloadFailure(string? provider)
    {
        string key = NormalizeProvider(provider);
        return key switch
        {
            LlmProviderCatalog.Codex =>
                "Check Codex sign-in, then retry or reset the session.",
            LlmProviderCatalog.Claude =>
                "Check Claude sign-in, then retry or reset the session.",
            LlmProviderCatalog.Agy =>
                "Check agy sign-in, then retry or reset the session.",
            LlmProviderCatalog.Pi =>
                "Check pi sign-in, then retry or reset the session.",
            LlmProviderCatalog.Gemini =>
                "Check your Gemini API key in Settings -> AI & Model, then retry or reset the session.",
            LlmProviderCatalog.OpenAi =>
                "Check your OpenAI API key in Settings -> AI & Model, then retry or reset the session.",
            LlmProviderCatalog.OpenRouter =>
                "Check your OpenRouter API key in Settings -> AI & Model, then retry or reset the session.",
            LlmProviderCatalog.Local =>
                "Start Ollama or LM Studio and check your Local server URL in Settings -> AI & Model, then retry.",
            _ => GenericReloadFailure,
        };
    }

    public static string ForStartupFailure(string? provider)
    {
        string key = NormalizeProvider(provider);
        return key switch
        {
            LlmProviderCatalog.Codex =>
                "Check CUDA drivers, audio devices, and Codex sign-in.",
            LlmProviderCatalog.Claude =>
                "Check CUDA drivers, audio devices, and Claude sign-in.",
            LlmProviderCatalog.Agy =>
                "Check CUDA drivers, audio devices, and agy sign-in.",
            LlmProviderCatalog.Pi =>
                "Check CUDA drivers, audio devices, and pi sign-in.",
            LlmProviderCatalog.Gemini =>
                "Check CUDA drivers, audio devices, and your Gemini API key in Settings -> AI & Model.",
            LlmProviderCatalog.OpenAi =>
                "Check CUDA drivers, audio devices, and your OpenAI API key in Settings -> AI & Model.",
            LlmProviderCatalog.OpenRouter =>
                "Check CUDA drivers, audio devices, and your OpenRouter API key in Settings -> AI & Model.",
            LlmProviderCatalog.Local =>
                "Check CUDA drivers, audio devices, and that Ollama or LM Studio is running.",
            _ => GenericStartupFailure,
        };
    }

    private static string NormalizeProvider(string? provider)
    {
        string raw = (provider ?? string.Empty).Trim().ToLowerInvariant();
        if (raw.Length == 0)
        {
            return string.Empty;
        }

        if (raw == "gemini_api")
        {
            return LlmProviderCatalog.Gemini;
        }

        string normalized = LlmProviderCatalog.NormalizeKey(raw);
        return LlmProviderCatalog.IsKnown(normalized) ? normalized : string.Empty;
    }
}
