namespace Backseat.Core.Contracts;

public sealed record PttEvent(PttMode Mode, PttAction Action, double Timestamp, bool ForceTapMode = false);

public sealed record ActionEvent(HotkeyActionKind Action, double Timestamp);

public sealed record CapturedImage(
    byte[] Data,
    string Mime,
    ulong DHash,
    double CapturedAt,
    int Width,
    int Height);

public sealed record CopilotRequest(
    string Transcript,
    PttMode Mode,
    IReadOnlyList<CapturedImage> Images,
    IReadOnlyList<string> ClipboardItems,
    string ExtraContext);

/// <summary>
/// Request to replay a failed chat turn with its original prompt and attachments.
/// For a turn still held in memory the orchestrator replays its captured payload;
/// for a restored history turn the prompt and any explicit attachments are used.
/// </summary>
public sealed record RetryTurnRequest
{
    public string TurnId { get; init; } = "";

    public string Prompt { get; init; } = "";

    public PttMode Mode { get; init; } = PttMode.Vision;

    public IReadOnlyList<AttachmentSummary> Attachments { get; init; } = [];

    public IReadOnlyList<string> ClipboardItems { get; init; } = [];

    public IReadOnlyList<CapturedImage> Images { get; init; } = [];

    public bool SpeakReply { get; init; } = true;
}

public sealed record CompactResult(string Outcome, string Error = "", bool Prewarmed = false);

public sealed record SpeechPcm(float[] Samples, int SampleRate, bool ApplyTtsVolume = true);
