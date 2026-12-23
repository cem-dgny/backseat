using System.Numerics;

namespace Backseat.Core.Imaging;

/// <summary>
/// Pure 64-bit difference hash math mirroring Python compute_dhash / dhash_distance.
/// Operates on raw grayscale 9x8 luminance bytes (row-major, 72 bytes); pixel
/// extraction/resizing lives in the Windows capture layer.
/// </summary>
public static class DHash
{
    public const int Width = 9;

    public const int Height = 8;

    public const int PixelCount = Width * Height;

    /// <summary>
    /// Compute the 64-bit difference hash from horizontal neighbor comparisons.
    /// Bit (y * 8 + x) is set when pixel (x, y) is brighter than pixel (x + 1, y).
    /// </summary>
    public static ulong Compute(ReadOnlySpan<byte> grayscale9x8)
    {
        if (grayscale9x8.Length != PixelCount)
        {
            throw new ArgumentException(
                $"Expected {PixelCount} grayscale bytes for a {Width}x{Height} image.",
                nameof(grayscale9x8));
        }

        ulong bits = 0;
        for (int y = 0; y < Height; y++)
        {
            int row = y * Width;
            int bitRow = y * Height;
            for (int x = 0; x < Height; x++)
            {
                if (grayscale9x8[row + x] > grayscale9x8[row + x + 1])
                {
                    bits |= 1UL << (bitRow + x);
                }
            }
        }

        return bits;
    }

    /// <summary>Return the Hamming distance between two 64-bit dhashes.</summary>
    public static int Distance(ulong a, ulong b)
    {
        return (int)BitOperations.PopCount(a ^ b);
    }
}
