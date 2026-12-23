using Backseat.Core.Audio;
using Backseat.Core.Contracts;
using Xunit;

namespace Backseat.Core.Tests.Audio;

public sealed class SilenceDetectorTests
{
    private const double SpeechRms = 0.02;
    private const double QuietRms = 0.0;

    private static SilenceDetectorOptions Options(
        double threshold = 0.015,
        int silenceStopMs = 900,
        int minSpeechMs = 250,
        int noSpeechTimeoutMs = 4000,
        int maxRecordMs = 30000) => new()
    {
        SilenceThresholdRms = threshold,
        SilenceStopMs = silenceStopMs,
        MinSpeechMs = minSpeechMs,
        NoSpeechTimeoutMs = noSpeechTimeoutMs,
        MaxRecordMs = maxRecordMs,
    };

    [Fact]
    public void Default_options_match_config_defaults_and_from_config_maps_all_fields()
    {
        var directDefaults = new SilenceDetectorOptions();
        Assert.Equal(SilenceDetectorMode.Rms, directDefaults.Mode);
        Assert.Equal(0.5, directDefaults.VadThreshold);

        var fromConfig = SilenceDetectorOptions.FromConfig(new AudioConfig());
        Assert.Equal(0.015, fromConfig.SilenceThresholdRms);
        Assert.Equal(900, fromConfig.SilenceStopMs);
        Assert.Equal(250, fromConfig.MinSpeechMs);
        Assert.Equal(4000, fromConfig.NoSpeechTimeoutMs);
        Assert.Equal(30000, fromConfig.MaxRecordMs);
        Assert.Equal(SilenceDetectorMode.Vad, fromConfig.Mode);
        Assert.Equal(0.5, fromConfig.VadThreshold);

        var config = new AudioConfig
        {
            SilenceThresholdRms = 0.08,
            SilenceStopMs = 1200,
            MinSpeechMs = 500,
            NoSpeechTimeoutMs = 8000,
            MaxRecordS = 12,
            SilenceDetector = "rms",
            VadThreshold = 0.7,
        };
        var mapped = SilenceDetectorOptions.FromConfig(config);
        Assert.Equal(0.08, mapped.SilenceThresholdRms);
        Assert.Equal(1200, mapped.SilenceStopMs);
        Assert.Equal(500, mapped.MinSpeechMs);
        Assert.Equal(8000, mapped.NoSpeechTimeoutMs);
        Assert.Equal(12000, mapped.MaxRecordMs);
        Assert.Equal(SilenceDetectorMode.Rms, mapped.Mode);
        Assert.Equal(0.7, mapped.VadThreshold);
    }

    [Fact]
    public void From_config_saturates_max_record_ms_instead_of_overflowing()
    {
        var mapped = SilenceDetectorOptions.FromConfig(new AudioConfig
        {
            MaxRecordS = int.MaxValue,
        });

        Assert.Equal(int.MaxValue, mapped.MaxRecordMs);
    }

    [Fact]
    public void Constructor_validates_options()
    {
        Assert.Throws<ArgumentNullException>(() => new SilenceDetector(null!));
        Assert.Throws<ArgumentOutOfRangeException>(
            () => new SilenceDetector(Options(threshold: 0.0)));
        Assert.Throws<ArgumentOutOfRangeException>(
            () => new SilenceDetector(Options(threshold: -0.1)));
        Assert.Throws<ArgumentOutOfRangeException>(
            () => new SilenceDetector(Options(threshold: double.NaN)));
        Assert.Throws<ArgumentOutOfRangeException>(
            () => new SilenceDetector(Options(threshold: double.PositiveInfinity)));
        Assert.Throws<ArgumentOutOfRangeException>(
            () => new SilenceDetector(Options(silenceStopMs: 0)));
        Assert.Throws<ArgumentOutOfRangeException>(
            () => new SilenceDetector(Options(minSpeechMs: 0)));
        Assert.Throws<ArgumentOutOfRangeException>(
            () => new SilenceDetector(Options(noSpeechTimeoutMs: 0)));
        Assert.Throws<ArgumentOutOfRangeException>(
            () => new SilenceDetector(Options(maxRecordMs: 0)));
    }

    [Fact]
    public void Default_boundary_speech_requires_nine_frames_and_trailing_silence_stops_on_thirtieth()
    {
        var detector = new SilenceDetector(Options());
        Assert.Equal(SilenceDetectorState.WaitingForSpeech, detector.State);
        Assert.Equal(SilenceStopReason.None, detector.StopReason);
        Assert.Equal(0.0, detector.ElapsedMs);
        Assert.False(detector.HasSpeech);

        for (int i = 0; i < 8; i++)
        {
            Assert.Equal(SilenceStopReason.None, detector.ProcessRms(SpeechRms));
        }

        Assert.Equal(SilenceDetectorState.WaitingForSpeech, detector.State);
        Assert.False(detector.HasSpeech);
        Assert.Equal(240.0, detector.ElapsedMs);

        Assert.Equal(SilenceStopReason.None, detector.ProcessRms(SpeechRms));
        Assert.Equal(SilenceDetectorState.SpeechActive, detector.State);
        Assert.True(detector.HasSpeech);
        Assert.Equal(270.0, detector.ElapsedMs);

        Assert.Equal(SilenceStopReason.None, detector.ProcessRms(QuietRms));
        Assert.Equal(SilenceDetectorState.SilenceTrailing, detector.State);

        for (int i = 0; i < 28; i++)
        {
            Assert.Equal(SilenceStopReason.None, detector.ProcessRms(QuietRms));
        }

        Assert.Equal(SilenceDetectorState.SilenceTrailing, detector.State);
        Assert.Equal(1140.0, detector.ElapsedMs);

        Assert.Equal(SilenceStopReason.AutoStop, detector.ProcessRms(QuietRms));
        Assert.Equal(SilenceDetectorState.Stopped, detector.State);
        Assert.Equal(SilenceStopReason.AutoStop, detector.StopReason);
        Assert.True(detector.HasSpeech);
        Assert.Equal(1170.0, detector.ElapsedMs);
    }

    [Fact]
    public void Brief_speech_blip_resets_pre_speech_accumulator()
    {
        var detector = new SilenceDetector(Options());
        for (int i = 0; i < 7; i++)
        {
            detector.ProcessRms(SpeechRms);
        }

        detector.ProcessRms(QuietRms);
        Assert.Equal(SilenceDetectorState.WaitingForSpeech, detector.State);
        Assert.Equal(240.0, detector.ElapsedMs);

        for (int i = 0; i < 8; i++)
        {
            Assert.Equal(SilenceStopReason.None, detector.ProcessRms(SpeechRms));
        }

        Assert.Equal(SilenceDetectorState.WaitingForSpeech, detector.State);
        Assert.False(detector.HasSpeech);
        Assert.Equal(480.0, detector.ElapsedMs);

        detector.ProcessRms(SpeechRms);
        Assert.Equal(SilenceDetectorState.SpeechActive, detector.State);
        Assert.Equal(510.0, detector.ElapsedMs);
    }

    [Fact]
    public void Speech_frame_resets_trailing_silence()
    {
        var detector = new SilenceDetector(Options());
        for (int i = 0; i < 9; i++)
        {
            detector.ProcessRms(SpeechRms);
        }

        for (int i = 0; i < 29; i++)
        {
            Assert.Equal(SilenceStopReason.None, detector.ProcessRms(QuietRms));
        }

        Assert.Equal(SilenceDetectorState.SilenceTrailing, detector.State);
        Assert.Equal(SilenceStopReason.None, detector.ProcessRms(SpeechRms));
        Assert.Equal(SilenceDetectorState.SpeechActive, detector.State);

        for (int i = 0; i < 29; i++)
        {
            Assert.Equal(SilenceStopReason.None, detector.ProcessRms(QuietRms));
        }

        Assert.Equal(SilenceDetectorState.SilenceTrailing, detector.State);
        Assert.Equal(SilenceStopReason.AutoStop, detector.ProcessRms(QuietRms));
    }

    [Fact]
    public void Threshold_comparison_is_inclusive()
    {
        var detector = new SilenceDetector(Options(threshold: 0.05, minSpeechMs: 30));
        Assert.Equal(SilenceStopReason.None, detector.ProcessRms(0.049999));
        Assert.Equal(SilenceDetectorState.WaitingForSpeech, detector.State);
        Assert.Equal(SilenceStopReason.None, detector.ProcessRms(0.05));
        Assert.Equal(SilenceDetectorState.SpeechActive, detector.State);
    }

    [Fact]
    public void No_speech_timeout_fires_only_while_waiting_for_speech()
    {
        var detector = new SilenceDetector(Options(noSpeechTimeoutMs: 1000));
        for (int i = 0; i < 33; i++)
        {
            Assert.Equal(SilenceStopReason.None, detector.ProcessRms(QuietRms));
        }

        Assert.Equal(SilenceDetectorState.WaitingForSpeech, detector.State);
        Assert.Equal(990.0, detector.ElapsedMs);
        Assert.Equal(SilenceStopReason.NoSpeechTimeout, detector.ProcessRms(QuietRms));
        Assert.Equal(SilenceDetectorState.Stopped, detector.State);
        Assert.Equal(SilenceStopReason.NoSpeechTimeout, detector.StopReason);
        Assert.False(detector.HasSpeech);
        Assert.Equal(1020.0, detector.ElapsedMs);
    }

    [Fact]
    public void Speech_that_reaches_min_speech_on_timeout_boundary_escapes_timeout()
    {
        var detector = new SilenceDetector(Options(
            noSpeechTimeoutMs: 1000,
            minSpeechMs: 60));
        for (int i = 0; i < 32; i++)
        {
            detector.ProcessRms(QuietRms);
        }

        Assert.Equal(SilenceStopReason.None, detector.ProcessRms(SpeechRms));
        Assert.Equal(990.0, detector.ElapsedMs);
        Assert.Equal(SilenceDetectorState.WaitingForSpeech, detector.State);

        Assert.Equal(SilenceStopReason.None, detector.ProcessRms(SpeechRms));
        Assert.Equal(1020.0, detector.ElapsedMs);
        Assert.Equal(SilenceDetectorState.SpeechActive, detector.State);
        Assert.Equal(SilenceStopReason.None, detector.ProcessRms(SpeechRms));
        Assert.Equal(SilenceDetectorState.SpeechActive, detector.State);
    }

    [Fact]
    public void Intermittent_speech_before_min_speech_still_times_out()
    {
        var detector = new SilenceDetector(Options(noSpeechTimeoutMs: 1000));
        for (int i = 0; i < 31; i++)
        {
            detector.ProcessRms(QuietRms);
        }

        Assert.Equal(SilenceStopReason.None, detector.ProcessRms(SpeechRms));
        Assert.Equal(SilenceStopReason.None, detector.ProcessRms(SpeechRms));
        Assert.Equal(990.0, detector.ElapsedMs);
        Assert.Equal(SilenceDetectorState.WaitingForSpeech, detector.State);
        Assert.Equal(SilenceStopReason.NoSpeechTimeout, detector.ProcessRms(QuietRms));
        Assert.Equal(SilenceDetectorState.Stopped, detector.State);
    }

    [Fact]
    public void Max_duration_wins_over_auto_stop_at_same_boundary()
    {
        var detector = new SilenceDetector(Options(
            threshold: 0.1,
            silenceStopMs: 30,
            minSpeechMs: 30,
            noSpeechTimeoutMs: 1000,
            maxRecordMs: 60));
        Assert.Equal(SilenceDetectorState.WaitingForSpeech, detector.State);
        Assert.Equal(SilenceStopReason.None, detector.ProcessRms(0.2));
        Assert.Equal(SilenceDetectorState.SpeechActive, detector.State);
        Assert.Equal(30.0, detector.ElapsedMs);

        Assert.Equal(SilenceStopReason.MaxDuration, detector.ProcessRms(0.0));
        Assert.Equal(SilenceDetectorState.Stopped, detector.State);
        Assert.Equal(SilenceStopReason.MaxDuration, detector.StopReason);
        Assert.Equal(60.0, detector.ElapsedMs);
    }

    [Fact]
    public void Max_duration_wins_before_no_speech_timeout()
    {
        var detector = new SilenceDetector(Options(
            noSpeechTimeoutMs: 1000,
            maxRecordMs: 600));
        for (int i = 0; i < 19; i++)
        {
            Assert.Equal(SilenceStopReason.None, detector.ProcessRms(QuietRms));
        }

        Assert.Equal(SilenceStopReason.MaxDuration, detector.ProcessRms(QuietRms));
        Assert.Equal(SilenceDetectorState.Stopped, detector.State);
        Assert.Equal(600.0, detector.ElapsedMs);
    }

    [Fact]
    public void Process_rms_after_stop_is_idempotent_and_does_not_advance_elapsed()
    {
        var detector = new SilenceDetector(Options(minSpeechMs: 30, maxRecordMs: 60));
        detector.ProcessRms(SpeechRms);
        Assert.Equal(SilenceStopReason.MaxDuration, detector.ProcessRms(SpeechRms));
        Assert.Equal(60.0, detector.ElapsedMs);

        Assert.Equal(SilenceStopReason.MaxDuration, detector.ProcessRms(SpeechRms));
        Assert.Equal(SilenceStopReason.MaxDuration, detector.ProcessRms(QuietRms, 30.0));
        Assert.Equal(SilenceStopReason.MaxDuration, detector.ProcessFrame(new float[480]));
        Assert.Equal(60.0, detector.ElapsedMs);
        Assert.Equal(SilenceDetectorState.Stopped, detector.State);
    }

    [Fact]
    public void Reset_restores_initial_state_and_zeroes_counters()
    {
        var detector = new SilenceDetector(Options(minSpeechMs: 30, maxRecordMs: 90));
        detector.ProcessRms(SpeechRms);
        detector.ProcessRms(SpeechRms);
        Assert.Equal(SilenceDetectorState.SpeechActive, detector.State);
        Assert.True(detector.HasSpeech);
        Assert.Equal(SilenceStopReason.MaxDuration, detector.ProcessRms(SpeechRms));

        detector.Reset();
        Assert.Equal(SilenceDetectorState.WaitingForSpeech, detector.State);
        Assert.Equal(SilenceStopReason.None, detector.StopReason);
        Assert.Equal(0.0, detector.ElapsedMs);
        Assert.False(detector.HasSpeech);

        Assert.Equal(SilenceStopReason.None, detector.ProcessRms(SpeechRms));
        Assert.Equal(30.0, detector.ElapsedMs);
        Assert.Equal(SilenceDetectorState.SpeechActive, detector.State);
    }

    [Fact]
    public void Empty_frame_is_a_noop_and_non_finite_inputs_are_handled()
    {
        var detector = new SilenceDetector(Options(minSpeechMs: 30));
        Assert.Equal(SilenceStopReason.None, detector.ProcessFrame(ReadOnlySpan<float>.Empty));
        Assert.Equal(0.0, detector.ElapsedMs);
        Assert.Equal(SilenceDetectorState.WaitingForSpeech, detector.State);

        Assert.Equal(SilenceStopReason.None, detector.ProcessRms(SpeechRms, double.NaN));
        Assert.Equal(SilenceStopReason.None, detector.ProcessRms(SpeechRms, 0.0));
        Assert.Equal(SilenceStopReason.None, detector.ProcessRms(SpeechRms, -30.0));
        Assert.Equal(SilenceStopReason.None, detector.ProcessRms(SpeechRms, double.PositiveInfinity));
        Assert.Equal(0.0, detector.ElapsedMs);
        Assert.Equal(SilenceDetectorState.WaitingForSpeech, detector.State);

        Assert.Equal(SilenceStopReason.None, detector.ProcessRms(double.NaN));
        Assert.Equal(30.0, detector.ElapsedMs);
        Assert.Equal(SilenceDetectorState.WaitingForSpeech, detector.State);

        detector.Reset();
        Assert.Equal(SilenceStopReason.None, detector.ProcessRms(double.PositiveInfinity));
        Assert.Equal(30.0, detector.ElapsedMs);
        Assert.Equal(SilenceDetectorState.WaitingForSpeech, detector.State);
    }

    [Fact]
    public void Process_frame_uses_raw_rms_and_length_based_frame_duration()
    {
        var detector = new SilenceDetector(Options(minSpeechMs: 30));
        var speechFrame = new float[480];
        Array.Fill(speechFrame, 0.02f);
        var quietFrame = new float[480];

        Assert.Equal(SilenceStopReason.None, detector.ProcessFrame(quietFrame));
        Assert.Equal(30.0, detector.ElapsedMs);
        Assert.Equal(SilenceDetectorState.WaitingForSpeech, detector.State);

        Assert.Equal(SilenceStopReason.None, detector.ProcessFrame(speechFrame));
        Assert.Equal(60.0, detector.ElapsedMs);
        Assert.Equal(SilenceDetectorState.SpeechActive, detector.State);

        var shortFrame = new float[160];
        for (int i = 0; i < shortFrame.Length; i++)
        {
            shortFrame[i] = 0.02f;
        }

        Assert.Equal(SilenceStopReason.None, detector.ProcessFrame(shortFrame));
        Assert.Equal(70.0, detector.ElapsedMs);
    }

    [Fact]
    public void Process_frame_non_finite_samples_are_treated_as_silence()
    {
        var detector = new SilenceDetector(Options(noSpeechTimeoutMs: 1000));
        var badFrame = new float[480];
        badFrame[0] = float.NaN;
        badFrame[1] = float.PositiveInfinity;
        for (int i = 0; i < 34; i++)
        {
            SilenceStopReason reason = detector.ProcessFrame(badFrame);
            Assert.Equal(i == 33 ? SilenceStopReason.NoSpeechTimeout : SilenceStopReason.None, reason);
        }

        Assert.Equal(SilenceDetectorState.Stopped, detector.State);
        Assert.False(detector.HasSpeech);
    }
}
