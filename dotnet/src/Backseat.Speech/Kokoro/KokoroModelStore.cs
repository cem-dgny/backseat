using System.IO.Compression;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;

namespace Backseat.Speech.Kokoro;

public sealed record KokoroModelPaths(string ModelPath, string VoicesArchivePath, string VoicesDirectory);

/// <summary>
/// Reuses or downloads the shared Kokoro v1.0 assets
/// (<c>kokoro-v1.0.onnx</c> and <c>voices-v1.0.bin</c>) and extracts the voices
/// archive into a directory of <c>.npy</c> files for KokoroSharp.
/// </summary>
public sealed class KokoroModelStore
{
    public const string ModelFileName = "kokoro-v1.0.onnx";
    public const string VoicesFileName = "voices-v1.0.bin";
    public const string ModelUrl =
        "https://github.com/thewh1teagle/kokoro-onnx/releases/download/model-files-v1.0/kokoro-v1.0.onnx";
    public const string VoicesUrl =
        "https://github.com/thewh1teagle/kokoro-onnx/releases/download/model-files-v1.0/voices-v1.0.bin";

    private const int CopyBufferSize = 81920;

    private static readonly HttpClient SharedHttpClient = new() { Timeout = TimeSpan.FromSeconds(120) };

    private readonly HttpClient _httpClient;
    private readonly ILogger _logger;
    private readonly string _bundledVoicesDirectory;

    public KokoroModelStore(
        string? modelDirectory = null,
        HttpClient? httpClient = null,
        ILogger? logger = null,
        string? bundledVoicesDirectory = null)
    {
        ModelDirectory = string.IsNullOrWhiteSpace(modelDirectory)
            ? SpeechPaths.KokoroModelsDirectory
            : Path.GetFullPath(modelDirectory);
        _httpClient = httpClient ?? SharedHttpClient;
        _logger = logger ?? NullLogger.Instance;
        _bundledVoicesDirectory = bundledVoicesDirectory ?? Path.Combine(AppContext.BaseDirectory, "voices");
    }

    public string ModelDirectory { get; }

    public string ModelPath => Path.Combine(ModelDirectory, ModelFileName);

    public string VoicesArchivePath => Path.Combine(ModelDirectory, VoicesFileName);

    public string VoicesDirectory => Path.Combine(ModelDirectory, "voices");

    public string BundledVoicesDirectory => _bundledVoicesDirectory;

    public async Task<KokoroModelPaths> EnsureModelsAsync(
        CancellationToken cancellationToken = default,
        IProgress<double>? progress = null)
    {
        cancellationToken.ThrowIfCancellationRequested();
        Directory.CreateDirectory(ModelDirectory);

        bool modelMissing = !IsUsable(ModelPath);
        bool voicesMissing = !IsUsable(VoicesArchivePath)
            && !HasVoiceFiles(VoicesDirectory)
            && !HasVoiceFiles(_bundledVoicesDirectory);
        int totalFiles = (modelMissing ? 1 : 0) + (voicesMissing ? 1 : 0);
        int completedFiles = 0;
        double lastReported = -1;

        void ReportAggregate(double aggregate)
        {
            if (progress is null || totalFiles == 0)
            {
                return;
            }

            double clamped = Math.Clamp(aggregate, 0.0, 1.0);
            if (clamped <= lastReported)
            {
                return;
            }

            lastReported = clamped;
            progress.Report(clamped);
        }

        IProgress<double>? FileProgress()
        {
            if (progress is null || totalFiles == 0)
            {
                return null;
            }

            int completedBefore = completedFiles;
            return new InlineProgress(fraction =>
                ReportAggregate((completedBefore + Math.Clamp(fraction, 0.0, 1.0)) / totalFiles));
        }

        void ReportFileDone()
        {
            if (progress is null || totalFiles == 0)
            {
                return;
            }

            completedFiles++;
            ReportAggregate((double)completedFiles / totalFiles);
        }

        if (modelMissing)
        {
            await DownloadFileAsync(ModelUrl, ModelPath, FileProgress(), cancellationToken).ConfigureAwait(false);
            ReportFileDone();
        }

        cancellationToken.ThrowIfCancellationRequested();

        if (voicesMissing)
        {
            await DownloadFileAsync(VoicesUrl, VoicesArchivePath, FileProgress(), cancellationToken).ConfigureAwait(false);
            ReportFileDone();
        }

        cancellationToken.ThrowIfCancellationRequested();
        string voicesDirectory = ResolveVoicesDirectory(cancellationToken);
        return new KokoroModelPaths(ModelPath, VoicesArchivePath, voicesDirectory);
    }

    public KokoroModelPaths EnsureModels(
        CancellationToken cancellationToken = default,
        IProgress<double>? progress = null) =>
        EnsureModelsAsync(cancellationToken, progress).GetAwaiter().GetResult();

    public string ResolveVoicesDirectory(CancellationToken cancellationToken = default)
    {
        if (HasVoiceFiles(VoicesDirectory))
        {
            return VoicesDirectory;
        }

        if (IsUsable(VoicesArchivePath))
        {
            try
            {
                ExtractVoicesZip(VoicesArchivePath, VoicesDirectory, cancellationToken);
                return VoicesDirectory;
            }
            catch (Exception ex) when (ex is InvalidDataException or IOException)
            {
                _logger.LogWarning(
                    ex,
                    "Could not extract Kokoro voices from {Archive}; checking bundled voices.",
                    VoicesArchivePath);
                if (HasVoiceFiles(_bundledVoicesDirectory))
                {
                    return _bundledVoicesDirectory;
                }

                throw;
            }
        }

        if (HasVoiceFiles(_bundledVoicesDirectory))
        {
            return _bundledVoicesDirectory;
        }

        throw new FileNotFoundException(
            $"Kokoro voices were not found in '{VoicesDirectory}', '{VoicesArchivePath}', or '{_bundledVoicesDirectory}'.",
            VoicesArchivePath);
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

    public static bool HasVoiceFiles(string? directory)
    {
        if (string.IsNullOrWhiteSpace(directory) || !Directory.Exists(directory))
        {
            return false;
        }

        try
        {
            return Directory.EnumerateFiles(directory, "*.npy", SearchOption.TopDirectoryOnly).Any();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or DirectoryNotFoundException)
        {
            return false;
        }
    }

    /// <summary>
    /// Lists installed or bundled voice IDs without downloading, extracting, or
    /// creating any directories.
    /// </summary>
    public IReadOnlyList<string> ListInstalledVoiceIds()
    {
        if (HasVoiceFiles(VoicesDirectory))
        {
            return ListVoiceIds(VoicesDirectory);
        }

        if (HasVoiceFiles(_bundledVoicesDirectory))
        {
            return ListVoiceIds(_bundledVoicesDirectory);
        }

        return [];
    }

    internal static IReadOnlyList<string> ListVoiceIds(string? directory)
    {
        if (string.IsNullOrWhiteSpace(directory) || !Directory.Exists(directory))
        {
            return [];
        }

        try
        {
            var ids = new SortedSet<string>(StringComparer.Ordinal);
            foreach (string file in Directory.EnumerateFiles(directory, "*.npy", SearchOption.TopDirectoryOnly))
            {
                string id = Path.GetFileNameWithoutExtension(file);
                if (!string.IsNullOrWhiteSpace(id))
                {
                    ids.Add(id);
                }
            }

            return ids.ToArray();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or DirectoryNotFoundException or ArgumentException or NotSupportedException)
        {
            return [];
        }
    }

    public static int ExtractVoicesZip(
        string archivePath,
        string outputDirectory,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(archivePath);
        ArgumentException.ThrowIfNullOrWhiteSpace(outputDirectory);
        cancellationToken.ThrowIfCancellationRequested();

        if (HasVoiceFiles(outputDirectory))
        {
            return CountVoiceFiles(outputDirectory);
        }

        string fullOutput = Path.GetFullPath(outputDirectory);
        string? parent = Path.GetDirectoryName(fullOutput);
        if (!string.IsNullOrEmpty(parent))
        {
            Directory.CreateDirectory(parent);
        }

        string staging = fullOutput.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar)
            + ".tmp-" + Guid.NewGuid().ToString("N");
        try
        {
            Directory.CreateDirectory(staging);
            int extracted = 0;
            using (ZipArchive archive = ZipFile.OpenRead(archivePath))
            {
                foreach (ZipArchiveEntry entry in archive.Entries)
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    if (entry.FullName.EndsWith("/", StringComparison.Ordinal))
                    {
                        continue;
                    }

                    if (!entry.Name.EndsWith(".npy", StringComparison.OrdinalIgnoreCase))
                    {
                        continue;
                    }

                    string fileName = Path.GetFileName(entry.Name);
                    if (fileName.Length == 0)
                    {
                        continue;
                    }

                    string destination = Path.Combine(staging, fileName);
                    entry.ExtractToFile(destination, overwrite: true);
                    extracted++;
                }
            }

            if (extracted == 0)
            {
                throw new InvalidDataException($"Kokoro voices archive '{archivePath}' contained no .npy voice files.");
            }

            cancellationToken.ThrowIfCancellationRequested();

            if (HasVoiceFiles(fullOutput))
            {
                // Another process extracted the same archive concurrently.
                return CountVoiceFiles(fullOutput);
            }

            if (Directory.Exists(fullOutput))
            {
                try
                {
                    Directory.Delete(fullOutput, recursive: true);
                }
                catch (IOException) when (HasVoiceFiles(fullOutput))
                {
                    return CountVoiceFiles(fullOutput);
                }
            }

            try
            {
                Directory.Move(staging, fullOutput);
            }
            catch (IOException) when (HasVoiceFiles(fullOutput))
            {
                // Another caller extracted the same archive concurrently.
            }

            return extracted;
        }
        finally
        {
            TryDeleteDirectory(staging);
        }
    }

    private static int CountVoiceFiles(string directory)
    {
        try
        {
            return Directory.EnumerateFiles(directory, "*.npy", SearchOption.TopDirectoryOnly).Count();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or DirectoryNotFoundException)
        {
            return 0;
        }
    }

    private async Task DownloadFileAsync(
        string url,
        string destination,
        IProgress<double>? progress,
        CancellationToken cancellationToken)
    {
        string? directory = Path.GetDirectoryName(Path.GetFullPath(destination));
        if (!string.IsNullOrEmpty(directory))
        {
            Directory.CreateDirectory(directory);
        }

        string partPath = $"{destination}.{Guid.NewGuid():N}.part";
        _logger.LogInformation("Downloading {Url} to {Destination}.", url, destination);
        try
        {
            using HttpResponseMessage response = await _httpClient
                .GetAsync(url, HttpCompletionOption.ResponseHeadersRead, cancellationToken)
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
                await using Stream content = await response.Content.ReadAsStreamAsync(cancellationToken).ConfigureAwait(false);
                await CopyWithProgressAsync(content, part, totalBytes, progress, cancellationToken).ConfigureAwait(false);
            }

            cancellationToken.ThrowIfCancellationRequested();

            if (new FileInfo(partPath).Length <= 0)
            {
                throw new InvalidDataException($"Downloaded file from '{url}' was empty.");
            }

            PublishDownloadedFile(partPath, destination);

            _logger.LogInformation(
                "Downloaded {FileName} ({Bytes} bytes) to {Destination}.",
                Path.GetFileName(destination),
                new FileInfo(destination).Length,
                destination);
        }
        finally
        {
            TryDeleteFile(partPath);
        }
    }

    private void PublishDownloadedFile(string partPath, string destination)
    {
        if (IsUsable(destination))
        {
            _logger.LogInformation(
                "{FileName} was installed concurrently at {Destination}.",
                Path.GetFileName(destination),
                destination);
            TryDeleteFile(partPath);
            return;
        }

        try
        {
            File.Move(partPath, destination, overwrite: false);
            return;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            if (IsUsable(destination))
            {
                _logger.LogInformation(
                    "{FileName} was installed concurrently at {Destination}.",
                    Path.GetFileName(destination),
                    destination);
                return;
            }
        }

        try
        {
            File.Move(partPath, destination, overwrite: true);
        }
        catch (Exception ex) when ((ex is IOException or UnauthorizedAccessException) && IsUsable(destination))
        {
            _logger.LogInformation(
                "{FileName} was installed concurrently at {Destination}.",
                Path.GetFileName(destination),
                destination);
        }
    }

    private static async Task CopyWithProgressAsync(
        Stream source,
        Stream destination,
        long? totalBytes,
        IProgress<double>? progress,
        CancellationToken cancellationToken)
    {
        byte[] buffer = new byte[CopyBufferSize];
        long copied = 0;
        double lastReported = 0;
        int read;
        while ((read = await source.ReadAsync(buffer.AsMemory(0, buffer.Length), cancellationToken).ConfigureAwait(false)) > 0)
        {
            cancellationToken.ThrowIfCancellationRequested();
            await destination.WriteAsync(buffer.AsMemory(0, read), cancellationToken).ConfigureAwait(false);
            copied += read;
            if (progress is not null && totalBytes is > 0)
            {
                double fraction = Math.Clamp((double)copied / totalBytes.Value, 0.0, 1.0);
                if (fraction > lastReported && (fraction - lastReported >= 0.01 || fraction >= 1.0))
                {
                    progress.Report(fraction);
                    lastReported = fraction;
                }
            }
        }
    }

    private sealed class InlineProgress(Action<double> report) : IProgress<double>
    {
        public void Report(double value) => report(value);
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

    private static void TryDeleteDirectory(string path)
    {
        try
        {
            if (Directory.Exists(path))
            {
                Directory.Delete(path, recursive: true);
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // Best effort cleanup.
        }
    }
}
