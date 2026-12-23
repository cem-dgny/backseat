namespace Backseat.Core.Llm;

public sealed record DiscoveredLlmModel(
    string Provider,
    string Id,
    string Label,
    long? ContextWindowTokens = null,
    IReadOnlyList<string>? ThinkingEfforts = null);

public sealed record LlmModelDiscoverySnapshot(
    string Provider,
    IReadOnlyList<DiscoveredLlmModel> Models,
    DateTimeOffset FetchedAt,
    bool FromCache,
    bool Stale,
    string? Error);

public interface ILlmModelDiscoveryService
{
    /// <summary>
    /// Returns the last successfully discovered model list for the provider from
    /// memory without spawning a process, or <c>null</c> when nothing is cached.
    /// </summary>
    LlmModelDiscoverySnapshot? GetCached(string providerKey);

    /// <summary>
    /// Returns a fresh cached snapshot when within TTL, or runs a single-flight
    /// discovery probe for the provider. <paramref name="forceRefresh"/> bypasses
    /// the TTL cache. Expected CLI failures are returned as a snapshot with
    /// <see cref="LlmModelDiscoverySnapshot.Error"/> (and stale cached models when
    /// present) instead of throwing.
    /// </summary>
    Task<LlmModelDiscoverySnapshot> RefreshAsync(
        string providerKey,
        bool forceRefresh = false,
        CancellationToken ct = default);

    event EventHandler<LlmModelDiscoverySnapshot>? ModelsChanged;
}
