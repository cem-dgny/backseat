using System.Buffers.Binary;
using Backseat.Core.Contracts;
using Backseat.Speech.Kokoro;
using Backseat.Windows.Tests.Audio;
using KokoroSharp.Core;
using Microsoft.Extensions.Logging;
using Microsoft.ML.OnnxRuntime;
using Xunit;

namespace Backseat.Windows.Tests.Speech;

public sealed class KokoroTextToSpeechTests
{
    private static readonly TimeSpan SlowCiTimeout = TimeSpan.FromSeconds(15);

    [Fact]
    public void Synthesize_returns_empty_24k_pcm_for_empty_or_unspeakable_text()
    {
        var config = new AppConfig();
        var synth = new FakeKokoroSynthesizer();
        using var tts = new KokoroTextToSpeech(config, synth);

        foreach (string text in new[] { "", "   ", "!!! ... ---", "```\n```", "***" })
        {
            SpeechPcm result = tts.Synthesize(text);

            Assert.Equal(24000, result.SampleRate);
            Assert.Empty(result.Samples);
        }

        Assert.Empty(synth.Calls);
    }

    [Fact]
    public void Synthesize_cleans_markdown_and_converts_pcm16_to_normalized_float()
    {
        var config = new AppConfig();
        config.Tts.Voice = "af_bella";
        config.Tts.Speed = 1.08;
        byte[] pcm16 = Pcm16(0, 32767, -32768, 16384, -16384);
        var synth = new FakeKokoroSynthesizer { Result = pcm16 };
        using var tts = new KokoroTextToSpeech(config, synth);

        SpeechPcm result = tts.Synthesize("**Hello** [world](https://example.com)");

        Assert.Equal(24000, result.SampleRate);
        Assert.Equal(5, result.Samples.Length);
        Assert.Equal(0f, result.Samples[0]);
        Assert.Equal(32767f / 32768f, result.Samples[1], precision: 6);
        Assert.Equal(-1f, result.Samples[2]);
        Assert.Equal(0.5f, result.Samples[3]);
        Assert.Equal(-0.5f, result.Samples[4]);

        (string Text, string Voice, float Speed) call = Assert.Single(synth.Calls);
        Assert.Equal("Hello world", call.Text);
        Assert.Equal("af_bella", call.Voice);
        Assert.Equal(1.08f, call.Speed, precision: 5);
    }

    [Fact]
    public void ConvertPcm16ToFloat32_handles_boundaries_empty_and_odd_length()
    {
        Assert.Empty(KokoroTextToSpeech.ConvertPcm16ToFloat32(ReadOnlySpan<byte>.Empty));

        float[] samples = KokoroTextToSpeech.ConvertPcm16ToFloat32(Pcm16(0, 1, -1, 32767, -32768));
        Assert.Equal(5, samples.Length);
        Assert.Equal(0f, samples[0]);
        Assert.Equal(1f / 32768f, samples[1]);
        Assert.Equal(-1f / 32768f, samples[2]);
        Assert.Equal(32767f / 32768f, samples[3], precision: 6);
        Assert.Equal(-1f, samples[4]);

        byte[] odd = [0x00, 0x40, 0x7f];
        float[] truncated = KokoroTextToSpeech.ConvertPcm16ToFloat32(odd);
        Assert.Equal([0.5f], truncated);
    }

    [Fact]
    public void Synthesize_reads_speed_live_from_config_each_call()
    {
        var config = new AppConfig();
        config.Tts.Speed = 1.08;
        var synth = new FakeKokoroSynthesizer();
        using var tts = new KokoroTextToSpeech(config, synth);

        _ = tts.Synthesize("First sentence.");
        config.Tts.Speed = 1.55;
        _ = tts.Synthesize("Second sentence.");
        config.Tts.Speed = 2.5;
        _ = tts.Synthesize("Third sentence.");

        Assert.Equal(3, synth.Calls.Count);
        Assert.Equal(1.08f, synth.Calls[0].Speed, precision: 5);
        Assert.Equal(1.55f, synth.Calls[1].Speed, precision: 5);
        Assert.Equal(2.0f, synth.Calls[2].Speed, precision: 5);
    }

    [Fact]
    public void Warmup_synthesizes_ready_once()
    {
        var config = new AppConfig();
        var synth = new FakeKokoroSynthesizer();
        using var tts = new KokoroTextToSpeech(config, synth);

        Assert.False(tts.IsReady);
        tts.Warmup();
        tts.Warmup();

        Assert.True(tts.IsReady);
        (string Text, string Voice, float Speed) call = Assert.Single(synth.Calls);
        Assert.Equal("Ready.", call.Text);
        Assert.Equal("af_heart", call.Voice);
    }

    [Fact]
    public void Reports_cpu_configured_and_active_device_cleanly()
    {
        var config = new AppConfig();
        config.Tts.Device = " CPU ";
        config.Tts.Voice = "af_nicole";
        var synth = new FakeKokoroSynthesizer { ActiveDevice = "cpu" };
        using var tts = new KokoroTextToSpeech(config, synth);

        Assert.Equal("cpu", tts.ConfiguredDevice);
        Assert.Equal("cpu", tts.ActiveDevice);
        Assert.Equal("af_nicole", tts.Voice);
    }

    [Fact]
    public void Reports_configured_and_active_devices_and_voice()
    {
        var config = new AppConfig();
        config.Tts.Device = "cuda";
        config.Tts.Voice = "af_nicole";
        var synth = new FakeKokoroSynthesizer { ActiveDevice = "cpu" };
        using var tts = new KokoroTextToSpeech(config, synth);

        Assert.Equal("cuda", tts.ConfiguredDevice);
        Assert.Equal("cpu", tts.ActiveDevice);
        Assert.Equal("af_nicole", tts.Voice);
    }

    [Fact]
    public void Dispose_is_idempotent_and_blocks_further_synthesis()
    {
        var config = new AppConfig();
        var synth = new FakeKokoroSynthesizer();
        var tts = new KokoroTextToSpeech(config, synth);

        tts.Dispose();
        tts.Dispose();

        Assert.Equal(1, synth.DisposeCount);
        Assert.Throws<ObjectDisposedException>(() => tts.Synthesize("Hello."));
    }

    [Fact]
    public void ResolveActiveDevice_requested_cpu_keeps_cpu_even_when_cuda_provider_is_available()
    {
        var logger = new TestListLogger();

        string active = KokoroProviderProbe.ResolveActiveDevice(
            requestedCuda: false,
            cudaProviderAvailable: true,
            ["CUDAExecutionProvider", "CPUExecutionProvider"],
            logger,
            "kokoro-v1.0.onnx");

        Assert.Equal("cpu", active);
        Assert.True(logger.HasEntry(LogLevel.Information, "loaded on CPU"));
        Assert.False(logger.HasEntry(LogLevel.Information, "loaded on CUDA"));
        Assert.False(logger.HasEntry(LogLevel.Warning, "falling back to CPU"));
    }

    [Fact]
    public void ResolveActiveDevice_reports_cuda_when_cuda_provider_is_active()
    {
        var logger = new TestListLogger();

        string active = KokoroProviderProbe.ResolveActiveDevice(
            requestedCuda: true,
            cudaProviderAvailable: true,
            ["CUDAExecutionProvider", "CPUExecutionProvider"],
            logger,
            "kokoro-v1.0.onnx");

        Assert.Equal("cuda", active);
        Assert.True(logger.HasEntry(LogLevel.Information, "loaded on CUDA device 0"));
        Assert.False(logger.HasEntry(LogLevel.Warning, "falling back to CPU"));
    }

    [Fact]
    public void ResolveActiveDevice_treats_null_ep_devices_as_cuda_when_cuda_session_loaded()
    {
        var logger = new TestListLogger();
        IReadOnlyList<string> providers = KokoroProviderProbe.ExtractProviderNames(
            new OrtEpDevice?[] { null, null, null });

        Assert.Empty(providers);

        string active = KokoroProviderProbe.ResolveActiveDevice(
            requestedCuda: true,
            cudaProviderAvailable: true,
            providers,
            logger,
            "kokoro-v1.0.onnx");

        Assert.Equal("cuda", active);
        Assert.True(logger.HasEntry(LogLevel.Information, "loaded on CUDA device 0"));
        Assert.False(logger.HasEntry(LogLevel.Warning, "falling back to CPU"));
    }

    [Fact]
    public void ResolveActiveDevice_warns_and_falls_back_when_cuda_provider_is_unavailable()
    {
        var logger = new TestListLogger();

        string active = KokoroProviderProbe.ResolveActiveDevice(
            requestedCuda: true,
            cudaProviderAvailable: false,
            activeProviders: null,
            logger,
            "kokoro-v1.0.onnx");

        Assert.Equal("cpu", active);
        Assert.True(logger.HasEntry(LogLevel.Warning, "CUDAExecutionProvider"));
        Assert.True(logger.HasEntry(LogLevel.Warning, "falling back to CPU"));
        Assert.False(logger.HasEntry(LogLevel.Information, "loaded on CUDA device 0"));
    }

    [Fact]
    public void ResolveActiveDevice_warns_and_falls_back_when_session_has_no_cuda_provider()
    {
        var logger = new TestListLogger();

        string active = KokoroProviderProbe.ResolveActiveDevice(
            requestedCuda: true,
            cudaProviderAvailable: true,
            ["CPUExecutionProvider"],
            logger,
            "kokoro-v1.0.onnx");

        Assert.Equal("cpu", active);
        Assert.True(logger.HasEntry(LogLevel.Warning, "falling back to CPU"));
        Assert.True(logger.HasEntry(LogLevel.Warning, "CPUExecutionProvider"));
        Assert.False(logger.HasEntry(LogLevel.Information, "loaded on CUDA device 0"));
    }

    [Fact]
    public void HasCudaProvider_requires_the_cuda_execution_provider_name()
    {
        Assert.True(KokoroProviderProbe.HasCudaProvider(
            ["TensorrtExecutionProvider", "CUDAExecutionProvider", "CPUExecutionProvider"]));
        Assert.False(KokoroProviderProbe.HasCudaProvider(["CPUExecutionProvider"]));
        Assert.False(KokoroProviderProbe.HasCudaProvider([]));
        Assert.False(KokoroProviderProbe.HasCudaProvider(null));
    }

    [Fact]
    public void ExtractProviderNames_skips_null_entries_and_empty_lists()
    {
        Assert.Empty(KokoroProviderProbe.ExtractProviderNames(new OrtEpDevice?[] { null, null, null }));
        Assert.Empty(KokoroProviderProbe.ExtractProviderNames([]));
        Assert.Empty(KokoroProviderProbe.ExtractProviderNames(null));
    }

    [Fact]
    public void TryGetActiveProviders_returns_false_for_object_without_onnx_session()
    {
        Assert.False(KokoroProviderProbe.TryGetActiveProviders(new object(), out IReadOnlyList<string> providers));
        Assert.Empty(providers);
    }

    [Fact]
    public async Task Dispose_during_first_run_download_cancels_promptly_and_cleans_part_file()
    {
        using var temp = new TempDirectory();
        var handler = new CancellationProbeHandler();
        using var client = new HttpClient(handler);
        var store = new KokoroModelStore(
            temp.Combine("kokoro"),
            client,
            bundledVoicesDirectory: temp.Combine("missing-bundled"));
        var config = new AppConfig();
        config.Tts.Device = "cpu";
        var tts = new KokoroTextToSpeech(config, new TestListLogger(), store, autoInstallCudnn: false);
        Task warmup = Task.Run(() => tts.Warmup());
        await handler.Started.WaitAsync(SlowCiTimeout);
        Assert.NotEmpty(Directory.GetFiles(temp.Combine("kokoro"), "*.part"));
        Task dispose = Task.Run(() => tts.Dispose());
        await dispose.WaitAsync(SlowCiTimeout);

        OperationCanceledException error = await Assert.ThrowsAnyAsync<OperationCanceledException>(
            () => warmup.WaitAsync(SlowCiTimeout));
        Assert.True(handler.ObservedCancellation);
        Assert.Equal(handler.ObservedToken, error.CancellationToken);
        Assert.True(error.CancellationToken.IsCancellationRequested);
        Assert.Empty(Directory.GetFiles(temp.Combine("kokoro"), "*.part"));
    }

    [Fact]
    public void Warmup_progress_overload_forwards_to_synthesizer_creation_and_ready_once()
    {
        var config = new AppConfig();
        var synth = new FakeKokoroSynthesizer();
        IProgress<double>? seen = null;
        int factoryCalls = 0;
        using var tts = new KokoroTextToSpeech(config, progress =>
        {
            factoryCalls++;
            seen = progress;
            return synth;
        });
        var progress = new ProgressRecorder();

        tts.Warmup(progress);
        tts.Warmup(progress);

        Assert.Same(progress, seen);
        Assert.Equal(1, factoryCalls);
        Assert.Single(synth.Calls);
        Assert.Equal("Ready.", synth.Calls[0].Text);
        Assert.True(tts.IsReady);
    }

    [Fact]
    public void Parameterless_Warmup_forwards_null_progress()
    {
        var config = new AppConfig();
        var synth = new FakeKokoroSynthesizer();
        IProgress<double>? seen = new ProgressRecorder();
        using var tts = new KokoroTextToSpeech(config, progress =>
        {
            seen = progress;
            return synth;
        });

        tts.Warmup();

        Assert.Null(seen);
        Assert.True(tts.IsReady);
        Assert.Single(synth.Calls);
    }

    [Fact]
    public async Task Warmup_progress_overload_forwards_download_progress_to_model_store()
    {
        using var temp = new TempDirectory();
        var handler = new FirstChunkHangHandler(new byte[2_048], contentLength: 100_000);
        using var client = new HttpClient(handler);
        var store = new KokoroModelStore(
            temp.Combine("kokoro"),
            client,
            bundledVoicesDirectory: temp.Combine("missing-bundled"));
        var config = new AppConfig();
        config.Tts.Device = "cpu";
        var recorder = new ProgressRecorder();
        TaskCompletionSource<bool> reported = new(TaskCreationOptions.RunContinuationsAsynchronously);
        recorder.OnReport = value =>
        {
            if (value > 0)
            {
                reported.TrySetResult(true);
            }
        };
        using var tts = new KokoroTextToSpeech(config, new TestListLogger(), store, autoInstallCudnn: false);
        Task warmup = Task.Run(() => tts.Warmup(recorder));
        await reported.Task.WaitAsync(TimeSpan.FromSeconds(2));
        List<double> during = recorder.Snapshot();

        tts.Dispose();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => warmup);
        Assert.NotEmpty(during);
        Assert.All(during, value => Assert.InRange(value, 0.0, 1.0));
        Assert.Empty(Directory.GetFiles(temp.Combine("kokoro"), "*.part"));
    }

    [Fact]
    public void SynthesizeWith_uses_explicit_voice_and_speed_without_mutating_config()
    {
        var config = new AppConfig();
        config.Tts.Voice = "af_heart";
        config.Tts.Speed = 1.0;
        var synth = new FakeKokoroSynthesizer();
        using var tts = new KokoroTextToSpeech(config, synth);

        SpeechPcm explicitResult = tts.SynthesizeWith("**Hello** there.", "af_bella", 1.42);
        SpeechPcm configuredResult = tts.Synthesize("Normal call.");

        Assert.Equal(24000, explicitResult.SampleRate);
        Assert.Equal(24000, configuredResult.SampleRate);
        Assert.Equal(2, synth.Calls.Count);
        Assert.Equal("Hello there.", synth.Calls[0].Text);
        Assert.Equal("af_bella", synth.Calls[0].Voice);
        Assert.Equal(1.42f, synth.Calls[0].Speed, precision: 5);
        Assert.Equal("Normal call.", synth.Calls[1].Text);
        Assert.Equal("af_heart", synth.Calls[1].Voice);
        Assert.Equal(1.0f, synth.Calls[1].Speed, precision: 5);
        Assert.Equal("af_heart", config.Tts.Voice);
        Assert.Equal(1.0, config.Tts.Speed);
    }

    [Fact]
    public void SynthesizeWith_normalizes_invalid_speeds_and_handles_unspeakable_text()
    {
        var config = new AppConfig();
        config.Tts.Speed = 1.25;
        var synth = new FakeKokoroSynthesizer();
        var logger = new TestListLogger();
        using var tts = new KokoroTextToSpeech(config, synth, logger);

        _ = tts.SynthesizeWith("Low.", "af_sky", 0.1);
        _ = tts.SynthesizeWith("High.", "af_sky", 9.0);
        _ = tts.SynthesizeWith("NaN.", "af_sky", double.NaN);
        SpeechPcm silent = tts.SynthesizeWith("!!! ... ---", "af_sky", 1.0);

        Assert.Equal(3, synth.Calls.Count);
        Assert.Equal(0.5f, synth.Calls[0].Speed);
        Assert.Equal(2.0f, synth.Calls[1].Speed);
        Assert.Equal(1.0f, synth.Calls[2].Speed);
        Assert.All(synth.Calls, call => Assert.Equal("af_sky", call.Voice));
        Assert.Empty(silent.Samples);
        Assert.Equal(1.25, config.Tts.Speed);
        Assert.True(logger.HasEntry(LogLevel.Warning, "outside"));
        Assert.True(logger.HasEntry(LogLevel.Warning, "not finite"));
    }

    [Fact]
    public void Synthesize_reads_voice_live_from_config_each_call()
    {
        var config = new AppConfig();
        config.Tts.Voice = "af_heart";
        var synth = new FakeKokoroSynthesizer();
        using var tts = new KokoroTextToSpeech(config, synth);

        _ = tts.Synthesize("First.");
        config.Tts.Voice = "am_michael";
        _ = tts.Synthesize("Second.");

        Assert.Equal(["af_heart", "am_michael"], synth.Calls.Select(call => call.Voice).ToArray());
        Assert.Equal("am_michael", tts.Voice);
    }

    [Fact]
    public void SynthesizeWith_after_dispose_throws_object_disposed()
    {
        var config = new AppConfig();
        var synth = new FakeKokoroSynthesizer();
        var tts = new KokoroTextToSpeech(config, synth);

        tts.Dispose();

        Assert.Throws<ObjectDisposedException>(() => tts.SynthesizeWith("Hello.", "af_heart", 1.0));
    }

    [Fact]
    public void ListVoices_uses_injected_catalog_with_configured_voice_and_does_not_warm_up()
    {
        var config = new AppConfig();
        config.Tts.Voice = "custom_voice";
        var catalog = new FakeVoiceCatalog
        {
            Result =
            [
                new VoiceOption("af_heart", "af_heart (Heart, US Female)"),
                new VoiceOption("custom_voice", "custom_voice"),
            ],
        };
        using var tts = new KokoroTextToSpeech(
            config,
            logger: null,
            modelStore: null,
            autoInstallCudnn: false,
            voiceCatalog: catalog);

        IReadOnlyList<VoiceOption> first = tts.ListVoices();
        config.Tts.Voice = "af_nicole";
        IReadOnlyList<VoiceOption> second = tts.ListVoices();

        Assert.Equal(["af_heart", "custom_voice"], first.Select(option => option.Id));
        Assert.Equal(["custom_voice", "af_nicole"], catalog.IncludeIds);
        Assert.Equal(first, second);
        Assert.False(tts.IsReady);
    }

    [Fact]
    public void ListVoices_without_catalog_scans_installed_store_and_preserves_custom_voice()
    {
        using var temp = new TempDirectory();
        string voicesDir = temp.Combine("kokoro", "voices");
        Directory.CreateDirectory(voicesDir);
        File.WriteAllBytes(Path.Combine(voicesDir, "af_heart.npy"), []);
        using var handler = new StubHttpMessageHandler(StubHttpMessageHandler.Throwing);
        using var client = new HttpClient(handler);
        var store = new KokoroModelStore(
            temp.Combine("kokoro"),
            client,
            bundledVoicesDirectory: temp.Combine("missing-bundled"));
        var config = new AppConfig();
        config.Tts.Voice = "my_custom";
        using var tts = new KokoroTextToSpeech(
            config,
            logger: null,
            modelStore: store,
            autoInstallCudnn: false);

        IReadOnlyList<VoiceOption> options = tts.ListVoices();

        Assert.Equal(["af_heart", "my_custom"], options.Select(option => option.Id));
        Assert.Equal("af_heart (Heart, US Female)", options[0].Label);
        Assert.Equal("my_custom", options[1].Label);
        Assert.False(tts.IsReady);
        Assert.Empty(handler.Requests);
        Assert.False(File.Exists(store.VoicesArchivePath));
    }

    [Fact]
    public void KokoroSharpSynthesizer_ResolveVoice_caches_known_voice_ordinal()
    {
        KokoroVoice heart = new() { Name = "af_heart" };
        KokoroVoice bella = new() { Name = "af_bella" };
        var lookups = new List<string>();
        var logger = new TestListLogger();
        var synth = new KokoroSharpSynthesizer(
            logger,
            name =>
            {
                lookups.Add(name);
                return name switch
                {
                    "af_bella" => bella,
                    "af_heart" => heart,
                    _ => throw new InvalidOperationException("missing"),
                };
            },
            () => [heart, bella]);

        KokoroVoice first = synth.ResolveVoice("af_bella");
        KokoroVoice second = synth.ResolveVoice("af_bella");

        Assert.Same(bella, first);
        Assert.Same(bella, second);
        Assert.Equal(["af_bella"], lookups);
        Assert.False(logger.HasEntry(LogLevel.Warning, "was not found"));
    }

    [Fact]
    public void KokoroSharpSynthesizer_ResolveVoice_falls_back_to_heart_and_caches_fallback()
    {
        KokoroVoice adam = new() { Name = "am_adam" };
        KokoroVoice heart = new() { Name = "af_heart" };
        int lookups = 0;
        var logger = new TestListLogger();
        var synth = new KokoroSharpSynthesizer(
            logger,
            _ =>
            {
                lookups++;
                throw new InvalidOperationException("missing");
            },
            () => [adam, heart]);

        KokoroVoice first = synth.ResolveVoice("missing_voice");
        KokoroVoice second = synth.ResolveVoice("missing_voice");

        Assert.Same(heart, first);
        Assert.Same(heart, second);
        Assert.Equal(1, lookups);
        Assert.True(logger.HasEntry(LogLevel.Warning, "missing_voice"));
        Assert.True(logger.HasEntry(LogLevel.Warning, "af_heart"));
        Assert.Single(logger.Entries, entry => entry.Level == LogLevel.Warning);
    }

    [Fact]
    public void KokoroSharpSynthesizer_ResolveVoice_falls_back_to_first_loaded_when_heart_is_absent()
    {
        KokoroVoice adam = new() { Name = "am_adam" };
        KokoroVoice michael = new() { Name = "am_michael" };
        var logger = new TestListLogger();
        var synth = new KokoroSharpSynthesizer(
            logger,
            _ => throw new InvalidOperationException("missing"),
            () => [adam, michael]);

        KokoroVoice resolved = synth.ResolveVoice("missing_voice");

        Assert.Same(adam, resolved);
        Assert.True(logger.HasEntry(LogLevel.Warning, "am_adam"));
    }

    [Fact]
    public void KokoroSharpSynthesizer_ResolveVoice_throws_when_no_voices_are_loaded()
    {
        var logger = new TestListLogger();
        var synth = new KokoroSharpSynthesizer(
            logger,
            _ => throw new InvalidOperationException("missing"),
            () => []);

        InvalidOperationException error = Assert.Throws<InvalidOperationException>(
            () => synth.ResolveVoice("missing_voice"));

        Assert.Equal("No Kokoro voices are loaded. Check the Kokoro voices directory.", error.Message);
    }

    [Fact]
    public void KokoroSharpSynthesizer_ResolveVoice_cache_is_per_instance()
    {
        KokoroVoice firstHeart = new() { Name = "af_heart" };
        KokoroVoice secondHeart = new() { Name = "af_heart" };
        var first = new KokoroSharpSynthesizer(
            new TestListLogger(),
            _ => throw new InvalidOperationException("missing"),
            () => [firstHeart]);
        var second = new KokoroSharpSynthesizer(
            new TestListLogger(),
            _ => throw new InvalidOperationException("missing"),
            () => [secondHeart]);

        Assert.Same(firstHeart, first.ResolveVoice("missing"));
        Assert.Same(secondHeart, second.ResolveVoice("missing"));
    }

    private sealed class FakeVoiceCatalog : IVoiceCatalog
    {
        public List<string?> IncludeIds { get; } = [];

        public IReadOnlyList<VoiceOption> Result { get; init; } = [];

        public IReadOnlyList<VoiceOption> ListVoices(string? includeVoiceId = null)
        {
            IncludeIds.Add(includeVoiceId);
            return Result;
        }
    }

    private sealed class ProgressRecorder : IProgress<double>
    {
        private readonly object _gate = new();
        private readonly List<double> _values = [];

        public Action<double>? OnReport { get; set; }

        public void Report(double value)
        {
            lock (_gate)
            {
                _values.Add(value);
            }

            OnReport?.Invoke(value);
        }

        public List<double> Snapshot()
        {
            lock (_gate)
            {
                return [.. _values];
            }
        }
    }

    private sealed class FirstChunkHangHandler(byte[] firstChunk, long contentLength) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(
            HttpRequestMessage request,
            CancellationToken cancellationToken)
        {
            var response = new HttpResponseMessage(System.Net.HttpStatusCode.OK)
            {
                Content = new StreamContent(new FirstChunkHangStream(firstChunk)),
            };
            response.Content.Headers.ContentLength = contentLength;
            return Task.FromResult(response);
        }
    }

    private sealed class FirstChunkHangStream(byte[] firstChunk) : Stream
    {
        private bool _served;

        public override bool CanRead => true;

        public override bool CanSeek => false;

        public override bool CanWrite => false;

        public override long Length => throw new NotSupportedException();

        public override long Position
        {
            get => throw new NotSupportedException();
            set => throw new NotSupportedException();
        }

        public override int Read(byte[] buffer, int offset, int count) => throw new NotSupportedException();

        public override async ValueTask<int> ReadAsync(
            Memory<byte> buffer,
            CancellationToken cancellationToken = default)
        {
            if (!_served)
            {
                _served = true;
                int count = Math.Min(firstChunk.Length, buffer.Length);
                firstChunk.AsSpan(0, count).CopyTo(buffer.Span);
                return count;
            }

            await Task.Delay(Timeout.Infinite, cancellationToken).ConfigureAwait(false);
            return 0;
        }

        public override Task<int> ReadAsync(
            byte[] buffer,
            int offset,
            int count,
            CancellationToken cancellationToken) =>
            ReadAsync(buffer.AsMemory(offset, count), cancellationToken).AsTask();

        public override void Flush()
        {
        }

        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();

        public override void SetLength(long value) => throw new NotSupportedException();

        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
    }

    private sealed class CancellationProbeHandler : HttpMessageHandler
    {
        private readonly CancellationProbeStream _stream = new();

        public Task Started => _stream.Started;

        public CancellationToken ObservedToken => _stream.ObservedToken;

        public bool ObservedCancellation => _stream.ObservedCancellation;

        protected override Task<HttpResponseMessage> SendAsync(
            HttpRequestMessage request,
            CancellationToken cancellationToken)
        {
            var response = new HttpResponseMessage(System.Net.HttpStatusCode.OK)
            {
                Content = new StreamContent(_stream),
            };
            return Task.FromResult(response);
        }
    }

    internal static byte[] Pcm16(params short[] samples)
    {
        byte[] bytes = new byte[samples.Length * 2];
        for (int i = 0; i < samples.Length; i++)
        {
            BinaryPrimitives.WriteInt16LittleEndian(bytes.AsSpan(i * 2, 2), samples[i]);
        }

        return bytes;
    }

    internal sealed class FakeKokoroSynthesizer : IKokoroSynthesizer
    {
        public string ActiveDevice { get; init; } = "cpu";

        public byte[] Result { get; init; } = [];

        public List<(string Text, string Voice, float Speed)> Calls { get; } = [];

        public int DisposeCount { get; private set; }

        public byte[] Synthesize(string text, string voiceName, float speed)
        {
            Calls.Add((text, voiceName, speed));
            return Result;
        }

        public void Dispose() => DisposeCount++;
    }
}
