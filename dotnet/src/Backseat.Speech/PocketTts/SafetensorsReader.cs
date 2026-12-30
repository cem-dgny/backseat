using System.Buffers.Binary;
using System.Runtime.InteropServices;
using System.Text.Json;

namespace Backseat.Speech.PocketTts;

/// <summary>Tensor data types accepted by the safetensors format.</summary>
public enum SafetensorsDType
{
    F32,
    F64,
    F16,
    BF16,
    I64,
    I32,
    I16,
    I8,
    U8,
    Bool,
}

/// <summary>
/// One validated tensor entry from a safetensors header. Offsets are relative
/// to the start of the payload (immediately after the header bytes).
/// </summary>
public sealed record SafetensorsTensorInfo(
    string Name,
    SafetensorsDType DType,
    long[] Shape,
    long DataStart,
    long DataEnd)
{
    public long DataLength => DataEnd - DataStart;

    public long ElementCount
    {
        get
        {
            long count = 1;
            foreach (long dimension in Shape)
            {
                count = checked(count * dimension);
            }

            return count;
        }
    }
}

/// <summary>
/// Pure managed safetensors reader with zero extra dependencies. Validates the
/// 8-byte header length, JSON header, dtype, shape, and data offsets before
/// exposing typed tensor reads. Also provides the Pocket TTS KV cache slice
/// helpers that expand a voice tensor of shape [2, 1, V, 16, 64] into a
/// NaN-filled [2, 1, 1000, 16, 64] state buffer.
/// </summary>
public sealed class SafetensorsReader
{
    public const long MaxHeaderLength = 1024 * 1024;
    public const int CacheHeadCount = 16;
    public const int CacheHeadDim = 64;
    public const int CacheInnerLength = CacheHeadCount * CacheHeadDim;
    public const int DefaultCacheLength = 1000;

    private readonly byte[] _data;
    private readonly long _payloadStart;
    private readonly long _payloadLength;
    private readonly Dictionary<string, SafetensorsTensorInfo> _byName;
    private readonly List<SafetensorsTensorInfo> _tensors;

    public SafetensorsReader(byte[] data)
    {
        ArgumentNullException.ThrowIfNull(data);
        if (data.Length < sizeof(ulong))
        {
            throw new InvalidDataException(
                "Safetensors data is truncated: the 8-byte header length is missing.");
        }

        ulong headerLength = BinaryPrimitives.ReadUInt64LittleEndian(data.AsSpan(0, sizeof(ulong)));
        if (headerLength == 0 || headerLength > (ulong)MaxHeaderLength)
        {
            throw new InvalidDataException(
                $"Safetensors header length {headerLength} is outside the allowed range 1..{MaxHeaderLength}.");
        }

        int availableHeaderBytes = data.Length - sizeof(ulong);
        if (headerLength > (ulong)availableHeaderBytes)
        {
            throw new InvalidDataException(
                $"Safetensors header length {headerLength} exceeds the available {availableHeaderBytes} bytes.");
        }

        int headerSize = (int)headerLength;
        _data = data;
        _payloadStart = sizeof(ulong) + headerSize;
        _payloadLength = data.Length - _payloadStart;
        _tensors = [];
        _byName = new Dictionary<string, SafetensorsTensorInfo>(StringComparer.Ordinal);

        JsonDocument document;
        try
        {
            document = JsonDocument.Parse(data.AsMemory(sizeof(ulong), headerSize));
        }
        catch (JsonException ex)
        {
            throw new InvalidDataException("Safetensors header is not valid JSON.", ex);
        }

        using (document)
        {
            JsonElement root = document.RootElement;
            if (root.ValueKind != JsonValueKind.Object)
            {
                throw new InvalidDataException("Safetensors header root must be a JSON object.");
            }

            foreach (JsonProperty property in root.EnumerateObject())
            {
                if (string.Equals(property.Name, "__metadata__", StringComparison.Ordinal))
                {
                    if (property.Value.ValueKind != JsonValueKind.Object)
                    {
                        throw new InvalidDataException("Safetensors __metadata__ must be a JSON object.");
                    }

                    continue;
                }

                if (property.Name.Length == 0)
                {
                    throw new InvalidDataException("Safetensors tensor names must not be empty.");
                }

                SafetensorsTensorInfo info = ParseTensor(property.Name, property.Value);
                if (!_byName.TryAdd(info.Name, info))
                {
                    throw new InvalidDataException(
                        $"Safetensors header contains duplicate tensor '{info.Name}'.");
                }

                _tensors.Add(info);
            }
        }
    }

    public SafetensorsReader(string path)
        : this(ReadAllBytes(path))
    {
    }

    public int Count => _tensors.Count;

    public IReadOnlyList<SafetensorsTensorInfo> Tensors => _tensors;

    public IReadOnlyList<string> TensorNames => _tensors.Select(static tensor => tensor.Name).ToArray();

    public bool TryGetTensor(string name, out SafetensorsTensorInfo? info)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(name);
        if (_byName.TryGetValue(name, out SafetensorsTensorInfo? found))
        {
            info = found;
            return true;
        }

        info = null;
        return false;
    }

    public SafetensorsTensorInfo GetTensor(string name)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(name);
        if (_byName.TryGetValue(name, out SafetensorsTensorInfo? info))
        {
            return info;
        }

        throw new KeyNotFoundException($"Tensor '{name}' was not found in the safetensors header.");
    }

    public float[] ReadFloat32(string name)
    {
        SafetensorsTensorInfo info = RequireDType(name, SafetensorsDType.F32);
        int count = CheckedElementCount(info);
        float[] values = new float[count];
        ReadOnlySpan<float> source = GetFloat32Span(info);
        source.CopyTo(values);
        return values;
    }

    public long[] ReadInt64(string name)
    {
        SafetensorsTensorInfo info = RequireDType(name, SafetensorsDType.I64);
        int count = CheckedElementCount(info);
        long[] values = new long[count];
        ReadOnlySpan<byte> raw = GetPayload(info);
        for (int index = 0; index < count; index++)
        {
            values[index] = BinaryPrimitives.ReadInt64LittleEndian(raw.Slice(index * sizeof(long), sizeof(long)));
        }

        return values;
    }

    public int[] ReadInt32(string name)
    {
        SafetensorsTensorInfo info = RequireDType(name, SafetensorsDType.I32);
        int count = CheckedElementCount(info);
        int[] values = new int[count];
        ReadOnlySpan<byte> raw = GetPayload(info);
        for (int index = 0; index < count; index++)
        {
            values[index] = BinaryPrimitives.ReadInt32LittleEndian(raw.Slice(index * sizeof(int), sizeof(int)));
        }

        return values;
    }

    public ReadOnlySpan<float> GetFloat32Span(string name)
    {
        SafetensorsTensorInfo info = RequireDType(name, SafetensorsDType.F32);
        if (!BitConverter.IsLittleEndian)
        {
            throw new PlatformNotSupportedException("Safetensors float32 slicing requires a little-endian host.");
        }

        return MemoryMarshal.Cast<byte, float>(GetPayload(info));
    }

    private ReadOnlySpan<float> GetFloat32Span(SafetensorsTensorInfo info)
    {
        if (!BitConverter.IsLittleEndian)
        {
            throw new PlatformNotSupportedException("Safetensors float32 slicing requires a little-endian host.");
        }

        return MemoryMarshal.Cast<byte, float>(GetPayload(info));
    }

    /// <summary>
    /// Copies a voice cache tensor shaped [2, 1, V, 16, 64] into a NaN-filled
    /// target buffer shaped [2, 1, targetCacheLength, 16, 64]. Positions at or
    /// beyond V stay NaN so later attention never reads stale audio state.
    /// </summary>
    public void CopyCacheToState(
        string tensorName,
        Span<float> destination,
        int targetCacheLength = DefaultCacheLength)
    {
        ValidateCacheTarget(destination, targetCacheLength);
        destination.Fill(float.NaN);
        _ = CopyCachePrefix(tensorName, destination, targetCacheLength);
    }

    /// <summary>
    /// Copies only the populated [2, 1, V, 16, 64] slices of a voice cache
    /// tensor into an existing target buffer without clearing the tail.
    /// </summary>
    public int CopyCachePrefix(
        string tensorName,
        Span<float> destination,
        int targetCacheLength = DefaultCacheLength)
    {
        ValidateCacheTarget(destination, targetCacheLength);
        SafetensorsTensorInfo info = GetCacheTensor(tensorName);
        int sourceLength = checked((int)info.Shape[2]);
        int copyLength = Math.Min(sourceLength, targetCacheLength);
        if (copyLength == 0)
        {
            return 0;
        }

        ReadOnlySpan<float> source = GetFloat32Span(info);
        int copyElements = checked(copyLength * CacheInnerLength);
        for (int k = 0; k < 2; k++)
        {
            int sourceOffset = checked(k * sourceLength * CacheInnerLength);
            int destinationOffset = checked(k * targetCacheLength * CacheInnerLength);
            source.Slice(sourceOffset, copyElements)
                .CopyTo(destination.Slice(destinationOffset, copyElements));
        }

        return copyLength;
    }

    /// <summary>
    /// Fills positions [fromPosition, toPosition) with NaN across both key and
    /// value blocks of a [2, 1, targetCacheLength, 16, 64] state buffer.
    /// </summary>
    public static void ClearCacheRange(
        Span<float> destination,
        int targetCacheLength,
        int fromPosition,
        int toPosition)
    {
        ValidateCacheTarget(destination, targetCacheLength);
        int from = Math.Clamp(fromPosition, 0, targetCacheLength);
        int to = Math.Clamp(toPosition, 0, targetCacheLength);
        if (to <= from)
        {
            return;
        }

        int count = checked((to - from) * CacheInnerLength);
        for (int k = 0; k < 2; k++)
        {
            int offset = checked((k * targetCacheLength + from) * CacheInnerLength);
            destination.Slice(offset, count).Fill(float.NaN);
        }
    }

    /// <summary>Validates that a [2, 1, V, 16, 64] cache tensor exists and returns its info.</summary>
    public SafetensorsTensorInfo GetCacheTensor(string tensorName)
    {
        SafetensorsTensorInfo info = GetTensor(tensorName);
        if (info.DType != SafetensorsDType.F32)
        {
            throw new InvalidDataException(
                $"Safetensors cache tensor '{tensorName}' must be F32, got {info.DType}.");
        }

        if (info.Shape.Length != 5
            || info.Shape[0] != 2
            || info.Shape[1] != 1
            || info.Shape[2] < 0
            || info.Shape[3] != CacheHeadCount
            || info.Shape[4] != CacheHeadDim)
        {
            throw new InvalidDataException(
                $"Safetensors cache tensor '{tensorName}' must have shape [2, 1, V, {CacheHeadCount}, {CacheHeadDim}].");
        }

        return info;
    }

    private static void ValidateCacheTarget(Span<float> destination, int targetCacheLength)
    {
        if (targetCacheLength <= 0)
        {
            throw new ArgumentOutOfRangeException(
                nameof(targetCacheLength),
                targetCacheLength,
                "Cache target length must be positive.");
        }

        long expected = 2L * targetCacheLength * CacheInnerLength;
        if (destination.Length != expected)
        {
            throw new ArgumentException(
                $"Cache target must contain {expected} floats for length {targetCacheLength}, got {destination.Length}.",
                nameof(destination));
        }
    }

    private SafetensorsTensorInfo ParseTensor(string name, JsonElement element)
    {
        if (element.ValueKind != JsonValueKind.Object)
        {
            throw new InvalidDataException($"Safetensors tensor '{name}' must be a JSON object.");
        }

        if (!element.TryGetProperty("dtype", out JsonElement dtypeElement)
            || dtypeElement.ValueKind != JsonValueKind.String)
        {
            throw new InvalidDataException($"Safetensors tensor '{name}' is missing its dtype.");
        }

        SafetensorsDType dtype = ParseDType(dtypeElement.GetString(), name);

        if (!element.TryGetProperty("shape", out JsonElement shapeElement)
            || shapeElement.ValueKind != JsonValueKind.Array)
        {
            throw new InvalidDataException($"Safetensors tensor '{name}' is missing its shape.");
        }

        long[] shape = new long[shapeElement.GetArrayLength()];
        int shapeIndex = 0;
        foreach (JsonElement dimensionElement in shapeElement.EnumerateArray())
        {
            if (dimensionElement.ValueKind != JsonValueKind.Number
                || !dimensionElement.TryGetInt64(out long dimension)
                || dimension < 0)
            {
                throw new InvalidDataException(
                    $"Safetensors tensor '{name}' has an invalid shape dimension.");
            }

            shape[shapeIndex++] = dimension;
        }

        if (!element.TryGetProperty("data_offsets", out JsonElement offsetsElement)
            || offsetsElement.ValueKind != JsonValueKind.Array
            || offsetsElement.GetArrayLength() != 2)
        {
            throw new InvalidDataException(
                $"Safetensors tensor '{name}' must have two data_offsets values.");
        }

        long[] offsets = new long[2];
        int offsetIndex = 0;
        foreach (JsonElement offsetElement in offsetsElement.EnumerateArray())
        {
            if (offsetElement.ValueKind != JsonValueKind.Number
                || !offsetElement.TryGetInt64(out long offset)
                || offset < 0)
            {
                throw new InvalidDataException(
                    $"Safetensors tensor '{name}' has an invalid data offset.");
            }

            offsets[offsetIndex++] = offset;
        }

        long dataStart = offsets[0];
        long dataEnd = offsets[1];
        if (dataStart > dataEnd)
        {
            throw new InvalidDataException(
                $"Safetensors tensor '{name}' has data_offsets reversed ({dataStart} > {dataEnd}).");
        }

        if (dataEnd > _payloadLength)
        {
            throw new InvalidDataException(
                $"Safetensors tensor '{name}' ends at {dataEnd}, beyond payload length {_payloadLength}.");
        }

        long elementCount = 1;
        try
        {
            foreach (long dimension in shape)
            {
                elementCount = checked(elementCount * dimension);
            }

            long expectedBytes = checked(elementCount * DTypeSize(dtype));
            if (dataEnd - dataStart != expectedBytes)
            {
                throw new InvalidDataException(
                    $"Safetensors tensor '{name}' declares {dataEnd - dataStart} bytes but dtype {dtype} and shape require {expectedBytes}.");
            }
        }
        catch (OverflowException ex)
        {
            throw new InvalidDataException(
                $"Safetensors tensor '{name}' shape or byte length overflows 64-bit arithmetic.",
                ex);
        }

        return new SafetensorsTensorInfo(name, dtype, shape, dataStart, dataEnd);
    }

    private static SafetensorsDType ParseDType(string? raw, string tensorName)
    {
        if (string.IsNullOrWhiteSpace(raw))
        {
            throw new InvalidDataException($"Safetensors tensor '{tensorName}' has an empty dtype.");
        }

        return raw.Trim().ToUpperInvariant() switch
        {
            "F32" => SafetensorsDType.F32,
            "F64" => SafetensorsDType.F64,
            "F16" => SafetensorsDType.F16,
            "BF16" => SafetensorsDType.BF16,
            "I64" => SafetensorsDType.I64,
            "I32" => SafetensorsDType.I32,
            "I16" => SafetensorsDType.I16,
            "I8" => SafetensorsDType.I8,
            "U8" => SafetensorsDType.U8,
            "BOOL" => SafetensorsDType.Bool,
            _ => throw new InvalidDataException(
                $"Safetensors tensor '{tensorName}' uses unsupported dtype '{raw}'."),
        };
    }

    private static int DTypeSize(SafetensorsDType dtype) => dtype switch
    {
        SafetensorsDType.F32 => 4,
        SafetensorsDType.F64 => 8,
        SafetensorsDType.F16 => 2,
        SafetensorsDType.BF16 => 2,
        SafetensorsDType.I64 => 8,
        SafetensorsDType.I32 => 4,
        SafetensorsDType.I16 => 2,
        SafetensorsDType.I8 => 1,
        SafetensorsDType.U8 => 1,
        SafetensorsDType.Bool => 1,
        _ => throw new InvalidDataException($"Unsupported safetensors dtype {dtype}."),
    };

    private SafetensorsTensorInfo RequireDType(string name, SafetensorsDType expected)
    {
        SafetensorsTensorInfo info = GetTensor(name);
        if (info.DType != expected)
        {
            throw new InvalidDataException(
                $"Safetensors tensor '{name}' must be {expected}, got {info.DType}.");
        }

        return info;
    }

    private static int CheckedElementCount(SafetensorsTensorInfo info)
    {
        long count = info.ElementCount;
        if (count < 0 || count > int.MaxValue)
        {
            throw new InvalidDataException(
                $"Safetensors tensor '{info.Name}' element count {count} is not supported in memory.");
        }

        return (int)count;
    }

    private ReadOnlySpan<byte> GetPayload(SafetensorsTensorInfo info)
    {
        int start = checked((int)(_payloadStart + info.DataStart));
        int length = checked((int)info.DataLength);
        return _data.AsSpan(start, length);
    }

    private static byte[] ReadAllBytes(string path)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);
        return File.ReadAllBytes(path);
    }
}
