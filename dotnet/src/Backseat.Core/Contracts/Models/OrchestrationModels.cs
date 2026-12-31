namespace Backseat.Core.Contracts;

public sealed record CopilotOrchestratorSnapshot
{
    public string ActiveProfileKey { get; init; } = "poe2";

    public UiState State { get; init; } = UiState.Starting;

    public int TurnCount { get; init; }

    public int MaxTurns { get; init; } = 20;

    public bool TurnInProgress { get; init; }

    public bool CompactionRunning { get; init; }

    public bool Closed { get; init; }

    public bool IsMicMuted { get; init; }

    public bool IsOpenMicActive { get; init; }
}

public sealed record GearSaveResult
{
    public bool Saved { get; init; }

    public string Slot { get; init; } = "";

    public string ItemName { get; init; } = "";

    public bool Replaced { get; init; }

    public string Error { get; init; } = "";
}
