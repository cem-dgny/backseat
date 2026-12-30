using Backseat.Core.Contracts;
using Backseat.Windows.Audio;
using Xunit;

namespace Backseat.Windows.Tests.Audio;

public sealed class WasapiPlayerVolumeTests
{
    private static (WasapiPlayer Player, FakeOutputSink Sink, FakeOutputSinkFactory Factory) CreatePlayer()
    {
        var sink = new FakeOutputSink(24000);
        var factory = new FakeOutputSinkFactory(sink);
        var player = new WasapiPlayer(new AudioConfig(), sampleRate: 24000, sinks: factory);
        return (player, sink, factory);
    }

    [Fact]
    public async Task SetVolume_zero_silences_output()
    {
        (WasapiPlayer player, FakeOutputSink sink, _) = CreatePlayer();
        using (player)
        {
            player.SetVolume(0.0);
            player.Start();
            player.Enqueue(new SpeechPcm([0.5f, -0.5f, 0.25f], 24000));

            Assert.True(await player.WaitUntilDoneAsync(TimeSpan.FromSeconds(2)));
            Assert.All(sink.SnapshotWritten(), sample => Assert.Equal(0f, sample));
        }
    }

    [Fact]
    public async Task SetVolume_half_scales_tts_chunks_to_half_amplitude()
    {
        (WasapiPlayer player, FakeOutputSink sink, _) = CreatePlayer();
        using (player)
        {
            player.SetVolume(0.5);
            player.Start();
            player.Enqueue(new SpeechPcm([0.5f, -0.5f, 0.25f], 24000));

            Assert.True(await player.WaitUntilDoneAsync(TimeSpan.FromSeconds(2)));
            float[] written = sink.SnapshotWritten();
            Assert.Equal(3, written.Length);
            Assert.Equal(0.25f, written[0], 6);
            Assert.Equal(-0.25f, written[1], 6);
            Assert.Equal(0.125f, written[2], 6);
        }
    }

    [Fact]
    public async Task SetVolume_unity_is_bit_clean_transparent_playback()
    {
        (WasapiPlayer player, FakeOutputSink sink, _) = CreatePlayer();
        using (player)
        {
            float[] samples = [0.1f, -0.9f, 0.33333334f, 1.0f, -1.0f, 0.0f];
            player.SetVolume(1.0);
            player.Start();
            player.Enqueue(new SpeechPcm(samples, 24000));

            Assert.True(await player.WaitUntilDoneAsync(TimeSpan.FromSeconds(2)));
            Assert.Equal(samples, sink.SnapshotWritten());
        }
    }

    [Fact]
    public async Task SetVolume_unity_clamps_out_of_range_and_replaces_non_finite_samples()
    {
        (WasapiPlayer player, FakeOutputSink sink, _) = CreatePlayer();
        using (player)
        {
            player.SetVolume(1.0);
            player.Start();
            player.Enqueue(new SpeechPcm(
                [float.NaN, float.PositiveInfinity, float.NegativeInfinity, 1.5f, -2.0f],
                24000));

            Assert.True(await player.WaitUntilDoneAsync(TimeSpan.FromSeconds(2)));
            float[] written = sink.SnapshotWritten();
            Assert.Equal([0f, 0f, 0f, 1f, -1f], written);
            Assert.All(written, sample => Assert.True(float.IsFinite(sample)));
        }
    }

    [Fact]
    public async Task SetVolume_boost_lifts_quiet_audio_and_soft_limits_loud_audio()
    {
        (WasapiPlayer player, FakeOutputSink sink, _) = CreatePlayer();
        using (player)
        {
            player.SetVolume(2.0);
            player.Start();
            player.Enqueue(new SpeechPcm(
                [0.1f, -0.1f, 0.5f, -0.5f, 0.75f, -0.75f, 0.9f, -0.9f],
                24000));

            Assert.True(await player.WaitUntilDoneAsync(TimeSpan.FromSeconds(2)));
            float[] written = sink.SnapshotWritten();
            Assert.Equal(8, written.Length);
            Assert.All(written, sample =>
            {
                Assert.True(float.IsFinite(sample));
                Assert.InRange(sample, -1f, 1f);
            });

            // Quiet audio stays in the linear region and gets twice as loud.
            Assert.Equal(0.2f, written[0], 5);
            Assert.Equal(-0.2f, written[1], 5);

            // Boosted loud audio is louder than unity but smoothly limited below 1.0.
            Assert.InRange(written[2], 0.9f, 0.99f);
            Assert.InRange(written[3], -0.99f, -0.9f);
            Assert.InRange(written[4], written[2], 0.99f);
            Assert.InRange(written[5], -0.99f, written[3]);
            Assert.InRange(written[6], written[4], 0.99f);
            Assert.InRange(written[7], -0.99f, written[5]);

            // No wrap-around: positive peaks stay positive, negative peaks stay negative.
            Assert.All(written.Where((_, index) => index % 2 == 0), sample => Assert.True(sample > 0f));
            Assert.All(written.Where((_, index) => index % 2 == 1), sample => Assert.True(sample < 0f));
        }
    }

    [Fact]
    public async Task SetVolume_boost_sanitizes_non_finite_samples()
    {
        (WasapiPlayer player, FakeOutputSink sink, _) = CreatePlayer();
        using (player)
        {
            player.SetVolume(2.0);
            player.Start();
            player.Enqueue(new SpeechPcm(
                [float.NaN, float.PositiveInfinity, float.NegativeInfinity, 0.1f],
                24000));

            Assert.True(await player.WaitUntilDoneAsync(TimeSpan.FromSeconds(2)));
            float[] written = sink.SnapshotWritten();
            Assert.Equal(0f, written[0]);
            Assert.Equal(0f, written[1]);
            Assert.Equal(0f, written[2]);
            Assert.Equal(0.2f, written[3], 5);
            Assert.All(written, sample => Assert.True(float.IsFinite(sample)));
        }
    }

    [Fact]
    public void SetVolume_clamps_to_supported_range()
    {
        using var player = new WasapiPlayer(new AudioConfig(), sampleRate: 24000, sinks: new FakeOutputSinkFactory());

        player.SetVolume(5.0);
        Assert.Equal(2.0, player.Volume);

        player.Volume = -1.0;
        Assert.Equal(0.0, player.Volume);

        player.Volume = double.NaN;
        Assert.Equal(1.0, player.Volume);

        player.SetVolume(double.PositiveInfinity);
        Assert.Equal(1.0, player.Volume);
    }

    [Fact]
    public async Task SetVolume_hot_reloads_without_recreating_output_sink()
    {
        (WasapiPlayer player, FakeOutputSink sink, FakeOutputSinkFactory factory) = CreatePlayer();
        using (player)
        {
            var first = new float[480];
            Array.Fill(first, 0.5f);
            var second = new float[480];
            Array.Fill(second, 0.5f);

            player.SetVolume(0.5);
            player.Start();
            player.Enqueue(new SpeechPcm(first, 24000));
            Assert.True(await player.WaitUntilDoneAsync(TimeSpan.FromSeconds(2)));

            player.SetVolume(2.0);
            player.Enqueue(new SpeechPcm(second, 24000));
            Assert.True(await player.WaitUntilDoneAsync(TimeSpan.FromSeconds(2)));

            Assert.Equal(1, factory.CreateCount);
            Assert.Equal(1, sink.StartCount);
            float[] written = sink.SnapshotWritten();
            Assert.Equal(960, written.Length);
            Assert.Equal(0.25f, written[0], 5);
            Assert.InRange(written[480], 0.9f, 0.99f);
        }
    }

    [Fact]
    public async Task Chime_chunks_bypass_tts_volume_gain()
    {
        (WasapiPlayer player, FakeOutputSink sink, _) = CreatePlayer();
        using (player)
        {
            player.SetVolume(2.0);
            player.Start();
            player.Enqueue(new SpeechPcm([0.2f, -0.2f], 24000, ApplyTtsVolume: false));

            Assert.True(await player.WaitUntilDoneAsync(TimeSpan.FromSeconds(2)));
            float[] written = sink.SnapshotWritten();
            Assert.Equal(2, written.Length);
            Assert.Equal(0.2f, written[0], 6);
            Assert.Equal(-0.2f, written[1], 6);
        }
    }
}
