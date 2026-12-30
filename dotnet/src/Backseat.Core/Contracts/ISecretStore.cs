namespace Backseat.Core.Contracts;

/// <summary>
/// Well-known credential store keys for optional BYOK LLM providers. Keys are
/// non-secret identifiers; the secret values live only in the configured
/// <see cref="ISecretStore"/> implementation.
/// </summary>
public static class SecretKeys
{
    public const string GeminiApiKey = "backseat/llm/gemini";
    public const string OpenAiApiKey = "backseat/llm/openai";
    public const string OpenRouterApiKey = "backseat/llm/openrouter";
    public const string LocalApiKey = "backseat/llm/local";

    /// <summary>
    /// Maps a provider key from the LLM provider catalog to its secret store key.
    /// </summary>
    public static string ForLlmProvider(string providerKey) => providerKey?.Trim().ToLowerInvariant() switch
    {
        "gemini" => GeminiApiKey,
        "openai" => OpenAiApiKey,
        "openrouter" => OpenRouterApiKey,
        "local" => LocalApiKey,
        _ => throw new ArgumentOutOfRangeException(
            nameof(providerKey),
            providerKey,
            "No API key secret is defined for this LLM provider."),
    };
}

/// <summary>
/// Secret storage abstraction. Implementations must never write raw secrets to
/// logs, config files, state files, or exception messages.
/// </summary>
public interface ISecretStore
{
    /// <summary>
    /// True when secrets survive process restarts (Windows Credential Manager),
    /// false for test or ephemeral stores.
    /// </summary>
    bool IsPersistent { get; }

    /// <summary>
    /// Short user-facing description of where secrets are stored.
    /// </summary>
    string StoreDescription { get; }

    /// <summary>
    /// Returns true when a secret exists for <paramref name="key"/>.
    /// </summary>
    bool HasSecret(string key);

    /// <summary>
    /// Returns the stored secret for <paramref name="key"/>, or null when absent.
    /// </summary>
    string? GetSecret(string key);

    /// <summary>
    /// Stores or overwrites the secret for <paramref name="key"/>.
    /// </summary>
    void SetSecret(string key, string value);

    /// <summary>
    /// Deletes the secret for <paramref name="key"/>. Returns true when a secret
    /// was present and removed, false when nothing was stored.
    /// </summary>
    bool DeleteSecret(string key);

    /// <summary>
    /// Returns the entries from <paramref name="candidateKeys"/> that currently
    /// have a stored secret, preserving candidate order and skipping duplicates.
    /// </summary>
    IReadOnlyList<string> ListKnownPresentKeys(IEnumerable<string> candidateKeys);
}
