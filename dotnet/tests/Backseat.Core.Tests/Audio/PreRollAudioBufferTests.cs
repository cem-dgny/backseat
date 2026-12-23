using Backseat.Core.Audio;
using Backseat.Core.Contracts;
using Xunit;

namespace Backseat.Core.Tests.Audio;

public sealed class PreRollAudioBufferTests
{
    private const int BlockSize = PreRollAudioBuffer.BlockSize;

    [Fact]
    public void Preroll_counts_toward_max_record_s()
    {
        var buffer = new PreRollAudioBuffer(new AudioConfig { PrerollMs = 150, MaxRecordS = 1 });
        Assert.Equal(16000, buffer.MaxSamples);
        Assert.Equal(5, buffer.PrerollCapacity);

        for (int i = 0; i < 5; i++)
        {
            buffer.PushBlock(Block(0.1f));
        }

        buffer.BeginRecording();
        for (int i = 0; i < 100; i++)
        {
            buffer.PushBlock(Block(0.2f));
        }

        float[] audio = buffer.EndRecording();

        Assert.Equal(16000, audio.Length);
        Assert.All(audio[..(5 * BlockSize)], sample => Assert.Equal(0.1f, sample));
        Assert.All(audio[(5 * BlockSize)..], sample => Assert.Equal(0.2f, sample));
    }

    [Fact]
    public void Trims_preroll_exceeding_max_record_s()
    {
        var buffer = new PreRollAudioBuffer(new AudioConfig { PrerollMs = 2000, MaxRecordS = 1 });
        Assert.Equal(67, buffer.PrerollCapacity);

        for (int index = 1; index <= 67; index++)
        {
            buffer.PushBlock(Block(index));
        }

        buffer.BeginRecording();
        buffer.PushBlock(Block(99.0f));
        float[] audio = buffer.EndRecording();

        Assert.Equal(16000, audio.Length);
        Assert.True(audio[0] > 1.0f);
        Assert.Equal(67.0f, audio[^1]);
    }

    [Fact]
    public void BeginRecording_clears_preroll_so_quick_repress_does_not_replay()
    {
        var buffer = new PreRollAudioBuffer(new AudioConfig { PrerollMs = 150, MaxRecordS = 2 });
        for (int i = 0; i < 5; i++)
        {
            buffer.PushBlock(Block(0.5f));
        }

        buffer.BeginRecording();
        float[] first = buffer.EndRecording();
        Assert.Equal(5 * BlockSize, first.Length);

        buffer.PushBlock(Block(0.25f));
        buffer.BeginRecording();
        float[] second = buffer.EndRecording();

        Assert.Equal(BlockSize, second.Length);
        Assert.All(second, sample => Assert.Equal(0.25f, sample));
    }

    [Fact]
    public void Recording_clamps_partial_block_to_remaining_cap()
    {
        var buffer = new PreRollAudioBuffer(new AudioConfig { PrerollMs = 0, MaxRecordS = 1 });
        buffer.BeginRecording();

        buffer.PushBlock(Block(0.3f, 16000));
        buffer.PushBlock(Block(0.9f));
        float[] audio = buffer.EndRecording();

        Assert.Equal(16000, audio.Length);
        Assert.All(audio, sample => Assert.Equal(0.3f, sample));

        buffer.BeginRecording();
        buffer.PushBlock(Block(0.4f, 15900));
        buffer.PushBlock(Block(0.7f, 480));
        audio = buffer.EndRecording();
        Assert.Equal(16000, audio.Length);
        Assert.Equal(0.4f, audio[0]);
        Assert.Equal(0.4f, audio[15899]);
        Assert.Equal(0.7f, audio[15900]);
        Assert.Equal(0.7f, audio[15999]);
    }

    [Fact]
    public void Large_max_record_s_saturates_max_samples_instead_of_overflowing_to_zero()
    {
        var maxed = new PreRollAudioBuffer(0, int.MaxValue);
        Assert.Equal(int.MaxValue, maxed.MaxSamples);

        var overflowing = new PreRollAudioBuffer(0, 200_000, PreRollAudioBuffer.SampleRate);
        Assert.Equal(int.MaxValue, overflowing.MaxSamples);
    }

    [Fact]
    public void Empty_recording_returns_empty_array()
    {
        var buffer = new PreRollAudioBuffer(new AudioConfig { PrerollMs = 0, MaxRecordS = 1 });
        buffer.BeginRecording();
        Assert.Empty(buffer.EndRecording());
    }

    [Fact]
    public void Zero_preroll_capacity_stores_nothing_and_recording_cap_respects_block_size()
    {
        var buffer = new PreRollAudioBuffer(new AudioConfig { PrerollMs = 0, MaxRecordS = 1 });
        Assert.Equal(0, buffer.PrerollCapacity);

        buffer.PushBlock(Block(0.5f));
        Assert.Equal(0, buffer.PrerollBlockCount);

        buffer.BeginRecording();
        Assert.True(buffer.IsRecording);
        buffer.PushBlock(Block(0.5f));
        Assert.Equal(480, buffer.RecordedSamples);
        Assert.Equal(480, buffer.EndRecording().Length);
        Assert.False(buffer.IsRecording);
    }

    [Fact]
    public void Preroll_ring_evicts_oldest_blocks()
    {
        var buffer = new PreRollAudioBuffer(new AudioConfig { PrerollMs = 150, MaxRecordS = 2 });
        for (int index = 1; index <= 8; index++)
        {
            buffer.PushBlock(Block(index));
        }

        Assert.Equal(5, buffer.PrerollBlockCount);

        buffer.BeginRecording();
        float[] audio = buffer.EndRecording();
        Assert.Equal(5 * BlockSize, audio.Length);
        Assert.Equal(4.0f, audio[0]);
        Assert.Equal(8.0f, audio[^1]);
    }

    [Fact]
    public void Reset_clears_preroll_and_recording()
    {
        var buffer = new PreRollAudioBuffer(new AudioConfig { PrerollMs = 150, MaxRecordS = 1 });
        buffer.PushBlock(Block(0.2f));
        buffer.BeginRecording();
        buffer.PushBlock(Block(0.2f));
        buffer.Reset();

        Assert.False(buffer.IsRecording);
        Assert.Equal(0, buffer.PrerollBlockCount);
        Assert.Empty(buffer.EndRecording());

        buffer.BeginRecording();
        Assert.Empty(buffer.EndRecording());
    }

    [Fact]
    public void Samples_fit_within_cap_across_repeated_takes()
    {
        var buffer = new PreRollAudioBuffer(new AudioConfig { PrerollMs = 500, MaxRecordS = 1 });
        for (int take = 0; take < 5; take++)
        {
            for (int i = 0; i < 20; i++)
            {
                buffer.PushBlock(Block(0.1f));
                if (take == 0)
                {
                    break;
                }
            }

            buffer.BeginRecording();
            for (int i = 0; i < 200; i++)
            {
                buffer.PushBlock(Block(0.2f));
            }

            Assert.Equal(16000, buffer.EndRecording().Length);
        }
    }

    private static float[] Block(float value, int length = BlockSize) =>
        Enumerable.Repeat(value, length).ToArray();
}
