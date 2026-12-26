using Backseat.Core.Contracts;

namespace Backseat.Core.Memory;

public sealed record SoulUpdateRequest
{
    public string? Tone { get; init; }

    public string? ReplyLength { get; init; }

    public string? SpoilerGuard { get; init; }

    public IReadOnlyList<string>? AddFocusAreas { get; init; }

    public IReadOnlyList<string>? RemoveFocusAreas { get; init; }

    public string? AddCustomInstruction { get; init; }

    public string? RemoveCustomInstruction { get; init; }

    public string? SetCustomInstructions { get; init; }

    public string? Reason { get; init; }
}

public sealed record SoulRevision(
    int Rev,
    string PreviousContent,
    string NewContent,
    string Summary,
    MemoryOrigin Origin,
    string? TurnId,
    int? Undoes,
    bool Undone,
    DateTimeOffset CreatedAtUtc);

public sealed record SoulUpdateResult(
    int SoulRev,
    bool NoOp,
    string Summary,
    SoulStyleState State,
    SoulDocument Document,
    ChangeSummary? Change);

public sealed record SoulUpdateEvent(
    SoulDocument Document,
    ChangeSummary Change,
    string? TurnId);
