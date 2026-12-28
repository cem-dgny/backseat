using Backseat.Core.Contracts;
using Backseat.Speech.PocketTts;
using Backseat.Windows.Tests.Audio;
using Microsoft.ML.OnnxRuntime;
using Xunit;

namespace Backseat.Windows.Tests.Speech;

public sealed class PocketTextToSpeechTests
{
    private static readonly TimeSpan SlowCiTimeout = TimeSpan.FromSeconds(15);

    [Fact]
    public void Warmup_loads_models_voice_and_marks_ready()
    {
        using var harness = new TestHarness();
        harness.Runner.EosLogitProvider = _ => 0f;

        harness.Tts.Warmup();
        harness.Tts.Warmup();

        Assert.True(harness.Tts.IsReady);
        Assert.Equal("cpu", harness.Tts.ConfiguredDevice);
        Assert.Equal("cpu", harness.Tts.ActiveDevice);
        Assert.Equal("alba", harness.Tts.Voice);
        Assert.Equal(10, harness.Tts.ListVoices().Count);
        Assert.Equal(1, harness.Manager.EnsureCoreCalls);
        Assert.Equal(["alba"], harness.Manager.RequestedVoices);
        Assert.Single(harness.Runner.LoadedPaths);
        Assert.Equal(["alba"], harness.Runner.VoicesSet);
        Assert.Single(harness.Runner.TokenChunks);
        Assert.Equal([10], harness.Runner.TokenChunks[0]);
        Assert.Equal(6, harness.Runner.Sequences.Count);
    }

    [Fact]
    public void Warmup_propagates_model_errors_without_marking_ready()
    {
        using var harness = new TestHarness();
        harness.Manager.CoreException = new InvalidOperationException("offline");

        Assert.Throws<InvalidOperationException>(() => harness.Tts.Warmup());

        Assert.False(harness.Tts.IsReady);
        Assert.Empty(harness.Runner.LoadedPaths);
        Assert.Empty(harness.Runner.TokenChunks);
    }

    [Fact]
    public void Warmup_forwards_progress_to_core_and_voice_downloads()
    {
        using var harness = new TestHarness();
        harness.Runner.EosLogitProvider = _ => 0f;
        var progress = new ProgressRecorder();

        harness.Tts.Warmup(progress);

        Assert.Same(progress, harness.Manager.LastCoreProgress);
        Assert.Same(progress, harness.Manager.LastVoiceProgress);
    }

    [Fact]
    public void SynthesizeStream_uses_bos_nan_frame_and_previous_latent_frames()
    {
        using var harness = new TestHarness();
        harness.Runner.EosLogitProvider = step => step == 1 ? 0f : -10f;

        harness.Tts.SynthesizeStream(
            "One two.",
            "alba",
            1.0,
            _ => { },
            CancellationToken.None);

        Assert.Equal(7, harness.Runner.Sequences.Count);
        float[] bos = harness.Runner.Sequences[0];
        Assert.Equal(PocketTextToSpeech.LatentDimension, bos.Length);
        Assert.All(bos, value => Assert.True(float.IsNaN(value)));

        Assert.All(harness.Runner.Sequences[1], value => Assert.Equal(1f, value));
        Assert.All(harness.Runner.Sequences[2], value => Assert.Equal(2f, value));
        Assert.All(harness.Runner.Sequences[6], value => Assert.Equal(6f, value));
        Assert.Equal([10, 11], harness.Runner.TokenChunks[0]);
    }

    [Fact]
    public void SynthesizeStream_stops_at_eos_threshold_plus_frames_after_eos()
    {
        using var shortHarness = new TestHarness();
        shortHarness.Runner.EosLogitProvider = step => step == 0 ? -3.9f : -10f;

        shortHarness.Tts.SynthesizeStream("One.", "alba", 1.0, _ => { }, CancellationToken.None);
        Assert.Equal(6, shortHarness.Runner.Sequences.Count);

        using var longHarness = new TestHarness();
        longHarness.Runner.EosLogitProvider = step => step == 2 ? 0f : -10f;

        longHarness.Tts.SynthesizeStream(
            "One two three four five.",
            "alba",
            1.0,
            _ => { },
            CancellationToken.None);
        Assert.Equal(6, longHarness.Runner.Sequences.Count);
        Assert.Equal(5, longHarness.Runner.TokenChunks[0].Count);
    }

    [Fact]
    public void SynthesizeStream_does_not_stop_when_eos_logit_equals_threshold()
    {
        using var harness = new TestHarness();
        harness.Runner.EosLogitProvider = _ => -4.0f;

        harness.Tts.SynthesizeStream("One.", "alba", 1.0, _ => { }, CancellationToken.None);

        Assert.Equal(PocketTextToSpeech.ComputeFrameLimit(1), harness.Runner.Sequences.Count);
        Assert.Equal(30, harness.Runner.Sequences.Count);
    }

    [Fact]
    public void ComputeFrameLimit_and_frames_after_eos_match_spec_formulas()
    {
        Assert.Equal(0, PocketTextToSpeech.ComputeFrameLimit(0));
        Assert.Equal(30, PocketTextToSpeech.ComputeFrameLimit(1));
        Assert.Equal(34, PocketTextToSpeech.ComputeFrameLimit(2));
        Assert.Equal(234, PocketTextToSpeech.ComputeFrameLimit(50));
        Assert.Equal(375, PocketTextToSpeech.ComputeFrameLimit(1000));

        Assert.Equal(5, PocketTextToSpeech.ComputeFramesAfterEos(1));
        Assert.Equal(5, PocketTextToSpeech.ComputeFramesAfterEos(4));
        Assert.Equal(3, PocketTextToSpeech.ComputeFramesAfterEos(5));
        Assert.Equal(3, PocketTextToSpeech.ComputeFramesAfterEos(20));
    }

    [Fact]
    public void SynthesizeStream_respects_max_frame_limit_when_eos_never_fires()
    {
        using var harness = new TestHarness();

        harness.Tts.SynthesizeStream("One two.", "alba", 1.0, _ => { }, CancellationToken.None);

        Assert.Equal(34, harness.Runner.Sequences.Count);
        Assert.Equal(PocketTextToSpeech.ComputeFrameLimit(2), harness.Runner.Sequences.Count);
        Assert.Equal(34, harness.Runner.DecodeFrameCounts.Sum());
    }

    [Fact]
    public void SynthesizeStream_emits_first_chunk_after_two_frames_then_adaptive_batches()
    {
        using var harness = new TestHarness(clockSeconds: () => 10.0);
        var chunks = new List<SpeechPcm>();

        harness.Tts.SynthesizeStream(
            "One two three four five.",
            "alba",
            1.0,
            chunks.Add,
            CancellationToken.None);

        Assert.Equal([2, 1, 12, 12, 12, 7], harness.Runner.DecodeFrameCounts);
        Assert.Equal(6, chunks.Count);
        Assert.Equal(3840, chunks[0].Samples.Length);
        Assert.All(chunks, chunk => Assert.Equal(24000, chunk.SampleRate));
        Assert.Equal(46 * 1920, chunks.Sum(chunk => chunk.Samples.Length));
        Assert.Equal(
            harness.Runner.DecodeFrameCounts.Select(count => count * 1920).ToArray(),
            chunks.Select(chunk => chunk.Samples.Length).ToArray());
    }

    [Fact]
    public void SynthesizeStream_cancels_before_decoding_next_frame()
    {
        using var harness = new TestHarness();
        using var cts = new CancellationTokenSource();
        harness.Runner.OnStep = step =>
        {
            if (step == 2)
            {
                cts.Cancel();
            }
        };

        Assert.ThrowsAny<OperationCanceledException>(
            () => harness.Tts.SynthesizeStream(
                "One.",
                "alba",
                1.0,
                _ => { },
                cts.Token));

        Assert.Equal(3, harness.Runner.Sequences.Count);
        Assert.Equal([2], harness.Runner.DecodeFrameCounts);
    }

    [Fact]
    public void SynthesizeStream_cancels_promptly_when_chunk_callback_cancels()
    {
        using var harness = new TestHarness();
        using var cts = new CancellationTokenSource();
        int callbackCalls = 0;

        Assert.ThrowsAny<OperationCanceledException>(
            () => harness.Tts.SynthesizeStream(
                "One two three.",
                "alba",
                1.0,
                _ =>
                {
                    callbackCalls++;
                    cts.Cancel();
                },
                cts.Token));

        Assert.Equal(1, callbackCalls);
        Assert.Equal(2, harness.Runner.Sequences.Count);
    }

    [Fact]
    public void Synthesize_returns_collected_24k_pcm_and_ignores_speed()
    {
        using var harness = new TestHarness();
        harness.Runner.EosLogitProvider = _ => 0f;

        SpeechPcm pcm = harness.Tts.SynthesizeWith("One two.", "marius", 2.5);

        Assert.Equal(24000, pcm.SampleRate);
        Assert.Equal(6 * 1920, pcm.Samples.Length);
        Assert.All(pcm.Samples, sample => Assert.Equal(0f, sample));
        Assert.Equal(["marius"], harness.Manager.RequestedVoices);
        Assert.Equal("marius", harness.Runner.ActiveVoice);
        Assert.Equal("alba", harness.Tts.Voice);
        Assert.Equal("alba", harness.Config.Tts.PocketVoice);
        Assert.Equal(1.08, harness.Config.Tts.Speed);
    }

    [Fact]
    public void Voice_state_is_reused_for_same_voice_and_reloaded_on_voice_change()
    {
        using var harness = new TestHarness();
        harness.Runner.EosLogitProvider = _ => 0f;

        _ = harness.Tts.Synthesize("One.");
        _ = harness.Tts.Synthesize("Two.");
        Assert.Equal(1, harness.Manager.EnsureVoiceCalls);
        Assert.Equal(["alba"], harness.Runner.VoicesSet);

        _ = harness.Tts.SynthesizeWith("Three.", "marius", 1.0);
        Assert.Equal(2, harness.Manager.EnsureVoiceCalls);
        Assert.Equal(["alba", "marius"], harness.Runner.VoicesSet);

        _ = harness.Tts.Synthesize("Four.");
        Assert.Equal(3, harness.Manager.EnsureVoiceCalls);
        Assert.Equal(["alba", "marius", "alba"], harness.Runner.VoicesSet);
    }

    [Fact]
    public void Empty_or_unspeakable_input_emits_nothing_without_loading_models()
    {
        using var harness = new TestHarness();
        int callbackCalls = 0;

        harness.Tts.SynthesizeStream(
            "!!! ... ---",
            "alba",
            1.0,
            _ => callbackCalls++,
            CancellationToken.None);
        SpeechPcm empty = harness.Tts.Synthesize("   ");
        SpeechPcm fenced = harness.Tts.SynthesizeWith("```\n```", "alba", 1.0);

        Assert.Equal(0, callbackCalls);
        Assert.Equal(24000, empty.SampleRate);
        Assert.Empty(empty.Samples);
        Assert.Equal(24000, fenced.SampleRate);
        Assert.Empty(fenced.Samples);
        Assert.Equal(0, harness.Manager.EnsureCoreCalls);
        Assert.Empty(harness.Runner.LoadedPaths);
        Assert.Empty(harness.Runner.Sequences);
    }

    [Fact]
    public void Dispose_is_idempotent_disposes_runner_once_and_blocks_further_calls()
    {
        using var harness = new TestHarness();
        harness.Runner.EosLogitProvider = _ => 0f;
        harness.Tts.Warmup();

        harness.Tts.Dispose();
        harness.Tts.Dispose();

        Assert.Equal(1, harness.Runner.DisposeCount);
        Assert.Throws<ObjectDisposedException>(() => harness.Tts.Synthesize("Hello."));
        Assert.Throws<ObjectDisposedException>(
            () => harness.Tts.SynthesizeStream("Hello.", "alba", 1.0, _ => { }, CancellationToken.None));
        Assert.Throws<ObjectDisposedException>(() => harness.Tts.Warmup());
    }

    [Fact]
    public async Task Dispose_cancels_in_flight_synthesis_and_disposes_runner_once()
    {
        using var harness = new TestHarness();
        using var started = new ManualResetEventSlim();
        using var release = new ManualResetEventSlim();
        harness.Runner.OnStep = step =>
        {
            if (step == 1)
            {
                started.Set();
                release.Wait(SlowCiTimeout);
            }
        };

        Task synthesis = Task.Run(
            () => harness.Tts.SynthesizeStream(
                "One two.",
                "alba",
                1.0,
                _ => { },
                CancellationToken.None));
        try
        {
            Assert.True(started.Wait(SlowCiTimeout), "synthesis did not reach step 1");
            Task dispose = Task.Factory.StartNew(
                () => harness.Tts.Dispose(),
                CancellationToken.None,
                TaskCreationOptions.LongRunning,
                TaskScheduler.Default);
            var canceled = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            using CancellationTokenRegistration registration = harness.Runner.CurrentStepToken.Register(
                () => canceled.TrySetResult(true));
            await canceled.Task.WaitAsync(SlowCiTimeout);
            release.Set();

            await Assert.ThrowsAnyAsync<OperationCanceledException>(() => synthesis);
            await dispose.WaitAsync(SlowCiTimeout);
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
        using SessionOptions options = OnnxPocketTtsSessionRunner.CreateCpuSessionOptions();

        Assert.Equal(
            Math.Clamp(Math.Min(Environment.ProcessorCount, 4), 1, 4),
            options.IntraOpNumThreads);
        Assert.Equal(1, options.InterOpNumThreads);
        Assert.Equal(ExecutionMode.ORT_SEQUENTIAL, options.ExecutionMode);
    }

    private static IReadOnlyList<int> WordEncoder(string text)
    {
        int words = text.Split(' ', StringSplitOptions.RemoveEmptyEntries).Length;
        int[] ids = new int[words];
        for (int index = 0; index < words; index++)
        {
            ids[index] = 10 + index;
        }

        return ids;
    }

    private sealed class TestHarness : IDisposable
    {
        public TestHarness(
            Func<string, IReadOnlyList<int>>? encoder = null,
            Func<double>? clockSeconds = null)
        {
            Manager.VoicePathResolver = voiceId =>
            {
                string path = Temp.Combine("voices", $"{voiceId}.safetensors");
                return File.Exists(path)
                    ? path
                    : PocketVoiceTestData.WriteVoiceFile(Temp.Combine("voices"), voiceId, 3);
            };
            Config.Tts.Engine = TtsEngineCatalog.PocketTts;
            Config.Tts.PocketVoice = "alba";
            Tokenizer = new PocketTtsTokenizer(encoder ?? WordEncoder);
            Tts = new PocketTextToSpeech(
                Config,
                Manager,
                Logger,
                Runner,
                Tokenizer,
                voiceStateLoader: null,
                clockSeconds: clockSeconds);
        }

        public TempDirectory Temp { get; } = new();

        public FakePocketTtsModelManager Manager { get; } = new();

        public FakePocketTtsSessionRunner Runner { get; } = new();

        public TestListLogger Logger { get; } = new();

        public AppConfig Config { get; } = new();

        public PocketTtsTokenizer Tokenizer { get; }

        public PocketTextToSpeech Tts { get; }

        public void Dispose()
        {
            Tts.Dispose();
            Temp.Dispose();
        }
    }
}

internal sealed class FakePocketTtsSessionRunner : IPocketTtsSessionRunner
{
    private int _stepIndex;

    public CancellationToken CurrentStepToken { get; private set; }

    public bool IsReady { get; set; } = true;

    public string ActiveVoice { get; private set; } = string.Empty;

    public List<PocketTtsModelPaths> LoadedPaths { get; } = [];

    public List<string> VoicesSet { get; } = [];

    public List<IReadOnlyList<int>> TokenChunks { get; } = [];

    public List<float[]> Sequences { get; } = [];

    public List<int> DecodeFrameCounts { get; } = [];

    public Func<int, float>? EosLogitProvider { get; set; }

    public Func<int, float[]>? LatentProvider { get; set; }

    public Action<int>? OnStep { get; set; }

    public Action<int>? OnDecode { get; set; }

    public int DisposeCount { get; private set; }

    public void Load(PocketTtsModelPaths paths) => LoadedPaths.Add(paths);

    public void SetVoiceState(PocketVoiceState voiceState)
    {
        VoicesSet.Add(voiceState.VoiceId);
        ActiveVoice = voiceState.VoiceId;
    }

    public void BeginTextChunk(IReadOnlyList<int> tokenIds, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        TokenChunks.Add(tokenIds.ToArray());
        _stepIndex = 0;
    }

    public PocketTtsFrameOutput StepFrame(
        ReadOnlyMemory<float> sequence,
        CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        CurrentStepToken = cancellationToken;
        int step = _stepIndex++;
        Sequences.Add(sequence.ToArray());
        OnStep?.Invoke(step);
        float eos = EosLogitProvider?.Invoke(step) ?? -10f;
        float[] latent = LatentProvider?.Invoke(step)
            ?? Enumerable.Repeat((float)(step + 1), PocketTextToSpeech.LatentDimension).ToArray();
        return new PocketTtsFrameOutput(
            new float[PocketTextToSpeech.ConditioningDimension],
            eos,
            latent);
    }

    public float[] DecodeLatents(
        IReadOnlyList<float[]> latents,
        CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        DecodeFrameCounts.Add(latents.Count);
        OnDecode?.Invoke(DecodeFrameCounts.Count - 1);
        return new float[latents.Count * PocketTextToSpeech.SamplesPerFrame];
    }

    public void Dispose() => DisposeCount++;
}
