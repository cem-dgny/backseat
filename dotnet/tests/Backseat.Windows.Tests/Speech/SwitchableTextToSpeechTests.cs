using System.Diagnostics;
using System.Reflection;
using Backseat.Core.Contracts;
using Backseat.Speech.PocketTts;
using Backseat.Speech.Supertonic;
using Backseat.Windows.Tests.Audio;
using Microsoft.Extensions.Logging;
using Xunit;

namespace Backseat.Windows.Tests.Speech;

public sealed class SwitchableTextToSpeechTests
{
    private static readonly TimeSpan SlowCiTimeout = TimeSpan.FromSeconds(15);
    private static readonly FieldInfo DisposeRequestedField = typeof(SwitchableTextToSpeech).GetField(
        "_disposeRequested",
        BindingFlags.Instance | BindingFlags.NonPublic)!;

    [Fact]
    public void Defaults_to_kokoro_and_routes_all_members()
    {
        var config = new AppConfig();
        config.Tts.Device = "cpu";
        config.Tts.Voice = "af_heart";
        config.Tts.Speed = 1.08;
        var kokoro = new FakeTextToSpeech
        {
            Voices = [new VoiceOption("af_heart", "af_heart (Heart, US Female)")],
            Result = new SpeechPcm([1f, 2f], 24000),
        };
        var pocket = new FakeStreamingTextToSpeech();
        int kokoroCreated = 0;
        int pocketCreated = 0;
        using var switchable = new SwitchableTextToSpeech(
            config,
            kokoroFactory: () =>
            {
                kokoroCreated++;
                return kokoro;
            },
            pocketFactory: () =>
            {
                pocketCreated++;
                return pocket;
            },
            isKokoroModelDownloaded: () => false);

        Assert.Equal(TtsEngineCatalog.Kokoro, switchable.ActiveEngineKey);
        Assert.Equal("af_heart", switchable.Voice);
        Assert.Equal("cpu", switchable.ConfiguredDevice);
        Assert.Equal("cpu", switchable.ActiveDevice);
        Assert.False(switchable.IsReady);
        Assert.Equal(0, kokoroCreated);

        var progress = new ProgressRecorder();
        switchable.Warmup(progress);
        Assert.True(switchable.IsReady);
        Assert.Equal(1, kokoroCreated);
        Assert.Equal(0, pocketCreated);
        Assert.Same(progress, Assert.Single(kokoro.WarmupCalls));

        SpeechPcm synthesized = switchable.Synthesize("Hello.");
        Assert.Equal([1f, 2f], synthesized.Samples);
        Assert.Equal(("Hello.", "af_heart", 1.08), kokoro.SynthesizeWithCalls[^1]);

        SpeechPcm explicitResult = switchable.SynthesizeWith("Explicit.", "af_bella", 1.5);
        Assert.Equal([1f, 2f], explicitResult.Samples);
        Assert.Equal(("Explicit.", "af_bella", 1.5), kokoro.SynthesizeWithCalls[^1]);

        Assert.Equal(kokoro.Voices, switchable.ListVoices());

        var chunks = new List<SpeechPcm>();
        switchable.SynthesizeStream(
            "Stream.",
            "af_heart",
            1.0,
            chunks.Add,
            CancellationToken.None);
        Assert.Equal([1f, 2f], Assert.Single(chunks).Samples);
        Assert.Equal(("Stream.", "af_heart", 1.0), kokoro.SynthesizeWithCalls[^1]);
        Assert.Equal(0, pocketCreated);
    }

    [Fact]
    public void Configured_and_active_devices_report_cpu_for_pocket_and_config_for_kokoro()
    {
        var config = new AppConfig();
        config.Tts.Engine = TtsEngineCatalog.PocketTts;
        config.Tts.Device = "cuda";
        using var switchable = new SwitchableTextToSpeech(
            config,
            pocketFactory: () => new FakeStreamingTextToSpeech(),
            isKokoroModelDownloaded: () => false);

        Assert.Equal("cpu", switchable.ConfiguredDevice);
        Assert.Equal("cpu", switchable.ActiveDevice);

        config.Tts.Engine = TtsEngineCatalog.Kokoro;
        Assert.Equal("cuda", switchable.ConfiguredDevice);
        Assert.Equal("cpu", switchable.ActiveDevice);
    }

    [Fact]
    public async Task SwitchEngineAsync_routes_to_pocket_disposes_kokoro_and_switches_back()
    {
        var config = new AppConfig();
        config.Tts.Device = "cpu";
        config.Tts.Voice = "af_heart";
        config.Tts.PocketVoice = "alba";
        var kokoro1 = new FakeTextToSpeech();
        var kokoro2 = new FakeTextToSpeech();
        var pocket = new FakeStreamingTextToSpeech
        {
            Chunks = [new SpeechPcm([3f], 24000), new SpeechPcm([4f], 24000)],
        };
        int kokoroCreated = 0;
        var manager = new FakePocketTtsModelManager
        {
            Status = new PocketTtsModelStatus(
                PocketTtsDownloadState.NotDownloaded,
                false,
                0,
                0,
                0.0,
                []),
        };
        using var switchable = new SwitchableTextToSpeech(
            config,
            kokoroFactory: () =>
            {
                kokoroCreated++;
                return kokoroCreated == 1 ? kokoro1 : kokoro2;
            },
            pocketFactory: () => pocket,
            pocketModelManager: manager,
            isKokoroModelDownloaded: () => false);

        switchable.Warmup();
        Assert.Equal(1, kokoroCreated);
        Assert.True(kokoro1.IsReady);

        await switchable.SwitchEngineAsync(TtsEngineCatalog.PocketTts);

        Assert.Equal(TtsEngineCatalog.PocketTts, switchable.ActiveEngineKey);
        Assert.True(kokoro1.IsDisposed);
        Assert.Equal(1, kokoro1.DisposeCount);
        Assert.False(pocket.IsDisposed);
        Assert.Equal("alba", switchable.Voice);

        var chunks = new List<SpeechPcm>();
        switchable.SynthesizeStream("Hello.", "alba", 1.0, chunks.Add, CancellationToken.None);
        Assert.Single(pocket.StreamCalls);
        Assert.Equal(("Hello.", "alba", 1.0), pocket.StreamCalls[0]);
        Assert.Equal([3f, 4f], chunks.SelectMany(c => c.Samples).ToArray());

        switchable.Warmup();
        Assert.True(pocket.IsReady);
        Assert.Single(pocket.WarmupCalls);

        await switchable.SwitchEngineAsync(TtsEngineCatalog.Kokoro);

        Assert.Equal(TtsEngineCatalog.Kokoro, switchable.ActiveEngineKey);
        Assert.True(pocket.IsDisposed);
        Assert.Equal(1, pocket.DisposeCount);
        SpeechPcm backToKokoro = switchable.Synthesize("Back.");
        Assert.Equal(2, kokoroCreated);
        Assert.Equal(("Back.", "af_heart", 1.08), kokoro2.SynthesizeWithCalls[^1]);
        Assert.Equal([1f, 2f], backToKokoro.Samples);
    }

    [Fact]
    public void Config_engine_is_read_live_without_explicit_switch()
    {
        var config = new AppConfig();
        config.Tts.PocketVoice = "alba";
        var kokoro = new FakeTextToSpeech { Result = new SpeechPcm([9f], 24000) };
        var pocket = new FakeStreamingTextToSpeech { Chunks = [new SpeechPcm([8f], 24000)] };
        using var switchable = new SwitchableTextToSpeech(
            config,
            kokoroFactory: () => kokoro,
            pocketFactory: () => pocket,
            isKokoroModelDownloaded: () => false);

        Assert.Equal(TtsEngineCatalog.Kokoro, switchable.ActiveEngineKey);
        config.Tts.Engine = TtsEngineCatalog.PocketTts;
        Assert.Equal(TtsEngineCatalog.PocketTts, switchable.ActiveEngineKey);
        Assert.Equal("alba", switchable.Voice);
        config.Tts.PocketVoice = "marius";
        Assert.Equal("marius", switchable.Voice);

        var chunks = new List<SpeechPcm>();
        switchable.SynthesizeStream("Stream.", "marius", 1.0, chunks.Add, CancellationToken.None);
        Assert.Equal([8f], chunks.SelectMany(c => c.Samples).ToArray());
        Assert.Single(pocket.StreamCalls);
        Assert.Empty(kokoro.SynthesizeWithCalls);

        config.Tts.Engine = TtsEngineCatalog.Kokoro;
        Assert.Equal(TtsEngineCatalog.Kokoro, switchable.ActiveEngineKey);
        SpeechPcm result = switchable.Synthesize("Back.");
        Assert.Equal([9f], result.Samples);
        Assert.Single(kokoro.SynthesizeWithCalls);
    }

    [Fact]
    public async Task SwitchEngineAsync_starts_background_warmup_only_when_pocket_model_is_downloaded()
    {
        var config = new AppConfig();
        var pocketReady = new FakeStreamingTextToSpeech();
        var readyManager = new FakePocketTtsModelManager
        {
            Status = new PocketTtsModelStatus(
                PocketTtsDownloadState.Ready,
                true,
                0,
                0,
                1.0,
                ["alba"]),
        };
        using var readySwitchable = new SwitchableTextToSpeech(
            config,
            pocketFactory: () => pocketReady,
            pocketModelManager: readyManager,
            isKokoroModelDownloaded: () => false);

        await readySwitchable.SwitchEngineAsync(TtsEngineCatalog.PocketTts);

        await WaitUntilAsync(() => pocketReady.WarmupCalls.Count == 1);
        Assert.True(pocketReady.IsReady);

        var config2 = new AppConfig();
        var pocketMissing = new FakeStreamingTextToSpeech();
        var missingManager = new FakePocketTtsModelManager
        {
            Status = new PocketTtsModelStatus(
                PocketTtsDownloadState.NotDownloaded,
                false,
                0,
                0,
                0.0,
                []),
        };
        using var missingSwitchable = new SwitchableTextToSpeech(
            config2,
            pocketFactory: () => pocketMissing,
            pocketModelManager: missingManager,
            isKokoroModelDownloaded: () => false);
        int scheduledWork = 0;
        missingSwitchable.BackgroundWorkScheduler = _ => Interlocked.Increment(ref scheduledWork);

        await missingSwitchable.SwitchEngineAsync(TtsEngineCatalog.PocketTts);

        Assert.Equal(0, Volatile.Read(ref scheduledWork));
        Assert.Empty(pocketMissing.WarmupCalls);
        Assert.False(pocketMissing.IsDisposed);
    }

    [Fact]
    public async Task SwitchEngineAsync_starts_background_warmup_for_kokoro_when_model_is_downloaded()
    {
        var config = new AppConfig();
        config.Tts.Engine = TtsEngineCatalog.PocketTts;
        var pocket = new FakeStreamingTextToSpeech();
        var kokoro = new FakeTextToSpeech();
        using var switchable = new SwitchableTextToSpeech(
            config,
            kokoroFactory: () => kokoro,
            pocketFactory: () => pocket,
            isKokoroModelDownloaded: () => true);

        await switchable.SwitchEngineAsync(TtsEngineCatalog.Kokoro);

        await WaitUntilAsync(() => kokoro.WarmupCalls.Count == 1);
        Assert.True(kokoro.IsReady);
        Assert.Equal(TtsEngineCatalog.Kokoro, switchable.ActiveEngineKey);
    }

    [Fact]
    public void Missing_model_failures_are_isolated_with_single_warning()
    {
        var config = new AppConfig();
        config.Tts.Engine = TtsEngineCatalog.PocketTts;
        var logger = new TestListLogger();
        using var switchable = new SwitchableTextToSpeech(
            config,
            kokoroFactory: () => throw new InvalidOperationException("Kokoro should not load."),
            pocketFactory: () => throw new FileNotFoundException("Pocket models missing."),
            logger: logger,
            isKokoroModelDownloaded: () => false);

        SpeechPcm first = switchable.Synthesize("Hello.");
        SpeechPcm second = switchable.SynthesizeWith("Again.", "alba", 1.0);

        Assert.Equal(24000, first.SampleRate);
        Assert.Empty(first.Samples);
        Assert.Equal(24000, second.SampleRate);
        Assert.Empty(second.Samples);

        int callbacks = 0;
        switchable.SynthesizeStream(
            "Hello.",
            "alba",
            1.0,
            _ => callbacks++,
            CancellationToken.None);
        Assert.Equal(0, callbacks);
        SpeechPcm preview = switchable.SynthesizeWithEngine(
            TtsEngineCatalog.PocketTts,
            "Preview.",
            "marius",
            1.25,
            CancellationToken.None);
        Assert.Empty(preview.Samples);

        int warnings = logger.Entries.Count(entry =>
            entry.Level == LogLevel.Warning
            && entry.Message.Contains("failed during", StringComparison.OrdinalIgnoreCase));
        Assert.Equal(1, warnings);
    }

    [Fact]
    public void Streaming_engine_failure_is_isolated_and_recovers_after_success()
    {
        var config = new AppConfig();
        config.Tts.Engine = TtsEngineCatalog.PocketTts;
        var logger = new TestListLogger();
        var pocket = new FakeStreamingTextToSpeech
        {
            Chunks = [new SpeechPcm([5f], 24000)],
            SynthesizeException = new InvalidOperationException("decode failed"),
        };
        using var switchable = new SwitchableTextToSpeech(
            config,
            pocketFactory: () => pocket,
            logger: logger,
            isKokoroModelDownloaded: () => false);

        Assert.Empty(switchable.SynthesizeWith("Hello.", "alba", 1.0).Samples);
        int callbacks = 0;
        switchable.SynthesizeStream("Hello.", "alba", 1.0, _ => callbacks++, CancellationToken.None);
        Assert.Equal(0, callbacks);
        Assert.Equal(1, WarningCount(logger));

        pocket.SynthesizeException = null;
        Assert.Equal([5f], switchable.SynthesizeWith("Hello.", "alba", 1.0).Samples);
        Assert.Equal(1, WarningCount(logger));

        pocket.SynthesizeException = new InvalidOperationException("decode failed");
        Assert.Empty(switchable.SynthesizeWith("Hello.", "alba", 1.0).Samples);
        Assert.Equal(2, WarningCount(logger));
    }

    [Fact]
    public void SynthesizeWithEngine_uses_requested_engine_without_switching()
    {
        var config = new AppConfig();
        config.Tts.Engine = TtsEngineCatalog.Kokoro;
        var kokoro = new FakeTextToSpeech { Result = new SpeechPcm([7f], 24000) };
        var pocket = new FakeStreamingTextToSpeech
        {
            Chunks = [new SpeechPcm([3f], 24000), new SpeechPcm([4f], 24000)],
        };
        using var switchable = new SwitchableTextToSpeech(
            config,
            kokoroFactory: () => kokoro,
            pocketFactory: () => pocket,
            isKokoroModelDownloaded: () => false);

        SpeechPcm pocketPreview = switchable.SynthesizeWithEngine(
            TtsEngineCatalog.PocketTts,
            "Preview.",
            "marius",
            1.5,
            CancellationToken.None);

        Assert.Equal([3f, 4f], pocketPreview.Samples);
        Assert.Equal(24000, pocketPreview.SampleRate);
        Assert.Equal(("Preview.", "marius", 1.5), Assert.Single(pocket.StreamCalls));
        Assert.Equal(TtsEngineCatalog.Kokoro, switchable.ActiveEngineKey);
        Assert.Empty(kokoro.SynthesizeWithCalls);

        SpeechPcm kokoroPreview = switchable.SynthesizeWithEngine(
            TtsEngineCatalog.Kokoro,
            "Kokoro preview.",
            "af_bella",
            1.25,
            CancellationToken.None);

        Assert.Equal([7f], kokoroPreview.Samples);
        Assert.Equal(("Kokoro preview.", "af_bella", 1.25), Assert.Single(kokoro.SynthesizeWithCalls));
        Assert.Equal(TtsEngineCatalog.Kokoro, switchable.ActiveEngineKey);
        Assert.False(pocket.IsDisposed);
    }

    [Fact]
    public async Task Invalid_engine_key_throws_argument_exception()
    {
        var config = new AppConfig();
        using var switchable = new SwitchableTextToSpeech(
            config,
            kokoroFactory: () => new FakeTextToSpeech(),
            pocketFactory: () => new FakeStreamingTextToSpeech(),
            isKokoroModelDownloaded: () => false);

        Assert.Throws<ArgumentException>(
            () => switchable.SynthesizeWithEngine(
                "unknown_engine",
                "Hello.",
                "af_heart",
                1.0,
                CancellationToken.None));
        await Assert.ThrowsAsync<ArgumentException>(
            () => switchable.SwitchEngineAsync("unknown_engine"));
        await Assert.ThrowsAsync<ArgumentException>(
            () => switchable.SwitchEngineAsync(""));
    }

    [Fact]
    public void Warmup_propagates_missing_model_errors()
    {
        var config = new AppConfig();
        config.Tts.Engine = TtsEngineCatalog.PocketTts;
        using var switchable = new SwitchableTextToSpeech(
            config,
            pocketFactory: () => throw new FileNotFoundException("Pocket models missing."),
            isKokoroModelDownloaded: () => false);

        Assert.Throws<FileNotFoundException>(() => switchable.Warmup());
    }

    [Fact]
    public async Task SwitchEngineAsync_waits_for_active_synthesis_before_disposing()
    {
        var config = new AppConfig();
        config.Tts.Engine = TtsEngineCatalog.PocketTts;
        var pocket = new FakeStreamingTextToSpeech
        {
            StreamStarted = new ManualResetEventSlim(),
            StreamRelease = new ManualResetEventSlim(),
        };
        var kokoro = new FakeTextToSpeech();
        using var switchable = new SwitchableTextToSpeech(
            config,
            kokoroFactory: () => kokoro,
            pocketFactory: () => pocket,
            isKokoroModelDownloaded: () => false);

        Task synthesis = Task.Run(
            () => switchable.SynthesizeStream(
                "Hello.",
                "alba",
                1.0,
                _ => { },
                CancellationToken.None));
        try
        {
            Assert.True(await Task.Run(() => pocket.StreamStarted!.Wait(TimeSpan.FromSeconds(2))));

            // The gate is held by the active synthesis, so the switch parks at the gate.
            Task switchTask = switchable.SwitchEngineAsync(TtsEngineCatalog.Kokoro);
            Assert.False(switchTask.IsCompleted);
            Assert.False(pocket.IsDisposed);

            pocket.StreamRelease!.Set();
            await synthesis.WaitAsync(SlowCiTimeout);
            await switchTask.WaitAsync(SlowCiTimeout);

            Assert.True(pocket.IsDisposed);
            Assert.Equal(1, pocket.DisposeCount);
            Assert.Equal(TtsEngineCatalog.Kokoro, switchable.ActiveEngineKey);
            Assert.Equal(["stream:start", "stream:end", "dispose"], pocket.CallOrder);
        }
        finally
        {
            pocket.StreamRelease!.Set();
        }
    }

    [Fact]
    public void Configured_and_active_devices_report_cpu_for_supertonic()
    {
        var config = new AppConfig();
        config.Tts.Engine = TtsEngineCatalog.Supertonic;
        config.Tts.Device = "cuda";
        config.Tts.SupertonicVoice = "m1";
        using var switchable = new SwitchableTextToSpeech(
            config,
            supertonicFactory: () => new FakeStreamingTextToSpeech { Voice = "M1" },
            isKokoroModelDownloaded: () => false);

        Assert.Equal(TtsEngineCatalog.Supertonic, switchable.ActiveEngineKey);
        Assert.Equal("cpu", switchable.ConfiguredDevice);
        Assert.Equal("cpu", switchable.ActiveDevice);
        Assert.Equal("M1", switchable.Voice);

        config.Tts.SupertonicVoice = " f3 ";
        Assert.Equal("F3", switchable.Voice);

        config.Tts.Engine = TtsEngineCatalog.Kokoro;
        Assert.Equal("cuda", switchable.ConfiguredDevice);
        Assert.Equal("cpu", switchable.ActiveDevice);
    }

    [Fact]
    public void Routes_supertonic_warmup_synthesis_stream_and_voices()
    {
        var config = new AppConfig();
        config.Tts.Engine = TtsEngineCatalog.Supertonic;
        config.Tts.Speed = 1.25;
        config.Tts.SupertonicVoice = "F2";
        var supertonic = new FakeStreamingTextToSpeech
        {
            Voice = "F2",
            Voices = SupertonicVoiceCatalog.Options,
            Chunks = [new SpeechPcm([0.1f], 44100), new SpeechPcm([0.2f], 44100)],
        };
        int created = 0;
        using var switchable = new SwitchableTextToSpeech(
            config,
            kokoroFactory: () => throw new InvalidOperationException("Kokoro should not load."),
            pocketFactory: () => throw new InvalidOperationException("Pocket should not load."),
            supertonicFactory: () =>
            {
                created++;
                return supertonic;
            },
            isKokoroModelDownloaded: () => false);

        Assert.Equal(TtsEngineCatalog.Supertonic, switchable.ActiveEngineKey);
        Assert.Equal("F2", switchable.Voice);
        Assert.Equal("cpu", switchable.ConfiguredDevice);
        Assert.Equal("cpu", switchable.ActiveDevice);
        Assert.False(switchable.IsReady);
        Assert.Equal(0, created);

        switchable.Warmup();
        Assert.True(switchable.IsReady);
        Assert.Equal(1, created);
        Assert.Single(supertonic.WarmupCalls);
        Assert.Equal(SupertonicVoiceCatalog.Options, switchable.ListVoices());

        SpeechPcm pcm = switchable.Synthesize("Hello.");
        Assert.Equal([0.1f], pcm.Samples);
        Assert.Equal(44100, pcm.SampleRate);
        Assert.Equal(("Hello.", "F2", 1.25), supertonic.SynthesizeWithCalls[^1]);

        var chunks = new List<SpeechPcm>();
        switchable.SynthesizeStream("Stream.", "m1", 0.8, chunks.Add, CancellationToken.None);
        Assert.Equal(("Stream.", "m1", 0.8), Assert.Single(supertonic.StreamCalls));
        Assert.Equal([0.1f, 0.2f], chunks.SelectMany(chunk => chunk.Samples).ToArray());
        Assert.All(chunks, chunk => Assert.Equal(44100, chunk.SampleRate));
    }

    [Fact]
    public void SynthesizeWithEngine_returns_44100_preview_for_supertonic_without_switching()
    {
        var config = new AppConfig();
        config.Tts.Engine = TtsEngineCatalog.Kokoro;
        var kokoro = new FakeTextToSpeech { Result = new SpeechPcm([7f], 24000) };
        var supertonic = new FakeStreamingTextToSpeech
        {
            Chunks = [new SpeechPcm([0.3f], 44100), new SpeechPcm([0.4f], 44100)],
        };
        using var switchable = new SwitchableTextToSpeech(
            config,
            kokoroFactory: () => kokoro,
            supertonicFactory: () => supertonic,
            isKokoroModelDownloaded: () => false);

        SpeechPcm preview = switchable.SynthesizeWithEngine(
            TtsEngineCatalog.Supertonic,
            "Preview.",
            "F1",
            1.1,
            CancellationToken.None);

        Assert.Equal([0.3f, 0.4f], preview.Samples);
        Assert.Equal(44100, preview.SampleRate);
        Assert.Equal(("Preview.", "F1", 1.1), Assert.Single(supertonic.StreamCalls));
        Assert.Equal(TtsEngineCatalog.Kokoro, switchable.ActiveEngineKey);
        Assert.Empty(kokoro.SynthesizeWithCalls);
        Assert.False(supertonic.IsDisposed);

        using var emptySwitchable = new SwitchableTextToSpeech(
            config,
            kokoroFactory: () => kokoro,
            supertonicFactory: () => new FakeStreamingTextToSpeech { Chunks = [] },
            isKokoroModelDownloaded: () => false);
        SpeechPcm emptyPreview = emptySwitchable.SynthesizeWithEngine(
            TtsEngineCatalog.Supertonic,
            "Preview.",
            "F1",
            1.0,
            CancellationToken.None);

        Assert.Empty(emptyPreview.Samples);
        Assert.Equal(44100, emptyPreview.SampleRate);
    }

    [Fact]
    public async Task SwitchEngineAsync_switches_kokoro_pocket_supertonic_and_disposes_previous()
    {
        var config = new AppConfig();
        var kokoro1 = new FakeTextToSpeech();
        var kokoro2 = new FakeTextToSpeech();
        int kokoroCreated = 0;
        var pocket = new FakeStreamingTextToSpeech
        {
            Chunks = [new SpeechPcm([3f], 24000)],
        };
        var supertonic = new FakeStreamingTextToSpeech
        {
            Voice = "F1",
            Voices = SupertonicVoiceCatalog.Options,
            Chunks = [new SpeechPcm([0.6f], 44100)],
        };
        using var switchable = new SwitchableTextToSpeech(
            config,
            kokoroFactory: () =>
            {
                kokoroCreated++;
                return kokoroCreated == 1 ? kokoro1 : kokoro2;
            },
            pocketFactory: () => pocket,
            supertonicFactory: () => supertonic,
            isKokoroModelDownloaded: () => false);

        switchable.Warmup();
        Assert.True(kokoro1.IsReady);

        await switchable.SwitchEngineAsync(TtsEngineCatalog.PocketTts);

        Assert.Equal(TtsEngineCatalog.PocketTts, switchable.ActiveEngineKey);
        Assert.True(kokoro1.IsDisposed);
        Assert.Equal(1, kokoro1.DisposeCount);
        switchable.SynthesizeStream("Pocket.", "alba", 1.0, _ => { }, CancellationToken.None);

        await switchable.SwitchEngineAsync(TtsEngineCatalog.Supertonic);

        Assert.Equal(TtsEngineCatalog.Supertonic, switchable.ActiveEngineKey);
        Assert.True(pocket.IsDisposed);
        Assert.Equal(1, pocket.DisposeCount);
        Assert.Equal("F1", switchable.Voice);
        Assert.Equal("cpu", switchable.ConfiguredDevice);
        SpeechPcm superPcm = switchable.Synthesize("Super.");
        Assert.Equal([0.6f], superPcm.Samples);
        Assert.Equal(44100, superPcm.SampleRate);

        await switchable.SwitchEngineAsync(TtsEngineCatalog.Supertonic);
        Assert.False(supertonic.IsDisposed);
        Assert.Equal(0, supertonic.DisposeCount);

        await switchable.SwitchEngineAsync(TtsEngineCatalog.Kokoro);

        Assert.Equal(TtsEngineCatalog.Kokoro, switchable.ActiveEngineKey);
        Assert.True(supertonic.IsDisposed);
        Assert.Equal(1, supertonic.DisposeCount);
        SpeechPcm back = switchable.Synthesize("Back.");
        Assert.Equal([1f, 2f], back.Samples);
        Assert.Equal(2, kokoroCreated);
        Assert.Equal(("Back.", "af_heart", 1.08), kokoro2.SynthesizeWithCalls[^1]);
    }

    [Fact]
    public async Task SwitchEngineAsync_waits_for_active_supertonic_synthesis_before_disposing()
    {
        var config = new AppConfig();
        config.Tts.Engine = TtsEngineCatalog.Supertonic;
        var supertonic = new FakeStreamingTextToSpeech
        {
            StreamStarted = new ManualResetEventSlim(),
            StreamRelease = new ManualResetEventSlim(),
        };
        var kokoro = new FakeTextToSpeech();
        using var switchable = new SwitchableTextToSpeech(
            config,
            kokoroFactory: () => kokoro,
            supertonicFactory: () => supertonic,
            isKokoroModelDownloaded: () => false);

        Task synthesis = Task.Run(
            () => switchable.SynthesizeStream(
                "Hello.",
                "F1",
                1.0,
                _ => { },
                CancellationToken.None));
        try
        {
            Assert.True(await Task.Run(() => supertonic.StreamStarted!.Wait(TimeSpan.FromSeconds(2))));

            // The gate is held by the active synthesis, so the switch parks at the gate.
            Task switchTask = switchable.SwitchEngineAsync(TtsEngineCatalog.Kokoro);
            Assert.False(switchTask.IsCompleted);
            Assert.False(supertonic.IsDisposed);

            supertonic.StreamRelease!.Set();
            await synthesis.WaitAsync(SlowCiTimeout);
            await switchTask.WaitAsync(SlowCiTimeout);

            Assert.True(supertonic.IsDisposed);
            Assert.Equal(1, supertonic.DisposeCount);
            Assert.Equal(TtsEngineCatalog.Kokoro, switchable.ActiveEngineKey);
            Assert.Equal(["stream:start", "stream:end", "dispose"], supertonic.CallOrder);
        }
        finally
        {
            supertonic.StreamRelease!.Set();
        }
    }

    [Fact]
    public void Missing_supertonic_model_failure_is_isolated_with_single_warning()
    {
        var config = new AppConfig();
        config.Tts.Engine = TtsEngineCatalog.Supertonic;
        var logger = new TestListLogger();
        using var switchable = new SwitchableTextToSpeech(
            config,
            kokoroFactory: () => throw new InvalidOperationException("Kokoro should not load."),
            supertonicFactory: () => throw new FileNotFoundException("Supertonic models missing."),
            logger: logger,
            isKokoroModelDownloaded: () => false);

        SpeechPcm first = switchable.Synthesize("Hello.");
        SpeechPcm second = switchable.SynthesizeWith("Again.", "F1", 1.0);

        Assert.Empty(first.Samples);
        Assert.Empty(second.Samples);
        Assert.Equal(SupertonicTextToSpeech.SampleRate, first.SampleRate);

        int callbacks = 0;
        switchable.SynthesizeStream("Hello.", "F1", 1.0, _ => callbacks++, CancellationToken.None);
        Assert.Equal(0, callbacks);

        IReadOnlyList<VoiceOption> voices = switchable.ListVoices();
        Assert.Equal(SupertonicVoiceCatalog.Options, voices);
        Assert.Equal(1, WarningCount(logger));
    }

    [Fact]
    public async Task SwitchEngineAsync_warms_supertonic_only_when_model_and_voice_are_installed()
    {
        var config = new AppConfig();
        config.Tts.Engine = TtsEngineCatalog.Kokoro;
        var ready = new FakeStreamingTextToSpeech { Voices = SupertonicVoiceCatalog.Options };
        var readyManager = new FakeSupertonicModelManager
        {
            Status = new TtsEngineDownloadStatus(
                TtsEngineDownloadState.Ready,
                true,
                0,
                0,
                1.0,
                ["F1"]),
        };
        using var readySwitchable = new SwitchableTextToSpeech(
            config,
            supertonicFactory: () => ready,
            supertonicModelManager: readyManager,
            isKokoroModelDownloaded: () => false);

        await readySwitchable.SwitchEngineAsync(TtsEngineCatalog.Supertonic);
        await WaitUntilAsync(() => ready.WarmupCalls.Count == 1);
        Assert.True(ready.IsReady);

        var missing = new FakeStreamingTextToSpeech();
        var missingManager = new FakeSupertonicModelManager
        {
            Status = new TtsEngineDownloadStatus(
                TtsEngineDownloadState.Ready,
                true,
                0,
                0,
                1.0,
                []),
        };
        using var missingSwitchable = new SwitchableTextToSpeech(
            config,
            supertonicFactory: () => missing,
            supertonicModelManager: missingManager,
            isKokoroModelDownloaded: () => false);
        int scheduledWork = 0;
        missingSwitchable.BackgroundWorkScheduler = _ => Interlocked.Increment(ref scheduledWork);

        await missingSwitchable.SwitchEngineAsync(TtsEngineCatalog.Supertonic);
        Assert.Equal(0, Volatile.Read(ref scheduledWork));
        Assert.Empty(missing.WarmupCalls);
        Assert.False(missing.IsDisposed);
    }

    [Fact]
    public async Task Dispose_is_idempotent_disposes_both_engines_and_blocks_calls()
    {
        var config = new AppConfig();
        var kokoro = new FakeTextToSpeech();
        var pocket = new FakeStreamingTextToSpeech();
        var switchable = new SwitchableTextToSpeech(
            config,
            kokoroFactory: () => kokoro,
            pocketFactory: () => pocket,
            isKokoroModelDownloaded: () => false);

        _ = switchable.Synthesize("Kokoro.");
        _ = switchable.SynthesizeWithEngine(
            TtsEngineCatalog.PocketTts,
            "Pocket.",
            "alba",
            1.0,
            CancellationToken.None);

        switchable.Dispose();
        switchable.Dispose();

        Assert.Equal(1, kokoro.DisposeCount);
        Assert.Equal(1, pocket.DisposeCount);
        Assert.Throws<ObjectDisposedException>(() => switchable.Synthesize("Hello."));
        Assert.Throws<ObjectDisposedException>(
            () => switchable.SynthesizeStream("Hello.", "alba", 1.0, _ => { }, CancellationToken.None));
        Assert.Throws<ObjectDisposedException>(() => switchable.Warmup());
        await Assert.ThrowsAsync<ObjectDisposedException>(
            () => switchable.SwitchEngineAsync(TtsEngineCatalog.PocketTts));
    }

    [Fact]
    public async Task Dispose_waits_for_and_disposes_engine_in_background_warmup()
    {
        var config = new AppConfig();
        config.Tts.Engine = TtsEngineCatalog.PocketTts;
        var startGate = new ManualResetEventSlim();
        var pocket = new FakeStreamingTextToSpeech
        {
            WarmupGate = startGate,
            WarmupStarted = new ManualResetEventSlim(),
        };
        var manager = new FakePocketTtsModelManager
        {
            Status = new PocketTtsModelStatus(
                PocketTtsDownloadState.Ready,
                true,
                0,
                0,
                1.0,
                ["alba"]),
        };
        var switchable = new SwitchableTextToSpeech(
            config,
            pocketFactory: () => pocket,
            pocketModelManager: manager,
            isKokoroModelDownloaded: () => false);
        await switchable.SwitchEngineAsync(TtsEngineCatalog.PocketTts);
        Assert.True(await Task.Run(() => pocket.WarmupStarted!.Wait(TimeSpan.FromSeconds(2))));

        Task disposeTask = Task.Run(() => switchable.Dispose());
        try
        {
            Assert.True(
                SpinWait.SpinUntil(
                    () => (int)DisposeRequestedField.GetValue(switchable)! != 0,
                    SlowCiTimeout),
                "Dispose did not enter.");
            Assert.False(disposeTask.IsCompleted);
            Assert.False(pocket.IsDisposed);
        }
        finally
        {
            startGate.Set();
        }

        await disposeTask.WaitAsync(SlowCiTimeout);

        Assert.True(pocket.IsDisposed);
        Assert.Equal(1, pocket.DisposeCount);
        Assert.Throws<ObjectDisposedException>(() => switchable.Synthesize("Hello."));
    }

    [Fact]
    public async Task SwitchEngineAsync_raises_state_change_and_becomes_ready_across_all_engine_pairs()
    {
        var config = new AppConfig();
        var pocketManager = new FakePocketTtsModelManager
        {
            Status = new PocketTtsModelStatus(
                PocketTtsDownloadState.Ready,
                true,
                0,
                0,
                1.0,
                ["alba"]),
        };
        var supertonicManager = new FakeSupertonicModelManager
        {
            Status = new TtsEngineDownloadStatus(
                TtsEngineDownloadState.Ready,
                true,
                0,
                0,
                1.0,
                ["F1"]),
        };
        var zonosManager = new SwitchableFakeZonosModelManager();
        var createdByKey = new Dictionary<string, List<FakeStreamingTextToSpeech>>(StringComparer.Ordinal)
        {
            [TtsEngineCatalog.Kokoro] = [],
            [TtsEngineCatalog.PocketTts] = [],
            [TtsEngineCatalog.Supertonic] = [],
            [TtsEngineCatalog.Zonos] = [],
        };

        FakeStreamingTextToSpeech CreateEngine(string key, string voice)
        {
            var engine = new FakeStreamingTextToSpeech { Voice = voice };
            lock (createdByKey)
            {
                createdByKey[key].Add(engine);
            }

            return engine;
        }

        using var switchable = new SwitchableTextToSpeech(
            config,
            kokoroFactory: () => CreateEngine(TtsEngineCatalog.Kokoro, "af_heart"),
            pocketFactory: () => CreateEngine(TtsEngineCatalog.PocketTts, "alba"),
            supertonicFactory: () => CreateEngine(TtsEngineCatalog.Supertonic, "F1"),
            zonosFactory: () => CreateEngine(TtsEngineCatalog.Zonos, "savannah"),
            pocketModelManager: pocketManager,
            supertonicModelManager: supertonicManager,
            zonosModelManager: zonosManager,
            isKokoroModelDownloaded: () => true);
        var changes = new List<TtsEngineStateChange>();
        switchable.StateChanged += change =>
        {
            lock (changes)
            {
                changes.Add(change);
            }
        };

        string[] engines =
        [
            TtsEngineCatalog.Kokoro,
            TtsEngineCatalog.PocketTts,
            TtsEngineCatalog.Supertonic,
            TtsEngineCatalog.Zonos,
        ];

        foreach (string from in engines)
        {
            await switchable.SwitchEngineAsync(from);
            await WaitUntilAsync(() => switchable.ActiveEngineKey == from && switchable.IsReady);

            foreach (string to in engines)
            {
                if (string.Equals(from, to, StringComparison.Ordinal))
                {
                    continue;
                }

                lock (changes)
                {
                    changes.Clear();
                }

                FakeStreamingTextToSpeech? previous = createdByKey[from].LastOrDefault();
                await switchable.SwitchEngineAsync(to);

                await WaitUntilAsync(() =>
                {
                    if (switchable.ActiveEngineKey != to || !switchable.IsReady || switchable.WarmupError is not null)
                    {
                        return false;
                    }

                    lock (changes)
                    {
                        return changes.Any(change =>
                            string.Equals(change.EngineKey, to, StringComparison.Ordinal)
                            && change.IsReady
                            && change.WarmupError is null);
                    }
                });

                Assert.Equal(to, switchable.ActiveEngineKey);
                Assert.True(switchable.IsReady);
                Assert.Null(switchable.WarmupError);
                FakeStreamingTextToSpeech latest = createdByKey[to][^1];
                Assert.True(latest.IsReady);
                if (previous is not null && !string.Equals(from, TtsEngineCatalog.Zonos, StringComparison.Ordinal))
                {
                    Assert.True(previous.IsDisposed);
                }

                await switchable.SwitchEngineAsync(from);
                await WaitUntilAsync(() => switchable.ActiveEngineKey == from && switchable.IsReady);
            }
        }
    }

    [Fact]
    public async Task SwitchEngineAsync_background_warmup_failure_sets_error_and_raises_state_change()
    {
        var config = new AppConfig();
        var logger = new TestListLogger();
        var pocketManager = new FakePocketTtsModelManager
        {
            Status = new PocketTtsModelStatus(
                PocketTtsDownloadState.Ready,
                true,
                0,
                0,
                1.0,
                ["alba"]),
        };
        using var switchable = new SwitchableTextToSpeech(
            config,
            pocketFactory: () => new FakeStreamingTextToSpeech
            {
                WarmupException = new InvalidOperationException("pocket weights corrupt"),
            },
            logger: logger,
            pocketModelManager: pocketManager,
            isKokoroModelDownloaded: () => false);
        var changes = new List<TtsEngineStateChange>();
        switchable.StateChanged += change =>
        {
            lock (changes)
            {
                changes.Add(change);
            }
        };

        await switchable.SwitchEngineAsync(TtsEngineCatalog.PocketTts);

        await WaitUntilAsync(() =>
        {
            lock (changes)
            {
                return changes.Any(change =>
                    string.Equals(change.EngineKey, TtsEngineCatalog.PocketTts, StringComparison.Ordinal)
                    && !change.IsReady
                    && change.WarmupError == "pocket weights corrupt");
            }
        });

        Assert.Equal(TtsEngineCatalog.PocketTts, switchable.ActiveEngineKey);
        Assert.False(switchable.IsReady);
        Assert.Equal("pocket weights corrupt", switchable.WarmupError);
        Assert.Contains(
            logger.Entries,
            entry => entry.Level == LogLevel.Warning
                && entry.Message.Contains("Background warmup for TTS engine 'pocket_tts' failed", StringComparison.Ordinal));
    }

    [Fact]
    public void Explicit_warmup_failure_records_error_and_clears_ready_state()
    {
        var config = new AppConfig();
        config.Tts.Engine = TtsEngineCatalog.PocketTts;
        using var switchable = new SwitchableTextToSpeech(
            config,
            pocketFactory: () => new FakeStreamingTextToSpeech
            {
                WarmupException = new InvalidOperationException("pocket model load failed"),
            },
            isKokoroModelDownloaded: () => false);

        Assert.Throws<InvalidOperationException>(() => switchable.Warmup());

        Assert.False(switchable.IsReady);
        Assert.Equal("pocket model load failed", switchable.WarmupError);
    }

    [Fact]
    public async Task SwitchEngineAsync_away_from_slow_zonos_does_not_block_new_engine_warmup()
    {
        var config = new AppConfig();
        config.Tts.Engine = TtsEngineCatalog.Zonos;
        using var zonosGate = new ManualResetEventSlim();
        using var zonosDisposeStarted = new ManualResetEventSlim();
        var zonos = new FakeStreamingTextToSpeech
        {
            Voice = "savannah",
            DisposeGate = zonosGate,
            DisposeStarted = zonosDisposeStarted,
        };
        var supertonic = new FakeStreamingTextToSpeech { Voice = "F1" };
        var supertonicManager = new FakeSupertonicModelManager
        {
            Status = new TtsEngineDownloadStatus(
                TtsEngineDownloadState.Ready,
                true,
                0,
                0,
                1.0,
                ["F1"]),
        };
        var zonosManager = new SwitchableFakeZonosModelManager();
        using var switchable = new SwitchableTextToSpeech(
            config,
            supertonicFactory: () => supertonic,
            zonosFactory: () => zonos,
            supertonicModelManager: supertonicManager,
            zonosModelManager: zonosManager,
            isKokoroModelDownloaded: () => false);
        switchable.Warmup();
        Assert.True(switchable.IsReady);

        try
        {
            await switchable.SwitchEngineAsync(TtsEngineCatalog.Supertonic).WaitAsync(TimeSpan.FromSeconds(2));
            await WaitUntilAsync(() => switchable.ActiveEngineKey == TtsEngineCatalog.Supertonic
                && switchable.IsReady
                && supertonic.WarmupCalls.Count == 1);

            Assert.True(zonosDisposeStarted.Wait(TimeSpan.FromSeconds(2)));
            Assert.False(zonos.IsDisposed);
            Assert.Equal(TtsEngineCatalog.Supertonic, switchable.ActiveEngineKey);
            Assert.True(switchable.IsReady);
            Assert.Null(switchable.WarmupError);
            Assert.Single(supertonic.WarmupCalls);
        }
        finally
        {
            zonosGate.Set();
        }

        await WaitUntilAsync(() => zonos.IsDisposed);
    }

    [Fact]
    public async Task Rapid_reselect_skips_older_generation_warmup_after_newer_is_ready()
    {
        var config = new AppConfig();
        var pocketManager = new FakePocketTtsModelManager
        {
            Status = new PocketTtsModelStatus(
                PocketTtsDownloadState.Ready,
                true,
                0,
                0,
                1.0,
                ["alba"]),
        };
        int created = 0;
        using var switchable = new SwitchableTextToSpeech(
            config,
            pocketFactory: () =>
            {
                created++;
                return new FakeStreamingTextToSpeech { Voice = "alba" };
            },
            pocketModelManager: pocketManager,
            isKokoroModelDownloaded: () => false);
        var queuedWork = new Queue<Func<Task>>();
        switchable.BackgroundWorkScheduler = work => queuedWork.Enqueue(work);
        var changes = new List<TtsEngineStateChange>();
        switchable.StateChanged += change =>
        {
            lock (changes)
            {
                changes.Add(change);
            }
        };

        await switchable.SwitchEngineAsync(TtsEngineCatalog.PocketTts);
        Assert.Single(queuedWork);
        Func<Task> olderWarmup = queuedWork.Dequeue();

        await switchable.SwitchEngineAsync(TtsEngineCatalog.PocketTts);
        Assert.Single(queuedWork);
        Func<Task> newerWarmup = queuedWork.Dequeue();

        await newerWarmup();
        await WaitUntilAsync(() => switchable.ActiveEngineKey == TtsEngineCatalog.PocketTts
            && switchable.IsReady);
        Assert.Equal(1, created);
        lock (changes)
        {
            changes.Clear();
        }

        // The older-generation task completes after the newer engine is ready.
        await olderWarmup();

        Assert.Equal(1, created);
        Assert.True(switchable.IsReady);
        Assert.Equal(TtsEngineCatalog.PocketTts, switchable.ActiveEngineKey);
        Assert.Null(switchable.WarmupError);
        lock (changes)
        {
            Assert.Empty(changes);
        }
    }

    [Fact]
    public async Task SwitchEngineAsync_to_zonos_times_out_pending_stop_without_overlapping_sidecar()
    {
        var config = new AppConfig();
        config.Tts.Engine = TtsEngineCatalog.Zonos;
        using var stopGate = new ManualResetEventSlim();
        using var stopStarted = new ManualResetEventSlim();
        var createdZonos = new List<FakeStreamingTextToSpeech>();
        var supertonic = new FakeStreamingTextToSpeech { Voice = "F1" };
        var supertonicManager = new FakeSupertonicModelManager
        {
            Status = new TtsEngineDownloadStatus(
                TtsEngineDownloadState.Ready,
                true,
                0,
                0,
                1.0,
                ["F1"]),
        };
        var zonosManager = new SwitchableFakeZonosModelManager();
        using var switchable = new SwitchableTextToSpeech(
            config,
            supertonicFactory: () => supertonic,
            zonosFactory: () =>
            {
                bool first = createdZonos.Count == 0;
                var engine = new FakeStreamingTextToSpeech
                {
                    Voice = "savannah",
                    DisposeGate = first ? stopGate : null,
                    DisposeStarted = first ? stopStarted : null,
                };
                createdZonos.Add(engine);
                return engine;
            },
            supertonicModelManager: supertonicManager,
            zonosModelManager: zonosManager,
            isKokoroModelDownloaded: () => false)
        {
            ZonosStopWaitTimeout = TimeSpan.FromSeconds(2),
        };

        switchable.Warmup();
        Assert.Single(createdZonos);
        await switchable.SwitchEngineAsync(TtsEngineCatalog.Supertonic);
        await WaitUntilAsync(() => switchable.ActiveEngineKey == TtsEngineCatalog.Supertonic
            && switchable.IsReady);
        Assert.True(stopStarted.Wait(TimeSpan.FromSeconds(2)));
        FakeStreamingTextToSpeech firstZonos = createdZonos[0];

        try
        {
            // SwitchEngineAsync parks synchronously at the pending stop wait.
            Task switchBack = switchable.SwitchEngineAsync(TtsEngineCatalog.Zonos);
            Assert.False(switchBack.IsCompleted);

            // The stop wait must happen outside _gate so the current engine stays usable.
            SpeechPcm synthesized = await Task.Run(() => switchable.SynthesizeWith("Hello.", "F1", 1.0))
                .WaitAsync(SlowCiTimeout);
            Assert.NotEmpty(synthesized.Samples);
            Assert.False(switchBack.IsCompleted);

            await switchBack.WaitAsync(SlowCiTimeout);

            Assert.Single(createdZonos);
            Assert.Equal(TtsEngineCatalog.Zonos, switchable.ActiveEngineKey);
            Assert.False(switchable.IsReady);
            Assert.Equal(
                "Previous ZONOS3-Mini voice server is still shutting down; try again in a moment.",
                switchable.WarmupError);
            Assert.False(firstZonos.IsDisposed);
        }
        finally
        {
            stopGate.Set();
        }

        await WaitUntilAsync(() => firstZonos.IsDisposed);

        await switchable.SwitchEngineAsync(TtsEngineCatalog.Zonos).WaitAsync(TimeSpan.FromSeconds(2));
        await WaitUntilAsync(() => switchable.ActiveEngineKey == TtsEngineCatalog.Zonos
            && switchable.IsReady
            && switchable.WarmupError is null);
        Assert.Equal(2, createdZonos.Count);
    }

    [Fact]
    public async Task Dispose_suppresses_state_changed_from_in_flight_background_warmup()
    {
        var config = new AppConfig();
        var pocketManager = new FakePocketTtsModelManager
        {
            Status = new PocketTtsModelStatus(
                PocketTtsDownloadState.Ready,
                true,
                0,
                0,
                1.0,
                ["alba"]),
        };
        using var warmupStarted = new ManualResetEventSlim();
        using var warmupGate = new ManualResetEventSlim();
        var pocket = new FakeStreamingTextToSpeech
        {
            WarmupStarted = warmupStarted,
            WarmupGate = warmupGate,
        };
        using var switchable = new SwitchableTextToSpeech(
            config,
            pocketFactory: () => pocket,
            pocketModelManager: pocketManager,
            isKokoroModelDownloaded: () => false);
        var changes = new List<TtsEngineStateChange>();
        switchable.StateChanged += change =>
        {
            lock (changes)
            {
                changes.Add(change);
            }
        };

        await switchable.SwitchEngineAsync(TtsEngineCatalog.PocketTts);
        Assert.True(await Task.Run(() => warmupStarted.Wait(TimeSpan.FromSeconds(2))));
        lock (changes)
        {
            changes.Clear();
        }

        Task disposeTask = Task.Run(() => switchable.Dispose());
        FieldInfo disposeRequested = typeof(SwitchableTextToSpeech).GetField(
            "_disposeRequested",
            BindingFlags.Instance | BindingFlags.NonPublic)!;
        Assert.True(SpinWait.SpinUntil(
            () => (int)disposeRequested.GetValue(switchable)! != 0,
            TimeSpan.FromSeconds(2)));

        warmupGate.Set();
        await disposeTask.WaitAsync(TimeSpan.FromSeconds(2));

        lock (changes)
        {
            Assert.Empty(changes);
        }

        Assert.True(pocket.IsDisposed);
    }

    [Fact]
    public void Successful_synthesis_and_preview_publish_ready_transition_without_prior_error()
    {
        var config = new AppConfig();
        config.Tts.Engine = TtsEngineCatalog.PocketTts;
        var pocket = new FakeStreamingTextToSpeech
        {
            Chunks = [new SpeechPcm([5f], 24000)],
            SynthesizeMarksReady = true,
        };
        using var switchable = new SwitchableTextToSpeech(
            config,
            pocketFactory: () => pocket,
            isKokoroModelDownloaded: () => false);
        var changes = new List<TtsEngineStateChange>();
        switchable.StateChanged += change =>
        {
            lock (changes)
            {
                changes.Add(change);
            }
        };

        Assert.False(switchable.IsReady);
        SpeechPcm pcm = switchable.SynthesizeWith("Hello.", "alba", 1.0);

        Assert.Equal([5f], pcm.Samples);
        Assert.True(switchable.IsReady);
        Assert.Null(switchable.WarmupError);
        lock (changes)
        {
            Assert.Contains(changes, change =>
                change.EngineKey == TtsEngineCatalog.PocketTts
                && change.IsReady
                && change.WarmupError is null);
        }

        var previewPocket = new FakeStreamingTextToSpeech
        {
            Chunks = [new SpeechPcm([0.2f], 24000)],
            SynthesizeMarksReady = true,
        };
        using var previewSwitchable = new SwitchableTextToSpeech(
            config,
            pocketFactory: () => previewPocket,
            isKokoroModelDownloaded: () => false);
        var previewChanges = new List<TtsEngineStateChange>();
        previewSwitchable.StateChanged += change =>
        {
            lock (previewChanges)
            {
                previewChanges.Add(change);
            }
        };

        Assert.False(previewSwitchable.IsReady);
        SpeechPcm preview = previewSwitchable.SynthesizeWithEngine(
            TtsEngineCatalog.PocketTts,
            "Preview.",
            "alba",
            1.0,
            CancellationToken.None);

        Assert.Equal([0.2f], preview.Samples);
        Assert.True(previewSwitchable.IsReady);
        lock (previewChanges)
        {
            Assert.Contains(previewChanges, change =>
                change.EngineKey == TtsEngineCatalog.PocketTts
                && change.IsReady
                && change.WarmupError is null);
        }
    }

    private static int WarningCount(TestListLogger logger) =>
        logger.Entries.Count(entry =>
            entry.Level == LogLevel.Warning
            && entry.Message.Contains("failed during", StringComparison.OrdinalIgnoreCase));

    private static async Task WaitUntilAsync(Func<bool> condition, int timeoutMs = 2000)
    {
        var stopwatch = Stopwatch.StartNew();
        while (!condition() && stopwatch.ElapsedMilliseconds < timeoutMs)
        {
            await Task.Delay(10);
        }

        Assert.True(condition());
    }
}

internal sealed class ProgressRecorder : IProgress<double>
{
    public List<double> Values { get; } = [];

    public void Report(double value) => Values.Add(value);
}

internal sealed class FakeTextToSpeech : ITextToSpeech, IDisposable
{
    public string Voice { get; set; } = "af_heart";

    public string ConfiguredDevice { get; set; } = "cpu";

    public string ActiveDevice { get; set; } = "cpu";

    public bool IsReady { get; set; }

    public IReadOnlyList<VoiceOption> Voices { get; set; } = [];

    public SpeechPcm Result { get; set; } = new([1f, 2f], 24000);

    public Exception? SynthesizeException { get; set; }

    public Exception? WarmupException { get; set; }

    public List<IProgress<double>?> WarmupCalls { get; } = [];

    public List<(string Text, string Voice, double Speed)> SynthesizeWithCalls { get; } = [];

    public int DisposeCount { get; private set; }

    public bool IsDisposed => DisposeCount > 0;

    public void Warmup() => Warmup(null);

    public void Warmup(IProgress<double>? progress)
    {
        if (WarmupException is not null)
        {
            throw WarmupException;
        }

        WarmupCalls.Add(progress);
        IsReady = true;
    }

    public SpeechPcm Synthesize(string text) => SynthesizeWith(text, Voice, 1.0);

    public SpeechPcm SynthesizeWith(string text, string voice, double speed)
    {
        SynthesizeWithCalls.Add((text, voice, speed));
        if (SynthesizeException is not null)
        {
            throw SynthesizeException;
        }

        return Result;
    }

    public IReadOnlyList<VoiceOption> ListVoices() => Voices;

    public void Dispose() => DisposeCount++;
}

internal sealed class FakeStreamingTextToSpeech : IStreamingTextToSpeech, IDisposable
{
    public string Voice { get; set; } = "alba";

    public string ConfiguredDevice { get; set; } = "cpu";

    public string ActiveDevice { get; set; } = "cpu";

    public bool IsReady { get; set; }

    public bool SynthesizeMarksReady { get; set; }

    public IReadOnlyList<VoiceOption> Voices { get; set; } = PocketVoiceCatalog.Options;

    public List<SpeechPcm> Chunks { get; set; } = [new SpeechPcm([3f, 4f], 24000)];

    public List<IProgress<double>?> WarmupCalls { get; } = [];

    public List<(string Text, string Voice, double Speed)> SynthesizeWithCalls { get; } = [];

    public List<(string Text, string Voice, double Speed)> StreamCalls { get; } = [];

    private readonly object _callOrderGate = new();
    private readonly List<string> _callOrder = [];

    public IReadOnlyList<string> CallOrder
    {
        get
        {
            lock (_callOrderGate)
            {
                return [.. _callOrder];
            }
        }
    }

    private void RecordCall(string entry)
    {
        lock (_callOrderGate)
        {
            _callOrder.Add(entry);
        }
    }

    public Exception? SynthesizeException { get; set; }

    public Exception? WarmupException { get; set; }

    public ManualResetEventSlim? StreamStarted { get; set; }

    public ManualResetEventSlim? StreamRelease { get; set; }

    public ManualResetEventSlim? WarmupGate { get; set; }

    public ManualResetEventSlim? WarmupStarted { get; set; }

    public ManualResetEventSlim? DisposeGate { get; set; }

    public ManualResetEventSlim? DisposeStarted { get; set; }

    public int DisposeCount { get; private set; }

    public bool IsDisposed => DisposeCount > 0;

    public void Warmup() => Warmup(null);

    public void Warmup(IProgress<double>? progress)
    {
        WarmupStarted?.Set();
        WarmupGate?.Wait(TimeSpan.FromSeconds(5));
        if (WarmupException is not null)
        {
            throw WarmupException;
        }

        WarmupCalls.Add(progress);
        IsReady = true;
    }

    public SpeechPcm Synthesize(string text) => SynthesizeWith(text, Voice, 1.0);

    public SpeechPcm SynthesizeWith(string text, string voice, double speed)
    {
        SynthesizeWithCalls.Add((text, voice, speed));
        if (SynthesizeException is not null)
        {
            throw SynthesizeException;
        }

        if (SynthesizeMarksReady)
        {
            IsReady = true;
        }

        return Chunks.Count > 0 ? Chunks[0] : new SpeechPcm([], 24000);
    }

    public void SynthesizeStream(
        string text,
        string voice,
        double speed,
        Action<SpeechPcm> onChunk,
        CancellationToken cancellationToken)
    {
        StreamCalls.Add((text, voice, speed));
        RecordCall("stream:start");
        if (SynthesizeException is not null)
        {
            throw SynthesizeException;
        }

        if (SynthesizeMarksReady)
        {
            IsReady = true;
        }

        StreamStarted?.Set();
        StreamRelease?.Wait(TimeSpan.FromSeconds(5));
        cancellationToken.ThrowIfCancellationRequested();
        foreach (SpeechPcm chunk in Chunks)
        {
            onChunk(chunk);
        }

        RecordCall("stream:end");
    }

    public IReadOnlyList<VoiceOption> ListVoices() => Voices;

    public void Dispose()
    {
        DisposeStarted?.Set();
        DisposeGate?.Wait(TimeSpan.FromSeconds(5));
        RecordCall("dispose");
        DisposeCount++;
    }
}

internal sealed class SwitchableFakeZonosModelManager : IZonosModelManager
{
    public string EngineKey => TtsEngineCatalog.Zonos;

    public bool IsServerBinaryInstalled { get; set; } = true;

    public bool AreWeightsInstalled { get; set; } = true;

    public string ServerExecutablePath => @"C:\temp\zonos3-server.exe";

    public string ModelsDirectory => @"C:\temp\zonos3-mini";

    public TtsEngineDownloadStatus GetStatus() => new(
        TtsEngineDownloadState.Ready,
        true,
        0,
        1_000_000,
        1.0,
        []);

    public Task<TtsEngineDownloadStatus> EnsureCoreModelsAsync(
        IProgress<double>? progress = null,
        CancellationToken ct = default) => Task.FromResult(GetStatus());

    public Task<string> EnsureVoiceAsync(
        string voiceId,
        IProgress<double>? progress = null,
        CancellationToken ct = default) => Task.FromResult(@"C:\temp\voice.safetensors");

    public void CancelActiveDownload()
    {
    }
}
