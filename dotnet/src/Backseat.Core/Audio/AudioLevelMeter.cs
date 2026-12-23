namespace Backseat.Core.Audio;

/// <summary>
/// Pure RMS level calculation for the live microphone bar (0.0..1.0).
/// </summary>
public static class AudioLevelMeter
{
    public const double DefaultGain = 4.0;

    public static double ComputeRms(ReadOnlySpan<float> samples)
    {
        if (samples.IsEmpty)
        {
            return 0.0;
        }

        double sumSquares = 0.0;
        foreach (float sample in samples)
        {
            if (!float.IsFinite(sample))
            {
                continue;
            }

            double value = sample;
            sumSquares += value * value;
        }

        double rms = Math.Sqrt(sumSquares / samples.Length);
        return double.IsFinite(rms) ? rms : 0.0;
    }

    public static double ComputeLevel(ReadOnlySpan<float> samples, double gain = DefaultGain)
    {
        if (!double.IsFinite(gain) || gain <= 0.0)
        {
            return 0.0;
        }

        double level = ComputeRms(samples) * gain;
        if (!double.IsFinite(level))
        {
            return 0.0;
        }

        return Math.Clamp(level, 0.0, 1.0);
    }
}
