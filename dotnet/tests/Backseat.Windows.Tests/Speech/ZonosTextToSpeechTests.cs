using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Text.Json;
using Backseat.Core.Contracts;
using Backseat.Speech.Zonos;
using Xunit;

namespace Backseat.Windows.Tests.Speech;

public sealed class ZonosTextToSpeechTests
{
    private static readonly TimeSpan SlowCiTimeout = TimeSpan.FromSeconds(15);

    [Fact]
    public void SynthesizeStream_decodes_split_float32_pcm_chunks_and_sends_verified_request()
    {
        using var temp = new TempDirectory();
        using var harness = CreateHarness(temp, speechHandler: (_, _) =>
        {
            byte[] pcm = ZonosTestFactory.PcmFloat32(0f, 0.5f, -0.25f, 1f, -1f);
            byte[][] chunks =
            [
                pcm[0..3],
                pcm[3..9],
                pcm[9..15],
                pcm[15..20],
            ];
            return Task.FromResult(ZonosTestFactory.PcmResponse(chunks));
        });
        var streamChunks = new List<SpeechPcm>();

        harness.Tts.SynthesizeStream(
            "Hello there",
            "savannah",
            1.0,
            streamChunks.Add,
            CancellationToken.None);

        float[] expected = [0f, 0.5f, -0.25f, 1f, -1f];
        Assert.NotEmpty(streamChunks);
        Assert.True(streamChunks.Count >= 2, "Expected multiple streamed PCM chunks across 4-byte sample boundaries.");
        Assert.All(streamChunks, static chunk => Assert.Equal(ZonosTextToSpeech.SampleRate, chunk.SampleRate));
        float[] streamed = streamChunks.SelectMany(static chunk => chunk.Samples).ToArray();
        AssertSamplesEqual(expected, streamed);

        ZonosCapturedRequest request = Assert.Single(harness.Speech.Requests);
        Assert.Equal(HttpMethod.Post, request.Method);
        Assert.Equal(new Uri("http://127.0.0.1:19191/v1/audio/speech"), request.RequestUri);
        Assert.Equal("application/json", request.ContentType);
        using JsonDocument document = JsonDocument.Parse(request.Body!);
        JsonElement root = document.RootElement;
        Assert.Equal(
            ["input", "model", "response_format", "speaker_reference_codes"],
            root.EnumerateObject()
                .Select(static property => property.Name)
                .OrderBy(static name => name, StringComparer.Ordinal)
                .ToArray());
        Assert.Equal(ZonosTextToSpeech.ModelId, root.GetProperty("model").GetString());
        Assert.Equal("zonos3", root.GetProperty("model").GetString());
        Assert.Equal("Hello there", root.GetProperty("input").GetString());
        Assert.Equal("pcm", root.GetProperty("response_format").GetString());
        Assert.False(root.TryGetProperty("voice", out _));
        Assert.False(root.TryGetProperty("speed", out _));
        Assert.False(root.TryGetProperty("stream", out _));
        AssertReferenceCodes(ZonosSyntheticVoice.ExpectedCodes("savannah"), root.GetProperty("speaker_reference_codes"));
        Assert.Equal("savannah", harness.Tts.ActiveVoiceId);
        Assert.Equal("savannah", harness.Tts.Voice);
        Assert.Equal("cpu", harness.Tts.ConfiguredDevice);
        Assert.Equal("cpu", harness.Tts.ActiveDevice);
        Assert.True(harness.Tts.IsReady);
        Assert.Equal(27, harness.Tts.ListVoices().Count);

        SpeechPcm whole = harness.Tts.Synthesize("Second request");
        Assert.Equal(ZonosTextToSpeech.SampleRate, whole.SampleRate);
        Assert.Equal(5, whole.Samples.Length);
        Assert.Equal(2, harness.Speech.Requests.Count);
        Assert.Equal(1, harness.Launcher.StartCount);
    }

    [Fact]
    public async Task SynthesizeStream_yields_first_chunk_before_stream_completes()
    {
        using var temp = new TempDirectory();
        var secondChunkGate = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        var firstChunk = new TaskCompletionSource<SpeechPcm>(TaskCreationOptions.RunContinuationsAsynchronously);
        var secondChunk = new TaskCompletionSource<SpeechPcm>(TaskCreationOptions.RunContinuationsAsynchronously);
        using var harness = CreateHarness(
            temp,
            speechHandler: (_, _) => Task.FromResult(ZonosTestFactory.PcmResponse(
                [ZonosTestFactory.PcmFloat32(0.5f, -0.5f), ZonosTestFactory.PcmFloat32(0.75f, -0.75f)],
                beforeChunk: (index, token) => index == 1
                    ? secondChunkGate.Task.WaitAsync(token)
                    : Task.CompletedTask)));

        Task synthesis = Task.Run(() => harness.Tts.SynthesizeStream(
            "Hold on",
            "savannah",
            1.0,
            chunk =>
            {
                if (!firstChunk.Task.IsCompleted)
                {
                    firstChunk.TrySetResult(chunk);
                }
                else
                {
                    secondChunk.TrySetResult(chunk);
                }
            },
            CancellationToken.None));

        SpeechPcm first = await firstChunk.Task.WaitAsync(SlowCiTimeout);
        AssertSamplesEqual([0.5f, -0.5f], first.Samples);
        Assert.False(secondChunk.Task.IsCompleted);
        Assert.False(synthesis.IsCompleted);

        secondChunkGate.TrySetResult(true);
        SpeechPcm second = await secondChunk.Task.WaitAsync(SlowCiTimeout);
        AssertSamplesEqual([0.75f, -0.75f], second.Samples);
        await synthesis.WaitAsync(SlowCiTimeout);
    }

    [Fact]
    public async Task SynthesizeStream_cancellation_aborts_stream_without_stopping_healthy_server()
    {
        using var temp = new TempDirectory();
        int requestCount = 0;
        var firstChunk = new TaskCompletionSource<SpeechPcm>(TaskCreationOptions.RunContinuationsAsynchronously);
        using var harness = CreateHarness(temp, speechHandler: (_, _) =>
        {
            int call = Interlocked.Increment(ref requestCount);
            if (call == 1)
            {
                return Task.FromResult(ZonosTestFactory.PcmResponse(
                    [ZonosTestFactory.PcmFloat32(0.25f, -0.25f), ZonosTestFactory.PcmFloat32(0.5f, -0.5f)],
                    beforeChunk: async (index, token) =>
                    {
                        if (index == 1)
                        {
                            await Task.Delay(Timeout.Infinite, token).ConfigureAwait(false);
                        }
                    }));
            }

            return Task.FromResult(ZonosTestFactory.PcmResponse([ZonosTestFactory.PcmFloat32(0.75f, -0.75f)]));
        });
        using var cts = new CancellationTokenSource();

        Task synthesis = Task.Run(() => harness.Tts.SynthesizeStream(
            "First turn",
            "savannah",
            1.0,
            chunk => firstChunk.TrySetResult(chunk),
            cts.Token));

        SpeechPcm first = await firstChunk.Task.WaitAsync(SlowCiTimeout);
        AssertSamplesEqual([0.25f, -0.25f], first.Samples);
        Assert.True(harness.Manager.IsRunning);

        cts.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(
            async () => await synthesis.WaitAsync(SlowCiTimeout));

        Assert.True(harness.Manager.IsRunning);
        Assert.False(harness.Handle.IsDisposed);
        Assert.Equal(1, harness.Launcher.StartCount);

        SpeechPcm second = harness.Tts.Synthesize("Second turn");
        AssertSamplesEqual([0.75f, -0.75f], second.Samples);
        Assert.Equal(2, harness.Speech.Requests.Count);
        Assert.Equal(1, harness.Launcher.StartCount);
        Assert.True(harness.Manager.IsRunning);
    }

    [Fact]
    public void SynthesizeStream_enforces_bounded_response_sizes()
    {
        using var temp = new TempDirectory();
        using var harness = CreateHarness(
            temp,
            speechHandler: (_, _) => Task.FromResult(ZonosTestFactory.PcmResponse(
                [ZonosTestFactory.PcmFloat32(0.25f, -0.25f), ZonosTestFactory.PcmFloat32(0.5f, -0.5f)])),
            maxTotalBytes: 8);

        InvalidDataException error = Assert.Throws<InvalidDataException>(
            () => harness.Tts.Synthesize("Too much audio"));

        Assert.Contains("maximum allowed size of 8 bytes", error.Message, StringComparison.Ordinal);
        Assert.True(harness.Manager.IsRunning);
        Assert.Single(harness.Speech.Requests);

        using var declaredTemp = new TempDirectory();
        using var declaredHarness = CreateHarness(
            declaredTemp,
            speechHandler: (_, _) =>
            {
                var content = new ByteArrayContent([]);
                content.Headers.ContentLength = 1024;
                return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = content });
            },
            maxTotalBytes: 8);

        InvalidDataException declaredError = Assert.Throws<InvalidDataException>(
            () => declaredHarness.Tts.Synthesize("Too much declared audio"));
        Assert.Contains("maximum allowed size of 8 bytes", declaredError.Message, StringComparison.Ordinal);
        Assert.True(declaredHarness.Manager.IsRunning);
    }

    [Fact]
    public void SynthesizeStream_rejects_wav_and_non_float32_audio_responses()
    {
        using var wavTemp = new TempDirectory();
        using (var wavHarness = CreateHarness(wavTemp, speechHandler: (_, _) =>
               {
                   byte[] wav =
                   [
                       0x52, 0x49, 0x46, 0x46, 0x24, 0x00, 0x00, 0x00,
                       0x57, 0x41, 0x56, 0x45, 0x66, 0x6D, 0x74, 0x20,
                   ];
                   var content = new ByteArrayContent(wav);
                   content.Headers.ContentType = new MediaTypeHeaderValue("audio/wav");
                   return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = content });
               }))
        {
            InvalidDataException error = Assert.Throws<InvalidDataException>(
                () => wavHarness.Tts.Synthesize("WAV response"));
            Assert.Contains("audio/pcm", error.Message, StringComparison.Ordinal);
            Assert.Contains("audio/wav", error.Message, StringComparison.Ordinal);
            Assert.Single(wavHarness.Speech.Requests);
            Assert.True(wavHarness.Manager.IsRunning);
        }

        using var pcmTemp = new TempDirectory();
        using (var pcm16Harness = CreateHarness(pcmTemp, speechHandler: (_, _) =>
               {
                   var content = new ByteArrayContent(ZonosTestFactory.PcmFloat32(0.25f));
                   content.Headers.ContentType = new MediaTypeHeaderValue("audio/pcm");
                   var response = new HttpResponseMessage(HttpStatusCode.OK) { Content = content };
                   response.Headers.TryAddWithoutValidation("X-Audio-Format", "pcm16");
                   response.Headers.TryAddWithoutValidation("X-Audio-Sample-Rate", "44100");
                   return Task.FromResult(response);
               }))
        {
            InvalidDataException error = Assert.Throws<InvalidDataException>(
                () => pcm16Harness.Tts.Synthesize("PCM16 response"));
            Assert.Contains("float32", error.Message, StringComparison.Ordinal);
            Assert.Contains("pcm16", error.Message, StringComparison.Ordinal);
        }

        using var rateTemp = new TempDirectory();
        using (var rateHarness = CreateHarness(rateTemp, speechHandler: (_, _) =>
               {
                   HttpResponseMessage response = ZonosTestFactory.PcmResponse(
                       [ZonosTestFactory.PcmFloat32(0.25f)]);
                   response.Headers.Remove("X-Audio-Sample-Rate");
                   response.Headers.TryAddWithoutValidation("X-Audio-Sample-Rate", "24000");
                   return Task.FromResult(response);
               }))
        {
            InvalidDataException error = Assert.Throws<InvalidDataException>(
                () => rateHarness.Tts.Synthesize("Wrong sample rate response"));
            Assert.Contains("44100", error.Message, StringComparison.Ordinal);
            Assert.Contains("24000", error.Message, StringComparison.Ordinal);
        }
    }

    [Fact]
    public void Synthesize_rejects_voice_safetensors_without_i32_codes_before_launching_sidecar()
    {
        using var temp = new TempDirectory();
        using var harness = CreateHarness(
            temp,
            speechHandler: (_, _) => Task.FromResult(
                ZonosTestFactory.PcmResponse([ZonosTestFactory.PcmFloat32(0.25f)])));
        string voicePath = harness.Store.GetVoicePath("savannah");
        byte[] voiceBytes = ZonosSyntheticVoice.BuildSafetensors("savannah");
        byte[] missingCodes = ReplaceAscii(voiceBytes, "\"codes\"", "\"cods_\"");
        File.WriteAllBytes(voicePath, missingCodes);

        InvalidDataException error = Assert.Throws<InvalidDataException>(
            () => harness.Tts.Synthesize("Missing codes"));

        Assert.Contains("codes", error.Message, StringComparison.Ordinal);
        Assert.Equal(0, harness.Launcher.StartCount);
        Assert.Empty(harness.Speech.Requests);

        byte[] wrongDtype = ReplaceAscii(voiceBytes, "\"I32\"", "\"F32\"");
        File.WriteAllBytes(voicePath, wrongDtype);

        InvalidDataException dtypeError = Assert.Throws<InvalidDataException>(
            () => harness.Tts.Synthesize("Wrong codes dtype"));

        Assert.Contains("I32", dtypeError.Message, StringComparison.Ordinal);
        Assert.Contains("F32", dtypeError.Message, StringComparison.Ordinal);
        Assert.Equal(0, harness.Launcher.StartCount);
        Assert.Empty(harness.Speech.Requests);
    }

    [Theory]
    [InlineData("http://127.0.0.1:19191/", true)]
    [InlineData("http://127.0.0.1:19191/v1/audio/speech", true)]
    [InlineData("http://192.168.1.10:19191/", false)]
    [InlineData("http://localhost:19191/", false)]
    [InlineData("https://127.0.0.1:19191/", false)]
    [InlineData("http://0.0.0.0:19191/", false)]
    [InlineData("http://127.0.0.1.evil.example:19191/", false)]
    [InlineData("http://user@127.0.0.1:19191/", false)]
    [InlineData("http://127.0.0.1:0/", false)]
    [InlineData("http://127.0.0.1:19191/v1/audio/speech?x=1", false)]
    [InlineData("http://127.0.0.1:19191/v1/audio/speech#fragment", false)]
    [InlineData("ftp://127.0.0.1:19191/", false)]
    public void Loopback_uri_validation_is_strict(string url, bool expected)
    {
        Assert.Equal(expected, ZonosTextToSpeech.IsAllowedLoopbackUri(new Uri(url)));
        Assert.False(ZonosTextToSpeech.IsAllowedLoopbackUri(null));
        Assert.False(ZonosTextToSpeech.IsAllowedLoopbackUri(new Uri("v1/audio/speech", UriKind.Relative)));
    }

    [Fact]
    public void SynthesizeStream_rejects_redirects_and_non_loopback_endpoints()
    {
        using var temp = new TempDirectory();
        using (var harness = CreateHarness(temp, speechHandler: (_, _) =>
               {
                   var redirect = new HttpResponseMessage(HttpStatusCode.Found);
                   redirect.Headers.Location = new Uri("http://127.0.0.1:19191/other");
                   return Task.FromResult(redirect);
               }))
        {
            InvalidOperationException error = Assert.Throws<InvalidOperationException>(
                () => harness.Tts.Synthesize("Redirected"));
            Assert.Contains("redirect", error.Message, StringComparison.OrdinalIgnoreCase);
            Assert.Single(harness.Speech.Requests);
            Assert.True(harness.Manager.IsRunning);
        }

        using (var autoHarness = CreateHarness(temp, speechHandler: (_, _) =>
               {
                   HttpResponseMessage response = ZonosTestFactory.PcmResponse(
                       [ZonosTestFactory.PcmFloat32(0.25f)]);
                   response.RequestMessage = new HttpRequestMessage(
                       HttpMethod.Post,
                       new Uri("http://192.168.1.50:19191/v1/audio/speech"));
                   return Task.FromResult(response);
               }))
        {
            InvalidOperationException error = Assert.Throws<InvalidOperationException>(
                () => autoHarness.Tts.Synthesize("Auto redirected"));
            Assert.Contains("redirected", error.Message, StringComparison.OrdinalIgnoreCase);
        }

        using var nonLoopbackTemp = new TempDirectory();
        ZonosServerOptions options = ZonosTestFactory.CreateOptions(
            nonLoopbackTemp,
            idleUnloadTimeout: Timeout.InfiniteTimeSpan);
        ZonosSyntheticManifest manifest = ZonosSyntheticManifest.CreateDefault();
        ZonosTestFactory.WriteReadyWorkspace(manifest, options);
        using ZonosModelStore store = ZonosTestFactory.CreateStore(options, manifest);
        var provider = new ZonosFakeEndpointProvider
        {
            Address = new Uri("http://192.168.1.50:19191/"),
        };
        var speechHandler = new ZonosAsyncHttpMessageHandler((_, _) =>
            Task.FromResult(ZonosTestFactory.PcmResponse([ZonosTestFactory.PcmFloat32(0.25f)])));
        using var nonLoopbackTts = ZonosTextToSpeech.CreateForTesting(
            options,
            store,
            provider,
            httpHandler: speechHandler);

        InvalidOperationException loopbackError = Assert.Throws<InvalidOperationException>(
            () => nonLoopbackTts.Synthesize("Non loopback"));
        Assert.Contains("non-loopback", loopbackError.Message, StringComparison.OrdinalIgnoreCase);
        Assert.Empty(speechHandler.Requests);
        Assert.Equal(1, provider.EnsureStartedCalls);
        Assert.Equal(0, provider.BeginRequestCalls);
    }

    [Fact]
    public void SynthesizeStream_marks_transport_failures_unhealthy_and_relaunches_next_turn()
    {
        using var temp = new TempDirectory();
        var firstHandle = new ZonosFakeProcessHandle();
        var secondHandle = new ZonosFakeProcessHandle();
        var handles = new Queue<IZonosProcessHandle>([firstHandle, secondHandle]);
        int requestCount = 0;
        using var harness = CreateHarness(
            temp,
            speechHandler: (_, _) =>
            {
                int call = Interlocked.Increment(ref requestCount);
                if (call == 1)
                {
                    return Task.FromException<HttpResponseMessage>(
                        new HttpRequestException("connection reset by sidecar"));
                }

                return Task.FromResult(ZonosTestFactory.PcmResponse(
                    [ZonosTestFactory.PcmFloat32(0.25f, -0.25f)]));
            },
            launcherFactory: _ => handles.Dequeue());

        InvalidOperationException error = Assert.Throws<InvalidOperationException>(
            () => harness.Tts.Synthesize("First turn"));
        Assert.Contains("sidecar request failed", error.Message, StringComparison.Ordinal);
        Assert.Contains("connection reset", error.Message, StringComparison.Ordinal);
        Assert.False(harness.Manager.IsRunning);
        Assert.Equal(1, harness.Launcher.StartCount);

        SpeechPcm recovered = harness.Tts.Synthesize("Second turn");

        AssertSamplesEqual([0.25f, -0.25f], recovered.Samples);
        Assert.Equal(2, harness.Launcher.StartCount);
        Assert.True(firstHandle.IsDisposed);
        Assert.True(firstHandle.KillCalls >= 1);
        Assert.False(secondHandle.IsDisposed);
        Assert.True(harness.Manager.IsRunning);
    }

    [Fact]
    public void SynthesizeStream_mid_stream_io_failure_marks_unhealthy_and_throws()
    {
        using var temp = new TempDirectory();
        using var harness = CreateHarness(temp, speechHandler: (_, _) =>
            Task.FromResult(ZonosTestFactory.PcmResponse(
                [ZonosTestFactory.PcmFloat32(0.25f, -0.25f), ZonosTestFactory.PcmFloat32(0.5f, -0.5f)],
                beforeChunk: (index, _) => index == 1
                    ? Task.FromException(new IOException("sidecar pipe closed"))
                    : Task.CompletedTask)));
        var received = new List<SpeechPcm>();

        InvalidOperationException error = Assert.Throws<InvalidOperationException>(
            () => harness.Tts.SynthesizeStream("Mid stream", "savannah", 1.0, received.Add, CancellationToken.None));

        Assert.Contains("stream failed", error.Message, StringComparison.Ordinal);
        Assert.Contains("sidecar pipe closed", error.Message, StringComparison.Ordinal);
        Assert.NotEmpty(received);
        Assert.False(harness.Manager.IsRunning);
        Assert.Equal(1, harness.Launcher.StartCount);
    }

    [Fact]
    public void SynthesizeStream_missing_binary_or_weights_throws_clear_error_without_launch()
    {
        using var binaryTemp = new TempDirectory();
        using (var noBinary = CreateHarness(binaryTemp, writeBinary: false))
        {
            InvalidOperationException error = Assert.Throws<InvalidOperationException>(
                () => noBinary.Tts.Synthesize("No binary"));
            Assert.Contains("zonos3-server.exe", error.Message, StringComparison.Ordinal);
            Assert.Contains("build-zonos3-server.ps1", error.Message, StringComparison.Ordinal);
            Assert.Equal(0, noBinary.Launcher.StartCount);
            Assert.Empty(noBinary.Speech.Requests);
            Assert.False(noBinary.Tts.IsReady);
            Assert.Throws<InvalidOperationException>(() => noBinary.Tts.Warmup());
            Assert.Equal(0, noBinary.Launcher.StartCount);
        }

        using var weightsTemp = new TempDirectory();
        using (var noWeights = CreateHarness(weightsTemp, writeWeights: false))
        {
            InvalidOperationException error = Assert.Throws<InvalidOperationException>(
                () => noWeights.Tts.Synthesize("No weights"));
            Assert.Contains("weights", error.Message, StringComparison.OrdinalIgnoreCase);
            Assert.Contains(noWeights.Options.ModelsDirectory, error.Message, StringComparison.Ordinal);
            Assert.Equal(0, noWeights.Launcher.StartCount);
            Assert.Empty(noWeights.Speech.Requests);
            Assert.False(noWeights.Tts.IsReady);
        }
    }

    [Fact]
    public void SynthesizeStream_rejects_unsafe_voice_ids_and_clamps_speed()
    {
        using var temp = new TempDirectory();
        using var harness = CreateHarness(
            temp,
            speechHandler: (_, _) => Task.FromResult(
                ZonosTestFactory.PcmResponse([ZonosTestFactory.PcmFloat32(0.25f)])));

        Assert.Throws<ArgumentException>(() => harness.Tts.SynthesizeWith("Bad voice", "../evil", 1.0));
        Assert.Throws<ArgumentException>(() => harness.Tts.SynthesizeWith("Bad voice", "savannah\n", 1.0));
        Assert.Equal(0, harness.Launcher.StartCount);
        Assert.Empty(harness.Speech.Requests);

        harness.Tts.SynthesizeWith("Unknown safe voice", "nobody", 5.0);
        harness.Tts.SynthesizeWith("Mixed case voice", "  RuPeRt  ", 0.1);
        Assert.Equal(2, harness.Speech.Requests.Count);

        using (JsonDocument first = JsonDocument.Parse(harness.Speech.Requests[0].Body!))
        {
            Assert.Equal("Unknown safe voice", first.RootElement.GetProperty("input").GetString());
            AssertReferenceCodes(
                ZonosSyntheticVoice.ExpectedCodes("savannah"),
                first.RootElement.GetProperty("speaker_reference_codes"));
            Assert.False(first.RootElement.TryGetProperty("speed", out _));
        }

        using (JsonDocument second = JsonDocument.Parse(harness.Speech.Requests[1].Body!))
        {
            Assert.Equal("Mixed case voice", second.RootElement.GetProperty("input").GetString());
            AssertReferenceCodes(
                ZonosSyntheticVoice.ExpectedCodes("rupert"),
                second.RootElement.GetProperty("speaker_reference_codes"));
            Assert.False(second.RootElement.TryGetProperty("speed", out _));
        }

        Assert.Equal(0.5f, ZonosTextToSpeech.ClampSpeed(-10.0));
        Assert.Equal(2.0f, ZonosTextToSpeech.ClampSpeed(10.0));
        Assert.Equal(1.0f, ZonosTextToSpeech.ClampSpeed(double.NaN));
        Assert.Equal("rupert", harness.Tts.ActiveVoiceId);
    }

    [Fact]
    public void SynthesizeStream_rejects_incomplete_final_sample_and_empty_text_needs_no_server()
    {
        using var temp = new TempDirectory();
        using var harness = CreateHarness(
            temp,
            speechHandler: (_, _) => Task.FromResult(ZonosTestFactory.PcmResponse([[1, 2, 3]])));

        InvalidDataException error = Assert.Throws<InvalidDataException>(
            () => harness.Tts.Synthesize("Malformed stream"));
        Assert.Contains("incomplete 32-bit float sample", error.Message, StringComparison.Ordinal);
        Assert.True(harness.Manager.IsRunning);

        using var silentTemp = new TempDirectory();
        using var silent = CreateHarness(
            silentTemp,
            speechHandler: (_, _) => Task.FromResult(
                ZonosTestFactory.PcmResponse([ZonosTestFactory.PcmFloat32(0.25f)])),
            writeBinary: false,
            writeWeights: false);
        SpeechPcm empty = silent.Tts.Synthesize("   ");
        Assert.Empty(empty.Samples);
        Assert.Equal(ZonosTextToSpeech.SampleRate, empty.SampleRate);
        Assert.Equal(0, silent.Launcher.StartCount);
        Assert.Empty(silent.Speech.Requests);
    }

    [Fact]
    public void Warmup_starts_sidecar_and_reports_progress()
    {
        using var temp = new TempDirectory();
        using var harness = CreateHarness(
            temp,
            speechHandler: (_, _) => Task.FromResult(
                ZonosTestFactory.PcmResponse([ZonosTestFactory.PcmFloat32(0.25f)])));
        var recorder = new ZonosProgressRecorder();

        Assert.False(harness.Manager.IsRunning);
        harness.Tts.Warmup(recorder);

        Assert.True(harness.Manager.IsRunning);
        Assert.Equal(1, harness.Launcher.StartCount);
        Assert.Equal([1.0], recorder.Snapshot());
        Assert.True(harness.Tts.IsReady);
        Assert.Equal("cpu", harness.Tts.ActiveDevice);
    }

    [Fact]
    public void SynthesizeStream_respects_max_audio_chunk_bytes()
    {
        using var temp = new TempDirectory();
        float[] expectedSamples = [0.125f, -0.125f, 0.25f, -0.25f, 0.375f, -0.375f, 0.5f, -0.5f];
        using var harness = CreateHarness(
            temp,
            speechHandler: (_, _) => Task.FromResult(
                ZonosTestFactory.PcmResponse([ZonosTestFactory.PcmFloat32(expectedSamples)])),
            maxChunkBytes: 4);
        var chunks = new List<SpeechPcm>();

        harness.Tts.SynthesizeStream(
            "Chunk splitting",
            "savannah",
            1.0,
            chunks.Add,
            CancellationToken.None);

        Assert.Equal(expectedSamples.Length, chunks.Count);
        Assert.All(chunks, static chunk => Assert.Single(chunk.Samples));
        float[] flattened = chunks.SelectMany(static chunk => chunk.Samples).ToArray();
        AssertSamplesEqual(expectedSamples, flattened);
    }

    [Fact]
    public void SynthesizeStream_handles_one_byte_pcm_network_chunks()
    {
        using var temp = new TempDirectory();
        byte[] pcm = ZonosTestFactory.PcmFloat32(-1f, 1f, 0f);
        byte[][] oneByteChunks = pcm.Select(static value => new[] { value }).ToArray();
        using var harness = CreateHarness(
            temp,
            speechHandler: (_, _) => Task.FromResult(ZonosTestFactory.PcmResponse(oneByteChunks)));
        var chunks = new List<SpeechPcm>();

        harness.Tts.SynthesizeStream(
            "One byte at a time",
            "savannah",
            1.0,
            chunks.Add,
            CancellationToken.None);

        Assert.Equal(3, chunks.Count);
        float[] flattened = chunks.SelectMany(static chunk => chunk.Samples).ToArray();
        AssertSamplesEqual([-1f, 1f, 0f], flattened);
    }

    [Fact]
    public void SynthesizeStream_mid_stream_http_request_exception_marks_unhealthy()
    {
        using var temp = new TempDirectory();
        using var harness = CreateHarness(
            temp,
            speechHandler: (_, _) => Task.FromResult(ZonosTestFactory.PcmResponse(
                [ZonosTestFactory.PcmFloat32(0.25f, -0.25f), ZonosTestFactory.PcmFloat32(0.5f, -0.5f)],
                beforeChunk: (index, _) => index == 1
                    ? Task.FromException(new HttpRequestException("mid-stream connection reset"))
                    : Task.CompletedTask)));
        var received = new List<SpeechPcm>();

        HttpRequestException error = Assert.Throws<HttpRequestException>(
            () => harness.Tts.SynthesizeStream(
                "Mid stream HTTP failure",
                "savannah",
                1.0,
                received.Add,
                CancellationToken.None));

        Assert.Contains("mid-stream connection reset", error.Message, StringComparison.Ordinal);
        Assert.NotEmpty(received);
        Assert.False(harness.Manager.IsRunning);
        Assert.Equal(1, harness.Launcher.StartCount);
    }

    [Fact]
    public void SynthesizeStream_surfaces_error_body_for_non_success_status()
    {
        using var temp = new TempDirectory();
        using var harness = CreateHarness(
            temp,
            speechHandler: (_, _) =>
            {
                var response = new HttpResponseMessage(HttpStatusCode.BadRequest)
                {
                    Content = new StringContent("{\"detail\":\"unknown voice\"}"),
                };
                return Task.FromResult(response);
            });

        HttpRequestException error = Assert.Throws<HttpRequestException>(
            () => harness.Tts.Synthesize("Bad response"));

        Assert.Contains("400", error.Message, StringComparison.Ordinal);
        Assert.Contains("unknown voice", error.Message, StringComparison.Ordinal);
        Assert.True(harness.Manager.IsRunning);
        Assert.False(harness.Handle.IsDisposed);
    }

    [Fact]
    public async Task Dispose_during_active_SynthesizeStream_is_race_free_across_iterations()
    {
        for (int iteration = 0; iteration < 6; iteration++)
        {
            using var temp = new TempDirectory();
            var firstChunk = new TaskCompletionSource<SpeechPcm>(TaskCreationOptions.RunContinuationsAsynchronously);
            using var harness = CreateHarness(
                temp,
                speechHandler: (_, _) => Task.FromResult(ZonosTestFactory.PcmResponse(
                    [ZonosTestFactory.PcmFloat32(0.25f, 0.5f), ZonosTestFactory.PcmFloat32(0.75f, 1f)],
                    beforeChunk: async (index, token) =>
                    {
                        if (index == 1)
                        {
                            await Task.Delay(Timeout.Infinite, token).ConfigureAwait(false);
                        }
                    })));

            Task synthesis = Task.Run(() => harness.Tts.SynthesizeStream(
                "Dispose race",
                "savannah",
                1.0,
                chunk => firstChunk.TrySetResult(chunk),
                CancellationToken.None));
            await firstChunk.Task.WaitAsync(SlowCiTimeout);

            harness.Tts.Dispose();
            harness.Tts.Dispose();

            Exception error = await Assert.ThrowsAnyAsync<Exception>(
                () => synthesis.WaitAsync(SlowCiTimeout));
            Assert.True(
                error is OperationCanceledException or ObjectDisposedException,
                $"Unexpected exception type during stream dispose race: {error.GetType().Name}");
            Assert.True(
                SpinWait.SpinUntil(() => harness.Handle.IsDisposed, SlowCiTimeout),
                "Sidecar handle was not disposed after the active stream unwound.");
            Assert.False(harness.Manager.IsRunning);
        }
    }

    [Fact]
    public async Task Dispose_during_active_startup_is_race_free_across_iterations()
    {
        for (int iteration = 0; iteration < 4; iteration++)
        {
            using var temp = new TempDirectory();
            var healthEntered = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            using var harness = CreateHarness(
                temp,
                speechHandler: (_, _) => Task.FromResult(
                    ZonosTestFactory.PcmResponse([ZonosTestFactory.PcmFloat32(0.25f)])),
                healthResponder: async (_, token) =>
                {
                    healthEntered.TrySetResult(true);
                    await Task.Delay(Timeout.Infinite, token).ConfigureAwait(false);
                    return new HttpResponseMessage(HttpStatusCode.OK);
                });

            Task synthesis = Task.Run(() => harness.Tts.Synthesize("Startup dispose race"));
            await healthEntered.Task.WaitAsync(SlowCiTimeout);

            harness.Tts.Dispose();

            Exception error = await Assert.ThrowsAnyAsync<Exception>(
                () => synthesis.WaitAsync(SlowCiTimeout));
            Assert.True(
                error is OperationCanceledException or ObjectDisposedException,
                $"Unexpected exception type during startup dispose race: {error.GetType().Name}");
            Assert.True(
                SpinWait.SpinUntil(() => harness.Handle.IsDisposed, SlowCiTimeout),
                "Sidecar handle was not disposed after the active startup unwound.");
            Assert.False(harness.Manager.IsRunning);
        }
    }

    private static Harness CreateHarness(
        TempDirectory temp,
        Func<HttpRequestMessage, CancellationToken, Task<HttpResponseMessage>>? speechHandler = null,
        Func<ZonosServerLaunchRequest, IZonosProcessHandle>? launcherFactory = null,
        int port = 19191,
        int? maxChunkBytes = null,
        long? maxTotalBytes = null,
        ZonosComputeMode computeMode = ZonosComputeMode.CpuOnly,
        bool writeWeights = true,
        bool writeBinary = true,
        string? defaultVoice = null,
        double defaultSpeed = 1.0,
        Func<HttpRequestMessage, CancellationToken, Task<HttpResponseMessage>>? healthResponder = null)
    {
        ZonosServerOptions options = ZonosTestFactory.CreateOptions(
            temp,
            computeMode: computeMode,
            idleUnloadTimeout: Timeout.InfiniteTimeSpan,
            maxAudioChunkBytes: maxChunkBytes,
            maxTotalResponseBytes: maxTotalBytes);
        return new Harness(
            options,
            speechHandler,
            launcherFactory,
            port,
            writeWeights,
            writeBinary,
            defaultVoice,
            defaultSpeed,
            healthResponder);
    }

    private static void AssertSamplesEqual(IReadOnlyList<float> expected, IReadOnlyList<float> actual)
    {
        Assert.Equal(expected.Count, actual.Count);
        for (int index = 0; index < expected.Count; index++)
        {
            Assert.Equal((double)expected[index], actual[index], 5);
        }
    }

    private static void AssertReferenceCodes(int[][] expected, JsonElement actual)
    {
        Assert.Equal(JsonValueKind.Array, actual.ValueKind);
        Assert.Equal(expected.Length, actual.GetArrayLength());
        for (int frame = 0; frame < expected.Length; frame++)
        {
            JsonElement row = actual[frame];
            Assert.Equal(JsonValueKind.Array, row.ValueKind);
            Assert.Equal(expected[frame].Length, row.GetArrayLength());
            for (int codebook = 0; codebook < expected[frame].Length; codebook++)
            {
                Assert.Equal(expected[frame][codebook], row[codebook].GetInt32());
            }
        }
    }

    private static byte[] ReplaceAscii(byte[] source, string oldValue, string newValue)
    {
        Assert.Equal(oldValue.Length, newValue.Length);
        byte[] oldBytes = System.Text.Encoding.ASCII.GetBytes(oldValue);
        byte[] replacement = System.Text.Encoding.ASCII.GetBytes(newValue);
        byte[] result = (byte[])source.Clone();
        bool replaced = false;
        for (int index = 0; index <= result.Length - replacement.Length; index++)
        {
            bool match = true;
            for (int offset = 0; offset < oldBytes.Length; offset++)
            {
                if (result[index + offset] != oldBytes[offset])
                {
                    match = false;
                    break;
                }
            }

            if (!match)
            {
                continue;
            }

            replacement.CopyTo(result, index);
            replaced = true;
            index += replacement.Length - 1;
        }

        Assert.True(replaced, $"Expected to find '{oldValue}' in the safetensors payload.");
        return result;
    }

    private sealed class Harness : IDisposable
    {
        public Harness(
            ZonosServerOptions options,
            Func<HttpRequestMessage, CancellationToken, Task<HttpResponseMessage>>? speechHandler,
            Func<ZonosServerLaunchRequest, IZonosProcessHandle>? launcherFactory,
            int port,
            bool writeWeights,
            bool writeBinary,
            string? defaultVoice,
            double defaultSpeed,
            Func<HttpRequestMessage, CancellationToken, Task<HttpResponseMessage>>? healthResponder)
        {
            Options = options;
            Manifest = ZonosSyntheticManifest.CreateDefault();
            if (writeWeights)
            {
                ZonosTestFactory.WriteArtifacts(Manifest, options.ModelsDirectory);
            }

            if (writeBinary)
            {
                ZonosTestFactory.WriteServerBinary(options);
            }

            Store = ZonosTestFactory.CreateStore(options, Manifest);
            Handle = new ZonosFakeProcessHandle();
            Launcher = new ZonosFakeProcessLauncher(launcherFactory ?? (_ => Handle));
            Health = new ZonosAsyncHttpMessageHandler(
                healthResponder
                ?? ((_, _) => Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK))));
            Manager = new ZonosServerProcessManager(
                options,
                Launcher,
                clock: new ZonosFakeClock(),
                healthHandler: Health,
                portAllocator: () => port,
                stopGracePeriod: TimeSpan.FromMilliseconds(20));
            Speech = new ZonosAsyncHttpMessageHandler(
                speechHandler
                ?? ((_, _) => Task.FromResult(
                    ZonosTestFactory.PcmResponse([ZonosTestFactory.PcmFloat32(0.25f)]))));
            Tts = ZonosTextToSpeech.CreateForTesting(
                options,
                Store,
                Manager,
                httpHandler: Speech,
                defaultVoice: defaultVoice,
                defaultSpeed: defaultSpeed);
        }

        public ZonosServerOptions Options { get; }

        public ZonosSyntheticManifest Manifest { get; }

        public ZonosModelStore Store { get; }

        public ZonosFakeProcessHandle Handle { get; }

        public ZonosFakeProcessLauncher Launcher { get; }

        public ZonosAsyncHttpMessageHandler Health { get; }

        public ZonosServerProcessManager Manager { get; }

        public ZonosAsyncHttpMessageHandler Speech { get; }

        public ZonosTextToSpeech Tts { get; }

        public void Dispose()
        {
            Tts.Dispose();
            Store.Dispose();
        }
    }

    private sealed class ZonosFakeEndpointProvider : IZonosServerEndpointProvider
    {
        public string ConfiguredDevice { get; set; } = "cpu";

        public string ActiveDevice { get; set; } = "cpu";

        public Uri Address { get; set; } = new("http://127.0.0.1:19191/");

        public int EnsureStartedCalls { get; private set; }

        public int BeginRequestCalls { get; private set; }

        public int MarkUnhealthyCalls { get; private set; }

        public Task<Uri> EnsureStartedAsync(CancellationToken cancellationToken = default)
        {
            EnsureStartedCalls++;
            cancellationToken.ThrowIfCancellationRequested();
            return Task.FromResult(Address);
        }

        public IDisposable BeginRequest()
        {
            BeginRequestCalls++;
            return new Lease();
        }

        public void MarkUnhealthy()
        {
            MarkUnhealthyCalls++;
        }

        private sealed class Lease : IDisposable
        {
            public void Dispose()
            {
            }
        }
    }
}
