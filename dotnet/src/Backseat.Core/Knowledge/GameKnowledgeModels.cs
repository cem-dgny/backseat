namespace Backseat.Core.Knowledge;

/// <summary>
/// Coarse classification of a game knowledge lookup so callers and tools can
/// pick a deterministic lookup cascade.
/// </summary>
public enum GameKnowledgeKind
{
    Unknown,
    Item,
    SkillGem,
    Boss,
    Mechanic,
    General,
}

/// <summary>
/// Request for a single structured game knowledge lookup.
/// </summary>
public sealed record GameKnowledgeRequest(
    string Query,
    string GameId = "poe2",
    GameKnowledgeKind KindHint = GameKnowledgeKind.Unknown,
    bool IncludeIcon = true);

/// <summary>
/// Sanitized, structured knowledge entry returned by an <see cref="IGameKnowledgeTool"/>.
/// </summary>
public sealed record GameKnowledgeEntry(
    string Title,
    GameKnowledgeKind Kind,
    string Summary,
    IReadOnlyList<string> KeyFacts,
    Uri? SourceUri,
    string? IconFileTitle,
    string? CachedIconPath,
    DateTimeOffset FetchedAt,
    bool FromCache);

/// <summary>
/// Outcome of a game knowledge lookup. Failures are reported through
/// <see cref="Error"/> with <see cref="Found"/> set to false rather than thrown.
/// </summary>
public sealed record GameKnowledgeResult(
    bool Found,
    GameKnowledgeEntry? Entry,
    IReadOnlyList<GameKnowledgeEntry> RelatedEntries,
    string? PromptBlock,
    string? Error,
    bool FromCache)
{
    public static GameKnowledgeResult NotFound(string? error = null) =>
        new(false, null, [], null, error, false);
}

/// <summary>
/// Offline-friendly structured knowledge lookup contract for game profiles.
/// </summary>
public interface IGameKnowledgeTool
{
    string GameId { get; }

    bool CanAnswer(string? userText, out string extractedQuery, out GameKnowledgeKind kindHint);

    Task<GameKnowledgeResult> LookupAsync(GameKnowledgeRequest request, CancellationToken ct = default);

    Task<GameKnowledgeResult> TryLookupFromQuestionAsync(
        string? userText,
        bool includeIcon = true,
        CancellationToken ct = default);
}
