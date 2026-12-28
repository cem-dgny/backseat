using System.Diagnostics;
using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Backseat.Core.Contracts;

namespace Backseat.Core.Updates;

/// <summary>
/// Coordinates release checks, verified installer downloads, and audited
/// silent relaunch for the Inno Setup per-user installation.
/// </summary>
public sealed class AppUpdateService : IAppUpdateService
{
    public const string InstallerVerificationFailedMessage =
        "Downloaded installer failed SHA-256 verification.";

    private const string UserAgentPrefix = "Backseat/";
    private const string AppFolderName = "Backseat";
    private const string UpdatesFolderName = "updates";

    private static readonly UTF8Encoding StrictUtf8 =
        new(encoderShouldEmitUTF8Identifier: false, throwOnInvalidBytes: true);

    private readonly IGitHubReleaseClient _releaseClient;
    private readonly bool _ownsReleaseClient;
    private readonly IUpdateStateStore _stateStore;
    private readonly IClock _clock;
    private readonly HttpClient _downloadClient;
    private readonly string _updateDirectory;
    private readonly Func<ProcessStartInfo, bool> _processStarter;
    private readonly Func<string, CancellationToken, Task<IPAddress[]>>? _dnsResolver;
    private readonly bool _useSystemDnsForDownloads;
    private readonly SemaphoreSlim _stateGate = new(1, 1);
    private readonly SemVer _currentVersion;
    private readonly UpdateInstallMode _installMode;
    private int _disposed;

    public AppUpdateService(
        IGitHubReleaseClient? releaseClient = null,
        IUpdateStateStore? stateStore = null,
        IInstallModeDetector? installModeDetector = null,
        IClock? clock = null,
        HttpMessageHandler? downloadHandler = null,
        string? updateDirectory = null,
        Func<ProcessStartInfo, bool>? processStarter = null,
        Func<string, CancellationToken, Task<IPAddress[]>>? dnsResolver = null,
        SemVer? currentVersionOverride = null,
        bool disposeHandler = false)
    {
        _currentVersion = currentVersionOverride ?? SemVer.GetCurrentAppVersion();
        _updateDirectory = ResolveUpdateDirectory(updateDirectory);
        _releaseClient = releaseClient ?? new GitHubReleaseClient(dnsResolver: dnsResolver);
        _ownsReleaseClient = releaseClient is null;
        _stateStore = stateStore ?? new UpdateStateStore();
        IInstallModeDetector detector = installModeDetector ?? new InstallModeDetector();
        _installMode = SafeDetectInstallMode(detector);
        _clock = clock ?? new SystemClock();
        _downloadClient = new HttpClient(
            downloadHandler ?? UpdateNetworkGuard.CreateHandler(dnsResolver),
            disposeHandler: downloadHandler is null || disposeHandler)
        {
            Timeout = TimeSpan.FromMinutes(15),
        };
        _dnsResolver = dnsResolver;
        _useSystemDnsForDownloads = downloadHandler is null;
        _processStarter = processStarter ?? DefaultProcessStarter;
    }

    public SemVer CurrentVersion => _currentVersion;

    public UpdateInstallMode InstallMode => _installMode;

    public UpdatePreferences GetPreferences()
    {
        ThrowIfDisposed();
        return _stateStore.Load();
    }

    public async Task SavePreferencesAsync(
        bool checkOnStartup,
        bool includePrereleases,
        CancellationToken ct = default)
    {
        ThrowIfDisposed();
        ct.ThrowIfCancellationRequested();

        await _stateGate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            if (Volatile.Read(ref _disposed) != 0)
            {
                return;
            }

            UpdatePreferences current = _stateStore.Load();
            UpdatePreferences updated = current with
            {
                CheckOnStartup = checkOnStartup,
                IncludePrereleases = includePrereleases,
            };
            await _stateStore.SaveAsync(updated, ct).ConfigureAwait(false);
        }
        finally
        {
            _stateGate.Release();
        }
    }

    public bool ShouldRunStartupCheck(DateTimeOffset nowUtc)
    {
        ThrowIfDisposed();
        UpdatePreferences preferences = _stateStore.Load();
        if (!preferences.CheckOnStartup)
        {
            return false;
        }

        if (preferences.LastCheckedUtc is not DateTimeOffset lastChecked)
        {
            return true;
        }

        return nowUtc - lastChecked >= UpdateLimits.StartupCheckInterval;
    }

    public async Task<UpdateCheckResult> CheckForUpdatesAsync(
        bool? includePrereleasesOverride = null,
        bool forceRefresh = false,
        CancellationToken ct = default)
    {
        ThrowIfDisposed();
        ct.ThrowIfCancellationRequested();
        DateTimeOffset checkedAt = _clock.UtcNow;
        UpdatePreferences preferences = _stateStore.Load();
        bool includePrereleases = includePrereleasesOverride
            ?? preferences.ResolveIncludePrereleases(_currentVersion);
        string? storedEtag = forceRefresh ? null : preferences.LastETag;
        string? requestEtag = GitHubReleaseClient.IsValidETag(storedEtag) ? storedEtag : null;

        try
        {
            GitHubReleaseFetchResult fetch = await _releaseClient
                .FetchReleasesAsync(requestEtag, ct)
                .ConfigureAwait(false);
            IReadOnlyList<GitHubReleaseInfo> releases;
            string? etagToStore = fetch.ETag;
            string? rawJsonToStore;

            if (fetch.NotModified)
            {
                if (TryParseCachedReleases(preferences.CachedReleasesJson, out IReadOnlyList<GitHubReleaseInfo> cached))
                {
                    releases = cached;
                    rawJsonToStore = preferences.CachedReleasesJson;
                    etagToStore = fetch.ETag;
                    GitHubReleaseInfo? cachedCandidate = SelectHighestRelease(releases, includePrereleases);
                    bool cachedUpdateAvailable = cachedCandidate is not null
                        && cachedCandidate.Version.CompareTo(_currentVersion) > 0;
                    var cachedResult = new UpdateCheckResult(
                        cachedUpdateAvailable,
                        _currentVersion,
                        _installMode,
                        cachedCandidate,
                        FromCache: true,
                        CheckedAtUtc: checkedAt);
                    await PersistCheckResultAsync(checkedAt, etagToStore, rawJsonToStore, ct).ConfigureAwait(false);
                    return cachedResult;
                }

                GitHubReleaseFetchResult retry = await _releaseClient
                    .FetchReleasesAsync(null, ct)
                    .ConfigureAwait(false);
                if (retry.NotModified)
                {
                    throw new InvalidOperationException("GitHub returned an unexpected not-modified response.");
                }

                releases = retry.Releases;
                etagToStore = retry.ETag;
                rawJsonToStore = retry.RawJson;
            }
            else
            {
                releases = fetch.Releases;
                rawJsonToStore = fetch.RawJson;
            }

            GitHubReleaseInfo? candidate = SelectHighestRelease(releases, includePrereleases);
            bool isUpdateAvailable = candidate is not null
                && candidate.Version.CompareTo(_currentVersion) > 0;
            var result = new UpdateCheckResult(
                isUpdateAvailable,
                _currentVersion,
                _installMode,
                candidate,
                FromCache: false,
                CheckedAtUtc: checkedAt);
            await PersistCheckResultAsync(checkedAt, etagToStore, rawJsonToStore, ct).ConfigureAwait(false);
            return result;
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            return new UpdateCheckResult(
                IsUpdateAvailable: false,
                CurrentVersion: _currentVersion,
                InstallMode: _installMode,
                LatestRelease: null,
                FromCache: false,
                CheckedAtUtc: checkedAt,
                ErrorMessage: BuildFriendlyError(ex));
        }
    }

    public async Task<UpdateDownloadResult> DownloadAndVerifyInstallerAsync(
        GitHubReleaseInfo release,
        IProgress<UpdateDownloadProgress>? progress = null,
        CancellationToken ct = default)
    {
        ThrowIfDisposed();
        ArgumentNullException.ThrowIfNull(release);
        ct.ThrowIfCancellationRequested();

        UpdateAssetInfo? setupAsset = release.SetupAsset;
        UpdateAssetInfo? checksumsAsset = release.ChecksumsAsset;
        if (setupAsset is null || checksumsAsset is null)
        {
            throw new InvalidOperationException("This release does not include a verified Windows installer.");
        }

        string assetName = setupAsset.Name;
        if (!UpdateAssetPatterns.IsValidSetupAssetFileName(assetName)
            || !string.Equals(Path.GetFileName(assetName), assetName, StringComparison.Ordinal))
        {
            throw new InvalidOperationException("The release installer asset name is not valid.");
        }

        if (!UpdateNetworkGuard.IsAllowedDownloadUri(setupAsset.DownloadUrl)
            || !UpdateNetworkGuard.IsAllowedDownloadUri(checksumsAsset.DownloadUrl))
        {
            throw new InvalidOperationException("The release asset URLs are not allowed.");
        }

        string updateDirectory = _updateDirectory;
        UpdatePathSafety.EnsureNoReparsePointsInAncestors(updateDirectory, "The update directory");
        try
        {
            Directory.CreateDirectory(updateDirectory);
        }
        catch (Exception ex) when (
            ex is IOException
                or UnauthorizedAccessException
                or NotSupportedException
                or ArgumentException
                or System.Security.SecurityException)
        {
            throw new InvalidOperationException("Could not create the update directory.", ex);
        }

        UpdatePathSafety.EnsureNoReparsePoint(updateDirectory, "The update directory");
        CleanupStaleFiles(updateDirectory);

        string destinationPath = Path.Combine(updateDirectory, assetName);
        string partPath = Path.Combine(updateDirectory, $"{assetName}.{Guid.NewGuid():N}.part");
        bool moved = false;
        try
        {
            string expectedHashHex = await DownloadChecksumsHashAsync(checksumsAsset, assetName, ct)
                .ConfigureAwait(false);
            byte[] expectedHash = DecodeExpectedHash(expectedHashHex);

            byte[] actualHash;
            using (HttpRequestMessage request = CreateDownloadRequest(setupAsset.DownloadUrl, "application/octet-stream"))
            using (HttpResponseMessage response = await UpdateNetworkGuard.SendWithValidatedRedirectsAsync(
                _downloadClient,
                request,
                UpdateUrlScope.Download,
                _dnsResolver,
                _useSystemDnsForDownloads,
                ct).ConfigureAwait(false))
            {
                if (!response.IsSuccessStatusCode)
                {
                    throw new InvalidOperationException(
                        $"Could not download the installer update (HTTP {(int)response.StatusCode}).");
                }

                actualHash = await UpdateNetworkGuard.DownloadToFileWithSha256Async(
                    response.Content,
                    partPath,
                    UpdateLimits.MaxInstallerBytes,
                    progress,
                    ct).ConfigureAwait(false);
            }

            if (expectedHash.Length != 32
                || actualHash.Length != 32
                || !CryptographicOperations.FixedTimeEquals(actualHash, expectedHash))
            {
                throw new InvalidOperationException(InstallerVerificationFailedMessage);
            }

            UpdatePathSafety.EnsureNoReparsePointsInAncestors(updateDirectory, "The update directory");
            UpdatePathSafety.EnsureNoReparsePoint(partPath, "The installer download part file");
            UpdatePathSafety.EnsureNoReparsePoint(destinationPath, "The update destination");
            try
            {
                File.Move(partPath, destinationPath, overwrite: true);
                moved = true;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                throw new InvalidOperationException("Could not finalize the downloaded installer.", ex);
            }

            string actualHex = Convert.ToHexString(actualHash).ToLowerInvariant();
            return new UpdateDownloadResult(destinationPath, expectedHashHex, actualHex, release.Version, assetName);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch (InvalidOperationException)
        {
            throw;
        }
        catch (Exception ex) when (
            ex is HttpRequestException
                or IOException
                or UnauthorizedAccessException
                or System.Security.SecurityException
                or TimeoutException
                or SocketException)
        {
            throw new InvalidOperationException(
                "Could not download or verify the installer update. Please try again.",
                ex);
        }
        finally
        {
            if (!moved)
            {
                UpdatePathSafety.TryDeleteFile(partPath);
            }
        }
    }

    public bool LaunchVerifiedInstaller(UpdateDownloadResult download)
    {
        ThrowIfDisposed();
        ArgumentNullException.ThrowIfNull(download);
        if (_installMode != UpdateInstallMode.InnoSetupPerUser)
        {
            throw new InvalidOperationException(
                "Automatic update launch is only available for the per-user installer build.");
        }

        if (string.IsNullOrWhiteSpace(download.AssetName)
            || !UpdateAssetPatterns.IsValidSetupAssetFileName(download.AssetName)
            || !UpdatePathSafety.TryNormalizeLocalPath(download.InstallerPath, out string fullPath))
        {
            throw new InvalidOperationException("The downloaded installer name is not valid.");
        }

        fullPath = Path.TrimEndingDirectorySeparator(fullPath);

        string fileName = Path.GetFileName(fullPath);
        if (!string.Equals(fileName, download.AssetName, StringComparison.OrdinalIgnoreCase))
        {
            throw new InvalidOperationException("The downloaded installer path does not match the verified asset.");
        }

        string? parent = Path.GetDirectoryName(fullPath);
        if (parent is null
            || !string.Equals(
                Path.TrimEndingDirectorySeparator(parent),
                _updateDirectory,
                StringComparison.OrdinalIgnoreCase))
        {
            throw new InvalidOperationException("The downloaded installer is outside the update directory.");
        }

        UpdatePathSafety.EnsureNoReparsePointsInAncestors(_updateDirectory, "The update directory");
        UpdatePathSafety.EnsureNoReparsePoint(fullPath, "The downloaded installer");
        if (!File.Exists(fullPath))
        {
            throw new InvalidOperationException("The downloaded installer could not be found.");
        }

        byte[] expectedHash = DecodeExpectedHash(download.ExpectedSha256);
        byte[] actualHash = ComputeFileSha256(fullPath);
        if (expectedHash.Length != 32
            || actualHash.Length != 32
            || !CryptographicOperations.FixedTimeEquals(actualHash, expectedHash))
        {
            throw new InvalidOperationException(InstallerVerificationFailedMessage);
        }

        var startInfo = new ProcessStartInfo
        {
            FileName = fullPath,
            UseShellExecute = false,
            WorkingDirectory = _updateDirectory,
        };
        startInfo.ArgumentList.Add("/SILENT");
        startInfo.ArgumentList.Add("/CLOSEAPPLICATIONS");
        startInfo.ArgumentList.Add("/SUPPRESSMSGBOXES");
        startInfo.ArgumentList.Add("/NORESTART");
        startInfo.ArgumentList.Add("/RELAUNCH=1");

        try
        {
            return _processStarter(startInfo);
        }
        catch (Exception ex) when (
            ex is System.ComponentModel.Win32Exception
                or InvalidOperationException
                or IOException
                or UnauthorizedAccessException
                or ObjectDisposedException)
        {
            return false;
        }
    }

    public Uri GetSafeReleasePageUri(GitHubReleaseInfo? release)
    {
        ThrowIfDisposed();
        if (release is not null)
        {
            if (UpdateNetworkGuard.IsAllowedReleasePageUri(release.HtmlUrl))
            {
                return release.HtmlUrl;
            }

            var canonical = new Uri(
                $"{UpdateLimits.ReleasesHtmlUrl}/tag/{release.Version.ToTagString()}",
                UriKind.Absolute);
            if (UpdateNetworkGuard.IsAllowedReleasePageUri(canonical))
            {
                return canonical;
            }
        }

        return new Uri(UpdateLimits.ReleasesHtmlUrl, UriKind.Absolute);
    }

    public void Dispose()
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0)
        {
            return;
        }

        _downloadClient.Dispose();
        if (_ownsReleaseClient && _releaseClient is IDisposable disposableReleaseClient)
        {
            disposableReleaseClient.Dispose();
        }

        GC.SuppressFinalize(this);
    }

    private async Task PersistCheckResultAsync(
        DateTimeOffset checkedAt,
        string? etag,
        string? rawJson,
        CancellationToken ct)
    {
        if (Volatile.Read(ref _disposed) != 0)
        {
            return;
        }

        try
        {
            await _stateGate.WaitAsync(ct).ConfigureAwait(false);
            try
            {
                if (Volatile.Read(ref _disposed) != 0)
                {
                    return;
                }

                UpdatePreferences current = _stateStore.Load();
                UpdatePreferences updated = current with
                {
                    LastCheckedUtc = checkedAt,
                    LastETag = GitHubReleaseClient.IsValidETag(etag) ? etag : null,
                    CachedReleasesJson = rawJson,
                };
                await _stateStore.SaveAsync(updated, ct).ConfigureAwait(false);
            }
            finally
            {
                _stateGate.Release();
            }
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            // The update result is already known; treat state persistence as best-effort.
        }
        catch (Exception ex) when (
            ex is IOException
                or UnauthorizedAccessException
                or NotSupportedException
                or InvalidOperationException
                or System.Security.SecurityException
                or ArgumentException)
        {
            // Best-effort state persistence; update check results remain usable.
        }
    }

    private async Task<string> DownloadChecksumsHashAsync(
        UpdateAssetInfo checksumsAsset,
        string assetName,
        CancellationToken ct)
    {
        using HttpRequestMessage request = CreateDownloadRequest(checksumsAsset.DownloadUrl, "text/plain");
        using HttpResponseMessage response = await UpdateNetworkGuard.SendWithValidatedRedirectsAsync(
            _downloadClient,
            request,
            UpdateUrlScope.Download,
            _dnsResolver,
            _useSystemDnsForDownloads,
            ct).ConfigureAwait(false);

        if (!response.IsSuccessStatusCode)
        {
            throw new InvalidOperationException(
                $"Could not download the installer checksum file (HTTP {(int)response.StatusCode}).");
        }

        byte[] bytes = await UpdateNetworkGuard
            .ReadBytesBoundedAsync(response.Content, UpdateLimits.MaxChecksumsBytes, ct)
            .ConfigureAwait(false);
        string content;
        try
        {
            content = StrictUtf8.GetString(bytes);
            if (content.Length > 0 && content[0] == '\uFEFF')
            {
                content = content[1..];
            }
        }
        catch (DecoderFallbackException ex)
        {
            throw new InvalidOperationException("The installer checksum file is not valid UTF-8.", ex);
        }

        if (!Sha256SumsParser.TryGetExpectedSha256(content, assetName, out string expectedHashHex))
        {
            throw new InvalidOperationException("Could not verify the installer checksum file.");
        }

        return expectedHashHex;
    }

    private HttpRequestMessage CreateDownloadRequest(Uri uri, string accept)
    {
        var request = new HttpRequestMessage(HttpMethod.Get, uri);
        request.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue(accept));
        request.Headers.TryAddWithoutValidation("User-Agent", $"{UserAgentPrefix}{_currentVersion}");
        return request;
    }

    private static void CleanupStaleFiles(string updateDirectory)
    {
        List<string> files;
        try
        {
            files = Directory.EnumerateFiles(updateDirectory, "*", SearchOption.TopDirectoryOnly).ToList();
        }
        catch (Exception ex) when (
            ex is IOException
                or UnauthorizedAccessException
                or DirectoryNotFoundException
                or NotSupportedException)
        {
            return;
        }

        foreach (string file in files)
        {
            string fileName = Path.GetFileName(file);
            bool isPartFile = fileName.EndsWith(".part", StringComparison.OrdinalIgnoreCase);
            bool isStaleInstaller = fileName.EndsWith(".exe", StringComparison.OrdinalIgnoreCase);
            if (!isPartFile && !isStaleInstaller)
            {
                continue;
            }

            if (!UpdatePathSafety.TryGetIsReparsePoint(file, out bool isReparse) || isReparse)
            {
                continue;
            }

            UpdatePathSafety.TryDeleteFile(file);
        }
    }

    private static byte[] DecodeExpectedHash(string? expectedHex)
    {
        if (string.IsNullOrWhiteSpace(expectedHex) || expectedHex.Length != 64)
        {
            throw new InvalidOperationException(InstallerVerificationFailedMessage);
        }

        try
        {
            return Convert.FromHexString(expectedHex);
        }
        catch (FormatException)
        {
            throw new InvalidOperationException(InstallerVerificationFailedMessage);
        }
    }

    private static byte[] ComputeFileSha256(string path)
    {
        try
        {
            using var stream = new FileStream(
                path,
                FileMode.Open,
                FileAccess.Read,
                FileShare.Read,
                bufferSize: 81920,
                FileOptions.SequentialScan);
            if (stream.Length > UpdateLimits.MaxInstallerBytes)
            {
                throw new InvalidOperationException(InstallerVerificationFailedMessage);
            }

            return SHA256.HashData(stream);
        }
        catch (Exception ex) when (
            ex is IOException
                or UnauthorizedAccessException
                or System.Security.SecurityException)
        {
            throw new InvalidOperationException("Could not verify the downloaded installer.", ex);
        }
    }

    private static GitHubReleaseInfo? SelectHighestRelease(
        IReadOnlyList<GitHubReleaseInfo> releases,
        bool includePrereleases)
    {
        GitHubReleaseInfo? candidate = null;
        foreach (GitHubReleaseInfo release in releases)
        {
            if (release is null)
            {
                continue;
            }

            if (!includePrereleases && (release.IsPrerelease || release.Version.IsPrerelease))
            {
                continue;
            }

            if (candidate is null || release.Version.CompareTo(candidate.Version) > 0)
            {
                candidate = release;
            }
        }

        return candidate;
    }

    private static bool TryParseCachedReleases(string? cachedJson, out IReadOnlyList<GitHubReleaseInfo> releases)
    {
        releases = Array.Empty<GitHubReleaseInfo>();
        if (string.IsNullOrWhiteSpace(cachedJson))
        {
            return false;
        }

        if (Encoding.UTF8.GetByteCount(cachedJson) > UpdateLimits.MaxReleasesJsonBytes)
        {
            return false;
        }

        try
        {
            releases = GitHubReleaseClient.ParseReleases(cachedJson);
            return true;
        }
        catch (Exception ex) when (
            ex is JsonException or InvalidOperationException or FormatException or ArgumentException)
        {
            releases = Array.Empty<GitHubReleaseInfo>();
            return false;
        }
    }

    private static string BuildFriendlyError(Exception ex) => ex switch
    {
        GitHubReleaseApiException api when api.IsRateLimited =>
            "GitHub is temporarily limiting update checks. Please try again later.",
        GitHubReleaseApiException api =>
            $"GitHub could not complete the update check right now (HTTP {(int)api.StatusCode}). Please try again later.",
        HttpRequestException or SocketException =>
            "Could not reach GitHub to check for updates. Check your internet connection and try again.",
        IOException =>
            "Could not read the update information from GitHub. Please try again later.",
        TimeoutException or TaskCanceledException =>
            "The update check timed out. Please try again later.",
        JsonException or InvalidOperationException or FormatException =>
            "GitHub returned an unexpected update response. Please try again later.",
        _ => "Could not check for updates right now. Please try again later.",
    };

    private static bool DefaultProcessStarter(ProcessStartInfo startInfo) =>
        StartProcess(startInfo);

    private static bool StartProcess(ProcessStartInfo startInfo)
    {
        using Process? process = Process.Start(startInfo);
        return process is not null;
    }

    private static UpdateInstallMode SafeDetectInstallMode(IInstallModeDetector detector)
    {
        try
        {
            return detector.Detect();
        }
        catch (Exception ex) when (
            ex is IOException
                or UnauthorizedAccessException
                or System.Security.SecurityException
                or PlatformNotSupportedException
                or InvalidOperationException)
        {
            return UpdateInstallMode.PortableOrDev;
        }
    }

    private static string ResolveUpdateDirectory(string? configured)
    {
        string path;
        if (configured is not null)
        {
            if (!UpdatePathSafety.TryNormalizeLocalPath(configured, out string normalizedConfigured))
            {
                throw new ArgumentException(
                    "The update directory must be an absolute local Windows drive path.",
                    nameof(configured));
            }

            path = normalizedConfigured;
        }
        else
        {
            string localAppData = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
            if (string.IsNullOrWhiteSpace(localAppData))
            {
                localAppData = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
            }

            if (!UpdatePathSafety.TryNormalizeLocalPath(
                Path.Combine(localAppData, AppFolderName, UpdatesFolderName),
                out string normalizedDefault))
            {
                throw new InvalidOperationException("The default update directory path is not valid.");
            }

            path = normalizedDefault;
        }

        return Path.TrimEndingDirectorySeparator(path);
    }

    private void ThrowIfDisposed()
    {
        ObjectDisposedException.ThrowIf(Volatile.Read(ref _disposed) != 0, this);
    }
}
