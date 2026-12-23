using Backseat.Core.Imaging;
using Xunit;

namespace Backseat.Core.Tests.Imaging;

public sealed class DHashTests
{
    [Fact]
    public void Compute_monotonic_gradients()
    {
        var increasing = new byte[9 * 8];
        for (int y = 0; y < 8; y++)
        {
            for (int x = 0; x < 9; x++)
            {
                increasing[(y * 9) + x] = (byte)Math.Min(255, 10 + (x * 2));
            }
        }

        Assert.Equal(0UL, DHash.Compute(increasing));

        var decreasing = new byte[increasing.Length];
        for (int i = 0; i < increasing.Length; i++)
        {
            decreasing[i] = (byte)(255 - increasing[i]);
        }

        Assert.Equal(ulong.MaxValue, DHash.Compute(decreasing));
    }

    [Fact]
    public void Compute_sets_bit_per_row_transition()
    {
        // Each row y is bright for x <= y, so the only descent is at x == y.
        var pixels = new byte[9 * 8];
        for (int y = 0; y < 8; y++)
        {
            for (int x = 0; x <= y; x++)
            {
                pixels[(y * 9) + x] = 255;
            }
        }

        ulong expected = 0;
        for (int y = 0; y < 8; y++)
        {
            expected |= 1UL << ((y * 8) + y);
        }

        Assert.Equal(expected, DHash.Compute(pixels));
    }

    [Fact]
    public void Compute_rejects_wrong_buffer_size()
    {
        Assert.Throws<ArgumentException>(() => DHash.Compute(new byte[71]));
        Assert.Throws<ArgumentException>(() => DHash.Compute(new byte[73]));
    }

    [Fact]
    public void Distance_counts_differing_bits()
    {
        Assert.Equal(0, DHash.Distance(0, 0));
        Assert.Equal(64, DHash.Distance(0, ulong.MaxValue));
        Assert.Equal(2, DHash.Distance(0b1011, 0b0010));
        Assert.Equal(2, DHash.Distance(0b0010, 0b1011));
        Assert.Equal(1, DHash.Distance((1UL << 40) + 1, 1));
    }
}
