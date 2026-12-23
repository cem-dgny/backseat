using System.Security.Cryptography;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;

namespace Backseat.Speech.Vad;

/// <summary>
/// Reuses or downloads the pinned Silero VAD v5.1.2 ONNX model into
/// <c>%LOCALAPPDATA%\game-copilot\models\vad\silero_vad.onnx</c>.
/// </summary>
public sealed class SileroVadModelStore
{
    public const string ModelFileName = "silero_vad.onnx";
    public const string ModelUrl =
        "https://github.com/snakers4/silero-vad/raw/v5.1.2/src/silero_vad/data/silero_vad.onnx";
    public const string ExpectedSha256 =
        "2623a2953f6ff3d2c1e61740c6cdb7168133479b267dfef114a4a3cc5bdd788f";
    public const long ExpectedSizeBytes = 2327524;

    private const int CopyBufferSize = 81920;
    private const double ProgressStep = 0.01;
    private static readonly TimeSpan StalePartMaxAge = TimeSpan.FromMinutes(10);

    private static readonly HttpClient SharedHttpClient = new() { Timeout = TimeSpan.FromSeconds(120) };

    private readonly HttpClient _httpClient;
    private readonly ILogger _logger;
    private readonly string _expectedSha256;
    private readonly long _expectedSizeBytes;

    public SileroVadModelStore(
        string? modelDirectory = null,
        HttpClient? httpClient = null,
        ILogger? logger = null)
        : this(modelDirectory, httpClient, logger, ExpectedSha256, ExpectedSizeBytes)
    {
    }

    internal SileroVadModelStore(
        string? modelDirectory,
        HttpClient? httpClient,
        ILogger? logger,
        string expectedSha256,
        long expectedSizeBytes)
    {
        ModelDirectory = string.IsNullOrWhiteSpace(modelDirectory)
            ? SpeechPaths.VadModelsDirectory
            : Path.GetFullPath(modelDirectory);
        _httpClient = httpClient ?? SharedHttpClient;
        _logger = logger ?? NullLogger.Instance;
        _expectedSha256 = expectedSha256;
        _expectedSizeBytes = expectedSizeBytes;
    }

    public string ModelDirectory { get; }

    public string ModelPath => Path.Combine(ModelDirectory, ModelFileName);

    public async Task<string> EnsureModelAsync(
        IProgress<double>? progress = null,
        CancellationToken ct = default)
    {
        ct.ThrowIfCancellationRequested();

        if (IsUsable(ModelPath))
        {
            if (await IsVerifiedModelAsync(ModelPath, ct).ConfigureAwait(false))
            {
                progress?.Report(1.0);
                return ModelPath;
            }

            _logger.LogWarning(
                "Cached Silero VAD model {Path} failed verification; redownloading.",
                ModelPath);
        }

        Directory.CreateDirectory(ModelDirectory);
        SweepStalePartFiles();
        string partPath = $"{ModelPath}.{Guid.NewGuid():N}.part";
        _logger.LogInformation("Downloading {Url} to {Destination}.", ModelUrl, ModelPath);
        try
        {
            using HttpResponseMessage response = await _httpClient
                .GetAsync(ModelUrl, HttpCompletionOption.ResponseHeadersRead, ct)
                .ConfigureAwait(false);
            response.EnsureSuccessStatusCode();
            long? totalBytes = response.Content.Headers.ContentLength;

            await using (var part = new FileStream(
                             partPath,
                             FileMode.Create,
                             FileAccess.Write,
                             FileShare.None,
                             CopyBufferSize,
                             useAsync: true))
            {
                await using Stream content = await response.Content
                    .ReadAsStreamAsync(ct)
                    .ConfigureAwait(false);
                await CopyWithProgressAsync(content, part, totalBytes, progress, ct)
                    .ConfigureAwait(false);
            }

            ct.ThrowIfCancellationRequested();

            long length = new FileInfo(partPath).Length;
            if (length <= 0)
            {
                throw new InvalidDataException($"Downloaded file from '{ModelUrl}' was empty.");
            }

            if (totalBytes is long declaredBytes && length != declaredBytes)
            {
                throw new InvalidDataException(
                    $"Downloaded file from '{ModelUrl}' was truncated: expected {declaredBytes} bytes, got {length}.");
            }

            if (length != _expectedSizeBytes)
            {
                throw new InvalidDataException(
                    $"Silero VAD model size mismatch: expected {_expectedSizeBytes} bytes, got {length}.");
            }

            string actualSha256 = await ComputeSha256Async(partPath, ct).ConfigureAwait(false);
            if (!string.Equals(actualSha256, _expectedSha256, StringComparison.OrdinalIgnoreCase))
            {
                throw new InvalidDataException(
                    $"Silero VAD model SHA256 mismatch: expected {_expectedSha256}, got {actualSha256}.");
            }

            ct.ThrowIfCancellationRequested();
            await PublishDownloadedFileAsync(partPath, ModelPath, ct).ConfigureAwait(false);

            _logger.LogInformation(
                "Downloaded {FileName} ({Bytes} bytes) to {Destination}.",
                ModelFileName,
                length,
                ModelPath);
        }
        finally
        {
            TryDeleteFile(partPath);
        }

        return ModelPath;
    }

    public static bool IsUsable(string? path)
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

    internal static async Task<string> ComputeSha256Async(string path, CancellationToken ct = default)
    {
        await using FileStream stream = new(
            path,
            FileMode.Open,
            FileAccess.Read,
            FileShare.Read,
            CopyBufferSize,
            useAsync: true);
        byte[] hash = await SHA256.HashDataAsync(stream, ct).ConfigureAwait(false);
        return Convert.ToHexString(hash).ToLowerInvariant();
    }

    private async Task<bool> IsVerifiedModelAsync(string path, CancellationToken ct)
    {
        if (!IsUsable(path))
        {
            return false;
        }

        try
        {
            if (new FileInfo(path).Length != _expectedSizeBytes)
            {
                return false;
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or NotSupportedException or ArgumentException)
        {
            return false;
        }

        return await MatchesExpectedHashAsync(path, ct).ConfigureAwait(false);
    }

    private async Task<bool> MatchesExpectedHashAsync(string path, CancellationToken ct)
    {
        try
        {
            string actual = await ComputeSha256Async(path, ct).ConfigureAwait(false);
            return string.Equals(actual, _expectedSha256, StringComparison.OrdinalIgnoreCase);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or NotSupportedException)
        {
            return false;
        }
    }

    private async Task PublishDownloadedFileAsync(string partPath, string destination, CancellationToken ct)
    {
        if (await IsVerifiedModelAsync(destination, ct).ConfigureAwait(false))
        {
            LogConcurrentInstall(destination);
            TryDeleteFile(partPath);
            return;
        }

        try
        {
            File.Move(partPath, destination, overwrite: true);
            return;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            if (await IsVerifiedModelAsync(destination, ct).ConfigureAwait(false))
            {
                LogConcurrentInstall(destination);
                TryDeleteFile(partPath);
                return;
            }

            throw;
        }
    }

    private void SweepStalePartFiles()
    {
        DateTime cutoffUtc = DateTime.UtcNow - StalePartMaxAge;
        try
        {
            foreach (string path in Directory.EnumerateFiles(
                         ModelDirectory,
                         $"{ModelFileName}.*.part",
                         SearchOption.TopDirectoryOnly))
            {
                try
                {
                    var info = new FileInfo(path);
                    if (!info.Exists || info.LastWriteTimeUtc >= cutoffUtc)
                    {
                        continue;
                    }

                    info.Delete();
                    _logger.LogInformation(
                        "Removed stale Silero VAD partial download {Path}.",
                        path);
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

    private void LogConcurrentInstall(string destination)
    {
        _logger.LogInformation(
            "{FileName} was installed concurrently at {Destination}.",
            ModelFileName,
            destination);
    }

    private static async Task CopyWithProgressAsync(
        Stream source,
        Stream destination,
        long? totalBytes,
        IProgress<double>? progress,
        CancellationToken ct)
    {
        byte[] buffer = new byte[CopyBufferSize];
        long copied = 0;
        double lastReported = 0;
        int read;
        while ((read = await source.ReadAsync(buffer.AsMemory(0, buffer.Length), ct).ConfigureAwait(false)) > 0)
        {
            ct.ThrowIfCancellationRequested();
            await destination.WriteAsync(buffer.AsMemory(0, read), ct).ConfigureAwait(false);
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
}
