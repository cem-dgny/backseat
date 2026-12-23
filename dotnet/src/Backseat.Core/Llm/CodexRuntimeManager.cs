using System.ComponentModel;
using System.Diagnostics;
using System.Formats.Tar;
using System.IO.Compression;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Backseat.Core.Contracts;
using Backseat.Core.Storage;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;

namespace Backseat.Core.Llm;

/// <summary>
/// App-managed official Codex runtime. Downloads the pinned
/// <c>openai/codex</c> archive, verifies its exact byte length and SHA-256
/// before extraction, extracts only the matching <c>codex*.exe</c> entry via
/// <see cref="GZipStream"/> and <see cref="TarReader"/>, swaps it atomically into
/// <c>%LOCALAPPDATA%\game-copilot\runtimes\codex\codex.exe</c>, and drives the
/// official login, device-auth, status, and logout commands. It never reads,
/// parses, copies, logs, or redirects Codex-owned credential files.
/// </summary>
public sealed class CodexRuntimeManager : ICodexRuntimeManager
{
    private const int CopyBufferSize = 81920;
    private const int MaxProcessCaptureChars = 1024 * 1024;
    private const int MaxLogErrorChars = 400;

    private static readonly HttpClient SharedHttpClient = new() { Timeout = Timeout.InfiniteTimeSpan };

    private static readonly JsonSerializerOptions MetadataJsonOptions = new()
    {
        WriteIndented = true,
    };

    private static readonly int[] MoveBackoffMs = [50, 100, 200];

    private readonly string _runtimeDirectory;
    private readonly string _executablePath;
    private readonly string _versionMetadataPath;
    private readonly string _downloadPartPath;
    private readonly string _stagingExecutablePath;
    private readonly string _backupExecutablePath;
    private readonly HttpClient _httpClient;
    private readonly ILogger _logger;
    private readonly ICodexProcessRunner _processRunner;
    private readonly CodexReleaseArtifact _pinnedRelease;
    private readonly IAtomicFileStore _fileStore;
    private readonly CodexBinaryLocator _binaryLocator;
    private readonly Func<string, long> _freeSpaceProbe;
    private readonly long _requiredFreeBytes;
    private readonly TimeSpan _updateCheckTimeout;
    private readonly TimeSpan _loginTimeout;
    private readonly TimeSpan _deviceAuthTimeout;
    private readonly TimeSpan _logoutTimeout;
    private readonly TimeSpan _statusTimeout;
    private readonly TimeSpan _smokeTestTimeout;
    private readonly SemaphoreSlim _installGate = new(1, 1);
    private readonly object _stateLock = new();
    private readonly HashSet<CancellationTokenSource> _activeDownloads = [];
    private CodexAuthState _lastAuthState = CodexAuthState.Unknown;
    private string _lastAuthSummary = string.Empty;
    private bool _lastUpdateAvailable;
    private string? _lastLatestTag;

    public CodexRuntimeManager(
        string? runtimeDirectory = null,
        HttpClient? httpClient = null,
        ILogger? logger = null,
        ICodexProcessRunner? processRunner = null,
        CodexReleaseArtifact? pinnedRelease = null,
        IAtomicFileStore? fileStore = null,
        CodexBinaryLocator? binaryLocator = null,
        Func<string, long>? freeSpaceProbe = null,
        long? requiredFreeBytes = null,
        TimeSpan? updateCheckTimeout = null,
        TimeSpan? loginTimeout = null,
        TimeSpan? deviceAuthTimeout = null,
        TimeSpan? logoutTimeout = null,
        TimeSpan? statusTimeout = null,
        TimeSpan? smokeTestTimeout = null)
    {
        if (binaryLocator is not null)
        {
            _binaryLocator = binaryLocator;
            _runtimeDirectory = string.IsNullOrWhiteSpace(runtimeDirectory)
                ? binaryLocator.ManagedDirectory
                : Path.GetFullPath(runtimeDirectory);
        }
        else
        {
            _runtimeDirectory = string.IsNullOrWhiteSpace(runtimeDirectory)
                ? CodexBinaryLocator.ResolveDefaultManagedDirectory()
                : Path.GetFullPath(runtimeDirectory);
            _binaryLocator = new CodexBinaryLocator(_runtimeDirectory);
        }

        _executablePath = Path.Combine(_runtimeDirectory, CodexRuntimeManifest.ExecutableFileName);
        _versionMetadataPath = Path.Combine(_runtimeDirectory, CodexRuntimeManifest.VersionMetadataFileName);
        _downloadPartPath = Path.Combine(_runtimeDirectory, CodexRuntimeManifest.DownloadPartFileName);
        _stagingExecutablePath = Path.Combine(_runtimeDirectory, CodexRuntimeManifest.StagingExecutableFileName);
        _backupExecutablePath = Path.Combine(_runtimeDirectory, CodexRuntimeManifest.BackupExecutableFileName);
        _httpClient = httpClient ?? SharedHttpClient;
        _logger = logger ?? NullLogger.Instance;
        _processRunner = processRunner ?? new DefaultCodexProcessRunner();
        _pinnedRelease = pinnedRelease ?? CodexRuntimeManifest.PinnedRelease;
        _fileStore = fileStore ?? new AtomicFileStore();
        _freeSpaceProbe = freeSpaceProbe ?? DefaultFreeSpaceProbe;
        _requiredFreeBytes = requiredFreeBytes ?? CodexRuntimeManifest.RequiredFreeSpaceBytes;
        _updateCheckTimeout = updateCheckTimeout ?? TimeSpan.FromSeconds(15);
        _loginTimeout = loginTimeout ?? TimeSpan.FromMinutes(5);
        _deviceAuthTimeout = deviceAuthTimeout ?? TimeSpan.FromMinutes(10);
        _logoutTimeout = logoutTimeout ?? TimeSpan.FromSeconds(20);
        _statusTimeout = statusTimeout ?? TimeSpan.FromSeconds(15);
        _smokeTestTimeout = smokeTestTimeout ?? TimeSpan.FromSeconds(10);
    }

    public string RuntimeDirectory => _runtimeDirectory;

    public string ExecutablePath => _executablePath;

    public string VersionMetadataPath => _versionMetadataPath;

    public string? ResolveExecutablePath()
        => _binaryLocator.ResolvePreferredPath();

    public void CancelActiveDownload()
    {
        List<CancellationTokenSource> active;
        lock (_stateLock)
        {
            active = [.. _activeDownloads];
        }

        foreach (CancellationTokenSource source in active)
        {
            try
            {
                source.Cancel();
            }
            catch (ObjectDisposedException)
            {
                // The operation completed and disposed concurrently.
            }
        }
    }

    public async Task<CodexRuntimeStatus> GetStatusAsync(CancellationToken ct = default)
    {
        CodexInstallInfo info = _binaryLocator.Resolve();
        CodexInstalledVersionMetadata? metadata = ReadInstalledMetadata(info);
        CodexLoginResult auth;
        if (!info.Installed)
        {
            auth = new CodexLoginResult(
                false,
                CodexAuthState.NotInstalled,
                "The ChatGPT helper isn't installed yet.",
                CodexRuntimeErrorCodes.NotInstalled,
                "Install the ChatGPT helper first.");
            RememberAuth(auth);
        }
        else
        {
            auth = await CheckLoginStatusAsync(ct).ConfigureAwait(false);
        }

        bool updateAvailable;
        string? latestTag;
        lock (_stateLock)
        {
            updateAvailable = _lastUpdateAvailable;
            latestTag = _lastLatestTag;
        }

        return new CodexRuntimeStatus(
            info.Installed ? CodexRuntimeInstallState.Installed : CodexRuntimeInstallState.NotInstalled,
            info.Installed,
            info.Path,
            info.Source,
            metadata,
            auth.AuthState,
            auth.Summary,
            auth.ErrorCode,
            auth.FriendlyHint,
            updateAvailable,
            latestTag);
    }

    public async Task<CodexRuntimeStatus> InstallOrUpdateAsync(
        IProgress<CodexDownloadProgress>? progress = null,
        CancellationToken ct = default)
    {
        bool entered = false;
        try
        {
            await _installGate.WaitAsync(ct).ConfigureAwait(false);
            entered = true;
            using OperationScope operation = BeginDownloadOperation(ct);
            return await InstallOrUpdateCoreAsync(progress, operation.Token).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            return BuildCancelledStatus();
        }
        catch (CodexRuntimeException ex)
        {
            _logger.LogWarning(
                "Codex runtime install failed ({ErrorCode}): {Detail}",
                ex.ErrorCode,
                Truncate(ex.Message, MaxLogErrorChars));
            return BuildFailureStatus(ex.ErrorCode, ex.FriendlyHint);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Unexpected Codex runtime install failure.");
            return BuildFailureStatus(
                CodexRuntimeErrorCodes.InstallFailed,
                "Couldn't install the ChatGPT helper right now. Check your connection and try again.");
        }
        finally
        {
            if (entered)
            {
                _installGate.Release();
            }
        }
    }

    public async Task<CodexLoginResult> StartBrowserLoginAsync(CancellationToken ct = default)
    {
        string? executable = ResolveExecutablePath();
        if (executable is null)
        {
            return NotInstalledLogin();
        }

        try
        {
            CodexProcessResult result = await _processRunner.RunAsync(
                executable,
                ["login"],
                _loginTimeout,
                ct: ct).ConfigureAwait(false);
            return MapLoginProcessResult(result, deviceAuth: false);
        }
        catch (OperationCanceledException)
        {
            return CancelledLogin();
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Failed to start codex login.");
            return ErrorLogin(
                CodexRuntimeErrorCodes.LoginFailed,
                "ChatGPT sign-in didn't finish. Please try again.",
                "Check that the ChatGPT helper can run, then try again.");
        }
    }

    public async Task<CodexLoginResult> StartDeviceAuthLoginAsync(
        Action<string>? onDeviceCodeLine = null,
        CancellationToken ct = default)
    {
        string? executable = ResolveExecutablePath();
        if (executable is null)
        {
            return NotInstalledLogin();
        }

        var streamedOutput = new StringBuilder();
        Action<string> lineCallback = line =>
        {
            if (string.IsNullOrWhiteSpace(line))
            {
                return;
            }

            string trimmed = line.Trim();
            lock (streamedOutput)
            {
                streamedOutput.AppendLine(trimmed);
            }

            if (onDeviceCodeLine is null)
            {
                return;
            }

            try
            {
                onDeviceCodeLine(trimmed);
            }
            catch (Exception ex)
            {
                _logger.LogDebug(ex, "Device auth line callback threw.");
            }
        };

        try
        {
            CodexProcessResult result = await _processRunner.RunAsync(
                executable,
                ["login", "--device-auth"],
                _deviceAuthTimeout,
                onOutputLine: lineCallback,
                onErrorLine: lineCallback,
                ct: ct).ConfigureAwait(false);
            string streamed;
            lock (streamedOutput)
            {
                streamed = streamedOutput.ToString();
            }

            (string? url, string? code) = ParseDeviceAuthOutput(
                string.Concat(streamed, "\n", result.StandardOutput),
                result.StandardError);
            CodexLoginResult mapped = MapLoginProcessResult(result, deviceAuth: true);
            return mapped with
            {
                VerificationUrl = mapped.VerificationUrl ?? url,
                DeviceCode = mapped.DeviceCode ?? code,
            };
        }
        catch (OperationCanceledException)
        {
            return CancelledLogin();
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Failed to start codex device auth login.");
            return ErrorLogin(
                CodexRuntimeErrorCodes.LoginFailed,
                "One-time code sign-in didn't finish. Please try again.",
                "Check that the ChatGPT helper can run, then try again.");
        }
    }

    public async Task<CodexLoginResult> CheckLoginStatusAsync(CancellationToken ct = default)
    {
        string? executable = ResolveExecutablePath();
        if (executable is null)
        {
            return NotInstalledLogin();
        }

        CodexProcessResult result;
        try
        {
            result = await _processRunner.RunAsync(
                executable,
                ["login", "status"],
                _statusTimeout,
                ct: ct).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            var canceled = new CodexLoginResult(
                false,
                CodexAuthState.Unknown,
                "Sign-in status check was cancelled.",
                CodexRuntimeErrorCodes.Cancelled,
                Cancelled: true);
            RememberAuth(canceled);
            return canceled;
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Failed to run codex login status.");
            var failed = ErrorLogin(
                CodexRuntimeErrorCodes.LoginFailed,
                "Couldn't check your ChatGPT sign-in status right now.",
                "Try again in a moment.");
            RememberAuth(failed);
            return failed;
        }

        CodexLoginResult mapped = MapLoginStatusResult(result);
        RememberAuth(mapped);
        return mapped;
    }

    public async Task<CodexLoginResult> LogoutAsync(CancellationToken ct = default)
    {
        string? executable = ResolveExecutablePath();
        if (executable is null)
        {
            return NotInstalledLogin();
        }

        CodexProcessResult result;
        try
        {
            result = await _processRunner.RunAsync(
                executable,
                ["logout"],
                _logoutTimeout,
                ct: ct).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            return new CodexLoginResult(
                false,
                CodexAuthState.Unknown,
                "Sign out was cancelled.",
                CodexRuntimeErrorCodes.Cancelled,
                Cancelled: true);
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Failed to run codex logout.");
            CodexLoginResult failed = ErrorLogin(
                CodexRuntimeErrorCodes.LogoutFailed,
                "Couldn't sign out right now. Please try again.",
                "Try again in a moment.");
            RememberAuth(failed);
            return failed;
        }

        CodexLoginResult mapped = MapLogoutResult(result);
        RememberAuth(mapped);
        return mapped;
    }

    public async Task<CodexUpdateCheckResult> CheckForUpdateAsync(CancellationToken ct = default)
    {
        string? installedTag = ReadManagedMetadata()?.Tag;
        if (string.IsNullOrWhiteSpace(installedTag)
            && File.Exists(_executablePath))
        {
            installedTag = null;
        }

        try
        {
            using var request = new HttpRequestMessage(HttpMethod.Get, CodexRuntimeManifest.LatestReleaseApiUrl);
            request.Headers.TryAddWithoutValidation("User-Agent", CodexRuntimeManifest.UserAgent);
            request.Headers.TryAddWithoutValidation("Accept", "application/vnd.github+json");
            request.Headers.TryAddWithoutValidation("X-GitHub-Api-Version", CodexRuntimeManifest.GitHubApiVersion);

            using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
            timeoutCts.CancelAfter(_updateCheckTimeout);
            using HttpResponseMessage response = await _httpClient
                .SendAsync(request, HttpCompletionOption.ResponseHeadersRead, timeoutCts.Token)
                .ConfigureAwait(false);
            if (!response.IsSuccessStatusCode)
            {
                _logger.LogDebug(
                    "Codex update check returned HTTP {StatusCode}.",
                    (int)response.StatusCode);
                return new CodexUpdateCheckResult(
                    Checked: false,
                    UpdateAvailable: false,
                    InstalledTag: installedTag,
                    LatestTag: null,
                    ErrorCode: CodexRuntimeErrorCodes.UpdateCheckFailed,
                    FriendlyHint: "Couldn't check for updates right now. Check your internet connection and try again.");
            }

            string json = await response.Content.ReadAsStringAsync(timeoutCts.Token).ConfigureAwait(false);
            using JsonDocument document = JsonDocument.Parse(json);
            JsonElement root = document.RootElement;
            string? latestTag = GetString(root, "tag_name");
            if (string.IsNullOrWhiteSpace(latestTag))
            {
                return new CodexUpdateCheckResult(
                    Checked: false,
                    UpdateAvailable: false,
                    InstalledTag: installedTag,
                    LatestTag: null,
                    ErrorCode: CodexRuntimeErrorCodes.UpdateCheckFailed,
                    FriendlyHint: "Couldn't check for updates right now. Check your internet connection and try again.");
            }

            string? releaseUrl = GetString(root, "html_url");
            bool updateAvailable = IsNewerTag(latestTag, installedTag);
            lock (_stateLock)
            {
                _lastUpdateAvailable = updateAvailable;
                if (!string.IsNullOrWhiteSpace(latestTag))
                {
                    _lastLatestTag = latestTag;
                }
            }

            return new CodexUpdateCheckResult(
                Checked: true,
                UpdateAvailable: updateAvailable,
                InstalledTag: installedTag,
                LatestTag: latestTag,
                ReleaseUrl: releaseUrl);
        }
        catch (OperationCanceledException)
        {
            if (ct.IsCancellationRequested)
            {
                return new CodexUpdateCheckResult(
                    Checked: false,
                    UpdateAvailable: false,
                    InstalledTag: installedTag,
                    LatestTag: null,
                    ErrorCode: CodexRuntimeErrorCodes.Cancelled,
                    FriendlyHint: "Update check was cancelled.");
            }

            _logger.LogDebug("Codex update check timed out.");
            return new CodexUpdateCheckResult(
                Checked: false,
                UpdateAvailable: false,
                InstalledTag: installedTag,
                LatestTag: null,
                ErrorCode: CodexRuntimeErrorCodes.Timeout,
                FriendlyHint: "Couldn't check for updates right now. Check your internet connection and try again.");
        }
        catch (Exception ex) when (
            ex is HttpRequestException
                or JsonException
                or IOException
                or NotSupportedException
                or InvalidOperationException)
        {
            _logger.LogDebug(ex, "Codex update check failed.");
            return new CodexUpdateCheckResult(
                Checked: false,
                UpdateAvailable: false,
                InstalledTag: installedTag,
                LatestTag: null,
                ErrorCode: CodexRuntimeErrorCodes.UpdateCheckFailed,
                FriendlyHint: "Couldn't check for updates right now. Check your internet connection and try again.");
        }
    }

    private async Task<CodexRuntimeStatus> InstallOrUpdateCoreAsync(
        IProgress<CodexDownloadProgress>? progress,
        CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        CodexReleaseArtifact release = _pinnedRelease;
        ValidateRelease(release);
        Directory.CreateDirectory(_runtimeDirectory);
        CleanupStaleArtifacts();

        Report(progress, new CodexDownloadProgress(
            CodexDownloadPhase.Preparing,
            0,
            release.SizeBytes,
            0.0,
            "Preparing download..."));

        if (IsTargetInstalled(release))
        {
            Report(progress, new CodexDownloadProgress(
                CodexDownloadPhase.Completed,
                release.SizeBytes,
                release.SizeBytes,
                1.0,
                "Already up to date."));
            return BuildInstalledStatus();
        }

        long freeBytes = _freeSpaceProbe(_runtimeDirectory);
        if (freeBytes >= 0 && freeBytes < _requiredFreeBytes)
        {
            throw new CodexRuntimeException(
                CodexRuntimeErrorCodes.LowDiskSpace,
                $"Only {freeBytes} bytes free on the runtime volume; {_requiredFreeBytes} bytes required.",
                "Backseat needs about 700 MB free to install the ChatGPT helper.");
        }

        bool hadExisting = File.Exists(_executablePath);
        try
        {
            string computedArchiveSha = await DownloadArchiveAsync(release, progress, token)
                .ConfigureAwait(false);
            token.ThrowIfCancellationRequested();

            Report(progress, new CodexDownloadProgress(
                CodexDownloadPhase.Verifying,
                release.SizeBytes,
                release.SizeBytes,
                1.0,
                "Verifying download..."));
            if (!string.Equals(computedArchiveSha, release.Sha256, StringComparison.OrdinalIgnoreCase))
            {
                throw new CodexRuntimeException(
                    CodexRuntimeErrorCodes.Sha256Mismatch,
                    $"Archive SHA-256 mismatch: expected {release.Sha256}, got {computedArchiveSha}.",
                    "The downloaded file didn't match OpenAI's expected checksum and was discarded for safety.");
            }

            token.ThrowIfCancellationRequested();
            Report(progress, new CodexDownloadProgress(
                CodexDownloadPhase.Extracting,
                release.SizeBytes,
                release.SizeBytes,
                1.0,
                "Extracting..."));
            await ExtractExecutableAsync(release, token).ConfigureAwait(false);
            TryDeleteFile(_downloadPartPath);

            token.ThrowIfCancellationRequested();
            Report(progress, new CodexDownloadProgress(
                CodexDownloadPhase.Installing,
                release.SizeBytes,
                release.SizeBytes,
                1.0,
                "Installing..."));
            await SwapAndVerifyAsync(release, hadExisting, token).ConfigureAwait(false);

            Report(progress, new CodexDownloadProgress(
                CodexDownloadPhase.Completed,
                release.SizeBytes,
                release.SizeBytes,
                1.0,
                "ChatGPT helper installed."));
            lock (_stateLock)
            {
                _lastUpdateAvailable = false;
            }

            return BuildInstalledStatus();
        }
        finally
        {
            TryDeleteFile(_downloadPartPath);
            TryDeleteFile(_stagingExecutablePath);
        }
    }

    private static void ValidateRelease(CodexReleaseArtifact release)
    {
        ArgumentNullException.ThrowIfNull(release);
        if (string.IsNullOrWhiteSpace(release.Tag)
            || string.IsNullOrWhiteSpace(release.AssetName)
            || release.SizeBytes <= 0
            || string.IsNullOrWhiteSpace(release.Sha256))
        {
            throw new CodexRuntimeException(
                CodexRuntimeErrorCodes.DownloadFailed,
                "Pinned Codex release metadata is incomplete.",
                "Couldn't prepare the ChatGPT helper download right now. Please try again.");
        }

        if (!CodexRuntimeManifest.IsAllowedDownloadHost(release.DownloadUrl))
        {
            throw new CodexRuntimeException(
                CodexRuntimeErrorCodes.DownloadFailed,
                $"Refusing to download Codex from untrusted host '{release.DownloadUrl.Host}'.",
                "Couldn't prepare the ChatGPT helper download right now. Please try again.");
        }
    }

    private async Task<string> DownloadArchiveAsync(
        CodexReleaseArtifact release,
        IProgress<CodexDownloadProgress>? progress,
        CancellationToken token)
    {
        try
        {
            using HttpResponseMessage response = await _httpClient
                .GetAsync(release.DownloadUrl, HttpCompletionOption.ResponseHeadersRead, token)
                .ConfigureAwait(false);
            if (!response.IsSuccessStatusCode)
            {
                throw new CodexRuntimeException(
                    CodexRuntimeErrorCodes.DownloadFailed,
                    $"Codex download returned HTTP {(int)response.StatusCode} from {release.DownloadUrl.Host}.",
                    "Couldn't download the ChatGPT helper right now. Check your internet connection and try again.");
            }

            await using Stream input = await response.Content
                .ReadAsStreamAsync(token)
                .ConfigureAwait(false);
            using IncrementalHash hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
            long totalBytes = 0;
            double lastReported = -1.0;
            await using (var output = new FileStream(
                             _downloadPartPath,
                             FileMode.Create,
                             FileAccess.Write,
                             FileShare.None,
                             CopyBufferSize,
                             useAsync: true))
            {
                byte[] buffer = new byte[CopyBufferSize];
                while (true)
                {
                    int read = await input.ReadAsync(buffer.AsMemory(0, buffer.Length), token)
                        .ConfigureAwait(false);
                    if (read <= 0)
                    {
                        break;
                    }

                    totalBytes += read;
                    if (totalBytes > release.SizeBytes)
                    {
                        throw new CodexRuntimeException(
                            CodexRuntimeErrorCodes.SizeMismatch,
                            $"Downloaded more than the expected {release.SizeBytes} bytes.",
                            "The downloaded file didn't match OpenAI's expected size and was discarded for safety.");
                    }

                    hash.AppendData(buffer, 0, read);
                    await output.WriteAsync(buffer.AsMemory(0, read), token).ConfigureAwait(false);
                    double fraction = Math.Clamp((double)totalBytes / release.SizeBytes, 0.0, 1.0);
                    if (progress is not null
                        && (fraction - lastReported >= 0.005 || totalBytes == release.SizeBytes))
                    {
                        lastReported = fraction;
                        Report(progress, new CodexDownloadProgress(
                            CodexDownloadPhase.Downloading,
                            totalBytes,
                            release.SizeBytes,
                            fraction));
                    }
                }

                await output.FlushAsync(token).ConfigureAwait(false);
                output.Flush(flushToDisk: true);
            }

            if (totalBytes != release.SizeBytes)
            {
                throw new CodexRuntimeException(
                    CodexRuntimeErrorCodes.SizeMismatch,
                    $"Downloaded {totalBytes} bytes; expected {release.SizeBytes}.",
                    "The downloaded file didn't match OpenAI's expected size and was discarded for safety.");
            }

            return Convert.ToHexString(hash.GetHashAndReset()).ToLowerInvariant();
        }
        catch (CodexRuntimeException)
        {
            throw;
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested)
        {
            throw;
        }
        catch (OperationCanceledException ex)
        {
            throw new CodexRuntimeException(
                CodexRuntimeErrorCodes.NetworkOffline,
                ex.Message,
                "Couldn't download the ChatGPT helper right now. Check your internet connection and try again.",
                ex);
        }
        catch (HttpRequestException ex)
        {
            throw new CodexRuntimeException(
                CodexRuntimeErrorCodes.NetworkOffline,
                ex.Message,
                "Couldn't download the ChatGPT helper right now. Check your internet connection and try again.",
                ex);
        }
        catch (IOException ex)
        {
            throw new CodexRuntimeException(
                CodexRuntimeErrorCodes.DownloadFailed,
                ex.Message,
                "Couldn't save the ChatGPT helper download. Check disk space and permissions and try again.",
                ex);
        }
    }

    private async Task ExtractExecutableAsync(CodexReleaseArtifact release, CancellationToken token)
    {
        TryDeleteFile(_stagingExecutablePath);
        try
        {
            await using var archive = new FileStream(
                _downloadPartPath,
                FileMode.Open,
                FileAccess.Read,
                FileShare.Read,
                CopyBufferSize,
                useAsync: true);
            await using var gzip = new GZipStream(archive, CompressionMode.Decompress);
            using var reader = new TarReader(gzip, leaveOpen: false);
            bool extracted = false;
            while (true)
            {
                token.ThrowIfCancellationRequested();
                TarEntry? entry = await reader
                    .GetNextEntryAsync(copyData: false, cancellationToken: token)
                    .ConfigureAwait(false);
                if (entry is null)
                {
                    break;
                }

                string entryName = entry.Name ?? string.Empty;
                ValidateArchiveEntryName(entryName);
                if (entry.EntryType is TarEntryType.SymbolicLink or TarEntryType.HardLink)
                {
                    throw new CodexRuntimeException(
                        CodexRuntimeErrorCodes.ExtractFailed,
                        $"Refusing archive link entry '{Truncate(entryName, MaxLogErrorChars)}'.",
                        "The downloaded file didn't pass safety checks and was discarded.");
                }

                if (extracted
                    || entry.EntryType is not (TarEntryType.RegularFile
                        or TarEntryType.V7RegularFile
                        or TarEntryType.ContiguousFile)
                    || !IsCodexExecutableEntry(entryName))
                {
                    continue;
                }

                Stream? data = entry.DataStream;
                if (data is null)
                {
                    continue;
                }

                await ExtractEntryAsync(data, release, token).ConfigureAwait(false);
                extracted = true;
            }

            if (!extracted)
            {
                throw new CodexRuntimeException(
                    CodexRuntimeErrorCodes.ExtractFailed,
                    "Archive did not contain a codex*.exe entry.",
                    "The downloaded archive didn't contain the ChatGPT helper.");
            }
        }
        catch (CodexRuntimeException)
        {
            throw;
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex) when (
            ex is IOException
                or InvalidDataException
                or NotSupportedException
                or UnauthorizedAccessException)
        {
            throw new CodexRuntimeException(
                CodexRuntimeErrorCodes.ExtractFailed,
                ex.Message,
                "The downloaded archive couldn't be unpacked. Please try again.",
                ex);
        }
    }

    private async Task ExtractEntryAsync(
        Stream data,
        CodexReleaseArtifact release,
        CancellationToken token)
    {
        using IncrementalHash hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        long bytes = 0;
        await using (var output = new FileStream(
                         _stagingExecutablePath,
                         FileMode.Create,
                         FileAccess.Write,
                         FileShare.None,
                         CopyBufferSize,
                         useAsync: true))
        {
            byte[] buffer = new byte[CopyBufferSize];
            while (true)
            {
                int read = await data.ReadAsync(buffer.AsMemory(0, buffer.Length), token)
                    .ConfigureAwait(false);
                if (read <= 0)
                {
                    break;
                }

                bytes += read;
                if (release.BinarySizeBytes is long expectedSize && bytes > expectedSize)
                {
                    throw new CodexRuntimeException(
                        CodexRuntimeErrorCodes.SizeMismatch,
                        $"Extracted executable exceeds expected {expectedSize} bytes.",
                        "The downloaded file didn't match OpenAI's expected size and was discarded for safety.");
                }

                hash.AppendData(buffer, 0, read);
                await output.WriteAsync(buffer.AsMemory(0, read), token).ConfigureAwait(false);
            }

            await output.FlushAsync(token).ConfigureAwait(false);
            output.Flush(flushToDisk: true);
        }

        if (release.BinarySizeBytes is long expectedBinarySize && bytes != expectedBinarySize)
        {
            throw new CodexRuntimeException(
                CodexRuntimeErrorCodes.SizeMismatch,
                $"Extracted executable size mismatch: expected {expectedBinarySize}, got {bytes}.",
                "The downloaded file didn't match OpenAI's expected checksum and was discarded for safety.");
        }

        string binarySha = Convert.ToHexString(hash.GetHashAndReset()).ToLowerInvariant();
        if (!string.IsNullOrWhiteSpace(release.BinarySha256)
            && !string.Equals(binarySha, release.BinarySha256, StringComparison.OrdinalIgnoreCase))
        {
            throw new CodexRuntimeException(
                CodexRuntimeErrorCodes.Sha256Mismatch,
                $"Extracted executable SHA-256 mismatch: expected {release.BinarySha256}, got {binarySha}.",
                "The downloaded file didn't match OpenAI's expected checksum and was discarded for safety.");
        }
    }

    private async Task SwapAndVerifyAsync(
        CodexReleaseArtifact release,
        bool hadExisting,
        CancellationToken token)
    {
        bool backupCreated = false;
        bool newInstalled = false;
        bool metadataCommitted = false;
        try
        {
            token.ThrowIfCancellationRequested();
            if (hadExisting)
            {
                TryDeleteFile(_backupExecutablePath);
                MoveWithRetry(_executablePath, _backupExecutablePath);
                backupCreated = true;
            }

            token.ThrowIfCancellationRequested();
            MoveWithRetry(_stagingExecutablePath, _executablePath);
            newInstalled = true;

            CodexProcessResult smoke = await _processRunner.RunAsync(
                _executablePath,
                ["--version"],
                _smokeTestTimeout,
                ct: token).ConfigureAwait(false);
            EnsureProcessSucceeded(smoke, "version check", token);

            var metadata = new CodexInstalledVersionMetadata
            {
                Tag = release.Tag,
                AssetName = release.AssetName,
                AssetSha256 = release.Sha256,
                BinarySha256 = release.BinarySha256 ?? string.Empty,
                BinaryBytes = release.BinarySizeBytes ?? new FileInfo(_executablePath).Length,
                InstalledAtUtc = DateTimeOffset.UtcNow,
                Source = CodexRuntimeManifest.Repository,
            };
            string json = JsonSerializer.Serialize(metadata, MetadataJsonOptions);
            _fileStore.WriteText(_versionMetadataPath, json);
            metadataCommitted = true;
            TryDeleteFile(_backupExecutablePath);
        }
        catch
        {
            if (!metadataCommitted)
            {
                RollbackSwap(backupCreated, newInstalled);
            }

            throw;
        }
    }

    private void RollbackSwap(bool backupCreated, bool newInstalled)
    {
        try
        {
            if (backupCreated && File.Exists(_backupExecutablePath))
            {
                if (newInstalled || File.Exists(_executablePath))
                {
                    TryDeleteFile(_executablePath);
                }

                MoveWithRetry(_backupExecutablePath, _executablePath);
                _logger.LogInformation("Restored previous Codex runtime executable after failed update.");
                return;
            }

            if (newInstalled && !backupCreated)
            {
                TryDeleteFile(_executablePath);
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            _logger.LogError(ex, "Failed to restore previous Codex runtime executable.");
        }
    }

    private void CleanupStaleArtifacts()
    {
        TryDeleteFile(_downloadPartPath);
        TryDeleteFile(_stagingExecutablePath);
        if (File.Exists(_backupExecutablePath) && !File.Exists(_executablePath))
        {
            try
            {
                MoveWithRetry(_backupExecutablePath, _executablePath);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                _logger.LogWarning(ex, "Could not restore stale Codex runtime backup.");
            }
        }
        else if (File.Exists(_backupExecutablePath))
        {
            TryDeleteFile(_backupExecutablePath);
        }
    }

    private bool IsTargetInstalled(CodexReleaseArtifact release)
    {
        if (!File.Exists(_executablePath))
        {
            return false;
        }

        CodexInstalledVersionMetadata? metadata = ReadManagedMetadata();
        if (metadata is null)
        {
            return false;
        }

        if (!string.Equals(metadata.Tag, release.Tag, StringComparison.OrdinalIgnoreCase)
            || !string.Equals(metadata.AssetSha256, release.Sha256, StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }

        if (release.BinarySizeBytes is long expectedBytes)
        {
            try
            {
                if (new FileInfo(_executablePath).Length != expectedBytes)
                {
                    return false;
                }
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or NotSupportedException)
            {
                return false;
            }
        }

        return true;
    }

    private CodexRuntimeStatus BuildInstalledStatus()
    {
        CodexInstallInfo info = _binaryLocator.Resolve();
        CodexInstalledVersionMetadata? metadata = ReadInstalledMetadata(info);
        CodexAuthState authState;
        string authSummary;
        bool updateAvailable;
        string? latestTag;
        lock (_stateLock)
        {
            authState = _lastAuthState;
            authSummary = _lastAuthSummary;
            updateAvailable = _lastUpdateAvailable;
            latestTag = _lastLatestTag;
        }

        if (authState == CodexAuthState.Unknown)
        {
            authSummary = "Sign-in status not checked yet.";
        }

        return new CodexRuntimeStatus(
            CodexRuntimeInstallState.Installed,
            info.Installed,
            info.Path,
            info.Source,
            metadata,
            authState,
            authSummary,
            UpdateAvailable: updateAvailable,
            LatestTag: latestTag);
    }

    private CodexRuntimeStatus BuildFailureStatus(string errorCode, string? friendlyHint)
    {
        CodexInstallInfo info = _binaryLocator.Resolve();
        CodexInstalledVersionMetadata? metadata = ReadInstalledMetadata(info);
        CodexAuthState authState;
        string authSummary;
        bool updateAvailable;
        string? latestTag;
        lock (_stateLock)
        {
            authState = _lastAuthState;
            authSummary = _lastAuthSummary;
            updateAvailable = _lastUpdateAvailable;
            latestTag = _lastLatestTag;
        }

        return new CodexRuntimeStatus(
            CodexRuntimeInstallState.Failed,
            info.Installed,
            info.Path,
            info.Source,
            metadata,
            authState,
            authSummary,
            errorCode,
            friendlyHint,
            updateAvailable,
            latestTag);
    }

    private CodexRuntimeStatus BuildCancelledStatus()
    {
        CodexInstallInfo info = _binaryLocator.Resolve();
        CodexInstalledVersionMetadata? metadata = ReadInstalledMetadata(info);
        CodexAuthState authState;
        string authSummary;
        bool updateAvailable;
        string? latestTag;
        lock (_stateLock)
        {
            authState = _lastAuthState;
            authSummary = _lastAuthSummary;
            updateAvailable = _lastUpdateAvailable;
            latestTag = _lastLatestTag;
        }

        return new CodexRuntimeStatus(
            CodexRuntimeInstallState.Cancelled,
            info.Installed,
            info.Path,
            info.Source,
            metadata,
            authState,
            authSummary,
            CodexRuntimeErrorCodes.Cancelled,
            "Setup cancelled. Nothing was changed.",
            updateAvailable,
            latestTag);
    }

    private CodexLoginResult MapLoginStatusResult(CodexProcessResult result)
    {
        if (result.Canceled)
        {
            return new CodexLoginResult(
                false,
                CodexAuthState.Unknown,
                "Sign-in status check was cancelled.",
                CodexRuntimeErrorCodes.Cancelled,
                Cancelled: true);
        }

        if (result.TimedOut)
        {
            return new CodexLoginResult(
                false,
                CodexAuthState.Error,
                "The ChatGPT helper didn't respond in time.",
                CodexRuntimeErrorCodes.Timeout,
                "Try again in a moment.");
        }

        if (result.ExitCode == 0)
        {
            string combined = CombineOutput(result).ToLowerInvariant();
            bool apiKeyMode = combined.Contains("api key", StringComparison.Ordinal)
                || combined.Contains("api_key", StringComparison.Ordinal)
                || combined.Contains("apikey", StringComparison.Ordinal);
            return new CodexLoginResult(
                true,
                CodexAuthState.SignedIn,
                apiKeyMode ? "Signed in with an OpenAI API key." : "Signed in with ChatGPT.");
        }

        string output = CombineOutput(result).ToLowerInvariant();
        if (ContainsAny(output, "expired", "token_expired", "session expired", "re-auth", "reauth"))
        {
            return new CodexLoginResult(
                false,
                CodexAuthState.SignedOut,
                "Your ChatGPT session expired. Sign in again to keep coaching.",
                CodexRuntimeErrorCodes.SessionExpired,
                "Sign in again.");
        }

        if (LooksLikeMissingVcRuntime(result.ExitCode, output))
        {
            return MissingRuntimeLogin();
        }

        if (LooksLikeAntivirusBlocked(output))
        {
            return AntivirusLogin();
        }

        return new CodexLoginResult(
            false,
            CodexAuthState.SignedOut,
            "Not signed in yet.",
            FriendlyHint: "Sign in with ChatGPT to connect your plan.");
    }

    private CodexLoginResult MapLoginProcessResult(CodexProcessResult result, bool deviceAuth)
    {
        if (result.Canceled)
        {
            return CancelledLogin();
        }

        if (result.TimedOut)
        {
            if (deviceAuth)
            {
                CodexLoginResult timedOut = new(
                    false,
                    CodexAuthState.SignedOut,
                    "The one-time code expired before sign-in finished.",
                    CodexRuntimeErrorCodes.Timeout,
                    "Request a new one-time code and try again.");
                RememberAuth(timedOut);
                return timedOut;
            }

            CodexLoginResult callback = new(
                false,
                CodexAuthState.Error,
                "Your VPN or firewall blocked the browser sign-in redirect.",
                CodexRuntimeErrorCodes.CallbackBlocked,
                "Sign in with a one-time code instead.");
            RememberAuth(callback);
            return callback;
        }

        if (result.ExitCode == 0)
        {
            CodexLoginResult success = new(
                true,
                CodexAuthState.SignedIn,
                "Signed in with ChatGPT.");
            RememberAuth(success);
            return success;
        }

        string output = CombineOutput(result).ToLowerInvariant();
        CodexLoginResult failure;
        if (ContainsAny(output, "contact your admin", "contact your administrator", "don't have access to codex", "do not have access to codex", "workspace admin"))
        {
            failure = new CodexLoginResult(
                false,
                CodexAuthState.Error,
                "Your ChatGPT workspace admin hasn't enabled Codex access for your account.",
                CodexRuntimeErrorCodes.WorkspaceAdminDisabled,
                "Ask your workspace admin to enable Codex, or switch to an API key.");
        }
        else if (LooksLikePlanIneligible(output))
        {
            failure = new CodexLoginResult(
                false,
                CodexAuthState.Error,
                "ChatGPT Sign-In needs a ChatGPT Plus, Pro, Team, or Enterprise plan. Free ChatGPT accounts aren't supported yet.",
                CodexRuntimeErrorCodes.PlanIneligible,
                "Upgrade your ChatGPT plan or switch to a free Gemini API key.");
        }
        else if (LooksLikeCallbackBlocked(result.ExitCode, output))
        {
            failure = new CodexLoginResult(
                false,
                CodexAuthState.Error,
                "Your VPN or firewall blocked the browser sign-in redirect.",
                CodexRuntimeErrorCodes.CallbackBlocked,
                "Sign in with a one-time code instead.");
        }
        else if (LooksLikeMissingVcRuntime(result.ExitCode, output))
        {
            failure = MissingRuntimeLogin();
        }
        else if (LooksLikeAntivirusBlocked(output))
        {
            failure = AntivirusLogin();
        }
        else if (ContainsAny(output, "network", "dns", "connection refused", "no such host", "offline", "connection reset", "unreachable"))
        {
            failure = new CodexLoginResult(
                false,
                CodexAuthState.Error,
                "Couldn't reach OpenAI to finish sign-in. Check your internet connection and try again.",
                CodexRuntimeErrorCodes.NetworkOffline,
                "Check your internet connection and try again.");
        }
        else
        {
            failure = new CodexLoginResult(
                false,
                CodexAuthState.Error,
                "ChatGPT sign-in didn't finish. Please try again.",
                CodexRuntimeErrorCodes.LoginFailed,
                "Try again, or use a one-time code if the browser didn't open.");
        }

        RememberAuth(failure);
        return failure;
    }

    private CodexLoginResult MapLogoutResult(CodexProcessResult result)
    {
        if (result.Canceled)
        {
            return new CodexLoginResult(
                false,
                CodexAuthState.Unknown,
                "Sign out was cancelled.",
                CodexRuntimeErrorCodes.Cancelled,
                Cancelled: true);
        }

        if (result.TimedOut)
        {
            return new CodexLoginResult(
                false,
                CodexAuthState.Error,
                "The ChatGPT helper didn't respond while signing out.",
                CodexRuntimeErrorCodes.Timeout,
                "Try again in a moment.");
        }

        if (result.ExitCode == 0)
        {
            return new CodexLoginResult(
                true,
                CodexAuthState.SignedOut,
                "Signed out of ChatGPT.");
        }

        string output = CombineOutput(result).ToLowerInvariant();
        if (ContainsAny(output, "not logged in", "not signed in", "already signed out", "no credentials", "no active session"))
        {
            return new CodexLoginResult(
                true,
                CodexAuthState.SignedOut,
                "Already signed out.");
        }

        return new CodexLoginResult(
            false,
            CodexAuthState.Error,
            "Couldn't sign out right now. Please try again.",
            CodexRuntimeErrorCodes.LogoutFailed,
            "Try again in a moment.");
    }

    private static void EnsureProcessSucceeded(
        CodexProcessResult result,
        string stage,
        CancellationToken token)
    {
        if (result.Canceled)
        {
            throw new OperationCanceledException(token);
        }

        if (result.TimedOut)
        {
            throw new CodexRuntimeException(
                CodexRuntimeErrorCodes.Timeout,
                $"Codex {stage} timed out.",
                "The ChatGPT helper didn't respond in time. Please try again.");
        }

        if (result.ExitCode == 0)
        {
            return;
        }

        string output = CombineOutput(result).ToLowerInvariant();
        if (LooksLikeMissingVcRuntime(result.ExitCode, output))
        {
            throw new CodexRuntimeException(
                CodexRuntimeErrorCodes.MissingRuntimeDll,
                $"Codex {stage} failed with {result.ExitCode}: missing VCRUNTIME140.dll or a required system component.",
                "Windows is missing a system component required to run the ChatGPT helper.");
        }

        if (LooksLikeAntivirusBlocked(output))
        {
            throw new CodexRuntimeException(
                CodexRuntimeErrorCodes.AntivirusBlocked,
                $"Codex {stage} was blocked by antivirus or Windows security.",
                "Windows Defender or your antivirus paused the ChatGPT helper. Allow Backseat's folder or switch to an API key.");
        }

        throw new CodexRuntimeException(
            CodexRuntimeErrorCodes.InstallFailed,
            $"Codex {stage} failed with exit code {result.ExitCode}.",
            "The ChatGPT helper didn't start correctly. Please try again.");
    }

    private static CodexLoginResult NotInstalledLogin()
        => new(
            false,
            CodexAuthState.NotInstalled,
            "The ChatGPT helper isn't installed yet.",
            CodexRuntimeErrorCodes.NotInstalled,
            "Install the ChatGPT helper first.");

    private static CodexLoginResult CancelledLogin()
        => new(
            false,
            CodexAuthState.SignedOut,
            "Setup cancelled. Nothing was changed.",
            CodexRuntimeErrorCodes.Cancelled,
            Cancelled: true);

    private static CodexLoginResult ErrorLogin(string errorCode, string summary, string hint)
        => new(false, CodexAuthState.Error, summary, errorCode, hint);

    private static CodexLoginResult MissingRuntimeLogin()
        => new(
            false,
            CodexAuthState.Error,
            "Windows is missing a system component required to run the ChatGPT helper.",
            CodexRuntimeErrorCodes.MissingRuntimeDll,
            "Install the Microsoft Visual C++ Redistributable and try again.");

    private static CodexLoginResult AntivirusLogin()
        => new(
            false,
            CodexAuthState.Error,
            "Windows Defender or your antivirus paused the ChatGPT helper. Allow Backseat's folder or switch to an API key.",
            CodexRuntimeErrorCodes.AntivirusBlocked,
            "Allow Backseat's folder in your antivirus or switch to an API key.");

    private static bool LooksLikeMissingVcRuntime(int exitCode, string lowerOutput)
    {
        unchecked
        {
            int missingDllCode = (int)0xC0000135;
            if (exitCode == missingDllCode || exitCode == 126)
            {
                return true;
            }
        }

        return lowerOutput.Contains("vcruntime140", StringComparison.Ordinal)
            || lowerOutput.Contains("0xc0000135", StringComparison.Ordinal)
            || lowerOutput.Contains("specified module could not be found", StringComparison.Ordinal)
            || lowerOutput.Contains("dll not found", StringComparison.Ordinal);
    }

    private static bool LooksLikeAntivirusBlocked(string lowerOutput)
        => lowerOutput.Contains("contains a virus", StringComparison.Ordinal)
            || lowerOutput.Contains("antivirus", StringComparison.Ordinal)
            || lowerOutput.Contains("operation did not complete successfully", StringComparison.Ordinal)
            || lowerOutput.Contains("access is denied", StringComparison.Ordinal)
            || lowerOutput.Contains("smart screen", StringComparison.Ordinal)
            || lowerOutput.Contains("smartscreen", StringComparison.Ordinal);

    private static bool LooksLikeCallbackBlocked(int exitCode, string lowerOutput)
        => lowerOutput.Contains("10013", StringComparison.Ordinal)
            || lowerOutput.Contains("1455", StringComparison.Ordinal)
            || lowerOutput.Contains("localhost", StringComparison.Ordinal)
            || lowerOutput.Contains("address already in use", StringComparison.Ordinal)
            || lowerOutput.Contains("failed to bind", StringComparison.Ordinal)
            || lowerOutput.Contains("callback", StringComparison.Ordinal) && lowerOutput.Contains("blocked", StringComparison.Ordinal)
            || exitCode == 10013;

    private static bool LooksLikePlanIneligible(string lowerOutput)
    {
        if (ContainsAny(
                lowerOutput,
                "upgrade",
                "subscription",
                "entitlement",
                "not eligible",
                "plus required",
                "chatgpt plus",
                "free account",
                "free plan",
                "free tier"))
        {
            return true;
        }

        return ContainsWord(lowerOutput, "plan")
            || ContainsWord(lowerOutput, "plus");
    }

    private static bool ContainsAny(string value, params string[] needles)
    {
        foreach (string needle in needles)
        {
            if (value.Contains(needle, StringComparison.Ordinal))
            {
                return true;
            }
        }

        return false;
    }

    private static bool ContainsWord(string value, string word)
    {
        int index = 0;
        while (index <= value.Length - word.Length)
        {
            int found = value.IndexOf(word, index, StringComparison.Ordinal);
            if (found < 0)
            {
                return false;
            }

            bool startBoundary = found == 0 || !char.IsLetterOrDigit(value[found - 1]);
            int end = found + word.Length;
            bool endBoundary = end >= value.Length || !char.IsLetterOrDigit(value[end]);
            if (startBoundary && endBoundary)
            {
                return true;
            }

            index = found + word.Length;
        }

        return false;
    }

    private static (string? Url, string? Code) ParseDeviceAuthOutput(string stdout, string stderr)
    {
        string combined = stdout + "\n" + stderr;
        string? url = null;
        string? code = null;
        foreach (string rawLine in combined.Split('\n'))
        {
            string line = rawLine.Trim();
            if (line.Length == 0)
            {
                continue;
            }

            if (url is null)
            {
                string[] tokens = line.Split(
                    [' ', '\t', '"', '\'', '<', '>', '(', ')'],
                    StringSplitOptions.RemoveEmptyEntries);
                foreach (string token in tokens)
                {
                    string trimmed = token.TrimEnd('.', ',', ';', ')', ']', '}');
                    if (trimmed.StartsWith("https://", StringComparison.OrdinalIgnoreCase)
                        || trimmed.StartsWith("http://", StringComparison.OrdinalIgnoreCase))
                    {
                        url = trimmed;
                        break;
                    }
                }
            }

            if (code is null)
            {
                code = ExtractDeviceCodeFromLine(line);
            }
        }

        return (url, code);
    }

    private static string? ExtractDeviceCodeFromLine(string line)
    {
        string[] tokens = line.Split(
            [' ', '\t', ':', '"', '\'', '(', ')', ','],
            StringSplitOptions.RemoveEmptyEntries);
        foreach (string rawToken in tokens)
        {
            string token = rawToken.TrimEnd('.');
            if (IsDeviceCodeToken(token))
            {
                return token.ToUpperInvariant();
            }
        }

        int label = line.IndexOf("code", StringComparison.OrdinalIgnoreCase);
        if (label >= 0)
        {
            string tail = line[(label + 4)..].TrimStart(':', ' ', '\t', '-');
            int end = tail.IndexOfAny([' ', '\t', ',', '.', '(', ')']);
            string candidate = (end >= 0 ? tail[..end] : tail).Trim();
            if (candidate.Length is >= 4 and <= 24
                && candidate.All(c => char.IsLetterOrDigit(c) || c == '-')
                && candidate.Any(char.IsDigit)
                && candidate != "code")
            {
                return candidate.ToUpperInvariant();
            }
        }

        return null;
    }

    private static bool IsDeviceCodeToken(string token)
    {
        if (token.Length is < 8 or > 24)
        {
            return false;
        }

        int dashes = 0;
        bool hasDigit = false;
        bool hasLetter = false;
        foreach (char c in token)
        {
            if (c == '-')
            {
                dashes++;
                continue;
            }

            if (!char.IsLetterOrDigit(c))
            {
                return false;
            }

            if (char.IsDigit(c))
            {
                hasDigit = true;
            }
            else
            {
                hasLetter = true;
            }
        }

        return dashes == 1 && hasDigit && hasLetter;
    }

    private static void ValidateArchiveEntryName(string entryName)
    {
        string normalized = entryName.Replace('\\', '/');
        if (normalized.Length == 0)
        {
            throw new CodexRuntimeException(
                CodexRuntimeErrorCodes.ExtractFailed,
                "Archive contains an entry with an empty name.",
                "The downloaded file didn't pass safety checks and was discarded.");
        }

        if (normalized.StartsWith('/')
            || normalized.StartsWith('\\')
            || (normalized.Length >= 2 && normalized[1] == ':')
            || Path.IsPathRooted(entryName))
        {
            throw new CodexRuntimeException(
                CodexRuntimeErrorCodes.ExtractFailed,
                $"Archive contains a rooted path entry '{Truncate(entryName, MaxLogErrorChars)}'.",
                "The downloaded file didn't pass safety checks and was discarded.");
        }

        foreach (string segment in normalized.Split('/', StringSplitOptions.RemoveEmptyEntries))
        {
            if (segment is ".." or ".")
            {
                throw new CodexRuntimeException(
                    CodexRuntimeErrorCodes.ExtractFailed,
                    $"Archive contains a path traversal entry '{Truncate(entryName, MaxLogErrorChars)}'.",
                    "The downloaded file didn't pass safety checks and was discarded.");
            }
        }
    }

    private static bool IsCodexExecutableEntry(string entryName)
    {
        string normalized = entryName.Replace('\\', '/').TrimEnd('/');
        int slash = normalized.LastIndexOf('/');
        string fileName = slash >= 0 ? normalized[(slash + 1)..] : normalized;
        return fileName.StartsWith("codex", StringComparison.OrdinalIgnoreCase)
            && fileName.EndsWith(".exe", StringComparison.OrdinalIgnoreCase);
    }

    private static void MoveWithRetry(string source, string destination)
    {
        for (int attempt = 0; ; attempt++)
        {
            try
            {
                File.Move(source, destination, overwrite: true);
                return;
            }
            catch (Exception ex) when (attempt < MoveBackoffMs.Length && ex is IOException or UnauthorizedAccessException)
            {
                Thread.Sleep(MoveBackoffMs[attempt]);
            }
        }
    }

    private static void TryDeleteFile(string path)
    {
        try
        {
            if (File.Exists(path))
            {
                File.Delete(path);
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // Best-effort cleanup of staging artifacts.
        }
    }

    private static long DefaultFreeSpaceProbe(string directory)
    {
        try
        {
            string root = Path.GetPathRoot(Path.GetFullPath(directory)) ?? string.Empty;
            if (root.Length == 0)
            {
                return -1;
            }

            return new DriveInfo(root).AvailableFreeSpace;
        }
        catch (Exception ex) when (
            ex is ArgumentException
                or IOException
                or UnauthorizedAccessException
                or NotSupportedException)
        {
            return -1;
        }
    }

    private CodexInstalledVersionMetadata? ReadManagedMetadata()
    {
        try
        {
            if (!File.Exists(_versionMetadataPath))
            {
                return null;
            }

            string json = File.ReadAllText(_versionMetadataPath);
            return JsonSerializer.Deserialize<CodexInstalledVersionMetadata>(json, MetadataJsonOptions);
        }
        catch (Exception ex) when (
            ex is IOException
                or UnauthorizedAccessException
                or JsonException
                or NotSupportedException)
        {
            _logger.LogWarning(ex, "Could not read Codex runtime metadata at {Path}.", _versionMetadataPath);
            return null;
        }
    }

    private CodexInstalledVersionMetadata? ReadInstalledMetadata(CodexInstallInfo info)
    {
        if (!info.Installed
            || !string.Equals(info.Source, CodexBinaryLocator.ManagedSource, StringComparison.Ordinal))
        {
            return null;
        }

        return ReadManagedMetadata();
    }

    private void RememberAuth(CodexLoginResult result)
    {
        lock (_stateLock)
        {
            _lastAuthState = result.AuthState;
            _lastAuthSummary = result.Summary;
        }
    }

    private static void Report(IProgress<CodexDownloadProgress>? progress, CodexDownloadProgress value)
    {
        if (progress is null)
        {
            return;
        }

        try
        {
            progress.Report(value);
        }
        catch (Exception)
        {
            // Progress observers must never break the install pipeline.
        }
    }

    private static string CombineOutput(CodexProcessResult result)
        => string.Concat(result.StandardOutput, "\n", result.StandardError);

    private static string? GetString(JsonElement element, string property)
    {
        if (element.ValueKind == JsonValueKind.Object
            && element.TryGetProperty(property, out JsonElement value)
            && value.ValueKind == JsonValueKind.String)
        {
            return value.GetString();
        }

        return null;
    }

    private static bool IsNewerTag(string? latestTag, string? installedTag)
    {
        if (string.IsNullOrWhiteSpace(latestTag) || string.IsNullOrWhiteSpace(installedTag))
        {
            return false;
        }

        return CodexReleaseVersion.Compare(latestTag, installedTag) > 0;
    }

    private static string Truncate(string value, int maxLength)
        => value.Length <= maxLength ? value : value[..maxLength];

    private OperationScope BeginDownloadOperation(CancellationToken ct)
        => new(this, ct);

    private sealed class OperationScope : IDisposable
    {
        private readonly CodexRuntimeManager _owner;
        private readonly CancellationTokenSource _cts;

        public OperationScope(CodexRuntimeManager owner, CancellationToken ct)
        {
            _owner = owner;
            _cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
            lock (owner._stateLock)
            {
                owner._activeDownloads.Add(_cts);
            }
        }

        public CancellationToken Token => _cts.Token;

        public void Dispose()
        {
            lock (_owner._stateLock)
            {
                _owner._activeDownloads.Remove(_cts);
            }

            _cts.Dispose();
        }
    }

    private sealed class CodexRuntimeException : Exception
    {
        public CodexRuntimeException(string errorCode, string message, string? friendlyHint, Exception? inner = null)
            : base(message, inner)
        {
            ErrorCode = errorCode;
            FriendlyHint = friendlyHint;
        }

        public string ErrorCode { get; }

        public string? FriendlyHint { get; }
    }
}

/// <summary>
/// Default <see cref="ICodexProcessRunner"/> that launches hidden-window
/// processes with bounded UTF-8 capture, optional line callbacks, hard timeouts,
/// and full process-tree termination on cancellation or timeout. It never adds
/// <c>CODEX_HOME</c> or any credential environment variable.
/// </summary>
public sealed class DefaultCodexProcessRunner : ICodexProcessRunner
{
    public async Task<CodexProcessResult> RunAsync(
        string executablePath,
        IReadOnlyList<string> arguments,
        TimeSpan timeout,
        Action<string>? onOutputLine = null,
        Action<string>? onErrorLine = null,
        CancellationToken ct = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(executablePath);
        ArgumentNullException.ThrowIfNull(arguments);
        if (ct.IsCancellationRequested)
        {
            return new CodexProcessResult(-1, string.Empty, string.Empty, TimedOut: false, Canceled: true);
        }

        var command = new List<string>(arguments.Count + 1) { executablePath };
        command.AddRange(arguments);
        string workingDirectory = Directory.GetCurrentDirectory();
        ProcessStartInfo startInfo = CliProcessHost.CreateStartInfo(command, workingDirectory);
        using var process = new Process { StartInfo = startInfo };
        try
        {
            if (!process.Start())
            {
                return new CodexProcessResult(
                    -1,
                    string.Empty,
                    "Process.Start returned false.",
                    TimedOut: false,
                    Canceled: false);
            }
        }
        catch (Win32Exception ex)
        {
            unchecked
            {
                int code = ex.NativeErrorCode == 0 ? -1 : ex.NativeErrorCode;
                if (ex.Message.Contains("module could not be found", StringComparison.OrdinalIgnoreCase)
                    || ex.Message.Contains("VCRUNTIME140", StringComparison.OrdinalIgnoreCase))
                {
                    code = (int)0xC0000135;
                }

                return new CodexProcessResult(code, string.Empty, ex.Message, TimedOut: false, Canceled: false);
            }
        }
        catch (Exception ex) when (ex is InvalidOperationException or IOException or UnauthorizedAccessException)
        {
            return new CodexProcessResult(-1, string.Empty, ex.Message, TimedOut: false, Canceled: false);
        }

        try
        {
            process.StandardInput.Close();
        }
        catch (Exception ex) when (ex is IOException or InvalidOperationException or ObjectDisposedException)
        {
        }

        var stdout = new StringBuilder();
        var stderr = new StringBuilder();
        object outputGate = new();
        Task stdoutTask = PumpAsync(
            process.StandardOutput,
            stdout,
            onOutputLine,
            outputGate,
            CancellationToken.None);
        Task stderrTask = PumpAsync(
            process.StandardError,
            stderr,
            onErrorLine,
            outputGate,
            CancellationToken.None);

        bool timedOut = false;
        bool canceled = false;
        using (var waitCts = CancellationTokenSource.CreateLinkedTokenSource(ct))
        {
            if (timeout != Timeout.InfiniteTimeSpan && timeout > TimeSpan.Zero)
            {
                waitCts.CancelAfter(timeout);
            }

            try
            {
                await process.WaitForExitAsync(waitCts.Token).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                canceled = ct.IsCancellationRequested;
                timedOut = !canceled;
                CliProcessHost.KillTree(process);
                try
                {
                    await process.WaitForExitAsync(CancellationToken.None)
                        .WaitAsync(TimeSpan.FromSeconds(2))
                        .ConfigureAwait(false);
                }
                catch (Exception ex) when (ex is OperationCanceledException or TimeoutException or InvalidOperationException)
                {
                }
            }
        }

        try
        {
            await Task.WhenAll(stdoutTask, stderrTask)
                .WaitAsync(TimeSpan.FromSeconds(2))
                .ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is TimeoutException or IOException or ObjectDisposedException or InvalidOperationException)
        {
        }

        int exitCode = -1;
        try
        {
            if (process.HasExited)
            {
                exitCode = process.ExitCode;
            }
        }
        catch (InvalidOperationException)
        {
        }

        string standardOutput;
        string standardError;
        lock (outputGate)
        {
            standardOutput = stdout.ToString();
            standardError = stderr.ToString();
        }

        return new CodexProcessResult(exitCode, standardOutput, standardError, timedOut, canceled);
    }

    private static async Task PumpAsync(
        StreamReader reader,
        StringBuilder buffer,
        Action<string>? onLine,
        object gate,
        CancellationToken ct)
    {
        _ = ct;
        try
        {
            while (true)
            {
                string? line = await reader.ReadLineAsync().ConfigureAwait(false);
                if (line is null)
                {
                    break;
                }

                lock (gate)
                {
                    if (buffer.Length < 1024 * 1024)
                    {
                        int remaining = (1024 * 1024) - buffer.Length;
                        int take = Math.Min(line.Length, remaining);
                        buffer.Append(line, 0, take);
                        if (buffer.Length < 1024 * 1024)
                        {
                            buffer.Append('\n');
                        }
                    }
                }

                if (onLine is not null && !string.IsNullOrWhiteSpace(line))
                {
                    try
                    {
                        onLine(line);
                    }
                    catch (Exception)
                    {
                        // Line callbacks must never stop process output draining.
                    }
                }
            }
        }
        catch (Exception ex) when (ex is IOException or ObjectDisposedException or InvalidOperationException)
        {
        }
    }
}
