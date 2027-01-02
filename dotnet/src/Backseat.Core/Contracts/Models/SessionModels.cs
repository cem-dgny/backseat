namespace Backseat.Core.Contracts;

public static class ChatSessionLimits
{
    public const int MaxSessionsPerProfile = 50;
    public const int MaxRestoredTurns = 50;
    public const int MaxTitleLength = 80;
    public const int MaxSnippetLength = 120;
    public const int FormatVersion = 1;
}

public sealed record ChatSessionMetaRecord
{
    public string Id { get; init; } = "";
    public string Profile { get; init; } = "";
    public string CreatedAt { get; init; } = "";
    public string UpdatedAt { get; init; } = "";
    public string Title { get; init; } = "";
    public string Model { get; init; } = "";
    public bool Closed { get; init; }
}

public sealed record ChatSessionAttachmentRecord
{
    public string Kind { get; init; } = "image";
    public string Label { get; init; } = "";
    public string Detail { get; init; } = "";
}

public sealed record ChatSessionTurnRecord
{
    public string TurnId { get; init; } = "";
    public string Question { get; init; } = "";
    public string Answer { get; init; } = "";
    public string Mode { get; init; } = "vision";
    public string CaptureMode { get; init; } = "";
    public string Status { get; init; } = "done";
    public string Model { get; init; } = "";
    public string CreatedAt { get; init; } = "";
    public int? TtftMs { get; init; }
    public int? TotalMs { get; init; }
    public IReadOnlyList<ChatSessionAttachmentRecord> Attachments { get; init; } = [];

    public Trade2SearchOffer? Trade2Search { get; init; }

    public WikiKnowledgeCardInfo? WikiKnowledge { get; init; }
}

public sealed record ChatSessionCompactionRecord
{
    public string Id { get; init; } = "";
    public string Summary { get; init; } = "";
    public string CreatedAt { get; init; } = "";
    public int TurnsCompacted { get; init; }

    /// <summary>
    /// Divider kind persisted as optional JSON property <c>divider_kind</c>.
    /// Missing values in legacy session files default to <c>compaction</c>.
    /// </summary>
    public string Kind { get; init; } = CompactionMarker.CompactionKind;

    /// <summary>Optional human-readable divider label persisted as <c>label</c>.</summary>
    public string Label { get; init; } = "";
}

public abstract record ChatSessionEntry;

public sealed record ChatSessionTurnEntry(ChatSessionTurnRecord Turn) : ChatSessionEntry;

public sealed record ChatSessionCompactionEntry(ChatSessionCompactionRecord Compaction) : ChatSessionEntry;

public sealed record ChatSessionRecord
{
    public ChatSessionMetaRecord Meta { get; init; } = new();
    public IReadOnlyList<ChatSessionEntry> Entries { get; init; } = [];

    public IReadOnlyList<ChatSessionTurnRecord> Turns =>
        Entries.OfType<ChatSessionTurnEntry>().Select(entry => entry.Turn).ToArray();

    public IReadOnlyList<ChatSessionCompactionRecord> Compactions =>
        Entries.OfType<ChatSessionCompactionEntry>().Select(entry => entry.Compaction).ToArray();

    public int TurnCount => Entries.Count(entry => entry is ChatSessionTurnEntry);
}

public sealed record ChatSessionSummary
{
    public string Id { get; init; } = "";
    public string Profile { get; init; } = "";
    public string Title { get; init; } = "";
    public string CreatedAt { get; init; } = "";
    public string UpdatedAt { get; init; } = "";
    public int TurnCount { get; init; }
    public string Model { get; init; } = "";
    public bool IsActive { get; init; }
    public string? MatchedSnippet { get; init; }
}
