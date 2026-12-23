using System.Buffers.Binary;
using System.Drawing;
using Backseat.Core.Contracts;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;

namespace Backseat.Windows.Imaging;

/// <summary>
/// Decodes arbitrary user-supplied image bytes into a bounded CapturedImage
/// using the existing capture codec. Invalid, oversized, or corrupt inputs are
/// rejected by returning null.
/// </summary>
public sealed class ImageCodecImporter : IImageImporter
{
    private const long MaxDecodedPixels = 64_000_000L;

    private readonly ILogger _logger;

    public ImageCodecImporter(ILogger? logger = null)
    {
        _logger = logger ?? NullLogger.Instance;
    }

    public CapturedImage? Import(byte[] bytes, ScreenConfig config, double capturedAt)
    {
        if (bytes is null || bytes.Length == 0)
        {
            return null;
        }

        if (bytes.Length > ImageImportLimits.MaxStageImageBytes)
        {
            return null;
        }

        if (config is null)
        {
            return null;
        }

        if (!TryReadEncodedDimensions(bytes, out int width, out int height)
            || width <= 0
            || height <= 0
            || width > ImageImportLimits.MaxSourceDimension
            || height > ImageImportLimits.MaxSourceDimension
            || (long)width * height > MaxDecodedPixels)
        {
            _logger.LogDebug(
                "Image import failed; encoded header is invalid or exceeds dimension limits.");
            return null;
        }

        try
        {
            using Bitmap decoded = ImageCodec.Decode(bytes);
            if (decoded.Width <= 0
                || decoded.Height <= 0
                || decoded.Width > ImageImportLimits.MaxSourceDimension
                || decoded.Height > ImageImportLimits.MaxSourceDimension)
            {
                return null;
            }

            return ImageCodec.EncodeCaptured(decoded, config, capturedAt);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            _logger.LogDebug(ex, "Image import failed; returning null.");
            return null;
        }
    }

    private static bool TryReadEncodedDimensions(
        ReadOnlySpan<byte> bytes,
        out int width,
        out int height)
    {
        width = 0;
        height = 0;
        if (bytes.Length >= 8
            && bytes[0] == 0x89
            && bytes[1] == 0x50
            && bytes[2] == 0x4E
            && bytes[3] == 0x47
            && bytes[4] == 0x0D
            && bytes[5] == 0x0A
            && bytes[6] == 0x1A
            && bytes[7] == 0x0A)
        {
            return TryReadPngDimensions(bytes, out width, out height);
        }

        if (bytes.Length >= 2 && bytes[0] == 0xFF && bytes[1] == 0xD8)
        {
            return TryReadJpegDimensions(bytes, out width, out height);
        }

        if (bytes.Length >= 2 && bytes[0] == (byte)'B' && bytes[1] == (byte)'M')
        {
            return TryReadBmpDimensions(bytes, out width, out height);
        }

        if (bytes.Length >= 12
            && bytes[0] == (byte)'R'
            && bytes[1] == (byte)'I'
            && bytes[2] == (byte)'F'
            && bytes[3] == (byte)'F'
            && bytes[8] == (byte)'W'
            && bytes[9] == (byte)'E'
            && bytes[10] == (byte)'B'
            && bytes[11] == (byte)'P')
        {
            return TryReadWebpDimensions(bytes, out width, out height);
        }

        return false;
    }

    private static bool TryReadPngDimensions(
        ReadOnlySpan<byte> bytes,
        out int width,
        out int height)
    {
        width = 0;
        height = 0;
        if (bytes.Length < 24)
        {
            return false;
        }

        if (bytes[12] != (byte)'I'
            || bytes[13] != (byte)'H'
            || bytes[14] != (byte)'D'
            || bytes[15] != (byte)'R')
        {
            return false;
        }

        uint rawWidth = BinaryPrimitives.ReadUInt32BigEndian(bytes.Slice(16, 4));
        uint rawHeight = BinaryPrimitives.ReadUInt32BigEndian(bytes.Slice(20, 4));
        if (rawWidth == 0 || rawHeight == 0 || rawWidth > int.MaxValue || rawHeight > int.MaxValue)
        {
            return false;
        }

        width = (int)rawWidth;
        height = (int)rawHeight;
        return true;
    }

    private static bool TryReadJpegDimensions(
        ReadOnlySpan<byte> bytes,
        out int width,
        out int height)
    {
        width = 0;
        height = 0;
        if (bytes.Length < 4)
        {
            return false;
        }

        int pos = 2;
        while (pos < bytes.Length)
        {
            if (bytes[pos] != 0xFF)
            {
                return false;
            }

            while (pos < bytes.Length && bytes[pos] == 0xFF)
            {
                pos++;
            }

            if (pos >= bytes.Length)
            {
                return false;
            }

            byte marker = bytes[pos++];
            if (marker == 0x00)
            {
                return false;
            }

            if (marker == 0xD9 || marker == 0xDA)
            {
                return false;
            }

            if (marker == 0xD8 || marker == 0x01 || (marker >= 0xD0 && marker <= 0xD7))
            {
                continue;
            }

            if (pos + 2 > bytes.Length)
            {
                return false;
            }

            int length = BinaryPrimitives.ReadUInt16BigEndian(bytes.Slice(pos, 2));
            if (length < 2 || pos + length > bytes.Length)
            {
                return false;
            }

            if (IsSofMarker(marker))
            {
                if (length < 7)
                {
                    return false;
                }

                int rawHeight = BinaryPrimitives.ReadUInt16BigEndian(bytes.Slice(pos + 3, 2));
                int rawWidth = BinaryPrimitives.ReadUInt16BigEndian(bytes.Slice(pos + 5, 2));
                if (rawWidth <= 0 || rawHeight <= 0)
                {
                    return false;
                }

                width = rawWidth;
                height = rawHeight;
                return true;
            }

            pos += length;
        }

        return false;
    }

    private static bool IsSofMarker(byte marker)
    {
        return marker is >= 0xC0 and <= 0xCF
            && marker is not (0xC4 or 0xC8 or 0xCC);
    }

    private static bool TryReadBmpDimensions(
        ReadOnlySpan<byte> bytes,
        out int width,
        out int height)
    {
        width = 0;
        height = 0;
        if (bytes.Length < 22)
        {
            return false;
        }

        uint headerSize = BinaryPrimitives.ReadUInt32LittleEndian(bytes.Slice(14, 4));
        if (headerSize == 12)
        {
            ushort rawWidth = BinaryPrimitives.ReadUInt16LittleEndian(bytes.Slice(18, 2));
            ushort rawHeight = BinaryPrimitives.ReadUInt16LittleEndian(bytes.Slice(20, 2));
            if (rawWidth == 0 || rawHeight == 0)
            {
                return false;
            }

            width = rawWidth;
            height = rawHeight;
            return true;
        }

        if (headerSize < 40 || bytes.Length < 26)
        {
            return false;
        }

        int bmpWidth = BinaryPrimitives.ReadInt32LittleEndian(bytes.Slice(18, 4));
        int bmpHeight = BinaryPrimitives.ReadInt32LittleEndian(bytes.Slice(22, 4));
        if (bmpHeight < 0)
        {
            if (bmpHeight == int.MinValue)
            {
                return false;
            }

            bmpHeight = -bmpHeight;
        }

        if (bmpWidth <= 0 || bmpHeight <= 0)
        {
            return false;
        }

        width = bmpWidth;
        height = bmpHeight;
        return true;
    }

    private static bool TryReadWebpDimensions(
        ReadOnlySpan<byte> bytes,
        out int width,
        out int height)
    {
        width = 0;
        height = 0;
        if (bytes.Length < 20)
        {
            return false;
        }

        ReadOnlySpan<byte> chunk = bytes.Slice(12, 4);
        if (chunk.SequenceEqual("VP8X"u8))
        {
            if (bytes.Length < 30)
            {
                return false;
            }

            width = 1
                + (bytes[24] | (bytes[25] << 8) | (bytes[26] << 16));
            height = 1
                + (bytes[27] | (bytes[28] << 8) | (bytes[29] << 16));
            return true;
        }

        if (chunk.SequenceEqual("VP8 "u8))
        {
            if (bytes.Length < 30
                || bytes[23] != 0x9D
                || bytes[24] != 0x01
                || bytes[25] != 0x2A)
            {
                return false;
            }

            int rawWidth = BinaryPrimitives.ReadUInt16LittleEndian(bytes.Slice(26, 2));
            int rawHeight = BinaryPrimitives.ReadUInt16LittleEndian(bytes.Slice(28, 2));
            width = rawWidth & 0x3FFF;
            height = rawHeight & 0x3FFF;
            return width > 0 && height > 0;
        }

        if (chunk.SequenceEqual("VP8L"u8))
        {
            if (bytes.Length < 25 || bytes[20] != 0x2F)
            {
                return false;
            }

            uint bits = BinaryPrimitives.ReadUInt32LittleEndian(bytes.Slice(21, 4));
            width = (int)(bits & 0x3FFF) + 1;
            height = (int)((bits >> 14) & 0x3FFF) + 1;
            return true;
        }

        return false;
    }
}
