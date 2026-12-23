using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Whisper.net.Ggml;

namespace Backseat.Speech.Whisper;

public sealed record WhisperModelSpec(
    string ModelName,
    string FileName,
    GgmlType? ModelType,
    QuantizationType Quantization,
    string DownloadUrl,
    string? ExplicitPath);

/// <summary>
/// Resolves Whisper model names to whisper.cpp GGML filenames and maintains the
/// shared <c>%LOCALAPPDATA%\game-copilot\models\whisper</c> cache.
/// </summary>
public sealed class WhisperModelStore
{
    public const string DefaultModelName = "large-v3-turbo";
    public const string DefaultModelFileName = "ggml-large-v3-turbo-q5_0.bin";
    public const string GgmlMagic = "lmgg";
    public const string HuggingFaceBaseUrl = "https://huggingface.co/ggerganov/whisper.cpp/resolve/main/";

    private const int CopyBufferSize = 81920;

    private static readonly IReadOnlyDictionary<string, GgmlType> KnownModels = new Dictionary<string, GgmlType>(StringComparer.OrdinalIgnoreCase)
    {
        ["tiny"] = GgmlType.Tiny,
        ["tiny.en"] = GgmlType.TinyEn,
        ["base"] = GgmlType.Base,
        ["base.en"] = GgmlType.BaseEn,
        ["small"] = GgmlType.Small,
        ["small.en"] = GgmlType.SmallEn,
        ["medium"] = GgmlType.Medium,
        ["medium.en"] = GgmlType.MediumEn,
        ["large-v1"] = GgmlType.LargeV1,
        ["large-v2"] = GgmlType.LargeV2,
        ["large-v3"] = GgmlType.LargeV3,
        ["large-v3-turbo"] = GgmlType.LargeV3Turbo,
    };

    private static readonly (string Suffix, QuantizationType Quantization)[] QuantizationSuffixes =
    [
        ("q4_0", QuantizationType.Q4_0),
        ("q4_1", QuantizationType.Q4_1),
        ("q5_0", QuantizationType.Q5_0),
        ("q5_1", QuantizationType.Q5_1),
        ("q8_0", QuantizationType.Q8_0),
    ];

    private static readonly HttpClient SharedHttpClient = new() { Timeout = TimeSpan.FromMinutes(15) };

    private readonly HttpClient _httpClient;
    private readonly ILogger _logger;

    public WhisperModelStore(string? modelDirectory = null, HttpClient? httpClient = null, ILogger? logger = null)
    {
        ModelDirectory = string.IsNullOrWhiteSpace(modelDirectory)
            ? SpeechPaths.WhisperModelsDirectory
            : Path.GetFullPath(modelDirectory);
        _httpClient = httpClient ?? SharedHttpClient;
        _logger = logger ?? NullLogger.Instance;
    }

    public string ModelDirectory { get; }

    public static WhisperModelSpec ResolveSpec(string? modelName)
    {
        string raw = string.IsNullOrWhiteSpace(modelName) ? DefaultModelName : modelName.Trim();

        if (raw.EndsWith(".bin", StringComparison.OrdinalIgnoreCase))
        {
            return ResolveFileSpec(raw);
        }

        string normalized = raw.ToLowerInvariant();
        if (normalized.StartsWith("ggml-", StringComparison.Ordinal))
        {
            normalized = normalized["ggml-".Length..];
        }

        QuantizationType quantization = QuantizationType.NoQuantization;
        bool explicitQuantization = false;
        foreach ((string suffix, QuantizationType candidate) in QuantizationSuffixes)
        {
            string dashed = "-" + suffix;
            if (normalized.EndsWith(dashed, StringComparison.Ordinal))
            {
                quantization = candidate;
                explicitQuantization = true;
                normalized = normalized[..^dashed.Length];
                break;
            }
        }

        bool isKnown = KnownModels.TryGetValue(normalized, out GgmlType modelType);
        if (string.Equals(normalized, "large-v3-turbo", StringComparison.OrdinalIgnoreCase) && !explicitQuantization)
        {
            quantization = QuantizationType.Q5_0;
        }

        string quantizationSuffix = quantization switch
        {
            QuantizationType.NoQuantization => "",
            QuantizationType.Q4_0 => "-q4_0",
            QuantizationType.Q4_1 => "-q4_1",
            QuantizationType.Q5_0 => "-q5_0",
            QuantizationType.Q5_1 => "-q5_1",
            QuantizationType.Q8_0 => "-q8_0",
            _ => "",
        };

        string fileName = $"ggml-{normalized}{quantizationSuffix}.bin";
        return new WhisperModelSpec(
            normalized,
            fileName,
            isKnown ? modelType : null,
            quantization,
            BuildDownloadUrl(fileName),
            ExplicitPath: null);
    }

    public string GetModelPath(string? modelName)
    {
        WhisperModelSpec spec = ResolveSpec(modelName);
        return ResolvePath(spec);
    }

    public async Task<string> EnsureModelAsync(
        string? modelName,
        CancellationToken cancellationToken = default,
        IProgress<double>? progress = null)
    {
        WhisperModelSpec spec = ResolveSpec(modelName);
        string path = ResolvePath(spec);

        if (IsUsableFile(path))
        {
            if (HasValidGgmlMagic(path))
            {
                return path;
            }

            if (spec.ExplicitPath is not null)
            {
                throw new InvalidDataException(
                    $"Whisper model at '{path}' is not a GGML whisper.cpp model (missing '{GgmlMagic}' magic header).");
            }

            _logger.LogWarning("Cached Whisper model {Path} has an invalid GGML header; redownloading.", path);
        }

        await DownloadModelAsync(spec, path, progress, cancellationToken).ConfigureAwait(false);
        return path;
    }

    public string EnsureModel(
        string? modelName,
        CancellationToken cancellationToken = default,
        IProgress<double>? progress = null) =>
        EnsureModelAsync(modelName, cancellationToken, progress).GetAwaiter().GetResult();

    public static bool IsUsableFile(string? path)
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

    public static bool HasValidGgmlMagic(string? path)
    {
        if (string.IsNullOrWhiteSpace(path))
        {
            return false;
        }

        try
        {
            if (!File.Exists(path))
            {
                return false;
            }

            using FileStream stream = File.OpenRead(path);
            Span<byte> header = stackalloc byte[4];
            return stream.Read(header) == 4 && HasValidGgmlMagic(header);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or NotSupportedException or ArgumentException)
        {
            return false;
        }
    }

    public static bool HasValidGgmlMagic(ReadOnlySpan<byte> header) =>
        header.Length >= 4
        && header[0] == (byte)'l'
        && header[1] == (byte)'m'
        && header[2] == (byte)'g'
        && header[3] == (byte)'g';

    private static WhisperModelSpec ResolveFileSpec(string raw)
    {
        string fileName = Path.GetFileName(raw);
        string stem = fileName[..^".bin".Length];
        if (stem.StartsWith("ggml-", StringComparison.OrdinalIgnoreCase))
        {
            stem = stem["ggml-".Length..];
        }

        QuantizationType quantization = QuantizationType.NoQuantization;
        foreach ((string suffix, QuantizationType candidate) in QuantizationSuffixes)
        {
            string dashed = "-" + suffix;
            if (stem.EndsWith(dashed, StringComparison.OrdinalIgnoreCase))
            {
                quantization = candidate;
                stem = stem[..^dashed.Length];
                break;
            }
        }

        bool isKnown = KnownModels.TryGetValue(stem, out GgmlType modelType);
        string quantizationSuffix = quantization switch
        {
            QuantizationType.NoQuantization => "",
            QuantizationType.Q4_0 => "-q4_0",
            QuantizationType.Q4_1 => "-q4_1",
            QuantizationType.Q5_0 => "-q5_0",
            QuantizationType.Q5_1 => "-q5_1",
            QuantizationType.Q8_0 => "-q8_0",
            _ => "",
        };
        string downloadFileName = fileName.StartsWith("ggml-", StringComparison.OrdinalIgnoreCase)
            ? fileName
            : $"ggml-{stem}{quantizationSuffix}.bin";
        string url = isKnown || fileName.StartsWith("ggml-", StringComparison.OrdinalIgnoreCase)
            ? BuildDownloadUrl(downloadFileName)
            : "";

        return new WhisperModelSpec(
            stem,
            fileName,
            isKnown ? modelType : null,
            quantization,
            url,
            ExplicitPath: raw);
    }

    private static string BuildDownloadUrl(string fileName) => HuggingFaceBaseUrl + fileName;

    private string ResolvePath(WhisperModelSpec spec)
    {
        if (spec.ExplicitPath is null)
        {
            return Path.Combine(ModelDirectory, spec.FileName);
        }

        if (Path.IsPathRooted(spec.ExplicitPath))
        {
            return spec.ExplicitPath;
        }

        if (spec.ExplicitPath.Contains('/', StringComparison.Ordinal)
            || spec.ExplicitPath.Contains('\\', StringComparison.Ordinal))
        {
            return Path.GetFullPath(spec.ExplicitPath);
        }

        return Path.Combine(ModelDirectory, spec.ExplicitPath);
    }

    private async Task DownloadModelAsync(
        WhisperModelSpec spec,
        string destination,
        IProgress<double>? progress,
        CancellationToken cancellationToken)
    {
        string? directory = Path.GetDirectoryName(destination);
        if (!string.IsNullOrEmpty(directory))
        {
            Directory.CreateDirectory(directory);
        }

        if (string.IsNullOrEmpty(spec.DownloadUrl))
        {
            throw new FileNotFoundException(
                $"Whisper model '{spec.ModelName}' was not found at '{destination}' and no download URL is known.",
                destination);
        }

        string partPath = $"{destination}.{Guid.NewGuid():N}.part";
        _logger.LogInformation(
            "Downloading Whisper model '{Model}' from {Url} to {Path}.",
            spec.ModelName,
            spec.DownloadUrl,
            destination);

        try
        {
            await using (var part = new FileStream(
                             partPath,
                             FileMode.Create,
                             FileAccess.Write,
                             FileShare.None,
                             CopyBufferSize,
                             useAsync: true))
            {
                await DownloadFreshFromUrlAsync(spec.DownloadUrl, part, progress, cancellationToken).ConfigureAwait(false);
            }

            cancellationToken.ThrowIfCancellationRequested();

            if (!HasValidGgmlMagic(partPath))
            {
                throw new InvalidDataException(
                    $"Downloaded Whisper model '{spec.ModelName}' does not start with the GGML magic header '{GgmlMagic}'.");
            }

            PublishModelFile(partPath, destination, spec, _logger);
            _logger.LogInformation(
                "Whisper model '{Model}' ready at {Path} ({Bytes} bytes).",
                spec.ModelName,
                destination,
                new FileInfo(destination).Length);
        }
        finally
        {
            TryDeleteFile(partPath);
        }
    }

    private static void PublishModelFile(
        string partPath,
        string destination,
        WhisperModelSpec spec,
        ILogger logger)
    {
        if (TryAcceptExistingModel(destination, spec, logger))
        {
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
            if (TryAcceptExistingModel(destination, spec, logger))
            {
                return;
            }
        }

        try
        {
            File.Move(partPath, destination, overwrite: true);
        }
        catch (Exception ex) when ((ex is IOException or UnauthorizedAccessException)
            && TryAcceptExistingModel(destination, spec, logger))
        {
        }
    }

    private static bool TryAcceptExistingModel(string destination, WhisperModelSpec spec, ILogger logger)
    {
        if (!IsUsableFile(destination) || !HasValidGgmlMagic(destination))
        {
            return false;
        }

        logger.LogInformation(
            "Whisper model '{Model}' was installed concurrently at {Path}.",
            spec.ModelName,
            destination);
        return true;
    }

    private async Task DownloadFreshFromUrlAsync(
        string url,
        FileStream part,
        IProgress<double>? progress,
        CancellationToken cancellationToken)
    {
        using HttpResponseMessage response = await _httpClient
            .GetAsync(url, HttpCompletionOption.ResponseHeadersRead, cancellationToken)
            .ConfigureAwait(false);
        response.EnsureSuccessStatusCode();
        long? totalBytes = response.Content.Headers.ContentLength;
        await using Stream content = await response.Content.ReadAsStreamAsync(cancellationToken).ConfigureAwait(false);
        await CopyWithProgressAsync(content, part, totalBytes, progress, cancellationToken).ConfigureAwait(false);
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

        if (progress is not null && totalBytes is > 0 && lastReported < 1.0)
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
