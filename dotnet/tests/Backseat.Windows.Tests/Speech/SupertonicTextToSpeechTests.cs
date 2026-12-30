using Backseat.Core.Contracts;
using Backseat.Speech.Supertonic;
using Backseat.Windows.Tests.Audio;
using Microsoft.ML.OnnxRuntime;
using Xunit;

namespace Backseat.Windows.Tests.Speech;

public sealed class SupertonicTextToSpeechTests
{
    [Fact]
    public void Warmup_loads_core_f1_style_and_marks_ready()
    {
        using var harness = new TestHarness();

        harness.Tts.Warmup();
        harness.Tts.Warmup();

        Assert.True(harness.Tts.IsReady);
        Assert.Equal("cpu", harness.Tts.ConfiguredDevice);
        Assert.Equal("cpu", harness.Tts.ActiveDevice);
        Assert.Equal("F1", harness.Tts.Voice);
        Assert.Equal("en", harness.Tts.Language);
        Assert.Equal(5, harness.Tts.TotalSteps);
        Assert.Equal("F1", harness.Tts.ActiveVoiceId);
        Assert.Equal(10, harness.Tts.ListVoices().Count);
        Assert.Equal(1, harness.Manager.EnsureCoreCalls);
        Assert.Equal(0, harness.Manager.EnsureVoiceCalls);
        Assert.Empty(harness.Manager.RequestedVoices);

        SupertonicModelPaths paths = Assert.Single(harness.Runner.LoadedPaths);
        Assert.Equal("duration_predictor.onnx", Path.GetFileName(paths.DurationPredictorPath));
        Assert.Equal("text_encoder.onnx", Path.GetFileName(paths.TextEncoderPath));
        Assert.Equal("vector_estimator.onnx", Path.GetFileName(paths.VectorEstimatorPath));
        Assert.Equal("vocoder.onnx", Path.GetFileName(paths.VocoderPath));

        int expectedLength = "<en>Ready.</en>".Length;
        Assert.Single(harness.Runner.DurationCalls);
        Assert.Equal(expectedLength, harness.Runner.DurationCalls[0].TextIds.Length);
        Assert.Equal(expectedLength, harness.Runner.DurationCalls[0].TextMask.Length);
        Assert.All(harness.Runner.DurationCalls[0].TextMask, value => Assert.Equal(1.0f, value));
        Assert.Equal("F1", harness.Runner.DurationCalls[0].Style.VoiceId);
        Assert.Single(harness.Runner.EncodeCalls);
        Assert.Equal(expectedLength, harness.Runner.EncodeCalls[0].TextIds.Length);
        Assert.Equal(5, harness.Runner.EstimateCalls.Count);
        Assert.Equal([0, 1, 2, 3, 4], harness.Runner.EstimateCalls.Select(call => call.CurrentStep));
        Assert.All(harness.Runner.EstimateCalls, call => Assert.Equal(5, call.TotalStep));
        Assert.All(harness.Runner.EstimateCalls, call => Assert.Equal(8, call.LatentLen));
        Assert.All(harness.Runner.EstimateCalls, call => Assert.Equal(expectedLength, call.TextLen));
        Assert.All(harness.Runner.EstimateCalls, call => Assert.Equal(8, call.LatentMask.Length));
        Assert.All(harness.Runner.EstimateCalls, call => Assert.Equal(144 * 8, call.NoisyLatent.Length));
        Assert.Single(harness.Runner.VocoderCalls);
        Assert.Equal(8, harness.Runner.VocoderCalls[0].LatentLen);
        Assert.Equal(144 * 8, harness.Runner.VocoderCalls[0].Latent.Length);
    }

    [Fact]
    public void Warmup_downloads_missing_f1_style_via_model_manager()
    {
        using var harness = new TestHarness(createF1File: false);

        harness.Tts.Warmup();

        Assert.True(harness.Tts.IsReady);
        Assert.Equal(1, harness.Manager.EnsureCoreCalls);
        Assert.Equal(1, harness.Manager.EnsureVoiceCalls);
        Assert.Equal(["F1"], harness.Manager.RequestedVoices);
        Assert.Equal("F1", harness.Tts.ActiveVoiceId);
    }

    [Fact]
    public void Warmup_downloads_non_default_voice_style_on_demand()
    {
        using var harness = new TestHarness();
        harness.Config.Tts.SupertonicVoice = "M1";

        harness.Tts.Warmup();

        Assert.True(harness.Tts.IsReady);
        Assert.Equal("M1", harness.Tts.Voice);
        Assert.Equal(["M1"], harness.Manager.RequestedVoices);
        Assert.Equal("M1", harness.Tts.ActiveVoiceId);
        Assert.All(harness.Runner.DurationCalls, call => Assert.Equal("M1", call.Style.VoiceId));
        Assert.All(harness.Runner.EncodeCalls, call => Assert.Equal("M1", call.Style.VoiceId));
        Assert.All(harness.Runner.EstimateCalls, call => Assert.Equal("M1", call.Style.VoiceId));
    }

    [Fact]
    public void Warmup_propagates_core_and_status_errors_without_marking_ready()
    {
        using (var harness = new TestHarness())
        {
            harness.Manager.CoreException = new InvalidOperationException("core offline");
            Assert.Throws<InvalidOperationException>(() => harness.Tts.Warmup());
            Assert.False(harness.Tts.IsReady);
            Assert.Empty(harness.Runner.LoadedPaths);
        }

        using (var harness = new TestHarness())
        {
            harness.Manager.CoreStatusResult = new TtsEngineDownloadStatus(
                TtsEngineDownloadState.Error,
                false,
                0,
                0,
                0,
                [],
                "core download failed");
            InvalidOperationException error = Assert.Throws<InvalidOperationException>(
                () => harness.Tts.Warmup());
            Assert.Contains("core download failed", error.Message, StringComparison.Ordinal);
            Assert.False(harness.Tts.IsReady);
            Assert.Empty(harness.Runner.LoadedPaths);
        }
    }

    [Fact]
    public void Warmup_propagates_voice_errors_without_marking_ready()
    {
        using var harness = new TestHarness(createF1File: false);
        harness.Manager.VoiceException = new IOException("voice offline");

        Assert.Throws<IOException>(() => harness.Tts.Warmup());

        Assert.False(harness.Tts.IsReady);
        Assert.Single(harness.Runner.LoadedPaths);
    }

    [Fact]
    public void Warmup_forwards_progress_to_core_and_voice_downloads()
    {
        using var harness = new TestHarness(createF1File: false);
        var progress = new ProgressRecorder();

        harness.Tts.Warmup(progress);

        Assert.Same(progress, harness.Manager.LastCoreProgress);
        Assert.Same(progress, harness.Manager.LastVoiceProgress);
        Assert.True(harness.Tts.IsReady);
    }

    [Fact]
    public void Synthesize_returns_44_1_khz_pcm_trimmed_to_scaled_duration()
    {
        using var harness = new TestHarness();

        SpeechPcm pcm = harness.Tts.Synthesize("Hello.");

        Assert.Equal(44_100, SupertonicTextToSpeech.SampleRate);
        Assert.Equal(44_100, pcm.SampleRate);
        Assert.Equal(22_050, pcm.Samples.Length);
        Assert.All(pcm.Samples, sample => Assert.Equal(0.5f, sample));
        Assert.Single(harness.Runner.DurationCalls);
        Assert.Single(harness.Runner.EncodeCalls);
        Assert.Equal(5, harness.Runner.EstimateCalls.Count);
        Assert.Single(harness.Runner.VocoderCalls);
        Assert.Equal(8, harness.Runner.VocoderCalls[0].LatentLen);
        Assert.Equal(144 * 8, harness.Runner.VocoderCalls[0].Latent.Length);
        Assert.Equal("<en>Hello.</en>".Length, harness.Runner.DurationCalls[0].TextIds.Length);
        Assert.Equal("F1", harness.Runner.DurationCalls[0].Style.VoiceId);
    }

    [Fact]
    public void Speed_scales_duration_predictions_and_clamps_to_supported_range()
    {
        Assert.Equal(0.5f, SupertonicTextToSpeech.ClampSpeed(0.1));
        Assert.Equal(2.0f, SupertonicTextToSpeech.ClampSpeed(10.0));
        Assert.Equal(1.0f, SupertonicTextToSpeech.ClampSpeed(double.NaN));
        Assert.Equal(1.25f, SupertonicTextToSpeech.ClampSpeed(1.25));

        Assert.Equal(0.1f, SupertonicTextToSpeech.ScaleDuration(float.NaN, 1.0));
        Assert.Equal(0.1f, SupertonicTextToSpeech.ScaleDuration(float.NegativeInfinity, 1.0));
        Assert.Equal(0.1f, SupertonicTextToSpeech.ScaleDuration(-2.0f, 1.0));
        Assert.Equal(0.1f, SupertonicTextToSpeech.ScaleDuration(0.0f, 1.0));
        Assert.Equal(0.1f, SupertonicTextToSpeech.ScaleDuration(0.001f, 1.0));
        Assert.Equal(30.0f, SupertonicTextToSpeech.ScaleDuration(float.PositiveInfinity, 1.0));
        Assert.Equal(30.0f, SupertonicTextToSpeech.ScaleDuration(1000.0f, 1.0));
        Assert.Equal(2.0f, SupertonicTextToSpeech.ScaleDuration(2.0f, 1.0));
        Assert.Equal(1.0f, SupertonicTextToSpeech.ScaleDuration(2.0f, 2.0));
        Assert.Equal(4.0f, SupertonicTextToSpeech.ScaleDuration(2.0f, 0.5));
        Assert.Equal(1.0f, SupertonicTextToSpeech.ScaleDuration(2.0f, 10.0));
        Assert.Equal(4.0f, SupertonicTextToSpeech.ScaleDuration(2.0f, 0.1));
        Assert.Equal(2.0f, SupertonicTextToSpeech.ScaleDuration(2.0f, double.NaN));

        using (var faster = new TestHarness())
        {
            faster.Runner.DurationProvider = _ => 2.0f;
            SpeechPcm pcm = faster.Tts.SynthesizeWith("Hello.", "F1", 2.0);
            Assert.Equal(44_100, pcm.SampleRate);
            Assert.Equal(44_100, pcm.Samples.Length);
        }

        using (var slower = new TestHarness())
        {
            slower.Runner.DurationProvider = _ => 2.0f;
            SpeechPcm pcm = slower.Tts.SynthesizeWith("Hello.", "F1", 0.5);
            Assert.Equal(176_400, pcm.Samples.Length);
        }
    }

    [Theory]
    [InlineData(5, 5)]
    [InlineData(8, 8)]
    [InlineData(10, 10)]
    [InlineData(3, 3)]
    [InlineData(20, 20)]
    [InlineData(1, 3)]
    [InlineData(0, 3)]
    [InlineData(99, 20)]
    public void Step_count_is_configurable_and_clamped_between_3_and_20(int configured, int expected)
    {
        using var harness = new TestHarness();
        harness.Config.Tts.SupertonicSteps = configured;

        _ = harness.Tts.Synthesize("Hello.");

        Assert.Equal(expected, harness.Tts.TotalSteps);
        Assert.Equal(expected, harness.Runner.EstimateCalls.Count);
        Assert.Equal(
            Enumerable.Range(0, expected),
            harness.Runner.EstimateCalls.Select(call => call.CurrentStep));
        Assert.All(harness.Runner.EstimateCalls, call => Assert.Equal(expected, call.TotalStep));
    }

    [Fact]
    public void Box_Muller_noise_is_deterministic_with_seed_finite_and_masked()
    {
        using var first = new TestHarness(randomFactory: () => new Random(12345));
        using var second = new TestHarness(randomFactory: () => new Random(12345));
        using var third = new TestHarness(randomFactory: () => new Random(54321));

        _ = first.Tts.Synthesize("Hello.");
        _ = second.Tts.Synthesize("Hello.");
        _ = third.Tts.Synthesize("Hello.");

        float[] firstNoise = first.Runner.EstimateCalls[0].NoisyLatent;
        float[] secondNoise = second.Runner.EstimateCalls[0].NoisyLatent;
        float[] thirdNoise = third.Runner.EstimateCalls[0].NoisyLatent;

        Assert.Equal(144 * 8, firstNoise.Length);
        Assert.Equal(firstNoise, secondNoise);
        Assert.False(firstNoise.SequenceEqual(thirdNoise));
        Assert.All(firstNoise, value => Assert.True(float.IsFinite(value)));
        Assert.Contains(firstNoise, value => MathF.Abs(value) > 1e-4f);
        Assert.All(first.Runner.EstimateCalls[0].LatentMask, value => Assert.Equal(1.0f, value));
    }

    [Fact]
    public void Box_Muller_guard_avoids_log_zero_for_extreme_random_values()
    {
        using var harness = new TestHarness(randomFactory: () => new MaxRandom());

        _ = harness.Tts.Synthesize("Hello.");

        Assert.All(
            harness.Runner.EstimateCalls[0].NoisyLatent,
            value => Assert.True(float.IsFinite(value)));
    }

    [Fact]
    public void Denoising_loop_feeds_each_step_output_into_next_step_and_vocoder()
    {
        using var harness = new TestHarness();
        int textLength = "<en>Hello.</en>".Length;
        harness.Runner.TextEmbProvider = _ => Enumerable
            .Repeat(0.125f, SupertonicTextToSpeech.TextEncoderHiddenSize * textLength)
            .ToArray();
        harness.Runner.DenoisedProvider = call => Enumerable
            .Repeat((float)(call.CurrentStep + 1), call.NoisyLatent.Length)
            .ToArray();

        _ = harness.Tts.Synthesize("Hello.");

        Assert.Equal(5, harness.Runner.EstimateCalls.Count);
        Assert.All(harness.Runner.EstimateCalls[0].NoisyLatent, value => Assert.True(float.IsFinite(value)));
        Assert.Equal(
            0.125f,
            harness.Runner.EstimateCalls[0].TextEmb[0]);
        Assert.Equal(
            SupertonicTextToSpeech.TextEncoderHiddenSize * textLength,
            harness.Runner.EstimateCalls[0].TextEmb.Length);
        Assert.Equal(textLength, harness.Runner.EstimateCalls[0].TextLen);
        for (int step = 1; step < 5; step++)
        {
            Assert.All(
                harness.Runner.EstimateCalls[step].NoisyLatent,
                value => Assert.Equal((float)step, value));
        }

        Assert.All(harness.Runner.VocoderCalls[0].Latent, value => Assert.Equal(5.0f, value));
    }

    [Fact]
    public void Vocoder_output_is_clamped_and_non_finite_samples_become_zero()
    {
        using var harness = new TestHarness();
        harness.Runner.VocoderProvider = _ =>
        [
            float.NaN,
            float.PositiveInfinity,
            float.NegativeInfinity,
            2.0f,
            -2.0f,
            0.25f,
            -0.75f,
        ];

        SpeechPcm pcm = harness.Tts.Synthesize("Hello.");

        Assert.Equal(44_100, pcm.SampleRate);
        Assert.Equal([0.0f, 0.0f, 0.0f, 1.0f, -1.0f, 0.25f, -0.75f], pcm.Samples);
        Assert.All(pcm.Samples, sample => Assert.True(float.IsFinite(sample)));
        Assert.All(pcm.Samples, sample => Assert.InRange(sample, -1.0f, 1.0f));

        using var shortHarness = new TestHarness();
        shortHarness.Runner.VocoderProvider = _ => [0.1f, 0.2f, 0.3f, 0.4f, 0.5f];
        SpeechPcm shortPcm = shortHarness.Tts.Synthesize("Hello.");
        Assert.Equal([0.1f, 0.2f, 0.3f, 0.4f, 0.5f], shortPcm.Samples);
    }

    [Fact]
    public void SynthesizeStream_emits_one_44_1_khz_chunk_per_sentence_paragraph()
    {
        using var harness = new TestHarness();
        var chunks = new List<SpeechPcm>();

        harness.Tts.SynthesizeStream(
            "First paragraph.\n\nSecond paragraph.",
            "F1",
            1.0,
            chunks.Add,
            CancellationToken.None);

        Assert.Equal(2, chunks.Count);
        Assert.All(chunks, chunk => Assert.Equal(44_100, chunk.SampleRate));
        Assert.All(chunks, chunk => Assert.Equal(22_050, chunk.Samples.Length));
        Assert.Equal(2, harness.Runner.DurationCalls.Count);
        Assert.Equal(2, harness.Runner.EncodeCalls.Count);
        Assert.Equal(10, harness.Runner.EstimateCalls.Count);
        Assert.Equal(2, harness.Runner.VocoderCalls.Count);
        Assert.Equal(
            "<en>First paragraph.</en>".Length,
            harness.Runner.DurationCalls[0].TextIds.Length);
        Assert.Equal(
            "<en>Second paragraph.</en>".Length,
            harness.Runner.DurationCalls[1].TextIds.Length);
    }

    [Fact]
    public void SynthesizeWith_inserts_0_3s_silence_between_chunks()
    {
        using var harness = new TestHarness();

        SpeechPcm pcm = harness.Tts.SynthesizeWith(
            "First paragraph.\n\nSecond paragraph.",
            "F1",
            1.0);

        Assert.Equal(44_100, pcm.SampleRate);
        Assert.Equal(22_050 + 13_230 + 22_050, pcm.Samples.Length);
        Assert.All(pcm.Samples[..22_050], sample => Assert.Equal(0.5f, sample));
        Assert.All(pcm.Samples.Skip(22_050).Take(13_230), sample => Assert.Equal(0.0f, sample));
        Assert.All(pcm.Samples.Skip(22_050 + 13_230), sample => Assert.Equal(0.5f, sample));
        Assert.Equal(2, harness.Runner.VocoderCalls.Count);
    }

    [Fact]
    public void Cancellation_is_checked_before_every_denoising_step()
    {
        using var harness = new TestHarness();
        using var cts = new CancellationTokenSource();
        harness.Runner.OnEstimate = (call, _) =>
        {
            if (call.CurrentStep == 1)
            {
                cts.Cancel();
            }
        };

        Assert.ThrowsAny<OperationCanceledException>(
            () => harness.Tts.SynthesizeStream("Hello.", "F1", 1.0, _ => { }, cts.Token));

        Assert.Equal(2, harness.Runner.EstimateCalls.Count);
        Assert.Equal([0, 1], harness.Runner.EstimateCalls.Select(call => call.CurrentStep));
        Assert.Empty(harness.Runner.VocoderCalls);
    }

    [Fact]
    public void Cancellation_before_vocoder_prevents_vocoder_call()
    {
        using var harness = new TestHarness();
        using var cts = new CancellationTokenSource();
        harness.Runner.OnEstimate = (call, _) =>
        {
            if (call.CurrentStep == 4)
            {
                cts.Cancel();
            }
        };

        Assert.ThrowsAny<OperationCanceledException>(
            () => harness.Tts.SynthesizeStream("Hello.", "F1", 1.0, _ => { }, cts.Token));

        Assert.Equal(5, harness.Runner.EstimateCalls.Count);
        Assert.Empty(harness.Runner.VocoderCalls);
    }

    [Fact]
    public void Cancellation_before_synthesis_does_not_load_models()
    {
        using var harness = new TestHarness();
        using var cts = new CancellationTokenSource();
        cts.Cancel();

        Assert.ThrowsAny<OperationCanceledException>(
            () => harness.Tts.SynthesizeStream("Hello.", "F1", 1.0, _ => { }, cts.Token));

        Assert.Equal(0, harness.Manager.EnsureCoreCalls);
        Assert.Empty(harness.Runner.LoadedPaths);
        Assert.Empty(harness.Runner.DurationCalls);
    }

    [Fact]
    public void Callback_cancellation_stops_before_next_chunk()
    {
        using var harness = new TestHarness();
        using var cts = new CancellationTokenSource();
        int callbacks = 0;

        Assert.ThrowsAny<OperationCanceledException>(
            () => harness.Tts.SynthesizeStream(
                "First paragraph.\n\nSecond paragraph.",
                "F1",
                1.0,
                _ =>
                {
                    callbacks++;
                    cts.Cancel();
                },
                cts.Token));

        Assert.Equal(1, callbacks);
        Assert.Single(harness.Runner.DurationCalls);
        Assert.Single(harness.Runner.VocoderCalls);
    }

    [Fact]
    public void Empty_or_unspeakable_input_emits_nothing_without_loading_models()
    {
        using var harness = new TestHarness();
        int callbacks = 0;

        harness.Tts.SynthesizeStream("!!! ... ---", "F1", 1.0, _ => callbacks++, CancellationToken.None);
        SpeechPcm empty = harness.Tts.Synthesize("   ");
        SpeechPcm fenced = harness.Tts.SynthesizeWith("```\n```", "F1", 1.0);

        Assert.Equal(0, callbacks);
        Assert.Equal(44_100, empty.SampleRate);
        Assert.Empty(empty.Samples);
        Assert.Equal(44_100, fenced.SampleRate);
        Assert.Empty(fenced.Samples);
        Assert.Equal(0, harness.Manager.EnsureCoreCalls);
        Assert.Empty(harness.Runner.LoadedPaths);
        Assert.Empty(harness.Runner.DurationCalls);
    }

    [Fact]
    public void Active_voice_style_is_loaded_on_demand_and_reused_for_same_voice()
    {
        using var harness = new TestHarness();

        harness.Tts.Warmup();
        Assert.Equal(0, harness.Manager.EnsureVoiceCalls);
        Assert.Equal("F1", harness.Tts.ActiveVoiceId);

        _ = harness.Tts.SynthesizeWith("Hello.", "M1", 1.0);
        Assert.Equal(1, harness.Manager.EnsureVoiceCalls);
        Assert.Equal(["M1"], harness.Manager.RequestedVoices);
        Assert.Equal("M1", harness.Tts.ActiveVoiceId);
        Assert.Equal("M1", harness.Runner.DurationCalls[^1].Style.VoiceId);

        _ = harness.Tts.SynthesizeWith("Again.", "m1", 1.0);
        Assert.Equal(1, harness.Manager.EnsureVoiceCalls);
        Assert.Equal("M1", harness.Runner.DurationCalls[^1].Style.VoiceId);

        _ = harness.Tts.SynthesizeWith("Back.", "F1", 1.0);
        Assert.Equal(1, harness.Manager.EnsureVoiceCalls);
        Assert.Equal("F1", harness.Tts.ActiveVoiceId);

        _ = harness.Tts.SynthesizeWith("F2.", "f2", 1.0);
        Assert.Equal(2, harness.Manager.EnsureVoiceCalls);
        Assert.Equal(["M1", "F2"], harness.Manager.RequestedVoices);
        Assert.Equal("F2", harness.Tts.ActiveVoiceId);
    }

    [Fact]
    public void Configured_language_wraps_each_chunk_with_its_language_tag()
    {
        using var harness = new TestHarness();
        harness.Config.Tts.SupertonicLanguage = "ja";

        _ = harness.Tts.Synthesize("こんにちは。");

        Assert.Equal("ja", harness.Tts.Language);
        Assert.Equal(
            "<ja>こんにちは。</ja>".Length,
            harness.Runner.DurationCalls[0].TextIds.Length);
    }

    [Fact]
    public void Dispose_is_idempotent_disposes_runner_once_and_blocks_further_calls()
    {
        using var harness = new TestHarness();
        harness.Tts.Warmup();

        harness.Tts.Dispose();
        harness.Tts.Dispose();

        Assert.Equal(1, harness.Runner.DisposeCount);
        Assert.Throws<ObjectDisposedException>(() => harness.Tts.Synthesize("Hello."));
        Assert.Throws<ObjectDisposedException>(
            () => harness.Tts.SynthesizeStream("Hello.", "F1", 1.0, _ => { }, CancellationToken.None));
        Assert.Throws<ObjectDisposedException>(() => harness.Tts.Warmup());
    }

    [Fact]
    public async Task Dispose_cancels_in_flight_synthesis_and_disposes_runner_once()
    {
        using var harness = new TestHarness();
        using var started = new ManualResetEventSlim();
        using var release = new ManualResetEventSlim();
        var cancellationObserved = new TaskCompletionSource(
            TaskCreationOptions.RunContinuationsAsynchronously);
        harness.Runner.OnEstimate = (call, ct) =>
        {
            if (call.CurrentStep == 1)
            {
                using CancellationTokenRegistration registration = ct.Register(
                    () => cancellationObserved.TrySetResult());
                started.Set();
                release.Wait();
            }
        };

        Task synthesis = Task.Run(
            () => harness.Tts.SynthesizeStream("Hello.", "F1", 1.0, _ => { }, CancellationToken.None));
        try
        {
            Assert.True(started.Wait(TimeSpan.FromSeconds(15)));

            Task dispose = Task.Run(() => harness.Tts.Dispose());
            await cancellationObserved.Task.WaitAsync(TimeSpan.FromSeconds(15));
            Assert.False(dispose.IsCompleted);

            release.Set();

            await Assert.ThrowsAnyAsync<OperationCanceledException>(
                () => synthesis.WaitAsync(TimeSpan.FromSeconds(15)));
            await dispose.WaitAsync(TimeSpan.FromSeconds(15));
            Assert.Equal(1, harness.Runner.DisposeCount);
        }
        finally
        {
            release.Set();
        }
    }

    [Fact]
    public void Onnx_runner_cpu_session_options_cap_threads_and_use_sequential_mode()
    {
        using SessionOptions options = OnnxSupertonicSessionRunner.CreateCpuSessionOptions();

        Assert.Equal(
            Math.Clamp(Math.Min(Environment.ProcessorCount, 4), 1, 4),
            options.IntraOpNumThreads);
        Assert.Equal(1, options.InterOpNumThreads);
        Assert.Equal(ExecutionMode.ORT_SEQUENTIAL, options.ExecutionMode);
    }

    [Fact]
    public void Onnx_runner_requires_existing_model_files_and_disposes_cleanly()
    {
        using var temp = new TempDirectory("backseat-supertonic-runner");
        SupertonicModelPaths paths = SupertonicModelPaths.ForDirectory(temp.Path);
        var runner = new OnnxSupertonicSessionRunner();
        try
        {
            Assert.False(runner.IsReady);
            Assert.Throws<FileNotFoundException>(() => runner.Load(paths));
            Assert.False(runner.IsReady);
        }
        finally
        {
            runner.Dispose();
            runner.Dispose();
        }
    }

    private sealed class TestHarness : IDisposable
    {
        public TestHarness(Func<Random>? randomFactory = null, bool createF1File = true)
        {
            Config.Tts.Engine = TtsEngineCatalog.Supertonic;
            Config.Tts.SupertonicVoice = TtsEngineCatalog.DefaultSupertonicVoice;
            Config.Tts.SupertonicLanguage = TtsEngineCatalog.DefaultSupertonicLanguage;
            Config.Tts.SupertonicSteps = TtsEngineCatalog.DefaultSupertonicSteps;
            Config.Tts.Speed = 1.0;
            Manager.VoicePathResolver = voiceId => Temp.Combine("voice_styles", $"{voiceId}.json");
            Manager.EnsureVoiceBehavior = (voiceId, progress, ct) =>
            {
                string path = Manager.VoicePathResolver(voiceId);
                Directory.CreateDirectory(Path.GetDirectoryName(path)!);
                File.WriteAllText(path, SupertonicTestData.ConstantStyleJson());
                progress?.Report(1.0);
                ct.ThrowIfCancellationRequested();
                return Task.FromResult(path);
            };
            if (createF1File)
            {
                string f1Path = Manager.VoicePathResolver("F1");
                Directory.CreateDirectory(Path.GetDirectoryName(f1Path)!);
                File.WriteAllText(f1Path, SupertonicTestData.ConstantStyleJson());
            }

            Loader = new SupertonicVoiceStyleLoader(Manager, Manager.VoicePathResolver);
            Processor = new SupertonicTextProcessor(SupertonicTestData.BuildIndexer());
            Tts = new SupertonicTextToSpeech(
                Config,
                Manager,
                Logger,
                Runner,
                Loader,
                Processor,
                randomFactory);
        }

        public TempDirectory Temp { get; } = new("backseat-supertonic-tts");

        public AppConfig Config { get; } = new();

        public FakeSupertonicModelManager Manager { get; } = new();

        public FakeSupertonicSessionRunner Runner { get; } = new();

        public TestListLogger Logger { get; } = new();

        public SupertonicVoiceStyleLoader Loader { get; }

        public SupertonicTextProcessor Processor { get; }

        public SupertonicTextToSpeech Tts { get; }

        public void Dispose()
        {
            Tts.Dispose();
            Temp.Dispose();
        }
    }

    private sealed class MaxRandom : Random
    {
        public override double NextDouble() => 1.0;
    }
}

internal sealed record EstimateCall(
    float[] NoisyLatent,
    int LatentLen,
    float[] TextEmb,
    int TextLen,
    float[] TextMask,
    float[] LatentMask,
    SupertonicVoiceStyle Style,
    int CurrentStep,
    int TotalStep);

internal sealed class FakeSupertonicSessionRunner : ISupertonicSessionRunner
{
    private int _durationCallCount;

    public bool IsReady { get; private set; } = true;

    public List<SupertonicModelPaths> LoadedPaths { get; } = [];

    public List<(long[] TextIds, float[] TextMask, SupertonicVoiceStyle Style)> DurationCalls { get; } = [];

    public List<(long[] TextIds, float[] TextMask, SupertonicVoiceStyle Style)> EncodeCalls { get; } = [];

    public List<EstimateCall> EstimateCalls { get; } = [];

    public List<(float[] Latent, int LatentLen)> VocoderCalls { get; } = [];

    public Func<int, float>? DurationProvider { get; set; }

    public Func<int, float[]>? TextEmbProvider { get; set; }

    public Func<EstimateCall, float[]>? DenoisedProvider { get; set; }

    public Func<int, float[]>? VocoderProvider { get; set; }

    public Action<int>? OnDuration { get; set; }

    public Action<int>? OnEncode { get; set; }

    public Action<EstimateCall, CancellationToken>? OnEstimate { get; set; }

    public Action<int>? OnVocoder { get; set; }

    public int DisposeCount { get; private set; }

    public void Load(SupertonicModelPaths paths)
    {
        LoadedPaths.Add(paths);
        IsReady = true;
    }

    public float PredictDuration(
        long[] textIds,
        float[] textMask,
        SupertonicVoiceStyle style,
        CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        int index = _durationCallCount++;
        OnDuration?.Invoke(index);
        DurationCalls.Add(((long[])textIds.Clone(), (float[])textMask.Clone(), style));
        return DurationProvider?.Invoke(index) ?? 0.5f;
    }

    public float[] EncodeText(
        long[] textIds,
        float[] textMask,
        SupertonicVoiceStyle style,
        CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        int index = EncodeCalls.Count;
        OnEncode?.Invoke(index);
        EncodeCalls.Add(((long[])textIds.Clone(), (float[])textMask.Clone(), style));
        return TextEmbProvider?.Invoke(index)
            ?? new float[SupertonicTextToSpeech.TextEncoderHiddenSize * textIds.Length];
    }

    public float[] EstimateVector(
        float[] noisyLatent,
        int latentLen,
        float[] textEmb,
        int textLen,
        float[] textMask,
        float[] latentMask,
        SupertonicVoiceStyle style,
        int currentStep,
        int totalStep,
        CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        var call = new EstimateCall(
            (float[])noisyLatent.Clone(),
            latentLen,
            textEmb,
            textLen,
            (float[])textMask.Clone(),
            (float[])latentMask.Clone(),
            style,
            currentStep,
            totalStep);
        EstimateCalls.Add(call);
        OnEstimate?.Invoke(call, ct);
        return DenoisedProvider?.Invoke(call) ?? (float[])noisyLatent.Clone();
    }

    public float[] DecodeVocoder(float[] latent, int latentLen, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        int index = VocoderCalls.Count;
        OnVocoder?.Invoke(index);
        VocoderCalls.Add(((float[])latent.Clone(), latentLen));
        if (VocoderProvider is not null)
        {
            return VocoderProvider(latentLen);
        }

        float[] wav = new float[latentLen * SupertonicTextToSpeech.SamplesPerLatentFrame];
        Array.Fill(wav, 0.5f);
        return wav;
    }

    public void Dispose() => DisposeCount++;
}
