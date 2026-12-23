using System.Buffers.Binary;
using System.Drawing;
using System.Drawing.Imaging;
using Backseat.Core.Contracts;
using Backseat.Core.Imaging;
using Backseat.Windows.Imaging;
using Backseat.Windows.Tests.Audio;
using Microsoft.Extensions.Logging;
using Xunit;

namespace Backseat.Windows.Tests.Imaging;

public sealed class ImageCodecTests
{
    [Fact]
    public void Resize_preserves_aspect_ratio_when_exceeding_max_width()
    {
        using var source = SolidBitmap(3840, 2160, Color.FromArgb(30, 60, 90));

        using Bitmap resized = ImageCodec.Resize(source, 1600);

        Assert.Equal(1600, resized.Width);
        Assert.Equal(900, resized.Height);
    }

    [Fact]
    public void Resize_does_not_upscale_when_within_limits()
    {
        using var source = SolidBitmap(640, 360, Color.CornflowerBlue);

        using Bitmap result = ImageCodec.Resize(source, 1600, 900);

        Assert.Equal(640, result.Width);
        Assert.Equal(360, result.Height);
    }

    [Fact]
    public void Resize_honors_max_height_and_clamps_tiny_dimensions_to_one()
    {
        using var wide = SolidBitmap(1600, 900, Color.Gray);
        using Bitmap limited = ImageCodec.Resize(wide, 1600, 180);
        Assert.Equal(320, limited.Width);
        Assert.Equal(180, limited.Height);

        using var extreme = SolidBitmap(1000, 1, Color.Gray);
        using Bitmap tiny = ImageCodec.Resize(extreme, 20);
        Assert.Equal(20, tiny.Width);
        Assert.Equal(1, tiny.Height);
    }

    [Fact]
    public void Encode_normalizes_jpg_and_produces_valid_jpeg_and_png()
    {
        using Bitmap source = GradientBitmap(64, 48);

        (byte[] jpeg, string jpegMime) = ImageCodec.Encode(source, "jpg", 85);
        Assert.Equal("image/jpeg", jpegMime);
        Assert.Equal(new byte[] { 0xFF, 0xD8 }, jpeg[..2]);
        using (var stream = new MemoryStream(jpeg))
        using (Image decoded = Image.FromStream(stream))
        {
            Assert.Equal(64, decoded.Width);
            Assert.Equal(48, decoded.Height);
        }

        (byte[] png, string pngMime) = ImageCodec.Encode(source, "PNG", 85);
        Assert.Equal("image/png", pngMime);
        Assert.Equal(new byte[] { 0x89, 0x50, 0x4E, 0x47 }, png[..4]);
    }

    [Fact]
    public void Encode_jpeg_quality_changes_output_size()
    {
        using Bitmap source = GradientBitmap(128, 96);

        byte[] low = ImageCodec.EncodeJpeg(source, 10);
        byte[] high = ImageCodec.EncodeJpeg(source, 95);

        Assert.True(high.Length > low.Length);
    }

    [Fact]
    public void Encode_webp_falls_back_to_png_with_png_mime()
    {
        using Bitmap source = SolidBitmap(16, 16, Color.Red);

        (byte[] data, string mime) = ImageCodec.Encode(source, "webp", 85);

        Assert.Equal("image/png", mime);
        Assert.Equal(new byte[] { 0x89, 0x50, 0x4E, 0x47 }, data[..4]);
    }

    [Fact]
    public void ComputeDHash_matches_core_for_increasing_and_decreasing_gradients()
    {
        using Bitmap increasing = GradientBitmap(9, 8);
        using Bitmap decreasing = InvertHorizontal(increasing);

        Assert.Equal(0UL, ImageCodec.ComputeDHash(increasing));
        Assert.Equal(ulong.MaxValue, ImageCodec.ComputeDHash(decreasing));
        Assert.Equal(
            DHash.Compute(ImageCodec.ExtractGrayscale9x8(increasing)),
            ImageCodec.ComputeDHash(increasing));
    }

    [Fact]
    public void ComputeDHash_sets_one_bit_per_row_transition()
    {
        using var bitmap = new Bitmap(9, 8, PixelFormat.Format24bppRgb);
        for (int y = 0; y < 8; y++)
        {
            for (int x = 0; x < 9; x++)
            {
                int value = x <= y ? 255 : 0;
                bitmap.SetPixel(x, y, Color.FromArgb(value, value, value));
            }
        }

        ulong expected = 0;
        for (int y = 0; y < 8; y++)
        {
            expected |= 1UL << ((y * 8) + y);
        }

        Assert.Equal(expected, ImageCodec.ComputeDHash(bitmap));
    }

    [Fact]
    public void ComputeDHash_downscales_large_monotonic_gradient_to_zero()
    {
        using Bitmap bitmap = HorizontalGradientBitmap(90, 80);

        Assert.Equal(0UL, ImageCodec.ComputeDHash(bitmap));
    }

    [Fact]
    public void IsEntirelyBlack_detects_black_and_any_non_black_pixel()
    {
        using var black24 = new Bitmap(8, 4, PixelFormat.Format24bppRgb);
        Assert.True(ImageCodec.IsEntirelyBlack(black24));

        black24.SetPixel(5, 2, Color.FromArgb(1, 0, 0));
        Assert.False(ImageCodec.IsEntirelyBlack(black24));

        using var black32 = new Bitmap(8, 4, PixelFormat.Format32bppArgb);
        Assert.True(ImageCodec.IsEntirelyBlack(black32));

        black32.SetPixel(0, 0, Color.FromArgb(255, 0, 0, 1));
        Assert.False(ImageCodec.IsEntirelyBlack(black32));
    }

    [Fact]
    public void Decode_reads_png_jpeg_and_bmp_into_detached_24bpp_bitmaps()
    {
        using Bitmap source = GradientBitmap(48, 32);
        byte[] png = ImageCodec.EncodePng(source);
        byte[] jpeg = ImageCodec.EncodeJpeg(source, 90);
        byte[] bmp;
        using (var stream = new MemoryStream())
        {
            source.Save(stream, ImageFormat.Bmp);
            bmp = stream.ToArray();
        }

        foreach (byte[] bytes in new[] { png, jpeg, bmp })
        {
            using Bitmap decoded = ImageCodec.Decode(bytes);
            Assert.Equal(48, decoded.Width);
            Assert.Equal(32, decoded.Height);
            Assert.Equal(PixelFormat.Format24bppRgb, decoded.PixelFormat);
            Assert.True(decoded.GetPixel(0, 0).R >= 0);
        }
    }

    [Fact]
    public void Decode_null_throws_argument_null()
    {
        Assert.Throws<ArgumentNullException>(() => ImageCodec.Decode(null!));
    }

    [Fact]
    public void EncodeCaptured_resizes_encodes_computes_dhash_and_uses_captured_at()
    {
        using Bitmap source = GradientBitmap(64, 32);
        var config = new ScreenConfig
        {
            MaxWidth = 32,
            Format = "png",
            Quality = 80,
        };

        CapturedImage result = ImageCodec.EncodeCaptured(source, config, 7.25);

        Assert.Equal("image/png", result.Mime);
        Assert.Equal(32, result.Width);
        Assert.Equal(16, result.Height);
        Assert.Equal(7.25, result.CapturedAt);
        Assert.Equal(new byte[] { 0x89, 0x50, 0x4E, 0x47 }, result.Data[..4]);
        using Bitmap decoded = ImageCodec.Decode(result.Data);
        Assert.Equal(32, decoded.Width);
        Assert.Equal(16, decoded.Height);
        Assert.Equal(ImageCodec.ComputeDHash(decoded), result.DHash);
    }

    [Fact]
    public void EncodeCaptured_null_arguments_throw()
    {
        using Bitmap source = GradientBitmap(8, 8);

        Assert.Throws<ArgumentNullException>(() => ImageCodec.EncodeCaptured(null!, new ScreenConfig(), 0));
        Assert.Throws<ArgumentNullException>(() => ImageCodec.EncodeCaptured(source, null!, 0));
    }

    [Fact]
    public void ImageCodecImporter_imports_png_jpeg_and_bmp_and_reencodes_per_config()
    {
        using Bitmap source = GradientBitmap(64, 32);
        var importer = new ImageCodecImporter();
        var pngConfig = new ScreenConfig { MaxWidth = 32, Format = "png", Quality = 80 };

        foreach (byte[] input in new[]
                 {
                     ImageCodec.EncodePng(source),
                     ImageCodec.EncodeJpeg(source, 90),
                     SaveBitmap(source, ImageFormat.Bmp),
                 })
        {
            CapturedImage? result = importer.Import(input, pngConfig, 12.5);

            Assert.NotNull(result);
            Assert.Equal("image/png", result!.Mime);
            Assert.Equal(32, result.Width);
            Assert.Equal(16, result.Height);
            Assert.Equal(12.5, result.CapturedAt);
            Assert.Equal(new byte[] { 0x89, 0x50, 0x4E, 0x47 }, result.Data[..4]);
            using Bitmap decoded = ImageCodec.Decode(result.Data);
            Assert.Equal(32, decoded.Width);
            Assert.Equal(16, decoded.Height);
            Assert.Equal(ImageCodec.ComputeDHash(decoded), result.DHash);
        }

        var jpegConfig = new ScreenConfig { MaxWidth = 64, Format = "jpeg", Quality = 85 };
        CapturedImage? jpegResult = importer.Import(
            ImageCodec.EncodePng(source),
            jpegConfig,
            3.0);
        Assert.NotNull(jpegResult);
        Assert.Equal("image/jpeg", jpegResult!.Mime);
        Assert.Equal(new byte[] { 0xFF, 0xD8 }, jpegResult.Data[..2]);
        Assert.Equal(64, jpegResult.Width);
        Assert.Equal(32, jpegResult.Height);
        Assert.Equal(3.0, jpegResult.CapturedAt);
    }

    [Fact]
    public void ImageCodecImporter_preserves_size_within_max_width_and_webp_falls_back_to_png()
    {
        using Bitmap source = GradientBitmap(40, 30);
        var importer = new ImageCodecImporter();
        byte[] png = ImageCodec.EncodePng(source);

        CapturedImage? preserved = importer.Import(
            png,
            new ScreenConfig { MaxWidth = 1600, Format = "png" },
            5.5);

        Assert.NotNull(preserved);
        Assert.Equal(40, preserved!.Width);
        Assert.Equal(30, preserved.Height);
        Assert.Equal(ImageCodec.ComputeDHash(source), preserved.DHash);

        CapturedImage? webp = importer.Import(
            png,
            new ScreenConfig { MaxWidth = 40, Format = "webp" },
            6.5);

        Assert.NotNull(webp);
        Assert.Equal("image/png", webp!.Mime);
        Assert.Equal(new byte[] { 0x89, 0x50, 0x4E, 0x47 }, webp.Data[..4]);
    }

    [Fact]
    public void ImageCodecImporter_rejects_null_empty_oversized_and_missing_config_inputs()
    {
        using Bitmap source = GradientBitmap(8, 8);
        byte[] png = ImageCodec.EncodePng(source);
        var importer = new ImageCodecImporter();
        var config = new ScreenConfig { MaxWidth = 64, Format = "png" };

        Assert.Null(importer.Import(null!, config, 0));
        Assert.Null(importer.Import([], config, 0));
        Assert.Null(importer.Import(new byte[ImageImportLimits.MaxStageImageBytes + 1], config, 0));
        Assert.Null(importer.Import(png, null!, 0));
    }

    [Fact]
    public void ImageCodecImporter_rejects_corrupt_and_truncated_bytes_and_logs_debug()
    {
        var logger = new TestListLogger();
        var importer = new ImageCodecImporter(logger);
        var config = new ScreenConfig { MaxWidth = 64, Format = "png" };
        using Bitmap source = GradientBitmap(16, 16);
        byte[] png = ImageCodec.EncodePng(source);
        byte[] truncated = png[..Math.Min(20, png.Length - 1)];

        Assert.Null(importer.Import("not an image"u8.ToArray(), config, 0));
        Assert.Null(importer.Import([0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A], config, 0));
        Assert.Null(importer.Import(truncated, config, 0));
        Assert.True(logger.HasEntry(LogLevel.Debug, "Image import failed"));
    }

    [Theory]
    [InlineData(16000, 16000)]
    [InlineData(16385, 1)]
    [InlineData(0, 1)]
    public void ImageCodecImporter_rejects_header_decompression_bombs_before_decode(
        int width,
        int height)
    {
        using var tiny = SolidBitmap(1, 1, Color.CornflowerBlue);
        byte[] bomb = PatchPngDimensions(
            SaveBitmap(tiny, ImageFormat.Png),
            (uint)width,
            (uint)height);
        var importer = new ImageCodecImporter();
        var config = new ScreenConfig { MaxWidth = 64, Format = "png" };

        Assert.Null(importer.Import(bomb, config, 0));
    }

    [Fact]
    public void ImageCodecImporter_rejects_decompression_bombs_above_max_source_dimension()
    {
        var importer = new ImageCodecImporter();
        var config = new ScreenConfig { MaxWidth = 32, Format = "png" };
        int limit = ImageImportLimits.MaxSourceDimension;

        using (var wide = new Bitmap(limit + 1, 1, PixelFormat.Format24bppRgb))
        {
            byte[] bytes = SaveBitmap(wide, ImageFormat.Png);
            Assert.Null(importer.Import(bytes, config, 0));
        }

        using (var tall = new Bitmap(1, limit + 1, PixelFormat.Format24bppRgb))
        {
            byte[] bytes = SaveBitmap(tall, ImageFormat.Png);
            Assert.Null(importer.Import(bytes, config, 0));
        }

        using var boundary = new Bitmap(limit, 1, PixelFormat.Format24bppRgb);
        using Graphics graphics = Graphics.FromImage(boundary);
        graphics.Clear(Color.FromArgb(20, 40, 60));
        CapturedImage? accepted = importer.Import(SaveBitmap(boundary, ImageFormat.Png), config, 0);
        Assert.NotNull(accepted);
        Assert.Equal(32, accepted!.Width);
        Assert.Equal(1, accepted.Height);
    }

    private static byte[] PatchPngDimensions(byte[] png, uint width, uint height)
    {
        Assert.Equal(
            new byte[] { 0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A },
            png[..8]);
        Assert.Equal("IHDR"u8.ToArray(), png[12..16]);
        byte[] patched = [.. png];
        BinaryPrimitives.WriteUInt32BigEndian(patched.AsSpan(16, 4), width);
        BinaryPrimitives.WriteUInt32BigEndian(patched.AsSpan(20, 4), height);
        uint crc = Crc32(patched.AsSpan(12, 17));
        BinaryPrimitives.WriteUInt32BigEndian(patched.AsSpan(29, 4), crc);
        return patched;
    }

    private static uint Crc32(ReadOnlySpan<byte> data)
    {
        uint crc = 0xFFFFFFFF;
        foreach (byte value in data)
        {
            crc ^= value;
            for (int bit = 0; bit < 8; bit++)
            {
                crc = (crc & 1) != 0 ? (crc >> 1) ^ 0xEDB88320u : crc >> 1;
            }
        }

        return ~crc;
    }

    private static byte[] SaveBitmap(Bitmap bitmap, ImageFormat format)
    {
        using var stream = new MemoryStream();
        bitmap.Save(stream, format);
        return stream.ToArray();
    }

    private static Bitmap SolidBitmap(int width, int height, Color color)
    {
        var bitmap = new Bitmap(width, height, PixelFormat.Format24bppRgb);
        using Graphics graphics = Graphics.FromImage(bitmap);
        graphics.Clear(color);
        return bitmap;
    }

    private static Bitmap GradientBitmap(int width, int height)
    {
        var bitmap = new Bitmap(width, height, PixelFormat.Format24bppRgb);
        for (int y = 0; y < height; y++)
        {
            for (int x = 0; x < width; x++)
            {
                int value = Math.Min(255, 10 + (x * 240 / Math.Max(1, width - 1)));
                bitmap.SetPixel(x, y, Color.FromArgb(value, value, value));
            }
        }

        return bitmap;
    }

    private static Bitmap HorizontalGradientBitmap(int width, int height)
    {
        var bitmap = new Bitmap(width, height, PixelFormat.Format24bppRgb);
        for (int y = 0; y < height; y++)
        {
            for (int x = 0; x < width; x++)
            {
                int value = Math.Min(255, 10 + (x * 2));
                bitmap.SetPixel(x, y, Color.FromArgb(value, value, value));
            }
        }

        return bitmap;
    }

    private static Bitmap InvertHorizontal(Bitmap source)
    {
        var inverted = new Bitmap(source.Width, source.Height, PixelFormat.Format24bppRgb);
        for (int y = 0; y < source.Height; y++)
        {
            for (int x = 0; x < source.Width; x++)
            {
                Color color = source.GetPixel(x, y);
                int value = 255 - color.R;
                inverted.SetPixel(x, y, Color.FromArgb(value, value, value));
            }
        }

        return inverted;
    }
}
