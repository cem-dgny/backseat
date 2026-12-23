using Backseat.Core.Audio;
using Backseat.Core.Contracts;
using Xunit;

namespace Backseat.Core.Tests.Audio;

public sealed class ChimeSynthTests
{
    [Fact]
    public void TonePcm_shape_envelope_and_volume()
    {
        float[] pcm = ChimeSynth.TonePcm(440.0f, 100.0f, 24000, 0.5);

        Assert.Equal(2400, pcm.Length);
        Assert.Equal(0.0f, pcm[0]);
        Assert.Equal(0.0f, pcm[^1]);
        float peak = pcm.Max(Math.Abs);
        Assert.True(peak > 0.1f);
        Assert.True(peak <= 0.5f + 1e-6f);
    }

    [Fact]
    public void TonePcm_clamps_volume_to_unit_range()
    {
        float[] loud = ChimeSynth.TonePcm(440.0f, 20.0f, 8000, 2.5);
        Assert.Equal(160, loud.Length);
        Assert.True(loud.Max(Math.Abs) <= 1.0f + 1e-6f);

        float[] silent = ChimeSynth.TonePcm(440.0f, 20.0f, 8000, -1.0);
        Assert.Equal(160, silent.Length);
        Assert.All(silent, sample => Assert.Equal(0.0f, sample));

        float[] nan = ChimeSynth.TonePcm(440.0f, 20.0f, 8000, double.NaN);
        Assert.Equal(160, nan.Length);
        Assert.All(nan, sample => Assert.Equal(0.0f, sample));
    }

    [Theory]
    [InlineData(0.0f, 24000)]
    [InlineData(-10.0f, 24000)]
    [InlineData(50.0f, 0)]
    [InlineData(50.0f, -1)]
    public void TonePcm_invalid_inputs_return_empty(float durationMs, int sampleRate)
    {
        float[] pcm = ChimeSynth.TonePcm(440.0f, durationMs, sampleRate);
        Assert.Empty(pcm);
    }

    [Fact]
    public void All_cues_match_python_specs_and_lengths()
    {
        var expected = new Dictionary<string, int>
        {
            ["ptt_vision_start"] = 1560,
            ["ptt_clipboard_start"] = 1320,
            ["ptt_voice_start"] = 1320,
            ["ptt_stop"] = 1200,
            ["profile_switch"] = 2880,
            ["memory_reset"] = 2880,
            ["gear_saved"] = 2640,
            ["error"] = 3120,
        };

        Assert.Equal(expected.Keys.OrderBy(k => k), ChimeSynth.CueNames.OrderBy(k => k));
        foreach ((string cue, int samples) in expected)
        {
            float[] pcm = ChimeSynth.SynthesizeCue(cue, 0.3);
            Assert.Equal(samples, pcm.Length);
            Assert.True(pcm.Max(Math.Abs) > 0.0f, cue);
            Assert.True(pcm.Max(Math.Abs) <= 0.3f + 1e-6f, cue);
        }
    }

    [Fact]
    public void Error_cue_pads_silent_gap_between_two_tones()
    {
        float[] pcm = ChimeSynth.SynthesizeCue("error", 0.3);

        Assert.Equal(3120, pcm.Length);
        Assert.Contains(pcm[..1320], sample => Math.Abs(sample) > 0.01f);
        for (int i = 1320; i < 1800; i++)
        {
            Assert.Equal(0.0f, pcm[i]);
        }

        Assert.Contains(pcm[1800..], sample => Math.Abs(sample) > 0.01f);
    }

    [Fact]
    public void Waveform_matches_hann_windowed_sine_reference()
    {
        const float freq = 640.0f;
        const float durationMs = 55.0f;
        const double volume = 0.3;
        int n = (int)Math.Round(durationMs * 24000 / 1000.0);
        float[] pcm = ChimeSynth.SynthesizeCue("ptt_clipboard_start", volume);

        Assert.Equal(n, pcm.Length);
        for (int i = 0; i < n; i++)
        {
            double t = i / 24000.0;
            double hann = 0.5 * (1.0 - Math.Cos(2.0 * Math.PI * i / (n - 1)));
            float expected = (float)(Math.Sin(2.0 * Math.PI * freq * t) * hann * volume);
            Assert.InRange(Math.Abs(pcm[i] - expected), 0.0f, 1e-6f);
        }
    }

    [Fact]
    public void Snap_cues_use_ascending_frequencies_and_clamp_count()
    {
        float[][] snaps = Enumerable.Range(1, 4)
            .Select(count => ChimeSynth.SynthesizeSnap(count, 0.4))
            .ToArray();

        Assert.All(snaps, pcm =>
        {
            Assert.Equal(1320, pcm.Length);
            Assert.True(pcm.Max(Math.Abs) <= 0.4f + 1e-6f);
        });

        int[] crossings = snaps.Select(ZeroCrossings).ToArray();
        Assert.Equal(crossings.OrderBy(value => value), crossings);
        Assert.Equal(4, crossings.Distinct().Count());

        Assert.Equal(snaps[0], ChimeSynth.SynthesizeSnap(0, 0.4));
        Assert.Equal(snaps[0], ChimeSynth.SynthesizeSnap(-5, 0.4));
        Assert.Equal(snaps[3], ChimeSynth.SynthesizeSnap(99, 0.4));
    }

    [Fact]
    public void Enum_kinds_map_to_distinct_cues_and_speech_pcm_rate()
    {
        ChimeKind[] kinds = Enum.GetValues<ChimeKind>();
        Assert.Equal("ptt_stop", ChimeKind.Compact.ToCueName());
        Assert.Equal("ptt_stop", ChimeKind.NoSpeech.ToCueName());
        string[] distinctNames = kinds
            .Where(kind => kind != ChimeKind.NoSpeech)
            .Select(kind => kind.ToCueName())
            .ToArray();
        Assert.Equal(kinds.Length - 1, distinctNames.Distinct().Count());
        Assert.All(distinctNames, name => Assert.True(ChimeSynth.HasCue(name), name));
        Assert.True(ChimeSynth.HasCue(ChimeKind.NoSpeech.ToCueName()));

        SpeechPcm speech = ChimeSynth.SynthesizeSpeech(ChimeKind.Error, 0.2);
        Assert.Equal(24000, speech.SampleRate);
        Assert.Equal(3120, speech.Samples.Length);

        SpeechPcm snap = ChimeSynth.SynthesizeSnapSpeech(2, 0.2);
        Assert.Equal(24000, snap.SampleRate);
        Assert.Equal(1320, snap.Samples.Length);
    }

    [Fact]
    public void Unknown_cue_throws_ArgumentException()
    {
        Assert.False(ChimeSynth.HasCue("does_not_exist"));
        Assert.Throws<ArgumentException>(() => ChimeSynth.SynthesizeCue("does_not_exist"));
    }

    private static int ZeroCrossings(float[] samples)
    {
        int crossings = 0;
        for (int i = 1; i < samples.Length; i++)
        {
            if ((samples[i - 1] < 0.0f && samples[i] >= 0.0f)
                || (samples[i - 1] >= 0.0f && samples[i] < 0.0f))
            {
                crossings++;
            }
        }

        return crossings;
    }
}
