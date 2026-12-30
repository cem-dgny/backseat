namespace Backseat.Core.Contracts;

public sealed record ProfileTemplate
{
    public string Id { get; init; } = "";

    public string Label { get; init; } = "";

    public string Description { get; init; } = "";

    public string DefaultDisplayName { get; init; } = "";

    public string DefaultKey { get; init; } = "";

    public string MemorySchema { get; init; } = "generic";

    public string WhisperPrompt { get; init; } = "";

    public string StarterPrompt { get; init; } = "";

    /// <summary>
    /// Optional per-game coaching focus presets. Empty means the game does not
    /// define coaching focus options and no Coaching focus chips are shown.
    /// </summary>
    public IReadOnlyList<string> CoachingFocusOptions { get; init; } = [];

    public override string ToString() => Label;
}

public sealed record ProfileRecord
{
    public string Key { get; init; } = "";

    public string DisplayName { get; init; } = "";

    public string MemorySchema { get; init; } = "generic";

    public string PromptFile { get; init; } = "";

    public string GearFile { get; init; } = "";

    public string PackId { get; init; } = "";

    public bool IsActive { get; init; }

    public string SchemaLabel => string.Equals(MemorySchema, "poe2", StringComparison.OrdinalIgnoreCase)
        ? "PoE2"
        : "Generic";
}

public sealed record ProfilePromptSnapshot
{
    public string Key { get; init; } = "";

    public string DisplayName { get; init; } = "";

    public string PromptFile { get; init; } = "";

    public string Content { get; init; } = "";
}

public sealed record ProfileCreateRequest
{
    public string DisplayName { get; init; } = "";

    public string Key { get; init; } = "";

    public string TemplateId { get; init; } = "general";

    /// <summary>Empty means use the template schema; otherwise "generic" or "poe2".</summary>
    public string MemorySchema { get; init; } = "";

    public string PromptContent { get; init; } = "";

    public string PackId { get; init; } = "";

    public bool Activate { get; init; }
}

public sealed record ProfileDuplicateRequest
{
    public string SourceKey { get; init; } = "";

    public string Key { get; init; } = "";

    public string DisplayName { get; init; } = "";

    public bool Activate { get; init; }
}

public sealed record ProfileUpdateRequest
{
    /// <summary>Null means leave unchanged; otherwise trimmed 1..60 char display name.</summary>
    public string? DisplayName { get; init; }

    /// <summary>Null means leave unchanged; otherwise full Markdown prompt text.</summary>
    public string? PromptContent { get; init; }
}

public sealed record ProfileDeleteResult
{
    public string DeletedKey { get; init; } = "";

    public string ActiveProfileKey { get; init; } = "";

    public bool PromptFileDeleted { get; init; }

    public int RemainingCount { get; init; }
}
