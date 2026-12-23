using Backseat.Core.Audio;
using Xunit;

namespace Backseat.Core.Tests.Audio;

public sealed class AudioLevelMeterTests
{
    [Fact]
    public void Empty_and_silent_buffers_report_zero()
    {
        Assert.Equal(0.0, AudioLevelMeter.ComputeRms(ReadOnlySpan<float>.Empty));
        Assert.Equal(0.0, AudioLevelMeter.ComputeLevel(ReadOnlySpan<float>.Empty));
        Assert.Equal(0.0, AudioLevelMeter.ComputeLevel(new float[480]));
    }

    [Fact]
    public void Level_is_rms_scaled_by_gain_and_clamped()
    {
        float[] quiet = Enumerable.Repeat(0.1f, 480).ToArray();
        Assert.Equal(0.1, AudioLevelMeter.ComputeRms(quiet), 6);
        Assert.Equal(0.4, AudioLevelMeter.ComputeLevel(quiet), 6);

        float[] loud = Enumerable.Repeat(0.25f, 480).ToArray();
        Assert.Equal(1.0, AudioLevelMeter.ComputeLevel(loud), 6);

        float[] overRange = Enumerable.Repeat(2.0f, 480).ToArray();
        Assert.Equal(1.0, AudioLevelMeter.ComputeLevel(overRange), 6);
    }

    [Fact]
    public void Gain_argument_scales_level()
    {
        float[] samples = Enumerable.Repeat(0.2f, 100).ToArray();
        Assert.Equal(0.2, AudioLevelMeter.ComputeLevel(samples, gain: 1.0), 6);
        Assert.Equal(0.4, AudioLevelMeter.ComputeLevel(samples, gain: 2.0), 6);

        Assert.Equal(0.0, AudioLevelMeter.ComputeLevel(samples, gain: 0.0));
        Assert.Equal(0.0, AudioLevelMeter.ComputeLevel(samples, gain: -2.0));
        Assert.Equal(0.0, AudioLevelMeter.ComputeLevel(samples, gain: double.NaN));
        Assert.Equal(0.0, AudioLevelMeter.ComputeLevel(samples, gain: double.PositiveInfinity));
    }

    [Fact]
    public void Signed_samples_use_amplitude_and_non_finite_samples_are_ignored()
    {
        float[] alternating = [-0.25f, 0.25f, -0.25f, 0.25f];
        Assert.Equal(0.25, AudioLevelMeter.ComputeRms(alternating), 6);
        Assert.Equal(1.0, AudioLevelMeter.ComputeLevel(alternating), 6);

        float[] withNan = [float.NaN, float.PositiveInfinity, float.NegativeInfinity];
        Assert.Equal(0.0, AudioLevelMeter.ComputeRms(withNan));
        Assert.Equal(0.0, AudioLevelMeter.ComputeLevel(withNan));
    }
}
