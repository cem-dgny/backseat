using System.Text.Json.Nodes;
using Backseat.Core.Memory;

namespace Backseat.Core.Contracts;

public sealed record GearSlotInfo
{
    public string Slot { get; init; } = "";

    public string Group { get; init; } = "equipment";

    public bool Occupied { get; init; }

    public string Name { get; init; } = "";

    public string BaseType { get; init; } = "";

    public string ItemClass { get; init; } = "";

    public string Rarity { get; init; } = "";

    public string RawText { get; init; } = "";

    public IReadOnlyList<string> SummaryLines { get; init; } = [];
}

public sealed record CharacterInfoView
{
    public string Name { get; init; } = "";

    public string CharClass { get; init; } = "";

    public string Ascendancy { get; init; } = "";

    public int? Level { get; init; }

    public string League { get; init; } = "";

    public string Summary { get; init; } = "";

    public FactConfidence Confidence { get; init; } = FactConfidence.Observed;

    public string Source { get; init; } = "";

    public DateTimeOffset? UpdatedAtUtc { get; init; }
}

public sealed record SkillView
{
    public string Name { get; init; } = "";

    public string Kind { get; init; } = "active";

    public int? Level { get; init; }

    public IReadOnlyList<string> Supports { get; init; } = [];

    public int? WeaponSet { get; init; }

    public string Source { get; init; } = "";

    public string UpdatedAt { get; init; } = "";

    public DateTimeOffset? UpdatedAtUtc { get; init; }

    public FactConfidence Confidence { get; init; } = FactConfidence.Observed;

    public string DeviationReason { get; init; } = "";

    public string Note { get; init; } = "";

    public IntentOrigin IntentOrigin { get; init; } = IntentOrigin.Unspecified;
}

public sealed record PassiveNodeView
{
    public string Name { get; init; } = "";

    public int? WeaponSet { get; init; }

    public FactConfidence Confidence { get; init; } = FactConfidence.Observed;

    public string Source { get; init; } = "";

    public DateTimeOffset? UpdatedAtUtc { get; init; }

    public string DeviationReason { get; init; } = "";

    public string Note { get; init; } = "";

    public IntentOrigin IntentOrigin { get; init; } = IntentOrigin.Unspecified;
}

public sealed record PassivesView
{
    public IReadOnlyList<PassiveNodeView> Keystones { get; init; } = [];

    public IReadOnlyList<PassiveNodeView> Notables { get; init; } = [];

    public IReadOnlyList<PassiveNodeView> Ascendancy { get; init; } = [];

    public int? PointsTotal { get; init; }

    public string UpdatedAt { get; init; } = "";

    public DateTimeOffset? UpdatedAtUtc { get; init; }

    public FactConfidence Confidence { get; init; } = FactConfidence.Observed;

    public string Source { get; init; } = "";

    public string DeviationReason { get; init; } = "";

    public string Note { get; init; } = "";

    public IntentOrigin IntentOrigin { get; init; } = IntentOrigin.Unspecified;
}

public sealed record BuildDeviationView
{
    public string Target { get; init; } = "";

    public string TargetKind { get; init; } = "skill";

    public string Reason { get; init; } = "";

    public IntentOrigin IntentOrigin { get; init; } = IntentOrigin.Unspecified;

    public FactConfidence Confidence { get; init; } = FactConfidence.Observed;

    public DateTimeOffset? UpdatedAtUtc { get; init; }
}

public sealed record LoadoutEntryView
{
    public string Label { get; init; } = "";

    public string Value { get; init; } = "";

    public FactConfidence Confidence { get; init; } = FactConfidence.Observed;

    public string Source { get; init; } = "";

    public DateTimeOffset? UpdatedAtUtc { get; init; }

    public IntentOrigin IntentOrigin { get; init; } = IntentOrigin.Unspecified;

    public string DeviationReason { get; init; } = "";

    public string Note { get; init; } = "";
}

public sealed record GoalView
{
    public string Id { get; init; } = "";

    public string Text { get; init; } = "";

    public bool Done { get; init; }

    public string CreatedAt { get; init; } = "";
}

public sealed record NoteView
{
    public string Id { get; init; } = "";

    public string Text { get; init; } = "";

    public string CreatedAt { get; init; } = "";

    public string Kind { get; init; } = "note";

    public FactConfidence Confidence { get; init; } = FactConfidence.Observed;

    public string Source { get; init; } = "";

    public DateTimeOffset? UpdatedAtUtc { get; init; }

    public IntentOrigin IntentOrigin { get; init; } = IntentOrigin.Unspecified;

    public string DeviationReason { get; init; } = "";
}

public sealed record MemoryView
{
    public string Profile { get; init; } = "";

    public string SchemaKey { get; init; } = "generic";

    public int Rev { get; init; }

    public IReadOnlyList<string> Sections { get; init; } = [];

    public CharacterInfoView Character { get; init; } = new();

    public IReadOnlyList<SkillView> Skills { get; init; } = [];

    public PassivesView? Passives { get; init; }

    public IReadOnlyList<LoadoutEntryView> Loadout { get; init; } = [];

    public IReadOnlyList<GoalView> Goals { get; init; } = [];

    public IReadOnlyList<NoteView> Notes { get; init; } = [];

    public IReadOnlyList<string> PlayerProfile { get; init; } = [];

    public IReadOnlyList<MemoryFileEntry> MemoryFiles { get; init; } = [];

    public IReadOnlyList<MemoryFactLine> MemoryFacts { get; init; } = [];

    public IReadOnlyList<BuildDeviationView> Deviations { get; init; } = [];

    public string UpdatedAt { get; init; } = "";

    public UiErrorInfo? LoadError { get; init; }
}

public sealed record OpsRequest
{
    public IReadOnlyList<JsonObject> Ops { get; init; } = [];

    public string Reason { get; init; } = "";

    public bool Confirm { get; init; }

    public bool DryRun { get; init; }
}

public sealed record ChangeSummary
{
    public ChangeKind Kind { get; init; }

    public string Label { get; init; } = "";

    public int Rev { get; init; }

    public MemoryOrigin Origin { get; init; }

    public bool Undoable { get; init; } = true;

    public int? Undoes { get; init; }
}

public sealed record ApplyResult
{
    public int Rev { get; init; }

    public string Summary { get; init; } = "";

    public IReadOnlyList<ChangeSummary> Changes { get; init; } = [];

    public bool DryRun { get; init; }

    public bool NoOp { get; init; }
}

public sealed record TurnContext
{
    public string TurnId { get; init; } = "";

    public string ProfileKey { get; init; } = "";

    public PttMode Mode { get; init; } = PttMode.Vision;

    public IReadOnlyList<string> ClipboardItems { get; init; } = [];

    public int ImageCount { get; init; }

    public double StartedAt { get; init; }
}

public sealed record MemoryEvent
{
    public string ProfileKey { get; init; } = "";

    public int Rev { get; init; }

    public MemoryOrigin Origin { get; init; }

    public IReadOnlyList<ChangeSummary> Changes { get; init; } = [];

    public string? TurnId { get; init; }

    public string? SessionId { get; init; }

    public bool FromCurrentSession { get; init; }

    public IReadOnlySet<ChangeKind> Kinds { get; init; } = new HashSet<ChangeKind>();
}

public sealed record Handoff
{
    public string Profile { get; init; } = "";

    public string CreatedAt { get; init; } = "";

    public int TurnsSummarized { get; init; }

    public CompactionReason Reason { get; init; } = CompactionReason.Manual;

    public string Character { get; init; } = "";

    public IReadOnlyList<string> CurrentGoal { get; init; } = [];

    public IReadOnlyList<string> RecentDecisions { get; init; } = [];

    public IReadOnlyList<string> OpenQuestions { get; init; } = [];

    public IReadOnlyList<string> ActiveWarnings { get; init; } = [];

    public bool Stale { get; init; }
}

public sealed record HandoffInfo
{
    public string Profile { get; init; } = "";

    public string CreatedAt { get; init; } = "";

    public int TurnsSummarized { get; init; }

    public CompactionReason Reason { get; init; } = CompactionReason.Manual;

    public IReadOnlyList<string> CurrentGoal { get; init; } = [];

    public IReadOnlyList<string> RecentDecisions { get; init; } = [];

    public IReadOnlyList<string> OpenQuestions { get; init; } = [];

    public IReadOnlyList<string> ActiveWarnings { get; init; } = [];

    public bool Stale { get; init; }
}

public sealed record MemoryHistoryEntry
{
    public int Rev { get; init; }

    public string Ts { get; init; } = "";

    public MemoryOrigin Origin { get; init; }

    public string Summary { get; init; } = "";

    public IReadOnlyList<ChangeKind> Kinds { get; init; } = [];

    public IReadOnlyList<string> Files { get; init; } = [];

    public string Reason { get; init; } = "";

    public int? Undoes { get; init; }

    public bool Undone { get; init; }

    public bool Undoable { get; init; } = true;
}

public sealed record MemoryChangeInfo
{
    public ChangeKind Kind { get; init; }

    public string Label { get; init; } = "";

    public int Rev { get; init; }

    public MemoryOrigin Origin { get; init; }

    public bool Undoable { get; init; } = true;

    public bool Undone { get; init; }

    public int? Undoes { get; init; }
}
