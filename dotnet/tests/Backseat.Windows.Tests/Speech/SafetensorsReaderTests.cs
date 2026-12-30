using System.Buffers.Binary;
using System.Text;
using System.Text.Json;
using Backseat.Speech.PocketTts;
using Xunit;

namespace Backseat.Windows.Tests.Speech;

public sealed class SafetensorsReaderTests
{
    [Fact]
    public void Reads_metadata_and_typed_tensors_from_valid_safetensors()
    {
        byte[] data = SafetensorsTestBuilder.Build(
            new Dictionary<string, (string DType, long[] Shape, byte[] Data)>
            {
                ["weights"] = ("F32", [2], SafetensorsTestBuilder.Float32Bytes(1.5f, -2.25f)),
                ["offset"] = ("I64", [1], SafetensorsTestBuilder.Int64Bytes(42)),
                ["codes"] = ("I32", [3], SafetensorsTestBuilder.Int32Bytes(1, -2, 4092)),
            },
            new Dictionary<string, string> { ["format"] = "pt" });
        var reader = new SafetensorsReader(data);

        Assert.Equal(3, reader.Count);
        Assert.Equal(["weights", "offset", "codes"], reader.TensorNames.ToArray());
        Assert.True(reader.TryGetTensor("weights", out SafetensorsTensorInfo? info));
        Assert.NotNull(info);
        Assert.Equal(SafetensorsDType.F32, info!.DType);
        Assert.Equal([2L], info.Shape);
        Assert.Equal(0, info.DataStart);
        Assert.Equal(8, info.DataEnd);
        Assert.Equal([1.5f, -2.25f], reader.ReadFloat32("weights"));
        Assert.Equal([42L], reader.ReadInt64("offset"));
        Assert.Equal([1, -2, 4092], reader.ReadInt32("codes"));

        SafetensorsTensorInfo offsetInfo = reader.GetTensor("offset");
        Assert.Equal(SafetensorsDType.I64, offsetInfo.DType);
        Assert.Equal(8, offsetInfo.DataStart);
        Assert.Equal(16, offsetInfo.DataEnd);

        Assert.False(reader.TryGetTensor("missing", out _));
        Assert.Throws<KeyNotFoundException>(() => reader.GetTensor("missing"));
        Assert.Throws<InvalidDataException>(() => reader.ReadFloat32("offset"));
        Assert.Throws<InvalidDataException>(() => reader.ReadInt64("weights"));
        Assert.Throws<InvalidDataException>(() => reader.ReadInt32("weights"));
    }

    [Fact]
    public void Accepts_an_empty_header_object()
    {
        var reader = new SafetensorsReader(SafetensorsTestBuilder.BuildRawHeader("{}"));

        Assert.Equal(0, reader.Count);
        Assert.Empty(reader.TensorNames);
    }

    [Fact]
    public void Rejects_truncated_empty_and_bad_header_lengths()
    {
        Assert.Throws<InvalidDataException>(() => new SafetensorsReader([]));
        Assert.Throws<InvalidDataException>(() => new SafetensorsReader(new byte[7]));

        byte[] zeroHeader = new byte[8];
        Assert.Throws<InvalidDataException>(() => new SafetensorsReader(zeroHeader));

        byte[] oversized = new byte[8];
        BinaryPrimitives.WriteUInt64LittleEndian(
            oversized.AsSpan(0, 8),
            (ulong)SafetensorsReader.MaxHeaderLength + 1);
        Assert.Throws<InvalidDataException>(() => new SafetensorsReader(oversized));

        byte[] beyondFile = new byte[8];
        BinaryPrimitives.WriteUInt64LittleEndian(beyondFile.AsSpan(0, 8), 100);
        Assert.Throws<InvalidDataException>(() => new SafetensorsReader(beyondFile));
    }

    [Fact]
    public void Rejects_malformed_json_and_non_object_roots()
    {
        Assert.Throws<InvalidDataException>(
            () => new SafetensorsReader(SafetensorsTestBuilder.BuildRawHeader("{not-json")));
        Assert.Throws<InvalidDataException>(
            () => new SafetensorsReader(SafetensorsTestBuilder.BuildRawHeader("[]")));
        Assert.Throws<InvalidDataException>(
            () => new SafetensorsReader(SafetensorsTestBuilder.BuildRawHeader("{\"__metadata__\":[]}")));
    }

    [Theory]
    [InlineData("{\"t\":{\"dtype\":\"F99\",\"shape\":[1],\"data_offsets\":[0,4]}}")]
    [InlineData("{\"t\":{\"shape\":[1],\"data_offsets\":[0,4]}}")]
    [InlineData("{\"t\":{\"dtype\":\"F32\",\"shape\":[-1],\"data_offsets\":[0,4]}}")]
    [InlineData("{\"t\":{\"dtype\":\"F32\",\"shape\":[1.5],\"data_offsets\":[0,4]}}")]
    [InlineData("{\"t\":{\"dtype\":\"F32\",\"shape\":[1],\"data_offsets\":[0]}}")]
    [InlineData("{\"t\":{\"dtype\":\"F32\",\"shape\":[1],\"data_offsets\":[-1,4]}}")]
    [InlineData("{\"t\":{\"dtype\":\"F32\",\"shape\":[1],\"data_offsets\":[4,0]}}")]
    [InlineData("{\"t\":{\"dtype\":\"F32\",\"shape\":[2],\"data_offsets\":[0,4]}}")]
    public void Rejects_malformed_tensor_entries(string headerJson)
    {
        byte[] payload = new byte[4];
        byte[] data = SafetensorsTestBuilder.BuildRawHeader(headerJson, payload);

        Assert.Throws<InvalidDataException>(() => new SafetensorsReader(data));
    }

    [Fact]
    public void Slices_voice_cache_into_nan_filled_target_with_separate_k_strides()
    {
        const int cacheLength = 3;
        float[] source = BuildCacheSource(cacheLength);
        byte[] data = SafetensorsTestBuilder.Build(
            new Dictionary<string, (string DType, long[] Shape, byte[] Data)>
            {
                ["cache"] = ("F32", [2, 1, cacheLength, 16, 64], SafetensorsTestBuilder.Float32Bytes(source)),
            });
        var reader = new SafetensorsReader(data);
        int targetLength = SafetensorsReader.DefaultCacheLength;
        float[] target = new float[2 * targetLength * 16 * 64];

        reader.CopyCacheToState("cache", target);

        for (int k = 0; k < 2; k++)
        {
            for (int position = 0; position < cacheLength; position++)
            {
                for (int inner = 0; inner < 16 * 64; inner++)
                {
                    int sourceIndex = ((k * cacheLength + position) * 16 * 64) + inner;
                    int targetIndex = ((k * targetLength + position) * 16 * 64) + inner;
                    Assert.Equal(source[sourceIndex], target[targetIndex]);
                }
            }

            for (int position = cacheLength; position < targetLength; position++)
            {
                int targetIndex = ((k * targetLength + position) * 16 * 64);
                Assert.True(float.IsNaN(target[targetIndex]));
                Assert.True(float.IsNaN(target[targetIndex + (16 * 64) - 1]));
            }
        }

        Assert.True(float.IsNaN(target[((cacheLength) * 16 * 64)]));
        Assert.True(float.IsNaN(target[((targetLength + cacheLength) * 16 * 64)]));
    }

    [Fact]
    public void Copy_prefix_preserves_tail_and_clear_range_nan_fills_both_blocks()
    {
        const int cacheLength = 2;
        float[] source = BuildCacheSource(cacheLength);
        byte[] data = SafetensorsTestBuilder.Build(
            new Dictionary<string, (string DType, long[] Shape, byte[] Data)>
            {
                ["cache"] = ("F32", [2, 1, cacheLength, 16, 64], SafetensorsTestBuilder.Float32Bytes(source)),
            });
        var reader = new SafetensorsReader(data);
        int targetLength = SafetensorsReader.DefaultCacheLength;
        float[] target = new float[2 * targetLength * 16 * 64];
        target.AsSpan().Fill(7f);

        int copied = reader.CopyCachePrefix("cache", target);

        Assert.Equal(cacheLength, copied);
        Assert.Equal(source[0], target[0]);
        Assert.Equal(source[(cacheLength * 16 * 64)], target[(targetLength * 16 * 64)]);
        Assert.Equal(7f, target[((cacheLength) * 16 * 64)]);
        Assert.Equal(7f, target[((targetLength + cacheLength) * 16 * 64)]);

        SafetensorsReader.ClearCacheRange(target, targetLength, 1, 3);
        Assert.True(float.IsNaN(target[(1 * 16 * 64)]));
        Assert.True(float.IsNaN(target[(2 * 16 * 64)]));
        Assert.Equal(source[0], target[0]);
        Assert.Equal(7f, target[(3 * 16 * 64)]);
        Assert.True(float.IsNaN(target[((targetLength + 1) * 16 * 64)]));
        Assert.True(float.IsNaN(target[((targetLength + 2) * 16 * 64)]));
    }

    [Fact]
    public void Cache_helpers_reject_wrong_shapes_dtypes_and_target_lengths()
    {
        byte[] wrongShape = SafetensorsTestBuilder.Build(
            new Dictionary<string, (string DType, long[] Shape, byte[] Data)>
            {
                ["cache"] = ("F32", [2, 1, 2, 8, 64], SafetensorsTestBuilder.Float32Bytes(new float[2 * 2 * 8 * 64])),
            });
        byte[] wrongDtype = SafetensorsTestBuilder.Build(
            new Dictionary<string, (string DType, long[] Shape, byte[] Data)>
            {
                ["cache"] = ("I64", [2, 1, 2, 16, 64], SafetensorsTestBuilder.Int64Bytes(new long[2 * 2 * 16 * 64])),
            });
        byte[] valid = SafetensorsTestBuilder.Build(
            new Dictionary<string, (string DType, long[] Shape, byte[] Data)>
            {
                ["cache"] = ("F32", [2, 1, 2, 16, 64], SafetensorsTestBuilder.Float32Bytes(new float[2 * 2 * 16 * 64])),
            });

        Assert.Throws<InvalidDataException>(
            () => new SafetensorsReader(wrongShape).GetCacheTensor("cache"));
        Assert.Throws<InvalidDataException>(
            () => new SafetensorsReader(wrongDtype).GetCacheTensor("cache"));
        var reader = new SafetensorsReader(valid);
        Assert.Throws<ArgumentException>(
            () => reader.CopyCacheToState("cache", new float[10]));
        Assert.Throws<ArgumentOutOfRangeException>(
            () => reader.CopyCacheToState("cache", [], 0));
    }

    [Fact]
    public void Reader_reports_cache_tensor_byte_length_for_default_layout()
    {
        const int cacheLength = 1;
        float[] source = BuildCacheSource(cacheLength);
        byte[] data = SafetensorsTestBuilder.Build(
            new Dictionary<string, (string DType, long[] Shape, byte[] Data)>
            {
                ["cache"] = ("F32", [2, 1, cacheLength, 16, 64], SafetensorsTestBuilder.Float32Bytes(source)),
            });
        var reader = new SafetensorsReader(data);
        SafetensorsTensorInfo info = reader.GetCacheTensor("cache");

        Assert.Equal(2L * cacheLength * 16 * 64 * 4, info.DataLength);
        Assert.Equal(source, reader.ReadFloat32("cache"));
    }

    private static float[] BuildCacheSource(int cacheLength)
    {
        float[] source = new float[2 * cacheLength * 16 * 64];
        int index = 0;
        for (int k = 0; k < 2; k++)
        {
            for (int position = 0; position < cacheLength; position++)
            {
                for (int inner = 0; inner < 16 * 64; inner++)
                {
                    source[index++] = (k * 100_000) + (position * 2_000) + inner;
                }
            }
        }

        return source;
    }
}

internal static class SafetensorsTestBuilder
{
    public static byte[] Build(
        IReadOnlyDictionary<string, (string DType, long[] Shape, byte[] Data)> tensors,
        Dictionary<string, string>? metadata = null)
    {
        var header = new Dictionary<string, object>();
        if (metadata is not null)
        {
            header["__metadata__"] = metadata;
        }

        long offset = 0;
        using var payload = new MemoryStream();
        foreach (KeyValuePair<string, (string DType, long[] Shape, byte[] Data)> pair in tensors)
        {
            header[pair.Key] = new Dictionary<string, object>
            {
                ["dtype"] = pair.Value.DType,
                ["shape"] = pair.Value.Shape,
                ["data_offsets"] = new[] { offset, offset + pair.Value.Data.Length },
            };
            payload.Write(pair.Value.Data, 0, pair.Value.Data.Length);
            offset += pair.Value.Data.Length;
        }

        byte[] headerBytes = JsonSerializer.SerializeToUtf8Bytes(header);
        return Assemble(headerBytes, payload.ToArray());
    }

    public static byte[] BuildRawHeader(string headerJson, byte[]? payload = null)
    {
        byte[] headerBytes = Encoding.UTF8.GetBytes(headerJson);
        return Assemble(headerBytes, payload ?? []);
    }

    public static byte[] Assemble(byte[] headerBytes, byte[] payload, ulong? declaredLength = null)
    {
        byte[] result = new byte[8 + headerBytes.Length + payload.Length];
        BinaryPrimitives.WriteUInt64LittleEndian(
            result.AsSpan(0, 8),
            declaredLength ?? (ulong)headerBytes.Length);
        headerBytes.CopyTo(result, 8);
        payload.CopyTo(result, 8 + headerBytes.Length);
        return result;
    }

    public static byte[] Float32Bytes(params float[] values)
    {
        byte[] bytes = new byte[values.Length * sizeof(float)];
        for (int index = 0; index < values.Length; index++)
        {
            BinaryPrimitives.WriteSingleLittleEndian(
                bytes.AsSpan(index * sizeof(float), sizeof(float)),
                values[index]);
        }

        return bytes;
    }

    public static byte[] Int64Bytes(params long[] values)
    {
        byte[] bytes = new byte[values.Length * sizeof(long)];
        for (int index = 0; index < values.Length; index++)
        {
            BinaryPrimitives.WriteInt64LittleEndian(
                bytes.AsSpan(index * sizeof(long), sizeof(long)),
                values[index]);
        }

        return bytes;
    }

    public static byte[] Int32Bytes(params int[] values)
    {
        byte[] bytes = new byte[values.Length * sizeof(int)];
        for (int index = 0; index < values.Length; index++)
        {
            BinaryPrimitives.WriteInt32LittleEndian(
                bytes.AsSpan(index * sizeof(int), sizeof(int)),
                values[index]);
        }

        return bytes;
    }
}
