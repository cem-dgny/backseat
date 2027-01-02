namespace Backseat.Core.Llm;

public enum LlmProviderKind
{
    Cli,
    HttpApi,
    Local,
}

public enum LlmProviderId
{
    Agy,
    Claude,
    Codex,
    Pi,
    Gemini,
    OpenAi,
    OpenRouter,
    Local,
}

public sealed record LlmModelOption(string Value, string Label)
{
    public override string ToString() => Label;
}

public sealed record LlmProviderProfile(
    LlmProviderId Id,
    string Key,
    string DisplayName,
    string BinaryName,
    string DefaultModel,
    IReadOnlyList<LlmModelOption> Models,
    LlmProviderKind Kind = LlmProviderKind.Cli,
    bool RequiresApiKey = false,
    string BaseEndpoint = "");

public static class LlmProviderCatalog
{
    public const string DefaultProviderKey = "agy";
    public const string Agy = "agy";
    public const string Claude = "claude";
    public const string Codex = "codex";
    public const string Pi = "pi";
    public const string Gemini = "gemini";
    public const string OpenAi = "openai";
    public const string OpenRouter = "openrouter";
    public const string Local = "local";
    public const string LegacyOmp = "omp";
    public const string ProviderListText =
        "agy, claude, codex, pi, gemini, openai, openrouter, local";
    public const string AgyDefaultModel = "gemini-4-neon-low";
    public const string ClaudeDefaultModel = "sonnet";
    public const string CodexDefaultModel = "";
    public const string PiDefaultModel = "opencode-go/deepseek-v4.1-flash";
    public const string GeminiDefaultModel = "gemini-2.5-flash";
    public const string OpenAiDefaultModel = "gpt-5.4-mini";
    public const string OpenRouterDefaultModel = "google/gemini-2.5-flash";
    public const string LocalDefaultModel = "";
    public const string GeminiBaseEndpoint = "https://generativelanguage.googleapis.com/v1beta";
    public const string OpenAiBaseEndpoint = "https://api.openai.com/v1";
    public const string OpenRouterBaseEndpoint = "https://openrouter.ai/api/v1";
    public const string LocalDefaultBaseEndpoint = "http://localhost:11434/v1";
    public const string LocalStudioBaseEndpoint = "http://localhost:1234/v1";
    public const string OpenRouterReferer = "https://github.com/cem-dgny/backseat";
    public const string OpenRouterTitle = "Backseat";
    public const string EffortChoices = "none, low, medium, high, xhigh, max";

    public static IReadOnlyList<LlmProviderProfile> Providers { get; } =
    [
        new LlmProviderProfile(
            LlmProviderId.Agy,
            Agy,
            "Antigravity (agy)",
            "agy",
            AgyDefaultModel,
            [
                new LlmModelOption("gemini-4-neon-low", "Gemini Neon (Low)"),
                new LlmModelOption("gemini-4-neon-medium", "Gemini Neon (Medium)"),
                new LlmModelOption("gemini-4-neon-high", "Gemini Neon (High)"),
                new LlmModelOption("gemini-4-neon-xhigh", "Gemini Neon (XHigh)"),
                new LlmModelOption("gemini-4-hydrogen-low", "Gemini Hydrogen (Low)"),
                new LlmModelOption("gemini-4-hydrogen-medium", "Gemini Hydrogen (Medium)"),
                new LlmModelOption("gemini-4-hydrogen-high", "Gemini Hydrogen (High)"),
                new LlmModelOption("gemini-4-hydrogen-xhigh", "Gemini Hydrogen (XHigh)"),
                new LlmModelOption("gemini-4-carbon-low", "Gemini Carbon (Low)"),
                new LlmModelOption("gemini-4-carbon-medium", "Gemini Carbon (Medium)"),
                new LlmModelOption("gemini-4-carbon-high", "Gemini Carbon (High)"),
                new LlmModelOption("gemini-helium-low", "Gemini Helium (Low)"),
                new LlmModelOption("gemini-helium-medium", "Gemini Helium (Medium)"),
                new LlmModelOption("gemini-helium-high", "Gemini Helium (High)"),
                new LlmModelOption("gemini-helium-xhigh", "Gemini Helium (XHigh)"),
                new LlmModelOption("gemini-pro-orchestrator-neon", "Orchestrator (Neon)"),
                new LlmModelOption("gemini-pro-orchestrator", "Orchestrator (Carbon)"),
                new LlmModelOption("claude-sonnet-5-5-low", "Claude Sonnet 5.5 (Low)"),
                new LlmModelOption("claude-sonnet-5-5-medium", "Claude Sonnet 5.5 (Medium)"),
                new LlmModelOption("claude-sonnet-5-5-high", "Claude Sonnet 5.5 (High)"),
                new LlmModelOption("claude-opus-5-5-low", "Claude Opus 5.5 (Low)"),
                new LlmModelOption("claude-opus-5-5-medium", "Claude Opus 5.5 (Medium)"),
                new LlmModelOption("claude-opus-5-5-high", "Claude Opus 5.5 (High)"),
            ]),
        new LlmProviderProfile(
            LlmProviderId.Claude,
            Claude,
            "Claude Code (claude)",
            "claude",
            ClaudeDefaultModel,
            [
                new LlmModelOption("sonnet", "Sonnet (latest)"),
                new LlmModelOption("opus", "Opus (latest)"),
                new LlmModelOption("fable", "Fable (latest)"),
            ]),
        new LlmProviderProfile(
            LlmProviderId.Codex,
            Codex,
            "Codex CLI (codex)",
            "codex",
            CodexDefaultModel,
            [
                new LlmModelOption("gpt-6.3-astra", "GPT-6.3 Astra"),
                new LlmModelOption("gpt-6-luna", "GPT-6 Luna"),
                new LlmModelOption("gpt-5.6-luna", "GPT-5.6 Luna"),
            ]),
        new LlmProviderProfile(
            LlmProviderId.Pi,
            Pi,
            "pi",
            "pi",
            PiDefaultModel,
            [
                new LlmModelOption("opencode-go/deepseek-v4.1-flash", "DeepSeek V4.1 Flash"),
                new LlmModelOption("opencode-go/glm-5.4", "GLM-5.4"),
                new LlmModelOption("opencode-go/kimi-k3", "Kimi K3"),
                new LlmModelOption("opencode-go/gemini-4-argon", "Gemini 4 Argon"),
                new LlmModelOption("opencode-go/claude-haiku-5-5", "Claude Haiku 5.5"),
                new LlmModelOption("opencode-go/gpt-6-luna", "GPT-6 Luna"),
            ]),
        new LlmProviderProfile(
            LlmProviderId.Gemini,
            Gemini,
            "Google Gemini (API Key)",
            "",
            GeminiDefaultModel,
            [
                new LlmModelOption("gemini-2.5-flash", "Gemini 2.5 Flash"),
                new LlmModelOption("gemini-2.5-pro", "Gemini 2.5 Pro"),
                new LlmModelOption("gemini-2.5-flash-lite", "Gemini 2.5 Flash-Lite"),
            ],
            LlmProviderKind.HttpApi,
            RequiresApiKey: true,
            BaseEndpoint: GeminiBaseEndpoint),
        new LlmProviderProfile(
            LlmProviderId.OpenAi,
            OpenAi,
            "OpenAI (API Key)",
            "",
            OpenAiDefaultModel,
            [
                new LlmModelOption("gpt-5.4-mini", "GPT-5.4 Mini"),
                new LlmModelOption("gpt-5.4", "GPT-5.4"),
                new LlmModelOption("gpt-4o-mini", "GPT-4o Mini"),
                new LlmModelOption("gpt-4o", "GPT-4o"),
            ],
            LlmProviderKind.HttpApi,
            RequiresApiKey: true,
            BaseEndpoint: OpenAiBaseEndpoint),
        new LlmProviderProfile(
            LlmProviderId.OpenRouter,
            OpenRouter,
            "OpenRouter (API Key)",
            "",
            OpenRouterDefaultModel,
            [
                new LlmModelOption("google/gemini-2.5-flash", "Gemini 2.5 Flash (OpenRouter)"),
                new LlmModelOption("openai/gpt-5.4-mini", "GPT-5.4 Mini (OpenRouter)"),
                new LlmModelOption("anthropic/claude-sonnet-4.5", "Claude Sonnet 4.5 (OpenRouter)"),
            ],
            LlmProviderKind.HttpApi,
            RequiresApiKey: true,
            BaseEndpoint: OpenRouterBaseEndpoint),
        new LlmProviderProfile(
            LlmProviderId.Local,
            Local,
            "Local LLM (Ollama / LM Studio)",
            "",
            LocalDefaultModel,
            [],
            LlmProviderKind.Local,
            RequiresApiKey: false,
            BaseEndpoint: LocalDefaultBaseEndpoint),
    ];

    public static IReadOnlyList<LlmProviderProfile> CliProviders { get; } =
        [.. Providers.Where(static profile => profile.Kind == LlmProviderKind.Cli)];

    public static IReadOnlyList<LlmProviderProfile> HttpApiProviders { get; } =
        [.. Providers.Where(static profile => profile.Kind == LlmProviderKind.HttpApi)];

    public static bool IsKnown(string? raw)
    {
        return TryGetProfile(raw, out _);
    }

    public static bool IsHttpApiProvider(string? raw)
    {
        return TryGetProfile(raw, out LlmProviderProfile? profile)
            && profile.Kind == LlmProviderKind.HttpApi;
    }

    public static bool IsCliProvider(string? raw)
    {
        return TryGetProfile(raw, out LlmProviderProfile? profile)
            && profile.Kind == LlmProviderKind.Cli;
    }

    public static LlmProviderKind GetProviderKind(string? raw)
    {
        return ProfileFor(raw).Kind;
    }

    public static bool RequiresApiKeyFor(string? raw)
    {
        return TryGetProfile(raw, out LlmProviderProfile? profile) && profile.RequiresApiKey;
    }

    public static bool IsLocalProvider(string? raw)
    {
        return TryGetProfile(raw, out LlmProviderProfile? profile)
            && profile.Kind == LlmProviderKind.Local;
    }

    public static bool IsApiKeyOptionalFor(string? raw)
    {
        return TryGetProfile(raw, out LlmProviderProfile? profile) && !profile.RequiresApiKey;
    }

    public static string NormalizeKey(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw))
        {
            return DefaultProviderKey;
        }

        string normalized = raw.Trim().ToLowerInvariant();
        if (string.Equals(normalized, LegacyOmp, StringComparison.Ordinal))
        {
            return Pi;
        }

        return normalized;
    }

    public static LlmProviderId ParseId(string? raw) => ProfileFor(raw).Id;

    public static LlmProviderProfile ProfileFor(string? providerKey)
    {
        string key = NormalizeKey(providerKey);
        foreach (LlmProviderProfile profile in Providers)
        {
            if (string.Equals(profile.Key, key, StringComparison.Ordinal))
            {
                return profile;
            }
        }

        throw UnknownProvider(providerKey, key);
    }

    public static IReadOnlyList<LlmModelOption> ModelsFor(string? providerKey)
        => ProfileFor(providerKey).Models;

    public static string DefaultModelFor(string? providerKey)
        => ProfileFor(providerKey).DefaultModel;

    public static string BaseEndpointFor(string? providerKey)
        => ProfileFor(providerKey).BaseEndpoint;

    public static string LabelForProvider(string? providerKey)
        => ProfileFor(providerKey).DisplayName;

    public static string LabelForModel(string? providerKey, string? model)
    {
        string id = (model ?? string.Empty).Trim();
        foreach (LlmModelOption option in ProfileFor(providerKey).Models)
        {
            if (string.Equals(option.Value, id, StringComparison.Ordinal))
            {
                return option.Label;
            }
        }

        return id;
    }

    public static bool IsCuratedModel(string? providerKey, string? model)
    {
        string id = (model ?? string.Empty).Trim();
        if (id.Length == 0)
        {
            return false;
        }

        foreach (LlmModelOption option in ProfileFor(providerKey).Models)
        {
            if (string.Equals(option.Value, id, StringComparison.Ordinal))
            {
                return true;
            }
        }

        return false;
    }

    public static string ResolveModelAfterProviderSwitch(
        string? previousProviderKey,
        string? nextProviderKey,
        string? currentModel,
        bool keepCustomModel)
    {
        string model = (currentModel ?? string.Empty).Trim();
        string previous = NormalizeKey(previousProviderKey);
        string next = NormalizeKey(nextProviderKey);
        string nextDefault = DefaultModelFor(next);
        if (model.Length == 0)
        {
            return nextDefault;
        }

        if (IsCuratedModel(next, model))
        {
            return model;
        }

        bool leavingLocalForRemote = previous == Local && next != Local;
        if (keepCustomModel && !leavingLocalForRemote && !IsCuratedForAnyProvider(model))
        {
            return model;
        }

        return nextDefault;
    }

    public static string ResolveEffortAfterModelSwitch(
        string? providerKey,
        string? model,
        string? currentEffort)
    {
        string provider = NormalizeKey(providerKey);
        string effort = (currentEffort ?? string.Empty).Trim().ToLowerInvariant();
        if (provider == Agy && effort.Length > 0 && AgyCommand.HasEffortSuffix(model))
        {
            return string.Empty;
        }

        return effort;
    }

    /// <summary>
    /// Returns true when the selected provider/model accepts a separately chosen
    /// reasoning effort. Mirrors each backend's effort handling: agy accepts
    /// <c>--effort</c> unless the model already carries a built-in effort suffix,
    /// Claude Code, Codex CLI, and pi map the shared effort levels, OpenAI
    /// reasoning models accept <c>reasoning_effort</c>, and Local, Gemini API,
    /// and OpenRouter do not send effort fields.
    /// </summary>
    public static bool SupportsEffortSelection(string? providerKey, string? model)
    {
        string provider = NormalizeKey(providerKey);
        if (!TryGetProfile(provider, out _))
        {
            return false;
        }

        return provider switch
        {
            Agy => !AgyCommand.HasEffortSuffix(model),
            Claude or Codex or Pi => true,
            OpenAi => IsOpenAiReasoningEffortModel(model),
            _ => false,
        };
    }

    /// <summary>
    /// Returns true for OpenAI model IDs that accept a <c>reasoning_effort</c>
    /// field on chat completion requests.
    /// </summary>
    public static bool IsOpenAiReasoningEffortModel(string? model)
    {
        string normalized = (model ?? string.Empty).Trim().ToLowerInvariant();
        return normalized.StartsWith("gpt-5", StringComparison.Ordinal)
            || normalized.StartsWith("o1", StringComparison.Ordinal)
            || normalized.StartsWith("o3", StringComparison.Ordinal)
            || normalized.StartsWith("o4", StringComparison.Ordinal);
    }

    private static bool IsCuratedForAnyProvider(string model)
    {
        foreach (LlmProviderProfile profile in Providers)
        {
            foreach (LlmModelOption option in profile.Models)
            {
                if (string.Equals(option.Value, model, StringComparison.Ordinal))
                {
                    return true;
                }
            }
        }

        return false;
    }

    private static bool TryGetProfile(string? raw, out LlmProviderProfile profile)
    {
        if (string.IsNullOrWhiteSpace(raw))
        {
            profile = null!;
            return false;
        }

        string key = NormalizeKey(raw);
        foreach (LlmProviderProfile candidate in Providers)
        {
            if (string.Equals(candidate.Key, key, StringComparison.Ordinal))
            {
                profile = candidate;
                return true;
            }
        }

        profile = null!;
        return false;
    }

    private static ArgumentOutOfRangeException UnknownProvider(string? raw, string key)
        => new(nameof(raw), raw ?? string.Empty, $"Unknown LLM provider '{key}'");
}
