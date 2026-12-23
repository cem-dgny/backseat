namespace Backseat.Core.Guides;

/// <summary>Best live match for the active profile's build guide stages.</summary>
public sealed record ActiveBuildStageInfo
{
    public string StageId { get; init; } = "";

    public string StageTitle { get; init; } = "";

    /// <summary>"act1", "act2", "act3", "cruel", or "endgame".</summary>
    public string Bucket { get; init; } = "";

    /// <summary>Example: "Act 2 · Area 21" (middle dot, never U+2014).</summary>
    public string MatchReason { get; init; } = "";

    /// <summary>Up to 4 concise stage goal bullets, formatted "Label: Detail" or "Label".</summary>
    public IReadOnlyList<string> Highlights { get; init; } = [];

    /// <summary>Title of the next trackable stage in document order, or empty.</summary>
    public string NextMilestone { get; init; } = "";
}
