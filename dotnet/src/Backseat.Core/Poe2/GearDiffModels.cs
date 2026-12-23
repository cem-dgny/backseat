namespace Backseat.Core.Poe2;

public enum GearDiffDirection
{
    Neutral = 0,
    Up = 1,
    Down = 2,
}

public sealed record GearStatDelta
{
    public string Label { get; init; } = "";

    public double EquippedValue { get; init; }

    public double CandidateValue { get; init; }

    public string EquippedText { get; init; } = "";

    public string CandidateText { get; init; } = "";

    /// <summary>Signed delta text: "+24", "-12%", "0", "0%".</summary>
    public string DeltaText { get; init; } = "";

    public GearDiffDirection Direction { get; init; }
}

public sealed record GearComparisonResult
{
    /// <summary>Resolved compared slot, for example "Ring 1" or "Helm".</summary>
    public string Slot { get; init; } = "";

    public string CandidateName { get; init; } = "";

    public string CandidateBaseType { get; init; } = "";

    public string CandidateRarity { get; init; } = "";

    /// <summary>Null when the resolved slot is empty.</summary>
    public string? EquippedName { get; init; }

    public string? EquippedBaseType { get; init; }

    public string? EquippedRarity { get; init; }

    public string EquippedSlot { get; init; } = "";

    public int? CandidateItemLevel { get; init; }

    public int? EquippedItemLevel { get; init; }

    public IReadOnlyList<GearStatDelta> StatDeltas { get; init; } = [];

    public IReadOnlyList<string> AddedMods { get; init; } = [];

    public IReadOnlyList<string> RemovedMods { get; init; } = [];

    public bool HasEquipped => EquippedName is not null;

    public int UpgradeCount => StatDeltas.Count(delta => delta.Direction == GearDiffDirection.Up);

    public int DowngradeCount => StatDeltas.Count(delta => delta.Direction == GearDiffDirection.Down);
}
