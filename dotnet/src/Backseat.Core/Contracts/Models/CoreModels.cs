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

public sealed record CompactResult(string Outcome, string Error = "", bool Prewarmed = false);

public sealed record SpeechPcm(float[] Samples, int SampleRate);
