using System.Collections.Concurrent;
using System.Text;
using System.Text.Json;
using Backseat.Core.Contracts;

namespace Backseat.Speech.Supertonic;

/// <summary>
/// Parsed Supertonic 3 voice style tensors. <see cref="Ttl"/> is the flattened
/// <c>style_ttl</c> tensor shaped <c>[1, 50, 256]</c> (12,800 floats) and
/// <see cref="Dp"/> is the flattened <c>style_dp</c> tensor shaped
/// <c>[1, 8, 16]</c> (128 floats).
/// </summary>
public sealed class SupertonicVoiceStyle
{
    public const int TtlBatch = 1;
    public const int TtlDim1 = 50;
    public const int TtlDim2 = 256;
    public const int TtlElements = TtlBatch * TtlDim1 * TtlDim2;

    public const int DpBatch = 1;
    public const int DpDim1 = 8;
    public const int DpDim2 = 16;
    public const int DpElements = DpBatch * DpDim1 * DpDim2;

    public static readonly int[] TtlShape = [TtlBatch, TtlDim1, TtlDim2];
    public static readonly int[] DpShape = [DpBatch, DpDim1, DpDim2];

    public SupertonicVoiceStyle(string voiceId, float[] ttl, float[] dp)
    {
        ArgumentNullException.ThrowIfNull(voiceId);
        ArgumentNullException.ThrowIfNull(ttl);
        ArgumentNullException.ThrowIfNull(dp);
        if (ttl.Length != TtlElements)
        {
            throw new ArgumentException(
                $"Supertonic style_ttl must contain {TtlElements} floats, got {ttl.Length}.",
                nameof(ttl));
        }

        if (dp.Length != DpElements)
        {
            throw new ArgumentException(
                $"Supertonic style_dp must contain {DpElements} floats, got {dp.Length}.",
                nameof(dp));
        }

        VoiceId = voiceId;
        Ttl = ttl;
        Dp = dp;
    }

    /// <summary>Normalized uppercase voice ID (for example "F1").</summary>
    public string VoiceId { get; }

    /// <summary>Flattened <c>style_ttl</c> tensor shaped [1, 50, 256].</summary>
    public float[] Ttl { get; }

    /// <summary>Flattened <c>style_dp</c> tensor shaped [1, 8, 16].</summary>
    public float[] Dp { get; }
}

/// <summary>
/// Loads cached Supertonic 3 <c>voice_styles/&lt;voice&gt;.json</c> files through
/// <see cref="ISupertonicModelManager"/> / <see cref="SupertonicModelStore"/>.
/// Parsing strictly validates the <c>style_ttl</c> [1, 50, 256] and
/// <c>style_dp</c> [1, 8, 16] float32 tensor shapes, and parsed styles are
/// cached per voice ID keyed by the file's last-write time and byte length.
/// </summary>
public sealed class SupertonicVoiceStyleLoader
{
    private readonly ISupertonicModelManager _modelManager;
    private readonly Func<string, string>? _voicePathResolver;
    private readonly ConcurrentDictionary<string, CacheEntry> _cache =
        new(StringComparer.OrdinalIgnoreCase);

    public SupertonicVoiceStyleLoader(
        ISupertonicModelManager? modelManager = null,
        Func<string, string>? voicePathResolver = null)
    {
        _modelManager = modelManager ?? new SupertonicModelStore();
        _voicePathResolver = voicePathResolver;
    }

    /// <summary>The 10 built-in voices aligned with TtsEngineCatalog.SupertonicVoices.</summary>
    public IReadOnlyList<TtsVoiceDescriptor> CuratedVoices => TtsEngineCatalog.SupertonicVoices;

    /// <summary>Curated voice options in display order, M1..M5 then F1..F5.</summary>
    public IReadOnlyList<VoiceOption> CuratedVoiceOptions => SupertonicVoiceCatalog.Options;

    public string ModelDirectory => _modelManager is SupertonicModelStore store
        ? store.ModelDirectory
        : SpeechPaths.SupertonicModelsDirectory;

    public string GetVoicePath(string voiceId)
    {
        string normalized = SupertonicVoiceCatalog.NormalizeVoiceId(voiceId);
        if (_voicePathResolver is not null)
        {
            return _voicePathResolver(normalized);
        }

        if (_modelManager is SupertonicModelStore store)
        {
            return store.GetVoicePath(normalized);
        }

        return SupertonicModelPaths.ForDirectory(ModelDirectory).GetVoiceStylePath(normalized);
    }

    public IReadOnlyList<string> ListInstalledVoices() => _modelManager.GetStatus().InstalledVoices;

    /// <summary>
    /// Loads an already cached voice style without downloading. Returns null
    /// when the voice file is not present on disk.
    /// </summary>
    public SupertonicVoiceStyle? TryLoadCached(string voiceId)
    {
        string normalized = SupertonicVoiceCatalog.NormalizeVoiceId(voiceId);
        string path = GetVoicePath(normalized);
        return File.Exists(path) ? LoadFile(path, normalized) : null;
    }

    /// <summary>Loads an already cached voice style or throws FileNotFoundException.</summary>
    public SupertonicVoiceStyle Load(string voiceId)
    {
        string normalized = SupertonicVoiceCatalog.NormalizeVoiceId(voiceId);
        string path = GetVoicePath(normalized);
        if (!File.Exists(path))
        {
            throw new FileNotFoundException(
                $"Supertonic voice '{normalized}' is not downloaded at {path}.",
                path);
        }

        return LoadFile(path, normalized);
    }

    /// <summary>
    /// Ensures the requested voice style is cached on disk through the model
    /// manager when the file is missing, then loads and caches the parsed style.
    /// A voice style already present on disk is loaded without a download call.
    /// </summary>
    public async Task<SupertonicVoiceStyle> EnsureAndLoadAsync(
        string voiceId,
        IProgress<double>? progress = null,
        CancellationToken ct = default)
    {
        string normalized = SupertonicVoiceCatalog.NormalizeVoiceId(voiceId);
        SupertonicVoiceStyle? cached = TryLoadCached(normalized);
        if (cached is not null)
        {
            return cached;
        }

        ct.ThrowIfCancellationRequested();
        string path = await _modelManager
            .EnsureVoiceAsync(normalized, progress, ct)
            .ConfigureAwait(false);
        if (string.IsNullOrWhiteSpace(path))
        {
            path = GetVoicePath(normalized);
        }

        return LoadFile(path, normalized);
    }

    public SupertonicVoiceStyle LoadFile(string path, string? voiceId = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);
        string fullPath = Path.GetFullPath(path);
        string resolvedVoiceId = string.IsNullOrWhiteSpace(voiceId)
            ? Path.GetFileNameWithoutExtension(fullPath).Trim().ToUpperInvariant()
            : SupertonicVoiceCatalog.NormalizeVoiceId(voiceId);
        var info = new FileInfo(fullPath);
        if (!info.Exists)
        {
            throw new FileNotFoundException(
                $"Supertonic voice '{resolvedVoiceId}' is not downloaded at {fullPath}.",
                fullPath);
        }

        DateTime lastWriteTimeUtc = info.LastWriteTimeUtc;
        long length = info.Length;
        if (_cache.TryGetValue(resolvedVoiceId, out CacheEntry? entry)
            && entry is not null
            && string.Equals(entry.Path, fullPath, StringComparison.OrdinalIgnoreCase)
            && entry.LastWriteTimeUtc == lastWriteTimeUtc
            && entry.Length == length)
        {
            return entry.Style;
        }

        byte[] data = File.ReadAllBytes(fullPath);
        SupertonicVoiceStyle style = ParseBytes(data, resolvedVoiceId);
        _cache[resolvedVoiceId] = new CacheEntry(fullPath, lastWriteTimeUtc, length, style);
        return style;
    }

    public static SupertonicVoiceStyle LoadBytes(byte[] data, string? voiceId = null)
    {
        ArgumentNullException.ThrowIfNull(data);
        string normalized = string.IsNullOrWhiteSpace(voiceId)
            ? string.Empty
            : SupertonicVoiceCatalog.NormalizeVoiceId(voiceId);
        return ParseBytes(data, normalized);
    }

    public static SupertonicVoiceStyle ParseJson(string json, string? voiceId = null)
    {
        ArgumentNullException.ThrowIfNull(json);
        string normalized = string.IsNullOrWhiteSpace(voiceId)
            ? string.Empty
            : SupertonicVoiceCatalog.NormalizeVoiceId(voiceId);
        return ParseBytes(Encoding.UTF8.GetBytes(json), normalized);
    }

    private static SupertonicVoiceStyle ParseBytes(byte[] data, string voiceId)
    {
        try
        {
            using JsonDocument document = JsonDocument.Parse(data);
            JsonElement root = document.RootElement;
            if (root.ValueKind != JsonValueKind.Object)
            {
                throw new InvalidDataException("Supertonic voice style JSON must be an object.");
            }

            float[] ttl = ParseStyleTensor(
                root,
                "style_ttl",
                SupertonicVoiceStyle.TtlShape,
                SupertonicVoiceStyle.TtlElements);
            float[] dp = ParseStyleTensor(
                root,
                "style_dp",
                SupertonicVoiceStyle.DpShape,
                SupertonicVoiceStyle.DpElements);
            return new SupertonicVoiceStyle(voiceId, ttl, dp);
        }
        catch (InvalidDataException)
        {
            throw;
        }
        catch (Exception ex) when (ex is JsonException
            or FormatException
            or InvalidOperationException
            or OverflowException)
        {
            throw new InvalidDataException(
                $"Supertonic voice style JSON is malformed: {ex.Message}",
                ex);
        }
    }

    private static float[] ParseStyleTensor(
        JsonElement root,
        string propertyName,
        int[] expectedDims,
        int expectedElements)
    {
        if (!root.TryGetProperty(propertyName, out JsonElement tensor)
            || tensor.ValueKind != JsonValueKind.Object)
        {
            throw new InvalidDataException(
                $"Supertonic voice style is missing '{propertyName}'.");
        }

        if (!tensor.TryGetProperty("type", out JsonElement typeElement)
            || typeElement.ValueKind != JsonValueKind.String
            || !string.Equals(typeElement.GetString(), "float32", StringComparison.Ordinal))
        {
            throw new InvalidDataException(
                $"Supertonic '{propertyName}' must declare type 'float32'.");
        }

        if (!tensor.TryGetProperty("dims", out JsonElement dimsElement)
            || dimsElement.ValueKind != JsonValueKind.Array)
        {
            throw new InvalidDataException(
                $"Supertonic '{propertyName}' is missing an integer dims array.");
        }

        if (dimsElement.GetArrayLength() != expectedDims.Length)
        {
            throw new InvalidDataException(
                $"Supertonic '{propertyName}' must have {expectedDims.Length} dims; got {dimsElement.GetArrayLength()}.");
        }

        int dimIndex = 0;
        foreach (JsonElement dim in dimsElement.EnumerateArray())
        {
            if (dim.ValueKind != JsonValueKind.Number
                || !dim.TryGetInt32(out int value)
                || value != expectedDims[dimIndex])
            {
                throw new InvalidDataException(
                    $"Supertonic '{propertyName}' dims must be [{string.Join(", ", expectedDims)}].");
            }

            dimIndex++;
        }

        if (!tensor.TryGetProperty("data", out JsonElement dataElement)
            || dataElement.ValueKind != JsonValueKind.Array)
        {
            throw new InvalidDataException(
                $"Supertonic '{propertyName}' is missing a nested data array.");
        }

        if (dataElement.GetArrayLength() != expectedDims[0])
        {
            throw new InvalidDataException(
                $"Supertonic '{propertyName}' data batch length must be {expectedDims[0]}.");
        }

        float[] result = new float[expectedElements];
        int index = 0;
        foreach (JsonElement batch in dataElement.EnumerateArray())
        {
            if (batch.ValueKind != JsonValueKind.Array
                || batch.GetArrayLength() != expectedDims[1])
            {
                throw new InvalidDataException(
                    $"Supertonic '{propertyName}' data must contain {expectedDims[1]} rows.");
            }

            foreach (JsonElement row in batch.EnumerateArray())
            {
                if (row.ValueKind != JsonValueKind.Array
                    || row.GetArrayLength() != expectedDims[2])
                {
                    throw new InvalidDataException(
                        $"Supertonic '{propertyName}' data rows must contain {expectedDims[2]} values.");
                }

                foreach (JsonElement value in row.EnumerateArray())
                {
                    if (value.ValueKind != JsonValueKind.Number)
                    {
                        throw new InvalidDataException(
                            $"Supertonic '{propertyName}' data must contain only numbers.");
                    }

                    float number = value.GetSingle();
                    if (!float.IsFinite(number))
                    {
                        throw new InvalidDataException(
                            $"Supertonic '{propertyName}' data must contain finite numbers.");
                    }

                    result[index++] = number;
                }
            }
        }

        if (index != expectedElements)
        {
            throw new InvalidDataException(
                $"Supertonic '{propertyName}' must contain {expectedElements} floats, got {index}.");
        }

        return result;
    }

    private sealed record CacheEntry(
        string Path,
        DateTime LastWriteTimeUtc,
        long Length,
        SupertonicVoiceStyle Style);
}
