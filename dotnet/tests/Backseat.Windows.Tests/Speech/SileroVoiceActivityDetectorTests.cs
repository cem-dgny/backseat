using System.Net;
using System.Net.Http;
using System.Security.Cryptography;
using Backseat.Speech;
using Backseat.Speech.Vad;
using Backseat.Windows.Tests.Audio;
using Microsoft.Extensions.Logging;
using Xunit;

namespace Backseat.Windows.Tests.Speech;

public sealed class SileroVoiceActivityDetectorTests
{
    [Fact]
    public void Constants_pin_silero_v5_tensor_contract()
    {
        Assert.Equal(16000, SileroVoiceActivityDetector.SampleRate);
        Assert.Equal(512, SileroVoiceActivityDetector.FrameSamples);
        Assert.Equal(64, SileroVoiceActivityDetector.ContextSamples);
        Assert.Equal(576, SileroVoiceActivityDetector.InputSamples);
        Assert.Equal(256, SileroVoiceActivityDetector.StateLength);
    }

    [Fact]
    public void Construction_does_zero_io_and_reports_not_ready()
    {
        using var temp = new TempDirectory();
        string modelDir = temp.Combine("models", "vad");
        var store = new SileroVadModelStore(
            modelDir,
            new HttpClient(new StubHttpMessageHandler(StubHttpMessageHandler.Throwing)),
            null,
            new string('0', 64),
            1);
        int factoryCalls = 0;
        using var detector = new SileroVoiceActivityDetector(
            store,
            null,
            _ =>
            {
                factoryCalls++;
                return new FakeSileroVadRunner();
            });

        Assert.False(detector.IsReady);
        Assert.Equal("rms", detector.ActiveEngine);
        Assert.Null(detector.EvaluateFrame(new short[512]));
        detector.Reset();
        Assert.False(Directory.Exists(modelDir));
        Assert.Equal(0, factoryCalls);
    }

    [Fact]
    public async Task EnsureReadyAsync_loads_model_creates_runner_warms_up_and_is_idempotent()
    {
        using var harness = new TestHarness();

        bool first = await harness.Detector.EnsureReadyAsync();

        Assert.True(first);
        Assert.True(harness.Detector.IsReady);
        Assert.Equal("silero_vad", harness.Detector.ActiveEngine);
        Assert.Single(harness.FactoryPaths);
        Assert.Equal(harness.ModelPath, harness.FactoryPaths[0]);
        RunnerCall warmup = Assert.Single(harness.Runner.Calls);
        Assert.Equal(576, warmup.Input.Length);
        Assert.All(warmup.Input, value => Assert.Equal(0f, value));
        Assert.Equal(256, warmup.State.Length);
        Assert.All(warmup.State, value => Assert.Equal(0f, value));
        Assert.True(harness.Logger.HasEntry(LogLevel.Information, "Silero VAD ready"));

        File.Delete(harness.ModelPath);
        Assert.True(await harness.Detector.EnsureReadyAsync());
        Assert.Single(harness.FactoryPaths);
        Assert.Single(harness.Runner.Calls);
    }

    [Fact]
    public async Task EnsureReadyAsync_store_failure_returns_false_and_logs_warning()
    {
        using var temp = new TempDirectory();
        string modelDir = temp.Combine("vad");
        var store = new SileroVadModelStore(
            modelDir,
            new HttpClient(new StubHttpMessageHandler(_ => new HttpResponseMessage(HttpStatusCode.InternalServerError))),
            null,
            new string('0', 64),
            128);
        var logger = new TestListLogger();
        int factoryCalls = 0;
        using var detector = new SileroVoiceActivityDetector(
            store,
            logger,
            _ =>
            {
                factoryCalls++;
                return new FakeSileroVadRunner();
            });

        bool ready = await detector.EnsureReadyAsync();

        Assert.False(ready);
        Assert.False(detector.IsReady);
        Assert.Equal("rms", detector.ActiveEngine);
        Assert.Equal(0, factoryCalls);
        Assert.True(logger.HasEntry(LogLevel.Warning, "Silero VAD unavailable; tap mode will use RMS fallback"));
    }

    [Fact]
    public async Task EnsureReadyAsync_runner_factory_failure_returns_false_and_logs_warning()
    {
        using var temp = new TempDirectory();
        string modelDir = temp.Combine("vad");
        byte[] content = "fake-model"u8.ToArray();
        Directory.CreateDirectory(modelDir);
        File.WriteAllBytes(Path.Combine(modelDir, SileroVadModelStore.ModelFileName), content);
        string sha256 = Convert.ToHexString(SHA256.HashData(content)).ToLowerInvariant();
        var store = new SileroVadModelStore(
            modelDir,
            new HttpClient(new StubHttpMessageHandler(StubHttpMessageHandler.Throwing)),
            null,
            sha256,
            content.Length);
        var logger = new TestListLogger();
        using var detector = new SileroVoiceActivityDetector(
            store,
            logger,
            _ => throw new InvalidOperationException("bad model"));

        bool ready = await detector.EnsureReadyAsync();

        Assert.False(ready);
        Assert.False(detector.IsReady);
        Assert.Equal("rms", detector.ActiveEngine);
        Assert.True(logger.HasEntry(LogLevel.Warning, "Silero VAD unavailable; tap mode will use RMS fallback"));
    }

    [Fact]
    public async Task EnsureReadyAsync_warmup_failure_returns_false_and_disposes_runner()
    {
        using var harness = new TestHarness();
        harness.Runner.ThrowOnEvaluate = true;

        bool ready = await harness.Detector.EnsureReadyAsync();

        Assert.False(ready);
        Assert.False(harness.Detector.IsReady);
        Assert.Equal(1, harness.Runner.DisposeCount);
        Assert.True(harness.Logger.HasEntry(LogLevel.Warning, "Silero VAD unavailable; tap mode will use RMS fallback"));
    }

    [Fact]
    public async Task EnsureReadyAsync_cancellation_returns_false_without_ready()
    {
        using var temp = new TempDirectory();
        string modelDir = temp.Combine("vad");
        var handler = new HangingDownloadHandler();
        using var client = new HttpClient(handler);
        var store = new SileroVadModelStore(modelDir, client, null, new string('0', 64), 128);
        int factoryCalls = 0;
        using var detector = new SileroVoiceActivityDetector(
            store,
            null,
            _ =>
            {
                factoryCalls++;
                return new FakeSileroVadRunner();
            });
        using var cts = new CancellationTokenSource();

        Task<bool> ensure = detector.EnsureReadyAsync(ct: cts.Token);
        await handler.Started.WaitAsync(TimeSpan.FromSeconds(2));
        cts.Cancel();

        Assert.False(await ensure);
        Assert.False(detector.IsReady);
        Assert.Equal(0, factoryCalls);
    }

    [Fact]
    public async Task EvaluateFrame_windows_480_sample_blocks_with_64_sample_context_carry_over()
    {
        using var harness = new TestHarness();
        await harness.WarmUpAsync();
        int call = 0;
        harness.Runner.EvaluateHandler = (_, _, state) =>
        {
            call++;
            Array.Fill(state, 7f * call);
            return call == 1 ? 0.75f : 0.25f;
        };

        float? first = harness.Detector.EvaluateFrame(ConstantSamples(480, 1000));
        Assert.Null(first);
        Assert.Empty(harness.Runner.Calls);

        float? second = harness.Detector.EvaluateFrame(ConstantSamples(480, 2000));
        Assert.Equal(0.75f, second);
        RunnerCall window1 = Assert.Single(harness.Runner.Calls);
        float sample1000 = 1000 / 32768f;
        float sample2000 = 2000 / 32768f;
        Assert.Equal(576, window1.Input.Length);
        Assert.All(window1.Input[..64], value => Assert.Equal(0f, value));
        Assert.All(window1.Input[64..(64 + 480)], value => Assert.Equal(sample1000, value));
        Assert.All(window1.Input[(64 + 480)..576], value => Assert.Equal(sample2000, value));
        Assert.All(window1.State, value => Assert.Equal(0f, value));

        float? third = harness.Detector.EvaluateFrame(ConstantSamples(480, 3000));
        Assert.Equal(0.25f, third);
        Assert.Equal(2, harness.Runner.Calls.Count);
        RunnerCall window2 = harness.Runner.Calls[1];
        float sample3000 = 3000 / 32768f;
        Assert.All(window2.State, value => Assert.Equal(7f, value));
        float[] expectedContext = [.. Enumerable.Repeat(sample1000, 32), .. Enumerable.Repeat(sample2000, 32)];
        float[] expectedWindow = [.. Enumerable.Repeat(sample2000, 448), .. Enumerable.Repeat(sample3000, 64)];
        Assert.Equal(expectedContext, window2.Input[..64]);
        Assert.Equal(expectedWindow, window2.Input[64..576]);
    }

    [Fact]
    public async Task Reset_clears_state_context_pending_and_last_probability()
    {
        using var harness = new TestHarness();
        await harness.WarmUpAsync();
        harness.Runner.EvaluateHandler = (_, _, state) =>
        {
            Array.Fill(state, 5f);
            return 0.9f;
        };
        Assert.Null(harness.Detector.EvaluateFrame(ConstantSamples(480, 1000)));
        Assert.Equal(0.9f, harness.Detector.EvaluateFrame(ConstantSamples(480, 2000)));
        harness.Runner.EvaluateHandler = null;
        harness.Runner.NextProbability = 0.3f;
        harness.Runner.ClearCalls();

        harness.Detector.Reset();

        Assert.Null(harness.Detector.EvaluateFrame(ReadOnlySpan<short>.Empty));
        Assert.Null(harness.Detector.EvaluateFrame(ConstantSamples(480, 3000)));
        Assert.Empty(harness.Runner.Calls);

        Assert.Equal(0.3f, harness.Detector.EvaluateFrame(ConstantSamples(480, 4000)));
        RunnerCall fresh = Assert.Single(harness.Runner.Calls);
        Assert.All(fresh.State, value => Assert.Equal(0f, value));
        Assert.All(fresh.Input[..64], value => Assert.Equal(0f, value));
        Assert.All(fresh.Input[64..(64 + 480)], value => Assert.Equal(3000 / 32768f, value));
        Assert.All(fresh.Input[(64 + 480)..576], value => Assert.Equal(4000 / 32768f, value));
        Assert.Equal(0, harness.Runner.DisposeCount);
        Assert.True(harness.Detector.IsReady);
    }

    [Fact]
    public async Task EvaluateFrame_clamps_probability_and_maps_non_finite_to_zero()
    {
        using var harness = new TestHarness();
        await harness.WarmUpAsync();
        (float Raw, float Expected)[] cases =
        [
            (float.NaN, 0f),
            (1.5f, 1f),
            (-0.2f, 0f),
            (0.42f, 0.42f),
        ];

        foreach ((float raw, float expected) in cases)
        {
            harness.Detector.Reset();
            harness.Runner.NextProbability = raw;
            float? probability = harness.Detector.EvaluateFrame(ConstantSamples(512, 0));
            Assert.NotNull(probability);
            Assert.Equal(expected, probability.Value);
        }

        Assert.Equal(4, harness.Runner.Calls.Count);
    }

    [Fact]
    public async Task EvaluateFrame_accumulates_arbitrary_short_frames()
    {
        using var harness = new TestHarness();
        await harness.WarmUpAsync();
        harness.Runner.NextProbability = 0.6f;

        for (short frame = 1; frame <= 3; frame++)
        {
            Assert.Null(harness.Detector.EvaluateFrame(ConstantSamples(160, frame)));
        }

        Assert.Empty(harness.Runner.Calls);
        Assert.Equal(0.6f, harness.Detector.EvaluateFrame(ConstantSamples(160, 4)));
        RunnerCall window = Assert.Single(harness.Runner.Calls);
        Assert.All(window.Input[..64], value => Assert.Equal(0f, value));
        Assert.All(window.Input[64..(64 + 160)], value => Assert.Equal(1 / 32768f, value));
        Assert.All(window.Input[(64 + 160)..(64 + 320)], value => Assert.Equal(2 / 32768f, value));
        Assert.All(window.Input[(64 + 320)..(64 + 480)], value => Assert.Equal(3 / 32768f, value));
        Assert.All(window.Input[(64 + 480)..576], value => Assert.Equal(4 / 32768f, value));
    }

    [Fact]
    public async Task EvaluateFrame_long_frame_runs_multiple_windows_and_returns_last_probability()
    {
        using var harness = new TestHarness();
        await harness.WarmUpAsync();
        int call = 0;
        harness.Runner.EvaluateHandler = (_, _, _) => ++call == 1 ? 0.2f : 0.8f;

        float? result = harness.Detector.EvaluateFrame(ConstantSamples(1280, 500));

        Assert.Equal(0.8f, result);
        Assert.Equal(2, harness.Runner.Calls.Count);
        Assert.Equal(0.8f, harness.Detector.EvaluateFrame(ConstantSamples(256, 600)));
        Assert.Equal(3, harness.Runner.Calls.Count);
        RunnerCall third = harness.Runner.Calls[2];
        Assert.All(third.Input[..64], value => Assert.Equal(500 / 32768f, value));
        Assert.All(third.Input[64..(64 + 256)], value => Assert.Equal(500 / 32768f, value));
        Assert.All(third.Input[(64 + 256)..576], value => Assert.Equal(600 / 32768f, value));
    }

    [Fact]
    public async Task Dispose_is_idempotent_disposes_runner_once_and_disables_detector()
    {
        using var harness = new TestHarness();
        await harness.WarmUpAsync();

        harness.Detector.Dispose();
        harness.Detector.Dispose();

        Assert.Equal(1, harness.Runner.DisposeCount);
        Assert.False(harness.Detector.IsReady);
        Assert.Equal("rms", harness.Detector.ActiveEngine);
        Assert.Null(harness.Detector.EvaluateFrame(ConstantSamples(512, 0)));
        harness.Detector.Reset();
        Assert.False(await harness.Detector.EnsureReadyAsync());
        Assert.Single(harness.FactoryPaths);
        Assert.Empty(harness.Runner.Calls);
    }

    [Fact]
    public async Task Concurrent_evaluate_reset_loop_during_dispose_never_throws()
    {
        using var harness = new TestHarness();
        await harness.WarmUpAsync();
        harness.Runner.NextProbability = 0.5f;
        short[] samples = ConstantSamples(512, 1000);
        Exception? failure = null;
        Task loop = Task.Run(() =>
        {
            try
            {
                for (int i = 0; i < 2000; i++)
                {
                    harness.Detector.EvaluateFrame(samples);
                    harness.Detector.Reset();
                }
            }
            catch (Exception ex)
            {
                Volatile.Write(ref failure, ex);
            }
        });
        Assert.True(SpinWait.SpinUntil(() => harness.Runner.CallCount > 0, TimeSpan.FromSeconds(2)));

        harness.Detector.Dispose();
        await loop.WaitAsync(TimeSpan.FromSeconds(10));

        Assert.Null(failure);
        Assert.Equal(1, harness.Runner.DisposeCount);
    }

    [Fact]
    [Trait("Category", "Integration")]
    public async Task Real_cached_model_scores_silence_and_tone_below_point_one()
    {
        string path = Path.Combine(SpeechPaths.VadModelsDirectory, SileroVadModelStore.ModelFileName);
        if (!File.Exists(path))
        {
            return;
        }

        var store = new SileroVadModelStore(
            SpeechPaths.VadModelsDirectory,
            new HttpClient(new StubHttpMessageHandler(StubHttpMessageHandler.Throwing)));
        using var detector = new SileroVoiceActivityDetector(store, null);
        Assert.True(await detector.EnsureReadyAsync());

        float? silence = RunFrames(detector, frame => Array.Clear(frame));
        Assert.NotNull(silence);
        Assert.InRange(silence.Value, 0f, 0.1f);

        detector.Reset();
        int frameCounter = 0;
        float? tone = RunFrames(detector, frame =>
        {
            for (int i = 0; i < frame.Length; i++)
            {
                double angle = 2.0 * Math.PI * 440.0 * (i + frame.Length * frameCounter) / SileroVoiceActivityDetector.SampleRate;
                frame[i] = (short)Math.Round(0.2 * Math.Sin(angle) * 32767.0);
            }

            frameCounter++;
        });
        Assert.NotNull(tone);
        Assert.InRange(tone.Value, 0f, 0.1f);
    }

    private static float? RunFrames(SileroVoiceActivityDetector detector, Action<short[]> fill)
    {
        float? last = null;
        for (int i = 0; i < 8; i++)
        {
            var frame = new short[SileroVoiceActivityDetector.FrameSamples];
            fill(frame);
            last = detector.EvaluateFrame(frame);
        }

        return last;
    }

    private static short[] ConstantSamples(int count, short value)
    {
        var samples = new short[count];
        Array.Fill(samples, value);
        return samples;
    }

    private sealed class TestHarness : IDisposable
    {
        private readonly TempDirectory _temp = new();

        public TestHarness(Func<string, FakeSileroVadRunner>? runnerFactory = null)
        {
            byte[] content = "fake-model"u8.ToArray();
            string modelDir = _temp.Combine("vad");
            Directory.CreateDirectory(modelDir);
            ModelPath = Path.Combine(modelDir, SileroVadModelStore.ModelFileName);
            File.WriteAllBytes(ModelPath, content);
            string sha256 = Convert.ToHexString(SHA256.HashData(content)).ToLowerInvariant();
            Store = new SileroVadModelStore(
                modelDir,
                new HttpClient(new StubHttpMessageHandler(StubHttpMessageHandler.Throwing)),
                null,
                sha256,
                content.Length);
            Detector = new SileroVoiceActivityDetector(Store, Logger, path =>
            {
                FactoryPaths.Add(path);
                return runnerFactory is not null ? runnerFactory(path) : Runner;
            });
        }

        public TestListLogger Logger { get; } = new();

        public FakeSileroVadRunner Runner { get; } = new();

        public List<string> FactoryPaths { get; } = [];

        public SileroVadModelStore Store { get; }

        public SileroVoiceActivityDetector Detector { get; }

        public string ModelPath { get; }

        public async Task WarmUpAsync()
        {
            Assert.True(await Detector.EnsureReadyAsync());
            Runner.ClearCalls();
        }

        public void Dispose()
        {
            Detector.Dispose();
            _temp.Dispose();
        }
    }

    private sealed record RunnerCall(float[] Input, float[] State);

    private sealed class FakeSileroVadRunner : ISileroVadRunner
    {
        private readonly object _gate = new();
        private readonly List<RunnerCall> _calls = [];

        public float NextProbability { get; set; } = 0.5f;

        public bool ThrowOnEvaluate { get; set; }

        public Func<int, float[], float[], float>? EvaluateHandler { get; set; }

        public int DisposeCount { get; private set; }

        public int CallCount
        {
            get
            {
                lock (_gate)
                {
                    return _calls.Count;
                }
            }
        }

        public IReadOnlyList<RunnerCall> Calls
        {
            get
            {
                lock (_gate)
                {
                    return [.. _calls];
                }
            }
        }

        public void ClearCalls()
        {
            lock (_gate)
            {
                _calls.Clear();
            }
        }

        public float Evaluate(float[] input576, float[] state256)
        {
            int callNumber;
            lock (_gate)
            {
                callNumber = _calls.Count + 1;
                _calls.Add(new RunnerCall((float[])input576.Clone(), (float[])state256.Clone()));
            }

            if (ThrowOnEvaluate)
            {
                throw new InvalidOperationException("runner failed");
            }

            return EvaluateHandler is not null
                ? EvaluateHandler(callNumber, input576, state256)
                : NextProbability;
        }

        public void Dispose()
        {
            lock (_gate)
            {
                DisposeCount++;
            }
        }
    }
}
