using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Runtime.InteropServices;
using Backseat.Core.Contracts;
using Backseat.Core.Imaging;

namespace Backseat.Windows.Imaging;

/// <summary>
/// System.Drawing based resize, encode, and dHash pixel extraction for
/// Windows screen captures. JPEG/PNG are encoded by GDI+; WebP is not
/// available in System.Drawing.Common and falls back to lossless PNG.
/// </summary>
public static class ImageCodec
{
    private static readonly ImageCodecInfo? JpegCodec = FindEncoder(ImageFormat.Jpeg);

    public static Bitmap Resize(Bitmap source, int maxWidth, int maxHeight = 0)
    {
        ArgumentNullException.ThrowIfNull(source);
        if (source.Width <= 0 || source.Height <= 0)
        {
            throw new ArgumentException("Source image must have positive dimensions.", nameof(source));
        }

        double scale = 1.0;
        if (maxWidth > 0 && source.Width > maxWidth)
        {
            scale = Math.Min(scale, (double)maxWidth / source.Width);
        }

        if (maxHeight > 0 && source.Height > maxHeight)
        {
            scale = Math.Min(scale, (double)maxHeight / source.Height);
        }

        int width;
        int height;
        if (scale >= 1.0)
        {
            width = source.Width;
            height = source.Height;
        }
        else
        {
            width = Math.Max(1, (int)Math.Round(source.Width * scale, MidpointRounding.AwayFromZero));
            height = Math.Max(1, (int)Math.Round(source.Height * scale, MidpointRounding.AwayFromZero));
            if (maxWidth > 0 && width > maxWidth)
            {
                width = maxWidth;
            }

            if (maxHeight > 0 && height > maxHeight)
            {
                height = maxHeight;
            }
        }

        var result = new Bitmap(width, height, PixelFormat.Format24bppRgb);
        try
        {
            using Graphics graphics = Graphics.FromImage(result);
            graphics.CompositingMode = CompositingMode.SourceCopy;
            graphics.CompositingQuality = CompositingQuality.HighQuality;
            graphics.InterpolationMode = scale >= 1.0
                ? InterpolationMode.NearestNeighbor
                : InterpolationMode.HighQualityBicubic;
            graphics.PixelOffsetMode = PixelOffsetMode.HighQuality;
            graphics.SmoothingMode = SmoothingMode.None;
            graphics.DrawImage(
                source,
                new Rectangle(0, 0, width, height),
                0,
                0,
                source.Width,
                source.Height,
                GraphicsUnit.Pixel);
            return result;
        }
        catch
        {
            result.Dispose();
            throw;
        }
    }

    public static byte[] EncodeJpeg(Bitmap image, int quality)
    {
        ArgumentNullException.ThrowIfNull(image);
        if (JpegCodec is null)
        {
            throw new InvalidOperationException("No JPEG encoder is available in GDI+.");
        }

        int clamped = Math.Clamp(quality, 1, 100);
        using var stream = new MemoryStream();
        using var parameters = new EncoderParameters(1);
        parameters.Param[0] = new EncoderParameter(System.Drawing.Imaging.Encoder.Quality, (long)clamped);
        image.Save(stream, JpegCodec, parameters);
        return stream.ToArray();
    }

    public static byte[] EncodePng(Bitmap image)
    {
        ArgumentNullException.ThrowIfNull(image);
        using var stream = new MemoryStream();
        image.Save(stream, ImageFormat.Png);
        return stream.ToArray();
    }

    /// <summary>
    /// Encode in the requested format. "jpg" normalizes to "jpeg". PNG is
    /// lossless and ignores quality. "webp" falls back to PNG because
    /// System.Drawing.Common has no WebP encoder; the returned MIME matches
    /// the actual encoded bytes.
    /// </summary>
    public static (byte[] Data, string Mime) Encode(Bitmap image, string format, int quality)
    {
        ArgumentNullException.ThrowIfNull(image);
        string normalized = (format ?? string.Empty).Trim().ToLowerInvariant();
        if (normalized == "jpg")
        {
            normalized = "jpeg";
        }

        return normalized switch
        {
            "jpeg" => (EncodeJpeg(image, quality), "image/jpeg"),
            "png" => (EncodePng(image), "image/png"),
            _ => (EncodePng(image), "image/png"),
        };
    }

    public static Bitmap Decode(byte[] data)
    {
        ArgumentNullException.ThrowIfNull(data);
        using var stream = new MemoryStream(data, writable: false);
        using var decoded = new Bitmap(stream);
        return CloneTo24bpp(decoded);
    }

    public static CapturedImage EncodeCaptured(Bitmap source, ScreenConfig config, double capturedAt)
    {
        ArgumentNullException.ThrowIfNull(source);
        ArgumentNullException.ThrowIfNull(config);
        using Bitmap resized = Resize(source, config.MaxWidth);
        ulong dhash = ComputeDHash(resized);
        (byte[] data, string mime) = Encode(resized, config.Format, config.Quality);
        return new CapturedImage(data, mime, dhash, capturedAt, resized.Width, resized.Height);
    }

    /// <summary>
    /// Extract 72 grayscale luminance bytes (9x8 row-major) suitable for
    /// <see cref="DHash.Compute(ReadOnlySpan{byte})"/>.
    /// </summary>
    public static byte[] ExtractGrayscale9x8(Bitmap image)
    {
        ArgumentNullException.ThrowIfNull(image);
        byte[] result = new byte[DHash.PixelCount];

        if (image.Width == DHash.Width && image.Height == DHash.Height)
        {
            for (int y = 0; y < DHash.Height; y++)
            {
                for (int x = 0; x < DHash.Width; x++)
                {
                    result[(y * DHash.Width) + x] = Luminance(image.GetPixel(x, y));
                }
            }

            return result;
        }

        using var small = new Bitmap(DHash.Width, DHash.Height, PixelFormat.Format24bppRgb);
        using (Graphics graphics = Graphics.FromImage(small))
        {
            graphics.CompositingMode = CompositingMode.SourceCopy;
            graphics.CompositingQuality = CompositingQuality.HighQuality;
            graphics.InterpolationMode = InterpolationMode.HighQualityBicubic;
            graphics.PixelOffsetMode = PixelOffsetMode.HighQuality;
            graphics.SmoothingMode = SmoothingMode.None;
            graphics.DrawImage(
                image,
                new Rectangle(0, 0, DHash.Width, DHash.Height),
                0,
                0,
                image.Width,
                image.Height,
                GraphicsUnit.Pixel);
        }

        for (int y = 0; y < DHash.Height; y++)
        {
            for (int x = 0; x < DHash.Width; x++)
            {
                result[(y * DHash.Width) + x] = Luminance(small.GetPixel(x, y));
            }
        }

        return result;
    }

    public static ulong ComputeDHash(Bitmap image)
    {
        return DHash.Compute(ExtractGrayscale9x8(image));
    }

    /// <summary>True when every RGB pixel is zero (alpha ignored).</summary>
    public static bool IsEntirelyBlack(Bitmap image)
    {
        ArgumentNullException.ThrowIfNull(image);
        int width = image.Width;
        int height = image.Height;
        if (width <= 0 || height <= 0)
        {
            return false;
        }

        PixelFormat format = image.PixelFormat;
        int bytesPerPixel = format switch
        {
            PixelFormat.Format24bppRgb => 3,
            PixelFormat.Format32bppArgb or PixelFormat.Format32bppPArgb or PixelFormat.Format32bppRgb => 4,
            _ => 0,
        };

        if (bytesPerPixel == 0)
        {
            for (int y = 0; y < height; y++)
            {
                for (int x = 0; x < width; x++)
                {
                    Color color = image.GetPixel(x, y);
                    if (color.R != 0 || color.G != 0 || color.B != 0)
                    {
                        return false;
                    }
                }
            }

            return true;
        }

        var rect = new Rectangle(0, 0, width, height);
        BitmapData data = image.LockBits(rect, ImageLockMode.ReadOnly, format);
        try
        {
            int stride = data.Stride;
            int rowBytes = width * bytesPerPixel;
            byte[] row = new byte[rowBytes];
            for (int y = 0; y < height; y++)
            {
                Marshal.Copy(IntPtr.Add(data.Scan0, y * stride), row, 0, rowBytes);
                for (int x = 0; x < width; x++)
                {
                    int offset = x * bytesPerPixel;
                    if (row[offset] != 0 || row[offset + 1] != 0 || row[offset + 2] != 0)
                    {
                        return false;
                    }
                }
            }

            return true;
        }
        finally
        {
            image.UnlockBits(data);
        }
    }

    private static Bitmap CloneTo24bpp(Bitmap source)
    {
        var copy = new Bitmap(source.Width, source.Height, PixelFormat.Format24bppRgb);
        try
        {
            using Graphics graphics = Graphics.FromImage(copy);
            graphics.CompositingMode = CompositingMode.SourceCopy;
            graphics.CompositingQuality = CompositingQuality.HighQuality;
            graphics.InterpolationMode = InterpolationMode.NearestNeighbor;
            graphics.PixelOffsetMode = PixelOffsetMode.HighQuality;
            graphics.SmoothingMode = SmoothingMode.None;
            graphics.DrawImage(
                source,
                new Rectangle(0, 0, source.Width, source.Height),
                0,
                0,
                source.Width,
                source.Height,
                GraphicsUnit.Pixel);
            return copy;
        }
        catch
        {
            copy.Dispose();
            throw;
        }
    }

    private static byte Luminance(Color color)
    {
        return (byte)(((color.R * 299) + (color.G * 587) + (color.B * 114)) / 1000);
    }

    private static ImageCodecInfo? FindEncoder(ImageFormat format)
    {
        Guid target = format.Guid;
        foreach (ImageCodecInfo codec in ImageCodecInfo.GetImageEncoders())
        {
            if (codec.FormatID == target)
            {
                return codec;
            }
        }

        return null;
    }
}
