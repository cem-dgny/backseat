using Backseat.Core.Contracts;

namespace Backseat.Speech.PocketTts;

/// <summary>
/// Compact precomputed voice KV state loaded from a Pocket TTS voice
/// <c>.safetensors</c> file. Each of the 6 transformer layers stores a cache
/// tensor shaped [2, 1, V, 16, 64] plus an int64 offset used as the Flow LM
/// step counter.
/// </summary>
public sealed class PocketVoiceState
{
    public const int LayerCount = 6;
    public const int StateCount = 18;
    public const int CacheHeadCount = SafetensorsReader.CacheHeadCount;
    public const int CacheHeadDim = SafetensorsReader.CacheHeadDim;
    public const int CacheInnerLength = SafetensorsReader.CacheInnerLength;
    public const int TargetCacheLength = SafetensorsReader.DefaultCacheLength;

    private readonly float[][] _layerCaches;
    private readonly long[] _layerOffsets;

    internal PocketVoiceState(
        string voiceId,
        int cacheLength,
        float[][] layerCaches,
        long[] layerOffsets)
    {
        ArgumentNullException.ThrowIfNull(layerCaches);
        ArgumentNullException.ThrowIfNull(layerOffsets);
        if (layerCaches.Length != LayerCount)
        {
            throw new ArgumentException(
                $"Pocket voice state requires {LayerCount} layers, got {layerCaches.Length}.",
                nameof(layerCaches));
        }

        if (layerOffsets.Length != LayerCount)
        {
            throw new ArgumentException(
                $"Pocket voice state requires {LayerCount} layer offsets, got {layerOffsets.Length}.",
                nameof(layerOffsets));
        }

        if (cacheLength < 0)
        {
            throw new ArgumentOutOfRangeException(nameof(cacheLength));
        }

        int expectedElements = checked(2 * cacheLength * CacheInnerLength);
        for (int layer = 0; layer < LayerCount; layer++)
        {
            if (layerCaches[layer] is null || layerCaches[layer].Length != expectedElements)
            {
                throw new ArgumentException(
                    $"Pocket voice state layer {layer} must contain {expectedElements} floats.",
                    nameof(layerCaches));
            }
        }

        VoiceId = voiceId;
        CacheLength = cacheLength;
        _layerCaches = layerCaches;
        _layerOffsets = layerOffsets;
    }

    public string VoiceId { get; }

    /// <summary>Populated KV cache length V for each layer.</summary>
    public int CacheLength { get; }

    /// <summary>Compact [2, 1, V, 16, 64] cache buffers for layers 0..5.</summary>
    public IReadOnlyList<float[]> LayerCaches => _layerCaches;

    /// <summary>Int64 Flow LM step offsets for layers 0..5.</summary>
    public IReadOnlyList<long> LayerOffsets => _layerOffsets;

    public int CacheElementsPerLayer => checked(2 * CacheLength * CacheInnerLength);

    /// <summary>
    /// Fills the target [2, 1, targetCacheLength, 16, 64] layer buffer with NaN and then copies
    /// the populated voice prefix into it.
    /// </summary>
    public void RestoreLayerCache(
        int layer,
        Span<float> destination,
        int targetCacheLength = TargetCacheLength)
    {
        ValidateLayer(layer);
        ValidateDestination(destination, targetCacheLength);
        destination.Fill(float.NaN);
        CopyLayerCachePrefix(layer, destination, targetCacheLength);
    }

    /// <summary>
    /// Copies only the populated voice prefix for one layer without modifying
    /// positions at or beyond <see cref="CacheLength"/>.
    /// </summary>
    public void CopyLayerCachePrefix(
        int layer,
        Span<float> destination,
        int targetCacheLength = TargetCacheLength)
    {
        ValidateLayer(layer);
        ValidateDestination(destination, targetCacheLength);
        int copyLength = Math.Min(CacheLength, targetCacheLength);
        if (copyLength == 0)
        {
            return;
        }

        ReadOnlySpan<float> source = _layerCaches[layer];
        int copyElements = checked(copyLength * CacheInnerLength);
        for (int k = 0; k < 2; k++)
        {
            int sourceOffset = checked(k * CacheLength * CacheInnerLength);
            int destinationOffset = checked(k * targetCacheLength * CacheInnerLength);
            source.Slice(sourceOffset, copyElements)
                .CopyTo(destination.Slice(destinationOffset, copyElements));
        }
    }

    public long GetLayerOffset(int layer)
    {
        ValidateLayer(layer);
        return _layerOffsets[layer];
    }

    private void ValidateLayer(int layer)
    {
        if (layer < 0 || layer >= LayerCount)
        {
            throw new ArgumentOutOfRangeException(nameof(layer));
        }
    }

    private static void ValidateDestination(Span<float> destination, int targetCacheLength)
    {
        if (targetCacheLength <= 0)
        {
            throw new ArgumentOutOfRangeException(nameof(targetCacheLength));
        }

        long expected = 2L * targetCacheLength * CacheInnerLength;
        if (destination.Length != expected)
        {
            throw new ArgumentException(
                $"Pocket voice state target must contain {expected} floats for length {targetCacheLength}, got {destination.Length}.",
                nameof(destination));
        }
    }
}

/// <summary>
/// Loads cached Pocket TTS voice <c>.safetensors</c> files through
/// <see cref="PocketTtsModelStore"/> / <see cref="IPocketTtsModelManager"/> and
/// maps the 12 stored tensors into the 18 Flow LM state slots.
/// </summary>
public sealed class PocketVoiceStateLoader
{
    private const string LayerTensorPrefix = "transformer.layers.";
    private const string CacheTensorSuffix = ".self_attn/cache";
    private const string OffsetTensorSuffix = ".self_attn/offset";

    private readonly IPocketTtsModelManager _modelManager;
    private readonly Func<string, string>? _voicePathResolver;

    public PocketVoiceStateLoader(
        IPocketTtsModelManager? modelManager = null,
        Func<string, string>? voicePathResolver = null)
    {
        _modelManager = modelManager ?? new PocketTtsModelStore();
        _voicePathResolver = voicePathResolver;
    }

    /// <summary>The 10 curated voices aligned with TtsEngineCatalog.PocketVoices.</summary>
    public IReadOnlyList<TtsVoiceDescriptor> CuratedVoices => TtsEngineCatalog.PocketVoices;

    /// <summary>Curated voice options in display order, alba first.</summary>
    public IReadOnlyList<VoiceOption> CuratedVoiceOptions => PocketVoiceCatalog.Options;

    public string ModelDirectory => _modelManager is PocketTtsModelStore store
        ? store.ModelDirectory
        : SpeechPaths.PocketTtsModelsDirectory;

    public string GetVoicePath(string voiceId)
    {
        string normalized = TtsEngineCatalog.NormalizePocketVoice(voiceId);
        if (_voicePathResolver is not null)
        {
            return _voicePathResolver(normalized);
        }

        if (_modelManager is PocketTtsModelStore store)
        {
            return store.GetVoicePath(normalized);
        }

        return Path.Combine(ModelDirectory, "voices", $"{normalized}.safetensors");
    }

    public IReadOnlyList<string> ListInstalledVoices() => _modelManager.GetStatus().InstalledVoices;

    /// <summary>
    /// Loads an already cached voice file without downloading. Returns null
    /// when the voice file is not present on disk.
    /// </summary>
    public PocketVoiceState? TryLoadCached(string voiceId)
    {
        string normalized = TtsEngineCatalog.NormalizePocketVoice(voiceId);
        string path = GetVoicePath(normalized);
        return File.Exists(path) ? LoadFile(path, normalized) : null;
    }

    /// <summary>Loads an already cached voice file or throws FileNotFoundException.</summary>
    public PocketVoiceState Load(string voiceId)
    {
        string normalized = TtsEngineCatalog.NormalizePocketVoice(voiceId);
        string path = GetVoicePath(normalized);
        if (!File.Exists(path))
        {
            throw new FileNotFoundException(
                $"Pocket TTS voice '{normalized}' is not downloaded at {path}.",
                path);
        }

        return LoadFile(path, normalized);
    }

    /// <summary>
    /// Ensures the curated voice is downloaded and verified through the model
    /// manager, then parses its safetensors state.
    /// </summary>
    public async Task<PocketVoiceState> EnsureAndLoadAsync(
        string voiceId,
        IProgress<double>? progress = null,
        CancellationToken ct = default)
    {
        string normalized = TtsEngineCatalog.NormalizePocketVoice(voiceId);
        string path = await _modelManager
            .EnsureVoiceAsync(normalized, progress, ct)
            .ConfigureAwait(false);
        if (string.IsNullOrWhiteSpace(path))
        {
            path = GetVoicePath(normalized);
        }

        return LoadFile(path, normalized);
    }

    public PocketVoiceState LoadFile(string path, string? voiceId = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);
        string resolvedVoiceId = string.IsNullOrWhiteSpace(voiceId)
            ? Path.GetFileNameWithoutExtension(path).Trim().ToLowerInvariant()
            : TtsEngineCatalog.NormalizePocketVoice(voiceId);
        return LoadBytes(File.ReadAllBytes(path), resolvedVoiceId);
    }

    public static PocketVoiceState LoadBytes(byte[] data, string? voiceId = null)
    {
        ArgumentNullException.ThrowIfNull(data);
        var reader = new SafetensorsReader(data);
        float[][] caches = new float[PocketVoiceState.LayerCount][];
        long[] offsets = new long[PocketVoiceState.LayerCount];
        int cacheLength = -1;

        for (int layer = 0; layer < PocketVoiceState.LayerCount; layer++)
        {
            string cacheName = $"{LayerTensorPrefix}{layer}{CacheTensorSuffix}";
            string offsetName = $"{LayerTensorPrefix}{layer}{OffsetTensorSuffix}";
            try
            {
                SafetensorsTensorInfo cacheInfo = reader.GetCacheTensor(cacheName);
                int layerLength = checked((int)cacheInfo.Shape[2]);
                if (cacheLength < 0)
                {
                    cacheLength = layerLength;
                    if (cacheLength > PocketVoiceState.TargetCacheLength)
                    {
                        throw new InvalidDataException(
                            $"Pocket TTS voice cache length {cacheLength} exceeds the {PocketVoiceState.TargetCacheLength}-token state capacity.");
                    }
                }
                else if (layerLength != cacheLength)
                {
                    throw new InvalidDataException(
                        $"Pocket TTS voice layer {layer} cache length {layerLength} does not match layer 0 length {cacheLength}.");
                }

                offsets[layer] = ReadOffset(reader, offsetName);
                caches[layer] = reader.ReadFloat32(cacheName);
            }
            catch (KeyNotFoundException ex)
            {
                throw new InvalidDataException(
                    $"Pocket TTS voice safetensors is missing a required layer tensor: {ex.Message}",
                    ex);
            }
        }

        if (cacheLength < 0)
        {
            cacheLength = 0;
        }

        return new PocketVoiceState(
            voiceId ?? string.Empty,
            cacheLength,
            caches,
            offsets);
    }

    private static long ReadOffset(SafetensorsReader reader, string offsetName)
    {
        SafetensorsTensorInfo info = reader.GetTensor(offsetName);
        if (info.DType != SafetensorsDType.I64 || info.ElementCount != 1)
        {
            throw new InvalidDataException(
                $"Pocket TTS voice tensor '{offsetName}' must be I64 with one element.");
        }

        long[] values = reader.ReadInt64(offsetName);
        if (values[0] < 0)
        {
            throw new InvalidDataException(
                $"Pocket TTS voice tensor '{offsetName}' must not be negative.");
        }

        return values[0];
    }
}
