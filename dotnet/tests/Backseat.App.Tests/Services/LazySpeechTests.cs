using System.Diagnostics;
using Backseat.App.Services;
using Backseat.Core.Contracts;
using Xunit;

namespace Backseat.App.Tests.Services;

public sealed class LazySpeechTests
{
    [Fact]
    public async Task LazySpeechToText_dispose_does_not_block_on_factory_and_disposes_created_engine()
    {
        var started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var release = new ManualResetEventSlim(false);
        var engine = new BlockingSpeechToText();
        CancellationToken observedToken = default;
        var lazy = new AppHost.LazySpeechToText(
            token =>
            {
                observedToken = token;
                started.TrySetResult();
                release.Wait();
                return engine;
            },
            "whisper",
            "cuda");

        Task warmup = Task.Run(() => lazy.Warmup());
        await started.Task.WaitAsync(TimeSpan.FromSeconds(5));

        Stopwatch stopwatch = Stopwatch.StartNew();
        lazy.Dispose();
        stopwatch.Stop();

        Assert.True(stopwatch.Elapsed < TimeSpan.FromMilliseconds(500), $"Dispose blocked for {stopwatch.ElapsedMilliseconds} ms.");
        Assert.True(observedToken.IsCancellationRequested);
        Assert.Equal(0, engine.DisposeCalls);

        release.Set();
        await Assert.ThrowsAsync<ObjectDisposedException>(() => warmup.WaitAsync(TimeSpan.FromSeconds(5)));
        Assert.Equal(1, engine.DisposeCalls);
    }

    [Fact]
    public async Task LazyTextToSpeech_dispose_does_not_block_on_factory_and_disposes_created_engine()
    {
        var started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var release = new ManualResetEventSlim(false);
        var engine = new BlockingTextToSpeech();
        CancellationToken observedToken = default;
        var lazy = new AppHost.LazyTextToSpeech(
            token =>
            {
                observedToken = token;
                started.TrySetResult();
                release.Wait();
                return engine;
            },
            "af_heart",
            "cuda");

        Task warmup = Task.Run(() => lazy.Warmup());
        await started.Task.WaitAsync(TimeSpan.FromSeconds(5));

        Stopwatch stopwatch = Stopwatch.StartNew();
        lazy.Dispose();
        stopwatch.Stop();

        Assert.True(stopwatch.Elapsed < TimeSpan.FromMilliseconds(500), $"Dispose blocked for {stopwatch.ElapsedMilliseconds} ms.");
        Assert.True(observedToken.IsCancellationRequested);
        Assert.Equal(0, engine.DisposeCalls);

        release.Set();
        await Assert.ThrowsAsync<ObjectDisposedException>(() => warmup.WaitAsync(TimeSpan.FromSeconds(5)));
        Assert.Equal(1, engine.DisposeCalls);
    }

    private sealed class BlockingSpeechToText : ISpeechToText, IDisposable
    {
        public string ModelName => "whisper";

        public string ConfiguredDevice => "cuda";

        public string ActiveDevice => "cuda";

        public int DisposeCalls { get; private set; }

        public void Warmup()
        {
        }

        public string Transcribe(float[] audio16kMono, string initialPrompt) => string.Empty;

        public void Dispose() => DisposeCalls++;
    }

    [Fact]
    public void LazyTextToSpeech_IsReady_and_ListVoices_do_not_force_inner_creation()
    {
        var inner = new RecordingTextToSpeech
        {
            IsReady = true,
            Voices = [new VoiceOption("af_heart", "af_heart (Heart, US Female)")],
        };
        int factoryCalls = 0;
        using var lazy = new AppHost.LazyTextToSpeech(
            _ =>
            {
                factoryCalls++;
                return inner;
            },
            "af_heart",
            "cuda");

        Assert.False(lazy.IsReady);
        Assert.Empty(lazy.ListVoices());
        Assert.Equal(0, factoryCalls);

        lazy.Warmup();

        Assert.Equal(1, factoryCalls);
        Assert.True(lazy.IsReady);
        Assert.Equal(inner.Voices, lazy.ListVoices());
        Assert.Equal(1, factoryCalls);
    }

    [Fact]
    public void LazyTextToSpeech_reads_live_voice_provider_and_forwards_SynthesizeWith()
    {
        string configuredVoice = "af_heart";
        var inner = new RecordingTextToSpeech { Voice = "inner_voice" };
        int factoryCalls = 0;
        using var lazy = new AppHost.LazyTextToSpeech(
            _ =>
            {
                factoryCalls++;
                return inner;
            },
            configuredVoice,
            "cuda",
            voiceProvider: () => configuredVoice);

        Assert.Equal("af_heart", lazy.Voice);
        configuredVoice = "af_bella";
        Assert.Equal("af_bella", lazy.Voice);
        Assert.Equal(0, factoryCalls);

        SpeechPcm pcm = lazy.SynthesizeWith("hello", "am_adam", 1.35);

        Assert.Equal(1, factoryCalls);
        Assert.Equal("hello", inner.LastText);
        Assert.Equal("am_adam", inner.LastVoice);
        Assert.Equal(1.35, inner.LastSpeed);
        Assert.Same(inner.LastPcm, pcm);
        Assert.Equal("inner_voice", lazy.Voice);
    }

    private sealed class BlockingTextToSpeech : ITextToSpeech, IDisposable
    {
        public string Voice => "af_heart";

        public string ConfiguredDevice => "cuda";

        public string ActiveDevice => "cuda";

        public int DisposeCalls { get; private set; }

        public void Warmup()
        {
        }

        public SpeechPcm Synthesize(string text) => new([0.1f], 24000);

        public void Dispose() => DisposeCalls++;
    }

    private sealed class RecordingTextToSpeech : ITextToSpeech
    {
        public string Voice { get; set; } = "af_heart";

        public string ConfiguredDevice => "cuda";

        public string ActiveDevice => "cuda";

        public bool IsReady { get; set; }

        public IReadOnlyList<VoiceOption> Voices { get; set; } = [];

        public string LastText { get; private set; } = string.Empty;

        public string LastVoice { get; private set; } = string.Empty;

        public double LastSpeed { get; private set; }

        public SpeechPcm LastPcm { get; private set; } = new([0.2f], 24000);

        public void Warmup()
        {
        }

        public SpeechPcm Synthesize(string text) => new([0.1f], 24000);

        public IReadOnlyList<VoiceOption> ListVoices() => Voices;

        public SpeechPcm SynthesizeWith(string text, string voice, double speed)
        {
            LastText = text;
            LastVoice = voice;
            LastSpeed = speed;
            return LastPcm;
        }
    }
}
