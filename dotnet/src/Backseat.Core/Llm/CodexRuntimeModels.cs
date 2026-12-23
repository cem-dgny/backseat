using System.Text.Json.Serialization;

namespace Backseat.Core.Llm;

/// <summary>
/// Lifecycle state of the app-managed Codex runtime under
/// <c>%LOCALAPPDATA%\game-copilot\runtimes\codex</c>.
/// </summary>
public enum CodexRuntimeInstallState
{
    NotInstalled,
    Installed,
    Downloading,
    Verifying,
    Extracting,
    Updating,
    Cancelled,
    Failed,
}

/// <summary>
/// Local sign-in state reported by official <c>codex.exe login status</c>.
/// Backseat never inspects Codex-owned credential files.
/// </summary>
public enum CodexAuthState
{
    Unknown,
    NotInstalled,
    SignedOut,
    SigningIn,
    SignedIn,
    Error,
}

/// <summary>Discrete stage reported through <see cref="CodexDownloadProgress"/>.</summary>
public enum CodexDownloadPhase
{
    Preparing,
    Downloading,
    Verifying,
    Extracting,
    Installing,
    Completed,
}

/// <summary>
/// Progress snapshot for an app-managed Codex runtime download and install.
/// </summary>
public sealed record CodexDownloadProgress(
    CodexDownloadPhase Phase,
    long BytesReceived,
    long TotalBytes,
    double Fraction,
    string? Message = null);

/// <summary>
/// Contents of <c>%LOCALAPPDATA%\game-copilot\runtimes\codex\version.json</c>.
/// </summary>
public sealed record CodexInstalledVersionMetadata
{
    [JsonPropertyName("tag")]
    public string Tag { get; init; } = string.Empty;

    [JsonPropertyName("asset_name")]
    public string AssetName { get; init; } = string.Empty;

    [JsonPropertyName("asset_sha256")]
    public string AssetSha256 { get; init; } = string.Empty;

    [JsonPropertyName("binary_sha256")]
    public string BinarySha256 { get; init; } = string.Empty;

    [JsonPropertyName("binary_bytes")]
    public long BinaryBytes { get; init; }

    [JsonPropertyName("installed_at_utc")]
    public DateTimeOffset InstalledAtUtc { get; init; }

    [JsonPropertyName("source")]
    public string Source { get; init; } = "openai/codex";
}

/// <summary>
/// Snapshot of the Codex runtime installation, sign-in state, and cached update
/// availability. Safe to render directly in the onboarding wizard and Settings.
/// </summary>
public sealed record CodexRuntimeStatus(
    CodexRuntimeInstallState InstallState,
    bool IsInstalled,
    string BinaryPath,
    string Source,
    CodexInstalledVersionMetadata? InstalledVersion,
    CodexAuthState AuthState,
    string AuthSummary,
    string? ErrorCode = null,
    string? FriendlyHint = null,
    bool UpdateAvailable = false,
    string? LatestTag = null)
{
    public bool IsManaged => string.Equals(Source, "managed", StringComparison.OrdinalIgnoreCase);

    public string? InstalledTag => InstalledVersion?.Tag;
}

/// <summary>
/// Result of an official <c>codex.exe login</c>, <c>login --device-auth</c>,
/// <c>login status</c>, or <c>logout</c> invocation.
/// </summary>
public sealed record CodexLoginResult(
    bool Success,
    CodexAuthState AuthState,
    string Summary,
    string? ErrorCode = null,
    string? FriendlyHint = null,
    string? VerificationUrl = null,
    string? DeviceCode = null,
    bool Cancelled = false);

/// <summary>
/// Result of a quiet, non-breaking GitHub Releases update check.
/// </summary>
public sealed record CodexUpdateCheckResult(
    bool Checked,
    bool UpdateAvailable,
    string? InstalledTag,
    string? LatestTag,
    string? ReleaseUrl = null,
    string? ErrorCode = null,
    string? FriendlyHint = null)
{
    public string? LatestVersion => CodexReleaseVersion.Normalize(LatestTag);

    public string? InstalledVersion => CodexReleaseVersion.Normalize(InstalledTag);
}

/// <summary>
/// Stable error codes returned by <see cref="ICodexRuntimeManager"/> so the
/// onboarding wizard and Settings can select recovery actions without parsing
/// raw CLI output.
/// </summary>
public static class CodexRuntimeErrorCodes
{
    public const string NotInstalled = "not_installed";
    public const string Cancelled = "cancelled";
    public const string PlanIneligible = "plan_ineligible";
    public const string WorkspaceAdminDisabled = "workspace_admin_disabled";
    public const string CallbackBlocked = "callback_blocked";
    public const string SessionExpired = "session_expired";
    public const string NetworkOffline = "network_offline";
    public const string Sha256Mismatch = "sha256_mismatch";
    public const string SizeMismatch = "size_mismatch";
    public const string LowDiskSpace = "low_disk_space";
    public const string MissingRuntimeDll = "missing_vcruntime140";
    public const string AntivirusBlocked = "antivirus_blocked";
    public const string DownloadFailed = "download_failed";
    public const string ExtractFailed = "extract_failed";
    public const string InstallFailed = "install_failed";
    public const string LoginFailed = "login_failed";
    public const string LogoutFailed = "logout_failed";
    public const string Timeout = "timeout";
    public const string UpdateCheckFailed = "update_check_failed";
}

/// <summary>
/// Contract for the app-managed official Codex runtime and its auth commands.
/// Backseat only invokes <c>codex.exe login</c>, <c>login --device-auth</c>,
/// <c>login status</c>, <c>logout</c>, and <c>exec</c>; it never reads or
/// redirects Codex-owned credential storage.
/// </summary>
public interface ICodexRuntimeManager
{
    Task<CodexRuntimeStatus> GetStatusAsync(CancellationToken ct = default);

    Task<CodexRuntimeStatus> InstallOrUpdateAsync(
        IProgress<CodexDownloadProgress>? progress = null,
        CancellationToken ct = default);

    void CancelActiveDownload();

    Task<CodexLoginResult> StartBrowserLoginAsync(CancellationToken ct = default);

    Task<CodexLoginResult> StartDeviceAuthLoginAsync(
        Action<string>? onDeviceCodeLine = null,
        CancellationToken ct = default);

    Task<CodexLoginResult> CheckLoginStatusAsync(CancellationToken ct = default);

    Task<CodexLoginResult> LogoutAsync(CancellationToken ct = default);

    Task<CodexUpdateCheckResult> CheckForUpdateAsync(CancellationToken ct = default);

    string? ResolveExecutablePath();
}

/// <summary>Captured output and outcome of one short-lived Codex CLI process.</summary>
public sealed record CodexProcessResult(
    int ExitCode,
    string StandardOutput,
    string StandardError,
    bool TimedOut,
    bool Canceled);

/// <summary>
/// Process-launch seam for <see cref="CodexRuntimeManager"/> so auth flows and
/// install smoke checks are deterministic and offline-testable.
/// </summary>
public interface ICodexProcessRunner
{
    Task<CodexProcessResult> RunAsync(
        string executablePath,
        IReadOnlyList<string> arguments,
        TimeSpan timeout,
        Action<string>? onOutputLine = null,
        Action<string>? onErrorLine = null,
        CancellationToken ct = default);
}

/// <summary>
/// Normalizes and compares <c>openai/codex</c> release tags such as
/// <c>rust-v0.180.0</c>.
/// </summary>
public static class CodexReleaseVersion
{
    public static string? Normalize(string? tag)
    {
        string trimmed = (tag ?? string.Empty).Trim();
        if (trimmed.StartsWith("rust-v", StringComparison.OrdinalIgnoreCase))
        {
            trimmed = trimmed[6..];
        }
        else if (trimmed.StartsWith('v') || trimmed.StartsWith('V'))
        {
            trimmed = trimmed[1..];
        }

        return trimmed.Length == 0 ? null : trimmed;
    }

    public static int Compare(string? left, string? right)
    {
        string? normalizedLeft = Normalize(left);
        string? normalizedRight = Normalize(right);
        if (normalizedLeft is null || normalizedRight is null)
        {
            return string.CompareOrdinal(normalizedLeft, normalizedRight);
        }

        if (Version.TryParse(normalizedLeft, out Version? leftVersion)
            && Version.TryParse(normalizedRight, out Version? rightVersion))
        {
            return leftVersion.CompareTo(rightVersion);
        }

        return string.Compare(normalizedLeft, normalizedRight, StringComparison.OrdinalIgnoreCase);
    }
}
