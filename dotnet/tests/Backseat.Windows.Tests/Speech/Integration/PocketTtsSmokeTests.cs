using System.Diagnostics;
using Backseat.Core.Contracts;
using Backseat.Speech.PocketTts;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;
using Xunit.Abstractions;

namespace Backseat.Windows.Tests.Speech.Integration;

[Trait("Category", "Integration")]
public sealed class PocketTtsSmokeTests
{
    private const string SmokeText = "Backseat ready. Voice check complete.";

    private readonly ITestOutputHelper _output;

    public PocketTtsSmokeTests(ITestOutputHelper output)
    {
        _output = output;
    }

    [Fact]
    public void PocketTts_real_models_synthesize_24k_non_silent_finite_pcm()
    {
        var config = new AppConfig();
        config.Tts.Engine = TtsEngineCatalog.PocketTts;
        config.Tts.PocketVoice = TtsEngineCatalog.DefaultPocketVoice;
        var store = new PocketTtsModelStore();
        using var tts = new PocketTextToSpeech(config, store, NullLogger.Instance);

        var warmupWatch = Stopwatch.StartNew();
        tts.Warmup();
        warmupWatch.Stop();
        _output.WriteLine($"Warmup completed in {warmupWatch.Elapsed.TotalSeconds:F2} s.");

        Assert.True(tts.IsReady);
        Assert.Equal("cpu", tts.ConfiguredDevice);
        Assert.Equal("cpu", tts.ActiveDevice);

        var chunks = new List<SpeechPcm>();
        var synthWatch = Stopwatch.StartNew();
        double? firstChunkSeconds = null;
        tts.SynthesizeStream(
            SmokeText,
            TtsEngineCatalog.DefaultPocketVoice,
            1.0,
            chunk =>
            {
                if (firstChunkSeconds is null)
                {
                    firstChunkSeconds = synthWatch.Elapsed.TotalSeconds;
                }

                chunks.Add(chunk);
            },
            CancellationToken.None);
        synthWatch.Stop();

        Assert.NotEmpty(chunks);
        Assert.NotNull(firstChunkSeconds);
        Assert.All(chunks, chunk => Assert.Equal(PocketTextToSpeech.SampleRate, chunk.SampleRate));
        float[] samples = chunks.SelectMany(static chunk => chunk.Samples).ToArray();
        Assert.NotEmpty(samples);
        Assert.All(samples, sample => Assert.True(float.IsFinite(sample)));
        Assert.Contains(samples, sample => MathF.Abs(sample) > 1e-4f);
        Assert.True(
            firstChunkSeconds < 5.0,
            $"First audio chunk took {firstChunkSeconds:F3} s.");
        _output.WriteLine(
            $"Synthesized {samples.Length} samples in {synthWatch.Elapsed.TotalSeconds:F2} s; first chunk at {firstChunkSeconds:F3} s.");
    }

    [Fact]
    public void PocketTts_real_models_cancel_cleanly_mid_stream()
    {
        var config = new AppConfig();
        config.Tts.Engine = TtsEngineCatalog.PocketTts;
        config.Tts.PocketVoice = TtsEngineCatalog.DefaultPocketVoice;
        var store = new PocketTtsModelStore();
        using var tts = new PocketTextToSpeech(config, store, NullLogger.Instance);
        tts.Warmup();

        string longText = string.Concat(
            Enumerable.Repeat(
                "Path of Exile two boss mechanics require steady movement and careful timing. ",
                5));
        using var cts = new CancellationTokenSource();
        var watch = Stopwatch.StartNew();
        double? cancelRequestedMs = null;
        int chunksEmitted = 0;

        Assert.ThrowsAny<OperationCanceledException>(
            () => tts.SynthesizeStream(
                longText,
                TtsEngineCatalog.DefaultPocketVoice,
                1.0,
                _ =>
                {
                    chunksEmitted++;
                    if (cancelRequestedMs is null)
                    {
                        cancelRequestedMs = watch.Elapsed.TotalMilliseconds;
                        cts.Cancel();
                    }
                },
                cts.Token));

        Assert.NotNull(cancelRequestedMs);
        Assert.True(chunksEmitted >= 1);
        double cancellationLatencyMs = watch.Elapsed.TotalMilliseconds - cancelRequestedMs!.Value;
        _output.WriteLine($"Cancellation completed in {cancellationLatencyMs:F1} ms after {chunksEmitted} chunk(s).");
        Assert.True(
            cancellationLatencyMs < 500.0,
            $"Cancellation took {cancellationLatencyMs:F1} ms.");
    }
}
