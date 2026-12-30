namespace Backseat.Core.Diagnostics;

/// <summary>
/// Safe diagnostic facts gathered by the app for user-submitted bug reports.
/// Never includes chat logs, memory text, clipboard contents, build XML, custom
/// prompts, API keys, endpoints, headers, user names, or machine names.
/// </summary>
public sealed record SanitizedDebugInfoInput
{
    public string? AppVersion { get; init; }

    public string? InstallMode { get; init; }

    public string? GameName { get; init; }

    public string? ProfileKey { get; init; }

    public string? ProviderId { get; init; }

    public string? Model { get; init; }

    public string? SttEngine { get; init; }

    public string? SttModel { get; init; }

    public string? TtsEngine { get; init; }

    public string? TtsVoice { get; init; }

    public string? Theme { get; init; }

    public bool AutoCompact { get; init; } = true;

    public string? OsVersion { get; init; }

    public string? Architecture { get; init; }

    public string? DotNetRuntime { get; init; }
}
