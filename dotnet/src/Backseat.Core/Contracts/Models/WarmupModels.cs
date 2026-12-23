namespace Backseat.Core.Contracts;

public enum WarmupStepState
{
    Waiting,
    Running,
    Done,
    Failed,
}

public sealed record WarmupStepInfo
{
    public string Id { get; init; } = "";
    public string Label { get; init; } = "";
    public string Detail { get; init; } = "";
    public WarmupStepState State { get; init; } = WarmupStepState.Waiting;
    public double? ProgressPercent { get; init; }
}

public sealed record WarmupProgress
{
    public IReadOnlyList<WarmupStepInfo> Steps { get; init; } = [];
}

public static class WarmupStepIds
{
    public const string Cuda = "cuda";
    public const string ClientLog = "client_log";
    public const string Whisper = "whisper";
    public const string Kokoro = "kokoro";
    public const string Agy = "agy";
}
