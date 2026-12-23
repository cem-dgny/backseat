using Backseat.Core.Audio;
using Backseat.Core.Contracts;
using Microsoft.Extensions.Logging;
using Xunit;

namespace Backseat.Core.Tests.Audio;

public sealed class ChimePlayerTests
{
    [Fact]
    public void Play_scales_live_volume_without_recreating_player()
    {
        var cfg = new AudioConfig { ChimesVolume = 0.1 };
        var player = new FakeAudioPlayer();
        var chimes = new ChimePlayer(cfg, player);

        chimes.Play("ptt_stop");
        float lowPeak = player.Enqueued[^1].Samples.Max(Math.Abs);
        Assert.InRange(lowPeak, 0.0001f, 0.1f + 1e-6f);
        Assert.Equal(24000, player.Enqueued[^1].SampleRate);

        cfg.ChimesVolume = 0.8;
        chimes.Play("ptt_stop");
        float highPeak = player.Enqueued[^1].Samples.Max(Math.Abs);
        Assert.InRange(highPeak, 0.0001f, 0.8f + 1e-6f);
        Assert.True(highPeak > lowPeak * 4);

        chimes.PlaySnap(2);
        float snapPeak = player.Enqueued[^1].Samples.Max(Math.Abs);
        Assert.InRange(snapPeak, 0.5f, 0.8f + 1e-6f);

        cfg.ChimesVolume = 0.0;
        chimes.Play("ptt_stop");
        chimes.PlaySnap(2);
        Assert.Equal(3, player.Enqueued.Count);
    }

    [Fact]
    public void Disabled_or_zero_volume_is_noop()
    {
        var configs = new[]
        {
            new AudioConfig { ChimesEnabled = false },
            new AudioConfig { ChimesVolume = 0.0 },
            new AudioConfig { ChimesVolume = -0.5 },
            new AudioConfig { ChimesVolume = double.NaN },
        };

        foreach (AudioConfig cfg in configs)
        {
            var player = new FakeAudioPlayer();
            var chimes = new ChimePlayer(cfg, player);
            chimes.Play("error");
            chimes.Play(ChimeKind.Save);
            chimes.PlaySnap(2);
            Assert.Empty(player.Enqueued);
        }
    }

    [Fact]
    public void Enable_flip_is_read_live_on_every_play()
    {
        var cfg = new AudioConfig { ChimesEnabled = false, ChimesVolume = 0.4 };
        var player = new FakeAudioPlayer();
        var chimes = new ChimePlayer(cfg, player);

        chimes.Play("gear_saved");
        Assert.Empty(player.Enqueued);

        cfg.ChimesEnabled = true;
        chimes.Play("gear_saved");
        Assert.Single(player.Enqueued);
        Assert.Equal(2640, player.Enqueued[0].Samples.Length);
    }

    [Fact]
    public void Play_enqueues_all_cues_with_expected_lengths()
    {
        var cfg = new AudioConfig { ChimesVolume = 0.3 };
        var player = new FakeAudioPlayer();
        var chimes = new ChimePlayer(cfg, player);

        Assert.Equal(ChimeSynth.CueNames.OrderBy(n => n), chimes.CueNames.OrderBy(n => n));
        foreach (string cue in chimes.CueNames)
        {
            chimes.Play(cue);
        }

        Assert.Equal(chimes.CueNames.Count, player.Enqueued.Count);
        Assert.All(player.Enqueued, pcm =>
        {
            Assert.NotEmpty(pcm.Samples);
            Assert.Equal(24000, pcm.SampleRate);
            Assert.True(pcm.Samples.Max(Math.Abs) <= 0.3f + 1e-6f);
        });
    }

    [Fact]
    public void Play_kind_uses_mapped_cue_waveform()
    {
        var player = new FakeAudioPlayer();
        var chimes = new ChimePlayer(new AudioConfig { ChimesVolume = 0.25 }, player);

        chimes.Play(ChimeKind.Profile);
        chimes.Play(ChimeKind.Error);

        Assert.Equal(2880, player.Enqueued[0].Samples.Length);
        Assert.Equal(3120, player.Enqueued[1].Samples.Length);
    }

    [Fact]
    public void Unknown_cue_warns_and_noops()
    {
        var player = new FakeAudioPlayer();
        var logger = new ListLogger();
        var chimes = new ChimePlayer(new AudioConfig(), player, logger);

        chimes.Play("does_not_exist");

        Assert.Empty(player.Enqueued);
        var entry = Assert.Single(logger.Entries);
        Assert.Equal(LogLevel.Warning, entry.Level);
        Assert.Contains("Unknown chime cue", entry.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void Player_failures_are_logged_and_swallowed()
    {
        var player = new FakeAudioPlayer { EnqueueError = new InvalidOperationException("device gone") };
        var logger = new ListLogger();
        var chimes = new ChimePlayer(new AudioConfig(), player, logger);

        chimes.Play("ptt_vision_start");
        chimes.PlaySnap(3);

        Assert.Empty(player.Enqueued);
        Assert.Equal(2, logger.Entries.Count);
        Assert.All(logger.Entries, entry => Assert.Equal(LogLevel.Warning, entry.Level));
        Assert.Equal(2, logger.Entries.Count(entry => entry.Message.Contains("Failed to play", StringComparison.Ordinal)));
    }

    [Fact]
    public void Play_snap_clamps_count_to_one_through_four()
    {
        var player = new FakeAudioPlayer();
        var chimes = new ChimePlayer(new AudioConfig { ChimesVolume = 0.5 }, player);

        chimes.PlaySnap(0);
        chimes.PlaySnap(2);
        chimes.PlaySnap(99);

        float[] first = player.Enqueued[0].Samples;
        float[] second = player.Enqueued[1].Samples;
        float[] fourth = player.Enqueued[2].Samples;
        float[] expectedFirst = ChimeSynth.SynthesizeSnap(1, 0.5);
        float[] expectedSecond = ChimeSynth.SynthesizeSnap(2, 0.5);
        float[] expectedFourth = ChimeSynth.SynthesizeSnap(4, 0.5);

        Assert.Equal(expectedFirst, first);
        Assert.Equal(expectedSecond, second);
        Assert.Equal(expectedFourth, fourth);
        Assert.NotEqual(first, second);
    }

    [Fact]
    public void Returned_pcm_is_not_shared_cache_poisoned_by_mutation()
    {
        var cfg = new AudioConfig { ChimesVolume = 0.5 };
        var player = new FakeAudioPlayer();
        var chimes = new ChimePlayer(cfg, player);

        chimes.Play("gear_saved");
        player.Enqueued[0].Samples[10] = 99.0f;
        chimes.Play("gear_saved");

        Assert.True(player.Enqueued[1].Samples[10] <= 0.5f);
    }
}
