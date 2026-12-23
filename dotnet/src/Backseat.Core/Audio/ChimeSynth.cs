using Backseat.Core.Contracts;

namespace Backseat.Core.Audio;

/// <summary>
/// Pure, platform-independent chime waveform synthesis (24 kHz mono float32).
/// Mirrors <c>game_copilot/audio/chimes.py</c>.
/// </summary>
public static class ChimeSynth
{
    public const int SampleRate = 24000;
    public const double DefaultVolume = 0.15;

    private static readonly Dictionary<string, (float FrequencyHz, float DurationMs)[]> CueSpecs =
        new(StringComparer.Ordinal)
        {
            ["ptt_vision_start"] = [(520.0f, 30.0f), (680.0f, 35.0f)],
            ["ptt_clipboard_start"] = [(640.0f, 55.0f)],
            ["ptt_voice_start"] = [(480.0f, 55.0f)],
            ["ptt_stop"] = [(420.0f, 25.0f), (340.0f, 25.0f)],
            ["profile_switch"] = [(523.0f, 55.0f), (784.0f, 65.0f)],
            ["memory_reset"] = [(660.0f, 60.0f), (440.0f, 60.0f)],
            ["gear_saved"] = [(660.0f, 50.0f), (880.0f, 60.0f)],
            ["error"] = [(240.0f, 55.0f), (0.0f, 20.0f), (200.0f, 55.0f)],
        };

    // Controller cues are intentionally kept out of CueNames so the Python-parity
    // cue catalog assertion in ChimeSynthTests stays unchanged; they resolve through
    // HasCue and SynthesizeCue like every other cue.
    private static readonly Dictionary<string, (float FrequencyHz, float DurationMs)[]> ControllerCueSpecs =
        new(StringComparer.Ordinal)
        {
            ["controller_ack"] = [(580.0f, 25.0f)],
            ["mute_on"] = [(520.0f, 25.0f), (360.0f, 30.0f)],
            ["mute_off"] = [(360.0f, 25.0f), (520.0f, 30.0f)],
        };

    private static readonly float[] SnapFrequenciesHz = [600.0f, 720.0f, 840.0f, 960.0f];

    private const float SnapDurationMs = 55.0f;

    public static IReadOnlyCollection<string> CueNames => CueSpecs.Keys;

    public static double ClampVolume(double volume)
    {
        if (!double.IsFinite(volume))
        {
            return 0.0;
        }

        return Math.Clamp(volume, 0.0, 1.0);
    }

    public static bool HasCue(string cue) =>
        !string.IsNullOrEmpty(cue)
        && (CueSpecs.ContainsKey(cue) || ControllerCueSpecs.ContainsKey(cue));

    /// <summary>
    /// Synthesizes a Hann-windowed sine wave as contiguous mono float32 PCM.
    /// </summary>
    public static float[] TonePcm(
        float frequencyHz,
        float durationMs,
        int sampleRate = SampleRate,
        double volume = DefaultVolume)
    {
        if (durationMs <= 0.0f || sampleRate <= 0)
        {
            return [];
        }

        int n = (int)Math.Round(durationMs * sampleRate / 1000.0);
        if (n <= 0)
        {
            return [];
        }

        double vol = ClampVolume(volume);
        var pcm = new float[n];
        if (vol <= 0.0 || n == 1)
        {
            return pcm;
        }

        double twoPi = 2.0 * Math.PI;
        double denominator = n - 1;
        for (int i = 0; i < n; i++)
        {
            double t = i / (double)sampleRate;
            double hann = 0.5 * (1.0 - Math.Cos(twoPi * i / denominator));
            double sample = Math.Sin(twoPi * frequencyHz * t) * hann * vol;
            pcm[i] = (float)sample;
        }

        return pcm;
    }

    public static float[] SynthesizeCue(string cue, double volume = DefaultVolume)
    {
        if (!string.IsNullOrEmpty(cue) && CueSpecs.TryGetValue(cue, out var spec))
        {
            return SynthesizeSpec(spec, SampleRate, volume);
        }

        if (!string.IsNullOrEmpty(cue) && ControllerCueSpecs.TryGetValue(cue, out var controllerSpec))
        {
            return SynthesizeSpec(controllerSpec, SampleRate, volume);
        }

        throw new ArgumentException($"Unknown chime cue: {cue}", nameof(cue));
    }

    public static float[] Synthesize(ChimeKind kind, double volume = DefaultVolume) =>
        SynthesizeCue(kind.ToCueName(), volume);

    public static SpeechPcm SynthesizeSpeechCue(string cue, double volume = DefaultVolume) =>
        new(SynthesizeCue(cue, volume), SampleRate);

    public static SpeechPcm SynthesizeSpeech(ChimeKind kind, double volume = DefaultVolume) =>
        new(Synthesize(kind, volume), SampleRate);

    public static float[] SynthesizeSnap(int count, double volume = DefaultVolume)
    {
        int clamped = Math.Clamp(count, 1, SnapFrequenciesHz.Length);
        return TonePcm(SnapFrequenciesHz[clamped - 1], SnapDurationMs, SampleRate, volume);
    }

    public static SpeechPcm SynthesizeSnapSpeech(int count, double volume = DefaultVolume) =>
        new(SynthesizeSnap(count, volume), SampleRate);

    internal static float[] SynthesizeSpec(
        (float FrequencyHz, float DurationMs)[] spec,
        int sampleRate,
        double volume)
    {
        int total = 0;
        var segmentLengths = new int[spec.Length];
        for (int i = 0; i < spec.Length; i++)
        {
            int n = spec[i].DurationMs <= 0.0f || sampleRate <= 0
                ? 0
                : Math.Max(0, (int)Math.Round(spec[i].DurationMs * sampleRate / 1000.0));
            segmentLengths[i] = n;
            total += n;
        }

        if (total == 0)
        {
            return [];
        }

        var result = new float[total];
        int offset = 0;
        for (int i = 0; i < spec.Length; i++)
        {
            int n = segmentLengths[i];
            if (n == 0)
            {
                continue;
            }

            if (spec[i].FrequencyHz <= 0.0f)
            {
                // Silent gap for the error double-tone stays at zero amplitude.
                offset += n;
                continue;
            }

            float[] segment = TonePcm(spec[i].FrequencyHz, spec[i].DurationMs, sampleRate, volume);
            if (segment.Length != n)
            {
                Array.Resize(ref segment, n);
            }

            Array.Copy(segment, 0, result, offset, n);
            offset += n;
        }

        return result;
    }
}
