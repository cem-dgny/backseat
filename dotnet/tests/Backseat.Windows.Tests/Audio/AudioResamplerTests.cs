using System.Buffers.Binary;
using System.Runtime.InteropServices;
using Backseat.Core.Audio;
using Backseat.Windows.Audio;
using NAudio.Wave;
using Xunit;

namespace Backseat.Windows.Tests.Audio;

public sealed class AudioResamplerTests
{
    [Fact]
    public void Converts_48k_stereo_float_to_16k_mono_float()
    {
        var format = WaveFormat.CreateIeeeFloatWaveFormat(48000, 2);
        var resampler = new AudioResampler(format, 16000);
        float[] stereo = AudioTestSignal.SineStereoFrames(4800, 48000, 440.0, 0.5f);
        byte[] bytes = MemoryMarshal.AsBytes(stereo.AsSpan()).ToArray();

        float[] output = resampler.Process(bytes);

        Assert.Equal(1594, output.Length);
        float[] settled = output[8..];
        double rms = AudioLevelMeter.ComputeRms(settled);
        Assert.InRange(rms, 0.30, 0.40);
        Assert.Contains(settled, sample => sample > 0.4f);
        Assert.Contains(settled, sample => sample < -0.4f);
    }

    [Fact]
    public void Downmixes_channels_by_averaging()
    {
        var format = WaveFormat.CreateIeeeFloatWaveFormat(48000, 2);
        var resampler = new AudioResampler(format, 16000);
        byte[] bytes = AudioTestSignal.FloatStereoBlock(0.5f, -0.25f, frames: 1440);

        float[] output = resampler.Process(bytes);

        Assert.Equal(474, output.Length);
        Assert.All(output[8..], sample => Assert.InRange(sample, 0.12f, 0.13f));
    }

    [Fact]
    public void Preserves_resampler_state_across_streaming_blocks_without_block_edge_ringing()
    {
        var format = WaveFormat.CreateIeeeFloatWaveFormat(48000, 2);
        var resampler = new AudioResampler(format, 16000);
        var output = new List<float>();
        for (int block = 0; block < 3; block++)
        {
            output.AddRange(resampler.Process(AudioTestSignal.FloatStereoBlock(0.2f, 0.2f)));
        }

        Assert.Equal(1434, output.Count);
        Assert.All(output.Skip(8), sample => Assert.InRange(sample, 0.195f, 0.205f));
    }

    [Fact]
    public void Converts_extensible_float_format()
    {
        var format = new WaveFormatExtensible(48000, 32, 2);
        var resampler = new AudioResampler(format, 16000);

        float[] output = resampler.Process(AudioTestSignal.FloatStereoBlock(0.3f, 0.1f, frames: 1440));

        Assert.Equal(474, output.Length);
        Assert.All(output[8..], sample => Assert.InRange(sample, 0.19f, 0.21f));
    }

    [Fact]
    public void Converts_16_bit_pcm_stereo_to_16k_mono_float()
    {
        var format = new WaveFormat(48000, 16, 2);
        var resampler = new AudioResampler(format, 16000);
        const int frames = 1440;
        var bytes = new byte[frames * 2 * 2];
        for (int frame = 0; frame < frames; frame++)
        {
            BinaryPrimitives.WriteInt16LittleEndian(bytes.AsSpan(frame * 4, 2), 16384);
            BinaryPrimitives.WriteInt16LittleEndian(bytes.AsSpan(frame * 4 + 2, 2), 0);
        }

        float[] output = resampler.Process(bytes);

        Assert.Equal(474, output.Length);
        Assert.All(output[8..], sample => Assert.InRange(sample, 0.24f, 0.26f));
    }

    [Fact]
    public void ResampleMono_handles_arbitrary_sample_rates()
    {
        var input = new float[2400];
        for (int i = 0; i < input.Length; i++)
        {
            input[i] = 0.25f * (float)Math.Sin(2.0 * Math.PI * 300.0 * i / 24000.0);
        }

        float[] up = AudioResampler.ResampleMono(input, 24000, 48000);
        float[] down = AudioResampler.ResampleMono(input, 24000, 16000);
        float[] same = AudioResampler.ResampleMono(input, 24000, 24000);

        Assert.InRange(up.Length, 4790, 4810);
        Assert.InRange(down.Length, 1590, 1610);
        Assert.Equal(input, same);
        Assert.NotSame(input, same);
    }

    [Fact]
    public void Empty_audio_returns_empty_output()
    {
        var resampler = new AudioResampler(WaveFormat.CreateIeeeFloatWaveFormat(48000, 2));

        Assert.Empty(resampler.Process([]));
        Assert.Empty(AudioResampler.ResampleMono([], 24000, 16000));
    }
}
