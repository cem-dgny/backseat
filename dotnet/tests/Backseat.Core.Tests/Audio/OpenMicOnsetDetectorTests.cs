using Backseat.Core.Audio;
using Backseat.Core.Contracts;
using Xunit;

namespace Backseat.Core.Tests.Audio;

public sealed class OpenMicOnsetDetectorTests
{
    private const int FrameSamples = OpenMicOnsetDetector.FrameSamples;

    private static short[] Frame(short amplitude)
    {
        var frame = new short[FrameSamples];
        if (amplitude != 0)
        {
            Array.Fill(frame, amplitude);
        }

        return frame;
    }

    private static AudioConfig RmsConfig(
        int prerollMs = 150,
        int minSpeechMs = 60,
        double thresholdRms = 0.015)
    {
        return new AudioConfig
        {
            PrerollMs = prerollMs,
            MinSpeechMs = minSpeechMs,
            SilenceDetector = "rms",
            SilenceThresholdRms = thresholdRms,
            VadThreshold = 0.5,
        };
    }

    private static AudioConfig VadConfig()
    {
        AudioConfig config = RmsConfig();
        config.SilenceDetector = "vad";
        return config;
    }

    [Fact]
    public void Onset_preserves_preroll_before_first_speech_and_never_clips_the_first_word()
    {
        var detector = new OpenMicOnsetDetector(RmsConfig());

        Assert.Equal(OpenMicOnsetDetector.MinPrerollMs, detector.PrerollMs);
        Assert.Equal(OpenMicOnsetDetector.MinOnsetSpeechMs, detector.RequiredSpeechMs);
        Assert.Equal(10, detector.PrerollCapacityFrames);

        short[] silence = Frame(0);
        short[] speech = Frame(3000);
        for (int i = 0; i < 20; i++)
        {
            Assert.Null(detector.Process(silence));
        }

        for (int i = 0; i < 4; i++)
        {
            Assert.Null(detector.Process(speech));
        }

        OpenMicOnsetResult? onset = detector.Process(speech);

        Assert.NotNull(onset);
        Assert.Equal(OpenMicOnsetDetector.MinOnsetSpeechMs, onset.SpeechMs);
        Assert.Equal(15, onset.FrameCount);
        Assert.Equal(15 * FrameSamples, onset.Pcm16.Length);
        Assert.Equal(15 * FrameSamples, onset.Audio.Length);

        int prerollSamples = 10 * FrameSamples;
        Assert.All(onset.Pcm16[..prerollSamples], sample => Assert.Equal(0, sample));
        Assert.All(onset.Pcm16[prerollSamples..], sample => Assert.Equal(3000, sample));
        Assert.All(onset.Audio[..prerollSamples], sample => Assert.Equal(0.0f, sample));
        Assert.All(
            onset.Audio[prerollSamples..],
            sample => Assert.InRange(sample, 0.09f, 0.092f));
        Assert.Equal(0, detector.BufferedFrames);
        Assert.Equal(0.0, detector.SpeechElapsedMs);
    }

    [Fact]
    public void Honoring_larger_preroll_config_keeps_more_pre_roll_audio()
    {
        var config = RmsConfig(prerollMs: 600);
        var detector = new OpenMicOnsetDetector(config);

        Assert.Equal(600, detector.PrerollMs);
        Assert.Equal(20, detector.PrerollCapacityFrames);

        short[] silence = Frame(0);
        short[] speech = Frame(3000);
        for (int i = 0; i < 30; i++)
        {
            Assert.Null(detector.Process(silence));
        }

        for (int i = 0; i < 4; i++)
        {
            Assert.Null(detector.Process(speech));
        }

        OpenMicOnsetResult? onset = detector.Process(speech);
        Assert.NotNull(onset);
        Assert.Equal(25, onset.FrameCount);
        Assert.Equal(25 * FrameSamples, onset.Audio.Length);
        Assert.All(onset.Pcm16[..(20 * FrameSamples)], sample => Assert.Equal(0, sample));
        Assert.All(onset.Pcm16[(20 * FrameSamples)..], sample => Assert.Equal(3000, sample));
    }

    [Fact]
    public void Default_min_speech_preserves_300ms_preroll_plus_all_onset_frames()
    {
        var detector = new OpenMicOnsetDetector(RmsConfig(prerollMs: 150, minSpeechMs: 250));
        Assert.Equal(250, detector.RequiredSpeechMs);

        short[] silence = Frame(0);
        short[] speech = Frame(3000);
        for (int i = 0; i < 15; i++)
        {
            Assert.Null(detector.Process(silence));
        }

        for (int i = 0; i < 8; i++)
        {
            Assert.Null(detector.Process(speech));
        }

        OpenMicOnsetResult? onset = detector.Process(speech);

        Assert.NotNull(onset);
        Assert.Equal(270.0, onset.SpeechMs);
        Assert.Equal(19, onset.FrameCount);
        Assert.Equal(19 * FrameSamples, onset.Audio.Length);
        Assert.All(onset.Pcm16[..(10 * FrameSamples)], sample => Assert.Equal(0, sample));
        Assert.All(onset.Pcm16[(10 * FrameSamples)..], sample => Assert.Equal(3000, sample));
    }

    [Fact]
    public void High_min_speech_350ms_preserves_300ms_preroll_plus_all_onset_frames()
    {
        var detector = new OpenMicOnsetDetector(RmsConfig(prerollMs: 150, minSpeechMs: 350));
        Assert.Equal(350, detector.RequiredSpeechMs);

        short[] silence = Frame(0);
        short[] speech = Frame(3000);
        for (int i = 0; i < 14; i++)
        {
            Assert.Null(detector.Process(silence));
        }

        for (int i = 0; i < 11; i++)
        {
            Assert.Null(detector.Process(speech));
        }

        OpenMicOnsetResult? onset = detector.Process(speech);

        Assert.NotNull(onset);
        Assert.Equal(360.0, onset.SpeechMs);
        Assert.Equal(22, onset.FrameCount);
        Assert.Equal(22 * FrameSamples, onset.Audio.Length);
        Assert.All(onset.Pcm16[..(10 * FrameSamples)], sample => Assert.Equal(0, sample));
        Assert.All(onset.Pcm16[(10 * FrameSamples)..], sample => Assert.Equal(3000, sample));
    }

    [Fact]
    public void Candidate_drop_back_to_silence_resets_accumulation_without_truncation()
    {
        var detector = new OpenMicOnsetDetector(RmsConfig(prerollMs: 150, minSpeechMs: 250));
        short[] silence = Frame(0);
        short[] speech = Frame(3000);
        for (int i = 0; i < 12; i++)
        {
            Assert.Null(detector.Process(silence));
        }

        for (int i = 0; i < 8; i++)
        {
            Assert.Null(detector.Process(speech));
        }

        Assert.Null(detector.Process(silence));
        for (int i = 0; i < 10; i++)
        {
            Assert.Null(detector.Process(silence));
        }

        for (int i = 0; i < 8; i++)
        {
            Assert.Null(detector.Process(speech));
        }

        OpenMicOnsetResult? onset = detector.Process(speech);

        Assert.NotNull(onset);
        Assert.Equal(19, onset.FrameCount);
        Assert.All(onset.Pcm16[..(10 * FrameSamples)], sample => Assert.Equal(0, sample));
        Assert.All(onset.Pcm16[(10 * FrameSamples)..], sample => Assert.Equal(3000, sample));
    }

    [Theory]
    [InlineData(1, 1)]
    [InlineData(2, 1)]
    [InlineData(1, 2)]
    [InlineData(2, 2)]
    public void Aborted_candidate_frames_roll_into_preroll_with_zero_timeline_gap(
        int candidateFrames,
        int abortSilenceFrames)
    {
        var detector = new OpenMicOnsetDetector(RmsConfig(prerollMs: 150, minSpeechMs: 250));
        short[] background = Frame(100);
        short[] spike = Frame(10000);
        short[] abortSilence = Frame(200);
        short[] onsetSpeech = Frame(3000);
        for (int i = 0; i < 12; i++)
        {
            Assert.Null(detector.Process(background));
        }

        for (int i = 0; i < candidateFrames; i++)
        {
            Assert.Null(detector.Process(spike));
        }

        for (int i = 0; i < abortSilenceFrames - 1; i++)
        {
            Assert.Null(detector.Process(abortSilence));
        }

        Assert.Null(detector.Process(abortSilence));
        for (int i = 0; i < 8; i++)
        {
            Assert.Null(detector.Process(onsetSpeech));
        }

        OpenMicOnsetResult? onset = detector.Process(onsetSpeech);

        Assert.NotNull(onset);
        var expectedFrames = new List<short>();
        int backgroundFrames = 10 - candidateFrames - abortSilenceFrames;
        for (int i = 0; i < backgroundFrames; i++)
        {
            expectedFrames.Add(100);
        }

        for (int i = 0; i < candidateFrames; i++)
        {
            expectedFrames.Add(10000);
        }

        for (int i = 0; i < abortSilenceFrames; i++)
        {
            expectedFrames.Add(200);
        }

        for (int i = 0; i < 9; i++)
        {
            expectedFrames.Add(3000);
        }

        Assert.Equal(expectedFrames.Count, onset.FrameCount);
        Assert.Equal(expectedFrames.Count * FrameSamples, onset.Pcm16.Length);
        Assert.Equal(expectedFrames.Count * FrameSamples, onset.Audio.Length);
        for (int frameIndex = 0; frameIndex < expectedFrames.Count; frameIndex++)
        {
            short expected = expectedFrames[frameIndex];
            ReadOnlySpan<short> framePcm = onset.Pcm16.AsSpan(
                frameIndex * FrameSamples,
                FrameSamples);
            Assert.All(framePcm.ToArray(), sample => Assert.Equal(expected, sample));
            Assert.Equal(expected / 32768f, onset.Audio[frameIndex * FrameSamples]);
        }
    }

    [Fact]
    public void Single_frame_click_and_clack_do_not_trigger_onset()
    {
        var detector = new OpenMicOnsetDetector(RmsConfig());
        short[] silence = Frame(0);
        short[] clack = Frame(12000);

        Assert.Null(detector.Process(clack));
        for (int i = 0; i < 12; i++)
        {
            Assert.Null(detector.Process(silence));
        }

        Assert.Null(detector.Process(clack));
        Assert.Null(detector.Process(silence));
        Assert.Null(detector.Process(clack));
        for (int i = 0; i < 10; i++)
        {
            Assert.Null(detector.Process(silence));
        }
    }

    [Fact]
    public void Required_speech_duration_uses_the_larger_of_config_and_150ms()
    {
        var shortConfig = new OpenMicOnsetDetector(RmsConfig(minSpeechMs: 60));
        Assert.Equal(150, shortConfig.RequiredSpeechMs);
        short[] speech = Frame(3000);
        for (int i = 0; i < 4; i++)
        {
            Assert.Null(shortConfig.Process(speech));
        }

        Assert.NotNull(shortConfig.Process(speech));

        var longConfig = new OpenMicOnsetDetector(RmsConfig(minSpeechMs: 600));
        Assert.Equal(600, longConfig.RequiredSpeechMs);
        for (int i = 0; i < 19; i++)
        {
            Assert.Null(longConfig.Process(speech));
        }

        Assert.NotNull(longConfig.Process(speech));
    }

    [Fact]
    public void Ready_vad_probabilities_drive_onset_instead_of_rms()
    {
        var vad = new OnsetTestVad { IsReady = true, DefaultProbability = 0.9f };
        var detector = new OpenMicOnsetDetector(VadConfig(), vad);
        short[] silence = Frame(0);

        for (int i = 0; i < 4; i++)
        {
            Assert.Null(detector.Process(silence));
        }

        OpenMicOnsetResult? onset = detector.Process(silence);

        Assert.NotNull(onset);
        Assert.Equal(5, vad.EvaluateCalls);
        Assert.Equal(5, onset.FrameCount);
        Assert.All(onset.Pcm16, sample => Assert.Equal(0, sample));
    }

    [Fact]
    public void Vad_not_ready_falls_back_to_rms_threshold()
    {
        var vad = new OnsetTestVad { IsReady = false, DefaultProbability = 0.0f };
        var detector = new OpenMicOnsetDetector(VadConfig(), vad);
        short[] speech = Frame(3000);
        for (int i = 0; i < 4; i++)
        {
            Assert.Null(detector.Process(speech));
        }

        Assert.NotNull(detector.Process(speech));
        Assert.Equal(0, vad.EvaluateCalls);
    }

    [Fact]
    public void Vad_exception_falls_back_to_rms_threshold()
    {
        var vad = new OnsetTestVad
        {
            IsReady = true,
            EvaluateError = new InvalidOperationException("onnx session disposed"),
        };
        var detector = new OpenMicOnsetDetector(VadConfig(), vad);
        short[] speech = Frame(3000);
        for (int i = 0; i < 4; i++)
        {
            Assert.Null(detector.Process(speech));
        }

        OpenMicOnsetResult? onset = detector.Process(speech);

        Assert.NotNull(onset);
        Assert.Equal(5, vad.EvaluateCalls);
    }

    [Fact]
    public void Vad_null_probability_falls_back_to_rms_threshold()
    {
        var vad = new OnsetTestVad { IsReady = true, DefaultProbability = null };
        var detector = new OpenMicOnsetDetector(VadConfig(), vad);
        short[] speech = Frame(3000);
        for (int i = 0; i < 4; i++)
        {
            Assert.Null(detector.Process(speech));
        }

        Assert.NotNull(detector.Process(speech));
        Assert.Equal(5, vad.EvaluateCalls);
    }

    [Fact]
    public void Reset_clears_pre_roll_and_unfinished_speech_accumulation()
    {
        var detector = new OpenMicOnsetDetector(RmsConfig());
        short[] silence = Frame(0);
        short[] speech = Frame(3000);
        for (int i = 0; i < 8; i++)
        {
            Assert.Null(detector.Process(silence));
        }

        for (int i = 0; i < 4; i++)
        {
            Assert.Null(detector.Process(speech));
        }

        Assert.True(detector.BufferedFrames > 0);
        Assert.True(detector.SpeechElapsedMs > 0.0);

        detector.Reset();

        Assert.Equal(0, detector.BufferedFrames);
        Assert.Equal(0.0, detector.SpeechElapsedMs);
        for (int i = 0; i < 4; i++)
        {
            Assert.Null(detector.Process(speech));
        }

        OpenMicOnsetResult? onset = detector.Process(speech);
        Assert.NotNull(onset);
        Assert.Equal(5, onset.FrameCount);
        Assert.Equal(5 * FrameSamples, onset.Audio.Length);
    }

    private sealed class OnsetTestVad : IVoiceActivityDetector
    {
        public bool IsReady { get; set; }

        public string ActiveEngine => IsReady ? "silero_vad" : "rms";

        public float? DefaultProbability { get; set; } = 0.9f;

        public Exception? EvaluateError { get; set; }

        public int EvaluateCalls { get; private set; }

        public int ResetCalls { get; private set; }

        public float? EvaluateFrame(ReadOnlySpan<short> pcm16k)
        {
            EvaluateCalls++;
            if (EvaluateError is not null)
            {
                throw EvaluateError;
            }

            return DefaultProbability;
        }

        public void Reset()
        {
            ResetCalls++;
        }

        public Task<bool> EnsureReadyAsync(
            IProgress<double>? progress = null,
            CancellationToken ct = default)
        {
            return Task.FromResult(IsReady);
        }
    }
}
