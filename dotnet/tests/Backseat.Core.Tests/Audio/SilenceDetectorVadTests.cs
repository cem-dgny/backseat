using Backseat.Core.Audio;
using Backseat.Core.Contracts;
using Backseat.Core.Tests.Orchestration;
using Xunit;

namespace Backseat.Core.Tests.Audio;

public sealed class SilenceDetectorVadTests
{
    private static SilenceDetectorOptions VadOptions(
        double vadThreshold = 0.5,
        double rmsThreshold = 0.015,
        int silenceStopMs = 900,
        int minSpeechMs = 250,
        int noSpeechTimeoutMs = 4000,
        int maxRecordMs = 30000) => new()
    {
        Mode = SilenceDetectorMode.Vad,
        VadThreshold = vadThreshold,
        SilenceThresholdRms = rmsThreshold,
        SilenceStopMs = silenceStopMs,
        MinSpeechMs = minSpeechMs,
        NoSpeechTimeoutMs = noSpeechTimeoutMs,
        MaxRecordMs = maxRecordMs,
    };

    private static float[] QuietFrame(int length = 480) => new float[length];

    private static float[] LoudFrame(int length = 480, float amplitude = 0.05f)
    {
        var frame = new float[length];
        Array.Fill(frame, amplitude);
        return frame;
    }

    [Fact]
    public void Vad_threshold_is_inclusive_at_boundary()
    {
        var fake = new FakeVoiceActivityDetector { DefaultProbability = 0.4999f };
        var detector = new SilenceDetector(
            VadOptions(vadThreshold: 0.5, minSpeechMs: 30),
            fake);
        float[] quiet = QuietFrame();

        Assert.Equal(SilenceStopReason.None, detector.ProcessFrame(quiet));
        Assert.Equal(SilenceDetectorState.WaitingForSpeech, detector.State);
        Assert.False(detector.HasSpeech);

        fake.DefaultProbability = 0.5f;
        Assert.Equal(SilenceStopReason.None, detector.ProcessFrame(quiet));
        Assert.Equal(SilenceDetectorState.SpeechActive, detector.State);
        Assert.True(detector.HasSpeech);
        Assert.Equal(2, fake.EvaluateCalls);
    }

    [Fact]
    public void Null_probability_falls_back_to_rms_in_the_same_frame()
    {
        var fake = new FakeVoiceActivityDetector { DefaultProbability = null };
        var detector = new SilenceDetector(VadOptions(minSpeechMs: 30), fake);
        float[] quiet = QuietFrame();
        float[] loud = LoudFrame();

        Assert.Equal(SilenceStopReason.None, detector.ProcessFrame(quiet));
        Assert.Equal(SilenceDetectorState.WaitingForSpeech, detector.State);

        Assert.Equal(SilenceStopReason.None, detector.ProcessFrame(loud));
        Assert.Equal(SilenceDetectorState.SpeechActive, detector.State);
        Assert.True(detector.HasSpeech);
        Assert.Equal(2, fake.EvaluateCalls);
    }

    [Fact]
    public void Vad_mode_without_detector_falls_back_to_rms_full_state_machine()
    {
        var detector = new SilenceDetector(
            VadOptions(minSpeechMs: 60, silenceStopMs: 90));
        float[] quiet = QuietFrame();
        float[] loud = LoudFrame();

        Assert.Equal(SilenceStopReason.None, detector.ProcessFrame(quiet));
        Assert.Equal(SilenceDetectorState.WaitingForSpeech, detector.State);

        Assert.Equal(SilenceStopReason.None, detector.ProcessFrame(loud));
        Assert.Equal(SilenceDetectorState.WaitingForSpeech, detector.State);

        Assert.Equal(SilenceStopReason.None, detector.ProcessFrame(loud));
        Assert.Equal(SilenceDetectorState.SpeechActive, detector.State);
        Assert.True(detector.HasSpeech);

        Assert.Equal(SilenceStopReason.None, detector.ProcessFrame(quiet));
        Assert.Equal(SilenceDetectorState.SilenceTrailing, detector.State);
        Assert.Equal(SilenceStopReason.None, detector.ProcessFrame(quiet));
        Assert.Equal(SilenceDetectorState.SilenceTrailing, detector.State);
        Assert.Equal(SilenceStopReason.AutoStop, detector.ProcessFrame(quiet));
        Assert.Equal(SilenceDetectorState.Stopped, detector.State);
        Assert.Equal(SilenceStopReason.AutoStop, detector.StopReason);
    }

    [Fact]
    public void Vad_min_speech_and_brief_blip_match_rms_state_machine()
    {
        var fake = new FakeVoiceActivityDetector { DefaultProbability = 0.9f };
        var detector = new SilenceDetector(VadOptions(minSpeechMs: 60), fake);
        float[] quiet = QuietFrame();

        Assert.Equal(SilenceStopReason.None, detector.ProcessFrame(quiet));
        Assert.Equal(SilenceDetectorState.WaitingForSpeech, detector.State);
        Assert.False(detector.HasSpeech);

        fake.DefaultProbability = 0.1f;
        Assert.Equal(SilenceStopReason.None, detector.ProcessFrame(quiet));
        Assert.Equal(SilenceDetectorState.WaitingForSpeech, detector.State);

        fake.DefaultProbability = 0.9f;
        Assert.Equal(SilenceStopReason.None, detector.ProcessFrame(quiet));
        Assert.Equal(SilenceDetectorState.WaitingForSpeech, detector.State);

        Assert.Equal(SilenceStopReason.None, detector.ProcessFrame(quiet));
        Assert.Equal(SilenceDetectorState.SpeechActive, detector.State);
        Assert.True(detector.HasSpeech);
    }

    [Fact]
    public void Vad_silence_stop_counts_below_threshold_frames_and_speech_resets_trailing()
    {
        var fake = new FakeVoiceActivityDetector { DefaultProbability = 0.9f };
        var detector = new SilenceDetector(
            VadOptions(minSpeechMs: 30, silenceStopMs: 90),
            fake);
        float[] quiet = QuietFrame();

        Assert.Equal(SilenceStopReason.None, detector.ProcessFrame(quiet));
        Assert.Equal(SilenceDetectorState.SpeechActive, detector.State);

        fake.DefaultProbability = 0.2f;
        Assert.Equal(SilenceStopReason.None, detector.ProcessFrame(quiet));
        Assert.Equal(SilenceDetectorState.SilenceTrailing, detector.State);

        fake.DefaultProbability = 0.9f;
        Assert.Equal(SilenceStopReason.None, detector.ProcessFrame(quiet));
        Assert.Equal(SilenceDetectorState.SpeechActive, detector.State);

        fake.DefaultProbability = 0.2f;
        Assert.Equal(SilenceStopReason.None, detector.ProcessFrame(quiet));
        Assert.Equal(SilenceDetectorState.SilenceTrailing, detector.State);
        Assert.Equal(SilenceStopReason.None, detector.ProcessFrame(quiet));
        Assert.Equal(SilenceDetectorState.SilenceTrailing, detector.State);
        Assert.Equal(SilenceStopReason.AutoStop, detector.ProcessFrame(quiet));
        Assert.Equal(SilenceDetectorState.Stopped, detector.State);
        Assert.Equal(SilenceStopReason.AutoStop, detector.StopReason);
    }

    [Fact]
    public void Vad_no_speech_timeout_fires_when_probability_stays_low_even_on_loud_frames()
    {
        var fake = new FakeVoiceActivityDetector { DefaultProbability = 0.1f };
        var detector = new SilenceDetector(VadOptions(noSpeechTimeoutMs: 1000), fake);
        float[] loud = LoudFrame();

        for (int i = 0; i < 33; i++)
        {
            Assert.Equal(SilenceStopReason.None, detector.ProcessFrame(loud));
        }

        Assert.Equal(SilenceDetectorState.WaitingForSpeech, detector.State);
        Assert.Equal(990.0, detector.ElapsedMs);
        Assert.Equal(SilenceStopReason.NoSpeechTimeout, detector.ProcessFrame(loud));
        Assert.Equal(SilenceDetectorState.Stopped, detector.State);
        Assert.Equal(SilenceStopReason.NoSpeechTimeout, detector.StopReason);
        Assert.False(detector.HasSpeech);
    }

    [Fact]
    public void Vad_max_duration_wins_over_auto_stop_at_same_boundary()
    {
        var fake = new FakeVoiceActivityDetector { DefaultProbability = 0.9f };
        var detector = new SilenceDetector(
            VadOptions(
                minSpeechMs: 30,
                silenceStopMs: 30,
                noSpeechTimeoutMs: 1000,
                maxRecordMs: 60),
            fake);
        float[] quiet = QuietFrame();

        Assert.Equal(SilenceStopReason.None, detector.ProcessFrame(quiet));
        Assert.Equal(SilenceDetectorState.SpeechActive, detector.State);
        Assert.Equal(30.0, detector.ElapsedMs);

        fake.DefaultProbability = 0.0f;
        Assert.Equal(SilenceStopReason.MaxDuration, detector.ProcessFrame(quiet));
        Assert.Equal(SilenceDetectorState.Stopped, detector.State);
        Assert.Equal(SilenceStopReason.MaxDuration, detector.StopReason);
        Assert.Equal(60.0, detector.ElapsedMs);
    }

    [Fact]
    public void Process_rms_in_vad_mode_uses_rms_threshold_and_does_not_call_vad()
    {
        var fake = new FakeVoiceActivityDetector { DefaultProbability = 0.0f };
        var detector = new SilenceDetector(VadOptions(minSpeechMs: 30), fake);

        Assert.Equal(SilenceStopReason.None, detector.ProcessRms(0.0));
        Assert.Equal(SilenceDetectorState.WaitingForSpeech, detector.State);

        Assert.Equal(SilenceStopReason.None, detector.ProcessRms(0.02));
        Assert.Equal(SilenceDetectorState.SpeechActive, detector.State);
        Assert.Equal(0, fake.EvaluateCalls);
        Assert.Equal(0, fake.ResetCalls);
    }

    [Fact]
    public void Non_finite_samples_convert_to_zero_and_finite_samples_clamp_pcm16()
    {
        var fake = new FakeVoiceActivityDetector { DefaultProbability = 0.0f };
        var detector = new SilenceDetector(VadOptions(), fake);
        var frame = new float[480];
        frame[0] = float.NaN;
        frame[1] = float.PositiveInfinity;
        frame[2] = float.NegativeInfinity;
        frame[3] = 0.25f;
        frame[4] = -0.25f;
        frame[5] = 2.0f;
        frame[6] = -2.0f;
        frame[7] = 0.0f;

        Assert.Equal(SilenceStopReason.None, detector.ProcessFrame(frame));

        short[] received = Assert.Single(fake.ReceivedFrames);
        Assert.Equal(480, received.Length);
        Assert.Equal((short)0, received[0]);
        Assert.Equal((short)0, received[1]);
        Assert.Equal((short)0, received[2]);
        Assert.Equal((short)8192, received[3]);
        Assert.Equal((short)-8192, received[4]);
        Assert.Equal((short)32767, received[5]);
        Assert.Equal((short)-32768, received[6]);
        Assert.Equal((short)0, received[7]);
        Assert.Equal((short)0, received[^1]);
    }

    [Fact]
    public void Frames_longer_than_1024_samples_use_pooled_buffer_and_preserve_length()
    {
        var fake = new FakeVoiceActivityDetector { DefaultProbability = 0.0f };
        var detector = new SilenceDetector(VadOptions(), fake);
        float[] frame = LoudFrame(2048, 0.25f);

        Assert.Equal(SilenceStopReason.None, detector.ProcessFrame(frame));

        short[] received = Assert.Single(fake.ReceivedFrames);
        Assert.Equal(2048, received.Length);
        Assert.All(received, sample => Assert.Equal((short)8192, sample));
        Assert.Equal(128.0, detector.ElapsedMs);
        Assert.Equal(1, fake.EvaluateCalls);
    }

    [Fact]
    public void Options_validation_rejects_invalid_vad_threshold_and_mode()
    {
        Assert.Throws<ArgumentOutOfRangeException>(
            () => new SilenceDetector(VadOptions(vadThreshold: double.NaN)));
        Assert.Throws<ArgumentOutOfRangeException>(
            () => new SilenceDetector(VadOptions(vadThreshold: double.PositiveInfinity)));
        Assert.Throws<ArgumentOutOfRangeException>(
            () => new SilenceDetector(VadOptions(vadThreshold: double.NegativeInfinity)));
        Assert.Throws<ArgumentOutOfRangeException>(
            () => new SilenceDetector(VadOptions(vadThreshold: 0.099)));
        Assert.Throws<ArgumentOutOfRangeException>(
            () => new SilenceDetector(VadOptions(vadThreshold: 0.951)));
        Assert.Throws<ArgumentOutOfRangeException>(
            () => new SilenceDetector(
                VadOptions() with { Mode = (SilenceDetectorMode)99 }));
        Assert.Throws<ArgumentOutOfRangeException>(
            () => new SilenceDetector(new SilenceDetectorOptions
            {
                Mode = SilenceDetectorMode.Rms,
                VadThreshold = 0.0,
            }));

        _ = new SilenceDetector(VadOptions(vadThreshold: 0.1));
        _ = new SilenceDetector(VadOptions(vadThreshold: 0.95));
    }

    [Fact]
    public void Process_frame_after_stopped_does_not_call_vad_or_advance_elapsed()
    {
        var fake = new FakeVoiceActivityDetector { DefaultProbability = 0.9f };
        var detector = new SilenceDetector(
            VadOptions(minSpeechMs: 30, maxRecordMs: 60),
            fake);

        Assert.Equal(SilenceStopReason.None, detector.ProcessRms(0.02));
        Assert.Equal(SilenceDetectorState.SpeechActive, detector.State);
        Assert.Equal(SilenceStopReason.MaxDuration, detector.ProcessRms(0.02));
        Assert.Equal(SilenceDetectorState.Stopped, detector.State);
        Assert.Equal(60.0, detector.ElapsedMs);
        Assert.Equal(0, fake.EvaluateCalls);

        Assert.Equal(SilenceStopReason.MaxDuration, detector.ProcessFrame(QuietFrame()));
        Assert.Equal(0, fake.EvaluateCalls);
        Assert.Equal(60.0, detector.ElapsedMs);
        Assert.Equal(SilenceDetectorState.Stopped, detector.State);
    }

    [Fact]
    public void Reset_restores_detector_state_without_resetting_shared_vad()
    {
        var fake = new FakeVoiceActivityDetector { DefaultProbability = 0.9f };
        var detector = new SilenceDetector(VadOptions(minSpeechMs: 30), fake);

        detector.ProcessFrame(QuietFrame());
        Assert.Equal(SilenceDetectorState.SpeechActive, detector.State);

        detector.Reset();

        Assert.Equal(SilenceDetectorState.WaitingForSpeech, detector.State);
        Assert.Equal(SilenceStopReason.None, detector.StopReason);
        Assert.Equal(0.0, detector.ElapsedMs);
        Assert.False(detector.HasSpeech);
        Assert.Equal(1, fake.EvaluateCalls);
        Assert.Equal(0, fake.ResetCalls);
    }

    [Fact]
    public void From_config_normalizes_detector_name_and_maps_vad_threshold()
    {
        Assert.Equal(
            SilenceDetectorMode.Vad,
            SilenceDetectorOptions.FromConfig(new AudioConfig
            {
                SilenceDetector = " VAD ",
                VadThreshold = 0.8,
            }).Mode);
        Assert.Equal(
            0.8,
            SilenceDetectorOptions.FromConfig(new AudioConfig
            {
                SilenceDetector = " VAD ",
                VadThreshold = 0.8,
            }).VadThreshold);
        Assert.Equal(
            SilenceDetectorMode.Rms,
            SilenceDetectorOptions.FromConfig(new AudioConfig
            {
                SilenceDetector = "rms",
            }).Mode);
        Assert.Equal(
            SilenceDetectorMode.Rms,
            SilenceDetectorOptions.FromConfig(new AudioConfig
            {
                SilenceDetector = "bogus",
            }).Mode);
    }
}
