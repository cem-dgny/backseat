using System.Collections.Concurrent;
using System.Collections.ObjectModel;
using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Net.Sockets;
using System.Security.Cryptography;
using Backseat.Core.Contracts;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;

namespace Backseat.Speech.Zonos;

/// <summary>
/// Downloads, verifies, and stores the pinned ZONOS3-Mini GGUF bundle and the
/// 27 built-in preset voice embeddings under
/// <c>%LOCALAPPDATA%\game-copilot\models\zonos3-mini</c>. Every file streams
/// to a unique <c>.part</c> file with bounded size checks, optional pinned
/// SHA-256 verification, manual allowlisted redirect handling, and atomic
/// promotion. The sidecar executable is reported separately so callers can
/// distinguish missing model weights from a missing <c>zonos3-server.exe</c>.
/// </summary>
public sealed class ZonosModelStore : IZonosModelManager, IDisposable
{
    private const int CopyBufferSize = 81920;
    private const double ProgressStep = 0.01;
    private const string PartFilePattern = "*.part";
    private static readonly TimeSpan DefaultConnectTimeout = TimeSpan.FromSeconds(15);

    private static readonly TimeSpan DefaultStalePartMaxAge = TimeSpan.FromMinutes(10);
    private static readonly HttpClient SharedHttpClient = CreateSharedHttpClient();

    private readonly HttpClient _httpClient;
    private readonly bool _ownsHttpClient;
    private readonly ILogger _logger;
    private readonly IReadOnlyList<ZonosModelArtifact> _coreFiles;
    private readonly IReadOnlyDictionary<string, ZonosModelArtifact> _voices;
    private readonly IReadOnlyList<string> _voiceIds;
    private readonly TimeSpan _stalePartMaxAge;
    private readonly long _totalCoreBytes;
    private readonly long _totalVoiceBytes;
    private readonly long _totalBundleBytes;
    private readonly ConcurrentDictionary<string, SemaphoreSlim> _fileGates = new(StringComparer.OrdinalIgnoreCase);
    private readonly object _stateLock = new();
    private readonly HashSet<CancellationTokenSource> _activeOperations = [];
    private int _activeCoreDownloads;
    private long _downloadedBytes;
    private double _progressFraction;
    private string _lastError = string.Empty;
    private int _disposed;

    public ZonosModelStore(
        ZonosServerOptions? options = null,
        HttpMessageHandler? handler = null,
        ILogger? logger = null,
        Func<string, CancellationToken, ValueTask<IPAddress[]>>? dnsResolver = null)
        : this(
            options ?? new ZonosServerOptions(),
            ZonosModelManifest.CoreFiles,
            ZonosModelManifest.Voices,
            handler,
            logger,
            stalePartMaxAge: null,
            dnsResolver: dnsResolver)
    {
    }

    internal ZonosModelStore(
        ZonosServerOptions options,
        IReadOnlyList<ZonosModelArtifact> coreFiles,
        IReadOnlyDictionary<string, ZonosModelArtifact> voices,
        HttpMessageHandler? handler = null,
        ILogger? logger = null,
        TimeSpan? stalePartMaxAge = null,
        Func<string, CancellationToken, ValueTask<IPAddress[]>>? dnsResolver = null)
    {
        ArgumentNullException.ThrowIfNull(options);
        ArgumentNullException.ThrowIfNull(coreFiles);
        ArgumentNullException.ThrowIfNull(voices);

        ModelDirectory = options.ModelsDirectory;
        ServerExecutablePath = options.ServerExecutablePath;
        _logger = logger ?? NullLogger.Instance;
        if (handler is not null)
        {
            _httpClient = new HttpClient(handler, disposeHandler: false)
            {
                Timeout = System.Threading.Timeout.InfiniteTimeSpan,
            };
            _ownsHttpClient = true;
        }
        else if (dnsResolver is not null)
        {
            _httpClient = new HttpClient(CreateDownloadHandler(dnsResolver), disposeHandler: true)
            {
                Timeout = System.Threading.Timeout.InfiniteTimeSpan,
            };
            _ownsHttpClient = true;
        }
        else
        {
            _httpClient = SharedHttpClient;
            _ownsHttpClient = false;
        }

        var coreCopy = new List<ZonosModelArtifact>(coreFiles.Count);
        foreach (ZonosModelArtifact artifact in coreFiles)
        {
            if (!ZonosModelManifest.TryValidateArtifact(artifact, out string error))
            {
                throw new ArgumentException("Invalid ZONOS3 core artifact: " + error, nameof(coreFiles));
            }

            coreCopy.Add(artifact);
        }

        _coreFiles = coreCopy;

        var voiceCopy = new Dictionary<string, ZonosModelArtifact>(voices.Count, StringComparer.OrdinalIgnoreCase);
        foreach (KeyValuePair<string, ZonosModelArtifact> pair in voices)
        {
            if (!ZonosModelManifest.IsSafeVoiceId(pair.Key))
            {
                throw new ArgumentException($"Invalid ZONOS3 voice ID '{pair.Key}'.", nameof(voices));
            }

            if (!ZonosModelManifest.TryValidateArtifact(pair.Value, out string error))
            {
                throw new ArgumentException($"Invalid ZONOS3 voice artifact for '{pair.Key}': {error}", nameof(voices));
            }

            string key = pair.Key.Trim().ToLowerInvariant();
            if (!voiceCopy.TryAdd(key, pair.Value))
            {
                throw new ArgumentException($"Duplicate ZONOS3 voice ID '{pair.Key}'.", nameof(voices));
            }
        }

        _voices = new ReadOnlyDictionary<string, ZonosModelArtifact>(voiceCopy);
        _voiceIds = [.. voiceCopy.Keys];
        _stalePartMaxAge = stalePartMaxAge ?? DefaultStalePartMaxAge;
        _totalCoreBytes = _coreFiles.Sum(static file => file.SizeBytes);
        _totalVoiceBytes = _voiceIds.Sum(id => _voices[id].SizeBytes);
        _totalBundleBytes = _totalCoreBytes + _totalVoiceBytes;
    }

    public string EngineKey => ZonosPaths.EngineKey;

    public string ModelDirectory { get; }

    public string ModelsDirectory => ModelDirectory;

    public string ServerExecutablePath { get; }

    public string GgufDirectory => Path.Combine(ModelDirectory, "gguf");

    public string VoicesDirectory => Path.Combine(ModelDirectory, "voices");

    public long TotalCoreBytes => _totalCoreBytes;

    public long TotalVoiceBytes => _totalVoiceBytes;

    public long TotalBundleBytes => _totalBundleBytes;

    public string DefaultVoiceId =>
        _voices.ContainsKey(ZonosModelManifest.DefaultVoiceId)
            ? ZonosModelManifest.DefaultVoiceId
            : (_voiceIds.Count > 0 ? _voiceIds[0] : ZonosModelManifest.DefaultVoiceId);

    /// <summary>True when every core GGUF and every built-in preset voice file is present at its exact byte length.</summary>
    public bool AreWeightsInstalled =>
        ZonosPathSafety.IsReparsePointChainSafe(ModelDirectory)
        && AreAllCoreFilesPresent()
        && InstalledVoiceIds().Count == _voiceIds.Count;

    /// <summary>True when the built <c>zonos3-server.exe</c> sidecar binary exists at the configured path.</summary>
    public bool IsServerBinaryInstalled =>
        ZonosPathSafety.IsReparsePointChainSafe(ModelDirectory)
        && ZonosPathSafety.IsReparsePointChainSafe(ServerExecutablePath)
        && ZonosPathSafety.IsUsableFile(ServerExecutablePath, out long length)
        && length > 0;

    /// <summary>True when both the model weights and the sidecar binary are installed.</summary>
    public bool IsReady => AreWeightsInstalled && IsServerBinaryInstalled;

    public string GetCorePath(string fileName)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(fileName);
        string normalized = fileName.Trim().Replace('\\', '/');
        ZonosModelArtifact? artifact = ZonosModelManifest.FindCoreFile(normalized);
        if (artifact is not null)
        {
            return ResolveArtifactPath(artifact);
        }

        foreach (ZonosModelArtifact file in _coreFiles)
        {
            if (string.Equals(file.RelativePath, normalized, StringComparison.OrdinalIgnoreCase)
                || string.Equals(file.FileName, normalized, StringComparison.OrdinalIgnoreCase))
            {
                return ResolveArtifactPath(file);
            }
        }

        if (!ZonosPathSafety.IsSafeRelativePath(normalized))
        {
            throw new ArgumentException($"Unsafe ZONOS3 core path '{fileName}'.", nameof(fileName));
        }

        return ZonosPathSafety.EnsureSafeModelPath(ModelDirectory, normalized, "ZONOS3 core file");
    }

    public string GetVoicePath(string voiceId)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(voiceId);
        if (!ZonosModelManifest.IsSafeVoiceId(voiceId))
        {
            throw new ArgumentException($"Invalid ZONOS3 voice ID '{voiceId}'.", nameof(voiceId));
        }

        string normalized = voiceId.Trim().ToLowerInvariant();
        if (_voices.TryGetValue(normalized, out ZonosModelArtifact? artifact))
        {
            return ResolveArtifactPath(artifact);
        }

        throw new ArgumentException(
            $"Unknown ZONOS3 voice '{voiceId}'. Available voices: {string.Join(", ", _voiceIds)}.",
            nameof(voiceId));
    }

    public TtsEngineDownloadStatus GetStatus()
    {
        long downloadedBytes = 0;
        bool corePresent = _coreFiles.Count > 0;
        foreach (ZonosModelArtifact file in _coreFiles)
        {
            long actual = GetFileLengthOrZero(ResolveArtifactPathOrEmpty(file));
            if (actual == file.SizeBytes)
            {
                downloadedBytes += file.SizeBytes;
            }
            else
            {
                corePresent = false;
                if (actual > 0)
                {
                    downloadedBytes += Math.Min(actual, file.SizeBytes);
                }
            }
        }

        var installedVoices = new List<string>();
        foreach (string voiceId in _voiceIds)
        {
            ZonosModelArtifact artifact = _voices[voiceId];
            long actual = GetFileLengthOrZero(ResolveArtifactPathOrEmpty(artifact));
            if (actual == artifact.SizeBytes)
            {
                downloadedBytes += artifact.SizeBytes;
                installedVoices.Add(voiceId);
            }
            else if (actual > 0)
            {
                downloadedBytes += Math.Min(actual, artifact.SizeBytes);
            }
        }

        bool weightsInstalled = ZonosPathSafety.IsReparsePointChainSafe(ModelDirectory)
            && corePresent
            && installedVoices.Count == _voiceIds.Count;

        bool downloading;
        long activeDownloaded;
        double activeProgress;
        string lastError;
        lock (_stateLock)
        {
            downloading = _activeCoreDownloads > 0;
            activeDownloaded = _downloadedBytes;
            activeProgress = _progressFraction;
            lastError = _lastError;
        }

        if (weightsInstalled)
        {
            return new TtsEngineDownloadStatus(
                TtsEngineDownloadState.Ready,
                true,
                _totalBundleBytes,
                _totalBundleBytes,
                _totalBundleBytes > 0 ? 1.0 : 0.0,
                installedVoices);
        }

        if (downloading)
        {
            long bytes = Math.Clamp(
                Math.Max(downloadedBytes, activeDownloaded),
                0,
                Math.Max(_totalBundleBytes, 0));
            double diskFraction = _totalBundleBytes > 0
                ? (double)downloadedBytes / _totalBundleBytes
                : 0.0;
            double fraction = _totalBundleBytes > 0
                ? Math.Clamp(Math.Max(diskFraction, activeProgress), 0.0, 1.0)
                : 0.0;
            return new TtsEngineDownloadStatus(
                TtsEngineDownloadState.Downloading,
                corePresent,
                bytes,
                _totalBundleBytes,
                fraction,
                installedVoices);
        }

        double progress = _totalBundleBytes > 0
            ? Math.Clamp((double)downloadedBytes / _totalBundleBytes, 0.0, 1.0)
            : 0.0;

        if (!string.IsNullOrEmpty(lastError))
        {
            return new TtsEngineDownloadStatus(
                TtsEngineDownloadState.Error,
                corePresent,
                downloadedBytes,
                _totalBundleBytes,
                progress,
                installedVoices,
                lastError);
        }

        return new TtsEngineDownloadStatus(
            TtsEngineDownloadState.NotDownloaded,
            corePresent,
            downloadedBytes,
            _totalBundleBytes,
            progress,
            installedVoices);
    }

    public async Task<TtsEngineDownloadStatus> EnsureCoreModelsAsync(
        IProgress<double>? progress = null,
        CancellationToken ct = default)
    {
        ThrowIfDisposed();
        lock (_stateLock)
        {
            _activeCoreDownloads++;
            _lastError = string.Empty;
        }

        try
        {
            await EnsureCoreModelsCoreAsync(progress, ct).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex)
        {
            lock (_stateLock)
            {
                _lastError = ex.Message;
            }

            _logger.LogError(ex, "Failed to ensure ZONOS3-Mini models in {Directory}.", ModelDirectory);
            throw;
        }
        finally
        {
            lock (_stateLock)
            {
                _activeCoreDownloads = Math.Max(0, _activeCoreDownloads - 1);
            }
        }

        return GetStatus();
    }

    public async Task<string> EnsureVoiceAsync(
        string voiceId,
        IProgress<double>? progress = null,
        CancellationToken ct = default)
    {
        ThrowIfDisposed();
        ArgumentException.ThrowIfNullOrWhiteSpace(voiceId);
        if (!ZonosModelManifest.IsSafeVoiceId(voiceId))
        {
            throw new ArgumentException($"Invalid ZONOS3 voice ID '{voiceId}'.", nameof(voiceId));
        }

        string normalized = voiceId.Trim().ToLowerInvariant();
        if (!_voices.TryGetValue(normalized, out ZonosModelArtifact? artifact))
        {
            throw new ArgumentException(
                $"Unknown ZONOS3 voice '{voiceId}'. Available voices: {string.Join(", ", _voiceIds)}.",
                nameof(voiceId));
        }

        string destination = ResolveArtifactPath(artifact);
        string? destinationDirectory = Path.GetDirectoryName(destination);
        if (!string.IsNullOrEmpty(destinationDirectory))
        {
            ZonosPathSafety.EnsureNoReparsePointChain(destinationDirectory, "ZONOS3 voice directory");
            Directory.CreateDirectory(destinationDirectory);
            SweepStalePartFiles(destinationDirectory);
        }

        using OperationScope operation = BeginOperation(ct);
        CancellationToken token = operation.Token;
        try
        {
            token.ThrowIfCancellationRequested();
            var monotonic = new MonotonicProgress(progress);
            await EnsureArtifactAsync(artifact, destination, monotonic, token).ConfigureAwait(false);
            lock (_stateLock)
            {
                _lastError = string.Empty;
            }

            return destination;
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex)
        {
            lock (_stateLock)
            {
                _lastError = ex.Message;
            }

            _logger.LogError(
                ex,
                "Failed to ensure ZONOS3 voice {VoiceId} in {Directory}.",
                normalized,
                destinationDirectory ?? ModelDirectory);
            throw;
        }
    }

    public void CancelActiveDownload()
    {
        List<CancellationTokenSource> active;
        lock (_stateLock)
        {
            active = [.. _activeOperations];
        }

        CancelSources(active);
    }

    private static void CancelSources(IEnumerable<CancellationTokenSource> sources)
    {
        foreach (CancellationTokenSource source in sources)
        {
            try
            {
                source.Cancel();
            }
            catch (ObjectDisposedException)
            {
            }
        }
    }

    public void Dispose()
    {
        List<CancellationTokenSource> active;
        lock (_stateLock)
        {
            if (_disposed != 0)
            {
                return;
            }

            _disposed = 1;
            active = [.. _activeOperations];
        }

        CancelSources(active);
        if (_ownsHttpClient)
        {
            _httpClient.Dispose();
        }
    }

    private async Task EnsureCoreModelsCoreAsync(IProgress<double>? progress, CancellationToken ct)
    {
        ZonosPathSafety.EnsureNoReparsePointChain(ModelDirectory, "ZONOS3 models directory");
        Directory.CreateDirectory(ModelDirectory);
        SweepStalePartFiles(ModelDirectory);
        SweepStalePartFiles(GgufDirectory);
        SweepStalePartFiles(VoicesDirectory);

        using OperationScope operation = BeginOperation(ct);
        CancellationToken token = operation.Token;
        token.ThrowIfCancellationRequested();

        var artifacts = new List<ZonosModelArtifact>(_coreFiles.Count + _voiceIds.Count);
        artifacts.AddRange(_coreFiles);
        foreach (string voiceId in _voiceIds)
        {
            artifacts.Add(_voices[voiceId]);
        }

        var pending = new List<ZonosModelArtifact>();
        long completedBytes = 0;
        foreach (ZonosModelArtifact artifact in artifacts)
        {
            string path = ResolveArtifactPath(artifact);
            if (await IsVerifiedFileAsync(path, artifact, token).ConfigureAwait(false))
            {
                completedBytes += artifact.SizeBytes;
            }
            else
            {
                pending.Add(artifact);
            }
        }

        double lastReported = -1.0;
        void Report(long bytes)
        {
            if (progress is null || _totalBundleBytes <= 0)
            {
                return;
            }

            double fraction = Math.Clamp((double)bytes / _totalBundleBytes, 0.0, 1.0);
            if (fraction <= lastReported)
            {
                return;
            }

            lastReported = fraction;
            lock (_stateLock)
            {
                _downloadedBytes = Math.Min(bytes, _totalBundleBytes);
                _progressFraction = fraction;
            }

            progress.Report(fraction);
        }

        lock (_stateLock)
        {
            _downloadedBytes = Math.Min(completedBytes, _totalBundleBytes);
            _progressFraction = _totalBundleBytes > 0
                ? Math.Clamp((double)completedBytes / _totalBundleBytes, 0.0, 1.0)
                : 0.0;
        }

        if (pending.Count == 0)
        {
            progress?.Report(1.0);
            lock (_stateLock)
            {
                _downloadedBytes = _totalBundleBytes;
                _progressFraction = 1.0;
                _lastError = string.Empty;
            }

            return;
        }

        Report(completedBytes);
        foreach (ZonosModelArtifact artifact in pending)
        {
            long baseCompleted = completedBytes;
            long fileSize = artifact.SizeBytes;
            IProgress<double>? fileProgress = progress is null
                ? null
                : new InlineProgress(fraction =>
                {
                    long bytes = baseCompleted
                        + (long)Math.Round(Math.Clamp(fraction, 0.0, 1.0) * fileSize);
                    Report(bytes);
                });
            await EnsureArtifactAsync(artifact, ResolveArtifactPath(artifact), fileProgress, token)
                .ConfigureAwait(false);
            completedBytes += fileSize;
            Report(completedBytes);
        }

        Report(_totalBundleBytes);
        if (_totalBundleBytes <= 0)
        {
            progress?.Report(1.0);
        }

        lock (_stateLock)
        {
            _downloadedBytes = _totalBundleBytes;
            _progressFraction = 1.0;
            _lastError = string.Empty;
        }
    }

    private async Task EnsureArtifactAsync(
        ZonosModelArtifact artifact,
        string destination,
        IProgress<double>? progress,
        CancellationToken token)
    {
        SemaphoreSlim gate = _fileGates.GetOrAdd(destination, static _ => new SemaphoreSlim(1, 1));
        await gate.WaitAsync(token).ConfigureAwait(false);
        try
        {
            if (await IsVerifiedFileAsync(destination, artifact, token).ConfigureAwait(false))
            {
                progress?.Report(1.0);
                return;
            }

            string? directory = Path.GetDirectoryName(destination);
            if (!string.IsNullOrEmpty(directory))
            {
                ZonosPathSafety.EnsureNoReparsePointChain(directory, "ZONOS3 model directory");
                Directory.CreateDirectory(directory);
                SweepStalePartFiles(directory);
            }

            ZonosPathSafety.EnsureNoReparsePointChain(destination, "ZONOS3 model file");

            IReadOnlyList<string> urls = artifact.DownloadUrls;
            var monotonic = new MonotonicProgress(progress);
            for (int index = 0; index < urls.Count; index++)
            {
                token.ThrowIfCancellationRequested();
                string url = urls[index];
                try
                {
                    await DownloadAndVerifyFromUrlAsync(url, destination, artifact, monotonic, token)
                        .ConfigureAwait(false);
                    return;
                }
                catch (OperationCanceledException) when (token.IsCancellationRequested)
                {
                    throw;
                }
                catch (Exception ex)
                {
                    if (index < urls.Count - 1)
                    {
                        _logger.LogWarning(
                            ex,
                            "ZONOS3 download of {FileName} from {Url} failed; trying verified fallback {Fallback}.",
                            artifact.FileName,
                            url,
                            urls[index + 1]);
                        continue;
                    }

                    throw;
                }
            }
        }
        finally
        {
            gate.Release();
        }
    }

    private async Task DownloadAndVerifyFromUrlAsync(
        string url,
        string destination,
        ZonosModelArtifact artifact,
        IProgress<double>? progress,
        CancellationToken token)
    {
        if (!Uri.TryCreate(url, UriKind.Absolute, out Uri? initialUri)
            || !ZonosModelManifest.IsAllowedDownloadUri(initialUri))
        {
            throw new InvalidOperationException($"The ZONOS3 download URL '{url}' is not allowed.");
        }

        string? directory = Path.GetDirectoryName(destination);
        if (!string.IsNullOrEmpty(directory))
        {
            ZonosPathSafety.EnsureNoReparsePointChain(directory, "ZONOS3 model directory");
            Directory.CreateDirectory(directory);
        }

        string partPath = $"{destination}.{Guid.NewGuid():N}.part";
        _logger.LogInformation(
            "Downloading ZONOS3 {FileName} from {Url} to {Destination}.",
            artifact.FileName,
            initialUri,
            destination);
        try
        {
            using HttpResponseMessage response = await SendWithValidatedRedirectsAsync(initialUri, token)
                .ConfigureAwait(false);
            response.EnsureSuccessStatusCode();
            long? declaredBytes = response.Content.Headers.ContentLength;
            if (declaredBytes is long declared && declared > artifact.SizeBytes)
            {
                throw new InvalidDataException(
                    $"ZONOS3 {artifact.FileName} download exceeds expected size: server declared {declared} bytes, expected {artifact.SizeBytes} bytes.");
            }

            long copied = 0;
            double lastReported = 0.0;
            using IncrementalHash? hash = artifact.HasPinnedSha256
                ? IncrementalHash.CreateHash(HashAlgorithmName.SHA256)
                : null;
            await using (var part = new FileStream(
                             partPath,
                             FileMode.CreateNew,
                             FileAccess.Write,
                             FileShare.None,
                             CopyBufferSize,
                             useAsync: true))
            {
                await using Stream content = await response.Content
                    .ReadAsStreamAsync(token)
                    .ConfigureAwait(false);
                byte[] buffer = new byte[CopyBufferSize];
                while (true)
                {
                    token.ThrowIfCancellationRequested();
                    int read = await content
                        .ReadAsync(buffer.AsMemory(0, buffer.Length), token)
                        .ConfigureAwait(false);
                    if (read == 0)
                    {
                        break;
                    }

                    copied += read;
                    if (copied > artifact.SizeBytes)
                    {
                        throw new InvalidDataException(
                            $"ZONOS3 {artifact.FileName} download exceeded expected size of {artifact.SizeBytes} bytes.");
                    }

                    await part.WriteAsync(buffer.AsMemory(0, read), token).ConfigureAwait(false);
                    hash?.AppendData(buffer, 0, read);
                    if (progress is not null)
                    {
                        long denominator = declaredBytes is long known && known > 0
                            ? known
                            : artifact.SizeBytes;
                        double fraction = denominator > 0
                            ? Math.Clamp((double)copied / denominator, 0.0, 1.0)
                            : 0.0;
                        if (fraction > lastReported
                            && (fraction - lastReported >= ProgressStep || copied == artifact.SizeBytes))
                        {
                            progress.Report(fraction);
                            lastReported = fraction;
                        }
                    }
                }

                await part.FlushAsync(token).ConfigureAwait(false);
                part.Flush(flushToDisk: true);
            }

            token.ThrowIfCancellationRequested();
            if (copied <= 0)
            {
                throw new InvalidDataException($"Downloaded file from '{initialUri}' was empty.");
            }

            if (declaredBytes is long declaredTotal && copied != declaredTotal)
            {
                throw new InvalidDataException(
                    $"Downloaded file from '{initialUri}' was truncated: expected {declaredTotal} bytes, got {copied}.");
            }

            if (copied != artifact.SizeBytes)
            {
                throw new InvalidDataException(
                    $"ZONOS3 {artifact.FileName} size mismatch: expected {artifact.SizeBytes} bytes, got {copied}.");
            }

            if (hash is not null)
            {
                string actualSha256 = Convert.ToHexString(hash.GetHashAndReset()).ToLowerInvariant();
                if (!string.Equals(actualSha256, artifact.Sha256, StringComparison.OrdinalIgnoreCase))
                {
                    throw new InvalidDataException(
                        $"ZONOS3 {artifact.FileName} SHA256 mismatch: expected {artifact.Sha256}, got {actualSha256}.");
                }
            }

            if (progress is not null && lastReported < 1.0)
            {
                progress.Report(1.0);
            }

            token.ThrowIfCancellationRequested();
            PublishDownloadedFile(partPath, destination, artifact);

            _logger.LogInformation(
                "Downloaded ZONOS3 {FileName} ({Bytes} bytes) to {Destination}.",
                artifact.FileName,
                copied,
                destination);
        }
        finally
        {
            TryDeleteFile(partPath);
        }
    }

    private async Task<HttpResponseMessage> SendWithValidatedRedirectsAsync(
        Uri initialUri,
        CancellationToken token)
    {
        Uri currentUri = initialUri;
        for (int redirectCount = 0; ; redirectCount++)
        {
            token.ThrowIfCancellationRequested();
            if (!ZonosModelManifest.IsAllowedDownloadUri(currentUri))
            {
                throw new InvalidOperationException($"The ZONOS3 download URL '{currentUri}' is not allowed.");
            }

            using var request = new HttpRequestMessage(HttpMethod.Get, currentUri);
            HttpResponseMessage response = await _httpClient
                .SendAsync(request, HttpCompletionOption.ResponseHeadersRead, token)
                .ConfigureAwait(false);
            bool dispose = true;
            try
            {
                if (response.RequestMessage?.RequestUri is Uri responseUri
                    && !responseUri.Equals(currentUri))
                {
                    throw new InvalidOperationException(
                        "Automatic redirects are not permitted for ZONOS3 model downloads.");
                }

                if (!IsRedirectStatus(response.StatusCode))
                {
                    dispose = false;
                    return response;
                }

                string? rawLocation = null;
                if (response.Headers.NonValidated.TryGetValues("Location", out HeaderStringValues rawValues)
                    && rawValues.Count > 0)
                {
                    if (rawValues.Count > 1)
                    {
                        throw new InvalidOperationException(
                            "The ZONOS3 model server returned multiple redirect Location headers.");
                    }

                    foreach (string value in rawValues)
                    {
                        rawLocation = value;
                        break;
                    }
                }

                if (string.IsNullOrWhiteSpace(rawLocation)
                    || !ZonosModelManifest.IsSafeRedirectLocationHeader(rawLocation))
                {
                    throw new InvalidOperationException(
                        "The ZONOS3 model server returned a missing or disallowed redirect target URL.");
                }

                if (!Uri.TryCreate(rawLocation, UriKind.RelativeOrAbsolute, out Uri? parsedLocation))
                {
                    throw new InvalidOperationException(
                        "The ZONOS3 model server returned an invalid redirect target URL.");
                }

                Uri nextUri = parsedLocation.IsAbsoluteUri
                    ? parsedLocation
                    : new Uri(currentUri, parsedLocation);
                if (!ZonosModelManifest.IsAllowedDownloadUri(nextUri))
                {
                    throw new InvalidOperationException(
                        "The ZONOS3 model server tried to redirect to a disallowed URL.");
                }

                if (redirectCount >= ZonosModelManifest.MaxRedirects)
                {
                    throw new InvalidOperationException(
                        "The ZONOS3 model server returned too many redirects.");
                }

                currentUri = nextUri;
            }
            finally
            {
                if (dispose)
                {
                    response.Dispose();
                }
            }
        }
    }

    private void PublishDownloadedFile(
        string partPath,
        string destination,
        ZonosModelArtifact artifact)
    {
        if (IsVerifiedCachedFile(destination, artifact))
        {
            _logger.LogInformation(
                "ZONOS3 {FileName} was installed concurrently at {Destination}.",
                artifact.FileName,
                destination);
            TryDeleteFile(partPath);
            return;
        }

        try
        {
            File.Move(partPath, destination, overwrite: true);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            if (IsVerifiedCachedFile(destination, artifact))
            {
                _logger.LogInformation(
                    "ZONOS3 {FileName} was installed concurrently at {Destination}.",
                    artifact.FileName,
                    destination);
                TryDeleteFile(partPath);
                return;
            }

            throw;
        }
    }

    private async Task<bool> IsVerifiedFileAsync(
        string path,
        ZonosModelArtifact artifact,
        CancellationToken token)
    {
        if (!ZonosPathSafety.IsUsableFile(path, out long length)
            || length != artifact.SizeBytes)
        {
            return false;
        }

        if (!artifact.HasPinnedSha256)
        {
            return true;
        }

        try
        {
            string actual = await ComputeSha256Async(path, token).ConfigureAwait(false);
            return string.Equals(actual, artifact.Sha256, StringComparison.OrdinalIgnoreCase);
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex) when (ZonosPathSafety.IsFileAccessException(ex))
        {
            return false;
        }
    }

    private static bool IsVerifiedCachedFile(string path, ZonosModelArtifact artifact)
    {
        if (!ZonosPathSafety.IsUsableFile(path, out long length)
            || length != artifact.SizeBytes)
        {
            return false;
        }

        if (!artifact.HasPinnedSha256)
        {
            return true;
        }

        try
        {
            using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read, CopyBufferSize);
            byte[] hash = SHA256.HashData(stream);
            string actual = Convert.ToHexString(hash).ToLowerInvariant();
            return string.Equals(actual, artifact.Sha256, StringComparison.OrdinalIgnoreCase);
        }
        catch (Exception ex) when (ZonosPathSafety.IsFileAccessException(ex))
        {
            return false;
        }
    }

    private static async Task<string> ComputeSha256Async(string path, CancellationToken token)
    {
        await using var stream = new FileStream(
            path,
            FileMode.Open,
            FileAccess.Read,
            FileShare.Read,
            CopyBufferSize,
            useAsync: true);
        byte[] hash = await SHA256.HashDataAsync(stream, token).ConfigureAwait(false);
        return Convert.ToHexString(hash).ToLowerInvariant();
    }

    private void SweepStalePartFiles(string? directory)
    {
        if (string.IsNullOrWhiteSpace(directory) || !Directory.Exists(directory))
        {
            return;
        }

        DateTime cutoffUtc = DateTime.UtcNow - _stalePartMaxAge;
        try
        {
            foreach (string path in Directory.EnumerateFiles(directory, PartFilePattern, SearchOption.TopDirectoryOnly))
            {
                try
                {
                    var info = new FileInfo(path);
                    if (!info.Exists || info.LastWriteTimeUtc >= cutoffUtc)
                    {
                        continue;
                    }

                    info.Delete();
                    _logger.LogInformation("Removed stale ZONOS3 partial download {Path}.", path);
                }
                catch (Exception ex) when (ZonosPathSafety.IsFileAccessException(ex))
                {
                }
            }
        }
        catch (Exception ex) when (ZonosPathSafety.IsFileAccessException(ex))
        {
        }
    }

    private OperationScope BeginOperation(CancellationToken ct)
    {
        CancellationTokenSource linked;
        lock (_stateLock)
        {
            ObjectDisposedException.ThrowIf(_disposed != 0, this);
            linked = CancellationTokenSource.CreateLinkedTokenSource(ct);
            _activeOperations.Add(linked);
        }

        return new OperationScope(this, linked);
    }

    private void EndOperation(CancellationTokenSource source)
    {
        lock (_stateLock)
        {
            _activeOperations.Remove(source);
        }
    }

    private string ResolveArtifactPath(ZonosModelArtifact artifact) =>
        ZonosPathSafety.EnsureSafeModelPath(ModelDirectory, artifact.RelativePath, "ZONOS3 model file");

    private string ResolveArtifactPathOrEmpty(ZonosModelArtifact artifact)
    {
        if (!ZonosPathSafety.TryResolveUnderDirectory(ModelDirectory, artifact.RelativePath, out string fullPath))
        {
            return string.Empty;
        }

        return ZonosPathSafety.IsReparsePointChainSafe(fullPath) ? fullPath : string.Empty;
    }

    private bool AreAllCoreFilesPresent()
    {
        if (_coreFiles.Count == 0)
        {
            return false;
        }

        foreach (ZonosModelArtifact artifact in _coreFiles)
        {
            if (GetFileLengthOrZero(ResolveArtifactPathOrEmpty(artifact)) != artifact.SizeBytes)
            {
                return false;
            }
        }

        return true;
    }

    private List<string> InstalledVoiceIds()
    {
        var installed = new List<string>();
        foreach (string voiceId in _voiceIds)
        {
            ZonosModelArtifact artifact = _voices[voiceId];
            if (GetFileLengthOrZero(ResolveArtifactPathOrEmpty(artifact)) == artifact.SizeBytes)
            {
                installed.Add(voiceId);
            }
        }

        return installed;
    }

    private static long GetFileLengthOrZero(string path)
    {
        if (string.IsNullOrWhiteSpace(path))
        {
            return 0L;
        }

        try
        {
            var info = new FileInfo(path);
            return info.Exists ? info.Length : 0L;
        }
        catch (Exception ex) when (ZonosPathSafety.IsFileAccessException(ex))
        {
            return 0L;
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
        }
    }

    private static bool IsRedirectStatus(HttpStatusCode statusCode) =>
        statusCode is HttpStatusCode.MovedPermanently
            or HttpStatusCode.Found
            or HttpStatusCode.SeeOther
            or HttpStatusCode.TemporaryRedirect
            or HttpStatusCode.PermanentRedirect;

    private static HttpClient CreateSharedHttpClient() =>
        new(CreateDownloadHandler(), disposeHandler: true)
        {
            Timeout = System.Threading.Timeout.InfiniteTimeSpan,
        };

    internal static SocketsHttpHandler CreateDownloadHandler(
        Func<string, CancellationToken, ValueTask<IPAddress[]>>? dnsResolver = null)
    {
        return new SocketsHttpHandler
        {
            AllowAutoRedirect = false,
            UseCookies = false,
            UseProxy = false,
            AutomaticDecompression = DecompressionMethods.None,
            ConnectTimeout = DefaultConnectTimeout,
            PooledConnectionLifetime = TimeSpan.FromMinutes(2),
            ConnectCallback = (context, cancellationToken) =>
                ConnectAsync(context.DnsEndPoint, dnsResolver, cancellationToken),
        };
    }

    internal static async ValueTask<Stream> ConnectAsync(
        DnsEndPoint endpoint,
        Func<string, CancellationToken, ValueTask<IPAddress[]>>? dnsResolver,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(endpoint);
        IPAddress[] addresses;
        try
        {
            addresses = await ResolveAndValidateAddressesAsync(endpoint.Host, dnsResolver, cancellationToken)
                .ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is InvalidOperationException or SocketException)
        {
            throw new HttpRequestException(
                "The ZONOS3 model host could not be resolved to a public network address.",
                ex);
        }

        using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeoutCts.CancelAfter(DefaultConnectTimeout);
        Exception? lastError = null;
        foreach (IPAddress address in addresses)
        {
            var socket = new Socket(address.AddressFamily, SocketType.Stream, ProtocolType.Tcp)
            {
                NoDelay = true,
            };
            try
            {
                await socket.ConnectAsync(address, endpoint.Port, timeoutCts.Token).ConfigureAwait(false);
                try
                {
                    return new NetworkStream(socket, ownsSocket: true);
                }
                catch
                {
                    socket.Dispose();
                    throw;
                }
            }
            catch (Exception ex) when (
                ex is SocketException
                    or OperationCanceledException
                    or IOException
                    or ObjectDisposedException)
            {
                socket.Dispose();
                if (cancellationToken.IsCancellationRequested)
                {
                    throw;
                }

                lastError = ex;
                if (timeoutCts.IsCancellationRequested)
                {
                    break;
                }
            }
            catch
            {
                socket.Dispose();
                throw;
            }
        }

        throw new HttpRequestException("Could not connect to the ZONOS3 model host.", lastError);
    }

    internal static async ValueTask<IPAddress[]> ResolveAndValidateAddressesAsync(
        string host,
        Func<string, CancellationToken, ValueTask<IPAddress[]>>? dnsResolver,
        CancellationToken cancellationToken)
    {
        IPAddress[] addresses = dnsResolver is not null
            ? await dnsResolver(host, cancellationToken).ConfigureAwait(false)
            : await Dns.GetHostAddressesAsync(host, cancellationToken).ConfigureAwait(false);
        if (addresses is null || addresses.Length == 0)
        {
            throw new InvalidOperationException("The ZONOS3 model host could not be resolved.");
        }

        foreach (IPAddress address in addresses)
        {
            if (IsDisallowedDownloadIpAddress(address))
            {
                throw new InvalidOperationException(
                    "The ZONOS3 model host resolved to a non-public network address.");
            }
        }

        return addresses;
    }

    internal static bool IsDisallowedDownloadIpAddress(IPAddress ip)
    {
        ArgumentNullException.ThrowIfNull(ip);
        if (ip.IsIPv4MappedToIPv6)
        {
            return true;
        }

        if (ip.AddressFamily == AddressFamily.InterNetwork)
        {
            byte[] bytes = ip.GetAddressBytes();
            if (bytes.Length != 4)
            {
                return true;
            }

            if (bytes[0] == 0)
            {
                return true;
            }

            if (bytes[0] == 10)
            {
                return true;
            }

            if (bytes[0] == 100 && bytes[1] >= 64 && bytes[1] <= 127)
            {
                return true;
            }

            if (bytes[0] == 127)
            {
                return true;
            }

            if (bytes[0] == 169 && bytes[1] == 254)
            {
                return true;
            }

            if (bytes[0] == 172 && bytes[1] >= 16 && bytes[1] <= 31)
            {
                return true;
            }

            if (bytes[0] == 192 && bytes[1] == 0 && (bytes[2] == 0 || bytes[2] == 2))
            {
                return true;
            }

            if (bytes[0] == 192 && bytes[1] == 168)
            {
                return true;
            }

            if (bytes[0] == 198 && (bytes[1] == 18 || bytes[1] == 19))
            {
                return true;
            }

            if (bytes[0] == 198 && bytes[1] == 51 && bytes[2] == 100)
            {
                return true;
            }

            if (bytes[0] == 203 && bytes[1] == 0 && bytes[2] == 113)
            {
                return true;
            }

            if (bytes[0] >= 224)
            {
                return true;
            }

            return false;
        }

        if (ip.AddressFamily == AddressFamily.InterNetworkV6)
        {
            byte[] bytes = ip.GetAddressBytes();
            if (bytes.Length != 16)
            {
                return true;
            }

            if (ip.Equals(IPAddress.IPv6Any) || ip.Equals(IPAddress.IPv6Loopback))
            {
                return true;
            }

            if (ip.IsIPv6LinkLocal || ip.IsIPv6SiteLocal || ip.IsIPv6Multicast)
            {
                return true;
            }

            if ((bytes[0] & 0xFE) == 0xFC)
            {
                return true;
            }

            if (bytes[0] == 0x20 && bytes[1] == 0x01 && bytes[2] == 0x0D && bytes[3] == 0xB8)
            {
                return true;
            }

            bool firstTenZero = true;
            for (int index = 0; index < 10; index++)
            {
                if (bytes[index] != 0)
                {
                    firstTenZero = false;
                    break;
                }
            }

            if (firstTenZero && bytes[10] == 0 && bytes[11] == 0)
            {
                return true;
            }

            if (firstTenZero && bytes[10] == 0xFF && bytes[11] == 0xFF)
            {
                return true;
            }

            return false;
        }

        return true;
    }

    private void ThrowIfDisposed() => ObjectDisposedException.ThrowIf(Volatile.Read(ref _disposed) != 0, this);

    private sealed class InlineProgress(Action<double> report) : IProgress<double>
    {
        public void Report(double value) => report(value);
    }

    private sealed class MonotonicProgress : IProgress<double>
    {
        private readonly IProgress<double>? _inner;
        private readonly object _gate = new();
        private double _last = -1.0;

        public MonotonicProgress(IProgress<double>? inner)
        {
            _inner = inner;
        }

        public void Report(double value)
        {
            if (_inner is null)
            {
                return;
            }

            double clamped = Math.Clamp(value, 0.0, 1.0);
            lock (_gate)
            {
                if (clamped <= _last)
                {
                    return;
                }

                _last = clamped;
            }

            _inner.Report(clamped);
        }
    }

    private sealed class OperationScope : IDisposable
    {
        private readonly ZonosModelStore _owner;
        private readonly CancellationTokenSource _source;
        private bool _disposed;

        public OperationScope(ZonosModelStore owner, CancellationTokenSource source)
        {
            _owner = owner;
            _source = source;
            Token = source.Token;
        }

        public CancellationToken Token { get; }

        public void Dispose()
        {
            if (_disposed)
            {
                return;
            }

            _disposed = true;
            _owner.EndOperation(_source);
            _source.Dispose();
        }
    }
}
