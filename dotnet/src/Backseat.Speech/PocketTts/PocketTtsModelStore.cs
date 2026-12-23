using System.Collections.Concurrent;
using System.Collections.ObjectModel;
using System.Security.Cryptography;
using Backseat.Core.Contracts;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;

namespace Backseat.Speech.PocketTts;

/// <summary>
/// Downloads, verifies, and stores the pinned Pocket TTS core bundle and
/// per-voice embeddings under
/// <c>%LOCALAPPDATA%\game-copilot\models\pocket-tts\english_2026-04</c>.
/// Every file is streamed to a unique <c>.part</c> file, checked against the
/// exact byte length and SHA-256 from <see cref="PocketTtsModelManifest"/>, then
/// promoted atomically. Primary download failures fall back once to the
/// verified PageEcho mirror when available.
/// </summary>
public sealed class PocketTtsModelStore : IPocketTtsModelManager
{
    private const int CopyBufferSize = 81920;
    private const double ProgressStep = 0.01;
    private const string PartFilePattern = "*.part";

    private static readonly TimeSpan DefaultStalePartMaxAge = TimeSpan.FromMinutes(10);
    private static readonly HttpClient SharedHttpClient = new() { Timeout = TimeSpan.FromSeconds(120) };

    private readonly HttpClient _httpClient;
    private readonly ILogger _logger;
    private readonly IReadOnlyList<PocketTtsModelArtifact> _coreFiles;
    private readonly IReadOnlyDictionary<string, PocketTtsModelArtifact> _voices;
    private readonly IReadOnlyList<string> _voiceIds;
    private readonly TimeSpan _stalePartMaxAge;
    private readonly long _totalCoreBytes;
    private readonly ConcurrentDictionary<string, SemaphoreSlim> _fileGates = new(StringComparer.OrdinalIgnoreCase);
    private readonly object _stateLock = new();
    private readonly HashSet<CancellationTokenSource> _activeOperations = [];
    private int _activeCoreDownloads;
    private long _downloadedBytes;
    private double _progressFraction;
    private string _lastError = string.Empty;

    public PocketTtsModelStore(
        string? modelDirectory = null,
        HttpClient? httpClient = null,
        ILogger? logger = null)
        : this(
            modelDirectory,
            httpClient,
            logger,
            PocketTtsModelManifest.CoreFiles,
            PocketTtsModelManifest.Voices,
            null)
    {
    }

    internal PocketTtsModelStore(
        string? modelDirectory,
        HttpClient? httpClient,
        ILogger? logger,
        IReadOnlyList<PocketTtsModelArtifact> coreFiles,
        IReadOnlyDictionary<string, PocketTtsModelArtifact> voices,
        TimeSpan? stalePartMaxAge = null)
    {
        ArgumentNullException.ThrowIfNull(coreFiles);
        ArgumentNullException.ThrowIfNull(voices);

        ModelDirectory = string.IsNullOrWhiteSpace(modelDirectory)
            ? SpeechPaths.PocketTtsModelsDirectory
            : Path.GetFullPath(modelDirectory);
        _httpClient = httpClient ?? SharedHttpClient;
        _logger = logger ?? NullLogger.Instance;
        _coreFiles = [.. coreFiles];
        var voiceCopy = new Dictionary<string, PocketTtsModelArtifact>(voices.Count, StringComparer.Ordinal);
        foreach (KeyValuePair<string, PocketTtsModelArtifact> pair in voices)
        {
            voiceCopy[pair.Key.Trim().ToLowerInvariant()] = pair.Value;
        }

        _voices = new ReadOnlyDictionary<string, PocketTtsModelArtifact>(voiceCopy);
        _voiceIds = [.. voiceCopy.Keys];
        _stalePartMaxAge = stalePartMaxAge ?? DefaultStalePartMaxAge;
        _totalCoreBytes = _coreFiles.Sum(static file => file.SizeBytes);
    }

    public string ModelDirectory { get; }

    public string VoicesDirectory => Path.Combine(ModelDirectory, "voices");

    public long TotalCoreBytes => _totalCoreBytes;

    public string GetCorePath(string fileName) => Path.Combine(ModelDirectory, fileName);

    public string GetVoicePath(string voiceId)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(voiceId);
        string normalized = voiceId.Trim().ToLowerInvariant();
        return Path.Combine(VoicesDirectory, $"{normalized}.safetensors");
    }

    public PocketTtsModelStatus GetStatus()
    {
        long downloadedBytes = 0;
        bool corePresent = _coreFiles.Count > 0;
        foreach (PocketTtsModelArtifact file in _coreFiles)
        {
            long actual = GetFileLengthOrZero(GetCorePath(file.FileName));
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
            PocketTtsModelArtifact artifact = _voices[voiceId];
            string voicePath = Path.Combine(VoicesDirectory, artifact.FileName);
            if (GetFileLengthOrZero(voicePath) == artifact.SizeBytes)
            {
                installedVoices.Add(voiceId);
            }
        }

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

        if (corePresent)
        {
            return new PocketTtsModelStatus(
                PocketTtsDownloadState.Ready,
                true,
                downloadedBytes,
                _totalCoreBytes,
                _totalCoreBytes > 0 ? 1.0 : 0.0,
                installedVoices);
        }

        if (downloading)
        {
            long bytes = Math.Clamp(
                Math.Max(downloadedBytes, activeDownloaded),
                0,
                Math.Max(_totalCoreBytes, 0));
            double diskFraction = _totalCoreBytes > 0
                ? (double)downloadedBytes / _totalCoreBytes
                : 0.0;
            double fraction = _totalCoreBytes > 0
                ? Math.Clamp(Math.Max(diskFraction, activeProgress), 0.0, 1.0)
                : 0.0;
            return new PocketTtsModelStatus(
                PocketTtsDownloadState.Downloading,
                corePresent,
                bytes,
                _totalCoreBytes,
                fraction,
                installedVoices);
        }

        double progress = _totalCoreBytes > 0
            ? Math.Clamp((double)downloadedBytes / _totalCoreBytes, 0.0, 1.0)
            : 0.0;

        if (!string.IsNullOrEmpty(lastError))
        {
            return new PocketTtsModelStatus(
                PocketTtsDownloadState.Error,
                false,
                downloadedBytes,
                _totalCoreBytes,
                progress,
                installedVoices,
                lastError);
        }

        return new PocketTtsModelStatus(
            PocketTtsDownloadState.NotDownloaded,
            false,
            downloadedBytes,
            _totalCoreBytes,
            progress,
            installedVoices);
    }

    public async Task<PocketTtsModelStatus> EnsureCoreModelsAsync(
        IProgress<double>? progress = null,
        CancellationToken ct = default)
    {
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
            // Cancellation is a clean user abort, not a persistent error state.
            throw;
        }
        catch (Exception ex)
        {
            lock (_stateLock)
            {
                _lastError = ex.Message;
            }

            _logger.LogError(ex, "Failed to ensure Pocket TTS core models in {Directory}.", ModelDirectory);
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

    private async Task EnsureCoreModelsCoreAsync(IProgress<double>? progress, CancellationToken ct)
    {
        Directory.CreateDirectory(ModelDirectory);
        SweepStalePartFiles(ModelDirectory);

        using OperationScope operation = BeginOperation(ct);
        CancellationToken token = operation.Token;
        token.ThrowIfCancellationRequested();

        var pending = new List<PocketTtsModelArtifact>();
        long completedBytes = 0;
        foreach (PocketTtsModelArtifact file in _coreFiles)
        {
            string path = GetCorePath(file.FileName);
            if (await IsVerifiedFileAsync(path, file, token).ConfigureAwait(false))
            {
                completedBytes += file.SizeBytes;
            }
            else
            {
                pending.Add(file);
            }
        }

        double lastReported = -1.0;
        void Report(long bytes)
        {
            if (progress is null || _totalCoreBytes <= 0)
            {
                return;
            }

            double fraction = Math.Clamp((double)bytes / _totalCoreBytes, 0.0, 1.0);
            if (fraction <= lastReported)
            {
                return;
            }

            lastReported = fraction;
            lock (_stateLock)
            {
                _downloadedBytes = bytes;
                _progressFraction = fraction;
            }

            progress.Report(fraction);
        }

        lock (_stateLock)
        {
            _downloadedBytes = completedBytes;
            _progressFraction = _totalCoreBytes > 0
                ? Math.Clamp((double)completedBytes / _totalCoreBytes, 0.0, 1.0)
                : 0.0;
        }

        if (pending.Count == 0)
        {
            progress?.Report(1.0);
            lock (_stateLock)
            {
                _downloadedBytes = _totalCoreBytes;
                _progressFraction = 1.0;
                _lastError = string.Empty;
            }

            return;
        }

        Report(completedBytes);
        foreach (PocketTtsModelArtifact file in pending)
        {
            long baseCompleted = completedBytes;
            long fileSize = file.SizeBytes;
            IProgress<double>? fileProgress = progress is null
                ? null
                : new InlineProgress(fraction =>
                {
                    long bytes = baseCompleted
                        + (long)Math.Round(Math.Clamp(fraction, 0.0, 1.0) * fileSize);
                    Report(bytes);
                });
            await EnsureArtifactAsync(file, GetCorePath(file.FileName), fileProgress, token)
                .ConfigureAwait(false);
            completedBytes += fileSize;
            Report(completedBytes);
        }

        Report(_totalCoreBytes);
        if (_totalCoreBytes <= 0)
        {
            progress?.Report(1.0);
        }

        lock (_stateLock)
        {
            _downloadedBytes = _totalCoreBytes;
            _progressFraction = 1.0;
            _lastError = string.Empty;
        }
    }

    public async Task<string> EnsureVoiceAsync(
        string voiceId,
        IProgress<double>? progress = null,
        CancellationToken ct = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(voiceId);
        string normalized = voiceId.Trim().ToLowerInvariant();
        if (!_voices.TryGetValue(normalized, out PocketTtsModelArtifact? artifact))
        {
            throw new ArgumentException(
                $"Unknown Pocket TTS voice '{voiceId}'. Available voices: {string.Join(", ", _voiceIds)}.",
                nameof(voiceId));
        }

        Directory.CreateDirectory(VoicesDirectory);
        SweepStalePartFiles(VoicesDirectory);

        using OperationScope operation = BeginOperation(ct);
        CancellationToken token = operation.Token;
        try
        {
            token.ThrowIfCancellationRequested();
            string destination = Path.Combine(VoicesDirectory, artifact.FileName);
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
                "Failed to ensure Pocket TTS voice {VoiceId} in {Directory}.",
                normalized,
                VoicesDirectory);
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

        foreach (CancellationTokenSource source in active)
        {
            try
            {
                source.Cancel();
            }
            catch (ObjectDisposedException)
            {
                // Operation completed and disposed concurrently.
            }
        }
    }

    private async Task EnsureArtifactAsync(
        PocketTtsModelArtifact artifact,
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
                Directory.CreateDirectory(directory);
                SweepStalePartFiles(directory);
            }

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
                            "Pocket TTS download of {FileName} from {Url} failed; trying verified mirror {Mirror}.",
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
        PocketTtsModelArtifact artifact,
        IProgress<double>? progress,
        CancellationToken token)
    {
        string? directory = Path.GetDirectoryName(destination);
        if (!string.IsNullOrEmpty(directory))
        {
            Directory.CreateDirectory(directory);
        }

        string partPath = $"{destination}.{Guid.NewGuid():N}.part";
        _logger.LogInformation(
            "Downloading Pocket TTS {FileName} from {Url} to {Destination}.",
            artifact.FileName,
            url,
            destination);
        try
        {
            using HttpResponseMessage response = await _httpClient
                .GetAsync(url, HttpCompletionOption.ResponseHeadersRead, token)
                .ConfigureAwait(false);
            response.EnsureSuccessStatusCode();
            long? declaredBytes = response.Content.Headers.ContentLength;

            await using (var part = new FileStream(
                             partPath,
                             FileMode.Create,
                             FileAccess.Write,
                             FileShare.None,
                             CopyBufferSize,
                             useAsync: true))
            {
                await using Stream content = await response.Content
                    .ReadAsStreamAsync(token)
                    .ConfigureAwait(false);
                await CopyWithProgressAsync(content, part, declaredBytes, progress, token)
                    .ConfigureAwait(false);
            }

            token.ThrowIfCancellationRequested();

            long length = new FileInfo(partPath).Length;
            if (length <= 0)
            {
                throw new InvalidDataException($"Downloaded file from '{url}' was empty.");
            }

            if (declaredBytes is long declared && length != declared)
            {
                throw new InvalidDataException(
                    $"Downloaded file from '{url}' was truncated: expected {declared} bytes, got {length}.");
            }

            if (length != artifact.SizeBytes)
            {
                throw new InvalidDataException(
                    $"Pocket TTS {artifact.FileName} size mismatch: expected {artifact.SizeBytes} bytes, got {length}.");
            }

            string actualSha256 = await ComputeSha256Async(partPath, token).ConfigureAwait(false);
            if (!string.Equals(actualSha256, artifact.Sha256, StringComparison.OrdinalIgnoreCase))
            {
                throw new InvalidDataException(
                    $"Pocket TTS {artifact.FileName} SHA256 mismatch: expected {artifact.Sha256}, got {actualSha256}.");
            }

            token.ThrowIfCancellationRequested();
            PublishDownloadedFile(partPath, destination, artifact);

            _logger.LogInformation(
                "Downloaded Pocket TTS {FileName} ({Bytes} bytes) to {Destination}.",
                artifact.FileName,
                length,
                destination);
        }
        finally
        {
            TryDeleteFile(partPath);
        }
    }

    private void PublishDownloadedFile(string partPath, string destination, PocketTtsModelArtifact artifact)
    {
        if (IsVerifiedCachedFile(destination, artifact))
        {
            _logger.LogInformation(
                "Pocket TTS {FileName} was installed concurrently at {Destination}.",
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
                    "Pocket TTS {FileName} was installed concurrently at {Destination}.",
                    artifact.FileName,
                    destination);
                TryDeleteFile(partPath);
                return;
            }

            throw;
        }
    }

    private static async Task<bool> IsVerifiedFileAsync(
        string path,
        PocketTtsModelArtifact artifact,
        CancellationToken token)
    {
        if (!IsUsable(path))
        {
            return false;
        }

        try
        {
            if (new FileInfo(path).Length != artifact.SizeBytes)
            {
                return false;
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or NotSupportedException or ArgumentException)
        {
            return false;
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
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or NotSupportedException)
        {
            return false;
        }
    }

    private static bool IsVerifiedCachedFile(string path, PocketTtsModelArtifact artifact)
    {
        if (!IsUsable(path))
        {
            return false;
        }

        try
        {
            if (new FileInfo(path).Length != artifact.SizeBytes)
            {
                return false;
            }

            using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read, CopyBufferSize);
            byte[] hash = SHA256.HashData(stream);
            string actual = Convert.ToHexString(hash).ToLowerInvariant();
            return string.Equals(actual, artifact.Sha256, StringComparison.OrdinalIgnoreCase);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or NotSupportedException or ArgumentException)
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

    private static async Task CopyWithProgressAsync(
        Stream source,
        Stream destination,
        long? totalBytes,
        IProgress<double>? progress,
        CancellationToken token)
    {
        byte[] buffer = new byte[CopyBufferSize];
        long copied = 0;
        double lastReported = 0.0;
        int read;
        while ((read = await source.ReadAsync(buffer.AsMemory(0, buffer.Length), token).ConfigureAwait(false)) > 0)
        {
            token.ThrowIfCancellationRequested();
            await destination.WriteAsync(buffer.AsMemory(0, read), token).ConfigureAwait(false);
            copied += read;
            if (progress is not null && totalBytes is > 0)
            {
                double fraction = Math.Clamp((double)copied / totalBytes.Value, 0.0, 1.0);
                if (fraction > lastReported
                    && (fraction - lastReported >= ProgressStep || fraction >= 1.0))
                {
                    progress.Report(fraction);
                    lastReported = fraction;
                }
            }
        }

        if (progress is not null && lastReported < 1.0)
        {
            progress.Report(1.0);
        }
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
                    _logger.LogInformation("Removed stale Pocket TTS partial download {Path}.", path);
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or NotSupportedException or ArgumentException)
                {
                    // Best effort cleanup; another process may still hold the partial file.
                }
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or NotSupportedException or ArgumentException)
        {
            // Best effort sweep; the model directory may be inaccessible.
        }
    }

    private OperationScope BeginOperation(CancellationToken ct)
    {
        var linked = CancellationTokenSource.CreateLinkedTokenSource(ct);
        lock (_stateLock)
        {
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

    private static bool IsUsable(string? path)
    {
        if (string.IsNullOrWhiteSpace(path))
        {
            return false;
        }

        try
        {
            var info = new FileInfo(path);
            return info.Exists && info.Length > 0;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or NotSupportedException or ArgumentException)
        {
            return false;
        }
    }

    private static long GetFileLengthOrZero(string path)
    {
        try
        {
            var info = new FileInfo(path);
            return info.Exists ? info.Length : 0L;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or NotSupportedException or ArgumentException)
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
            // Best effort cleanup.
        }
    }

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
        private readonly PocketTtsModelStore _owner;
        private readonly CancellationTokenSource _source;
        private bool _disposed;

        public OperationScope(PocketTtsModelStore owner, CancellationTokenSource source)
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
