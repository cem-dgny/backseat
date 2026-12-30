namespace Backseat.Core.Contracts;

public sealed record VoiceOption(string Id, string Label)
{
    public override string ToString() => Label;
}

public static class VoicePreviewDefaults
{
    public const string SampleText = "Backseat ready. Voice and audio check complete.";
    public const double MinSpeed = 0.5;
    public const double MaxSpeed = 2.0;
}

public sealed record VoicePreviewRequest(
    string Text,
    string Voice,
    double Speed,
    string? OutputDevice = null,
    string? Engine = null,
    double Volume = 1.0);

public sealed record VoicePreviewResult(
    bool Ok,
    bool Cancelled = false,
    string Error = "");

public enum PocketTtsDownloadState
{
    NotDownloaded,
    Downloading,
    Ready,
    Error,
}

public sealed record PocketTtsModelStatus(
    PocketTtsDownloadState State,
    bool CoreFilesPresent,
    long DownloadedBytes,
    long TotalCoreBytes,
    double ProgressFraction,
    IReadOnlyList<string> InstalledVoices,
    string ErrorMessage = "");

/// <summary>
/// Engine-agnostic download lifecycle state shared by downloadable TTS engines
/// (Pocket TTS and Supertonic 3) so Settings can render one reusable engine row.
/// </summary>
public enum TtsEngineDownloadState
{
    NotDownloaded,
    Downloading,
    Ready,
    Error,
}

/// <summary>
/// Engine-agnostic model download status surfaced through
/// <see cref="ITtsModelManager"/>.
/// </summary>
public sealed record TtsEngineDownloadStatus(
    TtsEngineDownloadState State,
    bool CoreFilesPresent,
    long DownloadedBytes,
    long TotalCoreBytes,
    double ProgressFraction,
    IReadOnlyList<string> InstalledVoices,
    string ErrorMessage = "");
