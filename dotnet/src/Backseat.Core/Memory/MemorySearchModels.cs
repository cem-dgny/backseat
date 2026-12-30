namespace Backseat.Core.Memory;

/// <summary>
/// Restricts a memory search to all Markdown files, journals only, or saved
/// notes and topic notes only.
/// </summary>
public enum MemorySearchScope
{
    All = 0,

    JournalsOnly = 1,

    NotesOnly = 2,
}

/// <summary>
/// Filter options for the FTS5-backed memory recall index.
/// </summary>
public sealed record MemorySearchFilter(
    DateOnly? FromDate = null,
    DateOnly? ToDate = null,
    MemorySearchScope Scope = MemorySearchScope.All,
    int MaxResults = 20);

/// <summary>
/// Sanitized historical memory hit surfaced to the model or UI.
/// </summary>
public sealed record MemoryRecallHit(
    string RelPath,
    string SourceLabel,
    string SourceKind,
    DateOnly? EntryDate,
    int LineNumber,
    string Snippet,
    double Score);

/// <summary>
/// Result of a per-turn memory recall pass. <see cref="PromptBlock"/> is empty
/// when no candidate clears the relevance floor or no meaningful query tokens
/// remain.
/// </summary>
public sealed record MemoryRecallResult(
    IReadOnlyList<MemoryRecallHit> Hits,
    string PromptBlock,
    bool IndexRebuilt);
