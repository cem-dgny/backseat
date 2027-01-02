using Backseat.Core.Contracts;
using Backseat.Speech.Whisper;
using Backseat.Windows.Tests.Audio;
using Microsoft.Extensions.Logging;
using Xunit;

namespace Backseat.Windows.Tests.Speech;

public sealed class WhisperSpeechToTextTests
{
    private static readonly TimeSpan SlowCiTimeout = TimeSpan.FromSeconds(15);

    [Fact]
    public void Transcribe_returns_empty_for_null_empty_or_very_short_audio()
    {
        var config = new AppConfig();
        var engine = new FakeWhisperEngine();
        using var stt = new WhisperSpeechToText(config.Stt, engine);

        Assert.Equal("", stt.Transcribe(null!, ""));
        Assert.Equal("", stt.Transcribe([], ""));
        Assert.Equal("", stt.Transcribe(new float[WhisperSpeechToText.MinAudioSamples - 1], ""));

        Assert.Empty(engine.TranscribeCalls);
        Assert.Empty(engine.WarmupCalls);
        Assert.False(stt.IsReady);
    }

    [Fact]
    public void Transcribe_warms_engine_once_and_forwards_language_beam_and_trimmed_prompt()
    {
        var config = new AppConfig();
        config.Stt.Language = "en";
        config.Stt.BeamSize = 1;
        var engine = new FakeWhisperEngine { Result = "  hello world  " };
        using var stt = new WhisperSpeechToText(config.Stt, engine);
        float[] audio = SpeechAudio();

        string text = stt.Transcribe(audio, "  test prompt  ");

        Assert.Equal("hello world", text);
        Assert.True(stt.IsReady);
        (string Language, int BeamSize) warmup = Assert.Single(engine.WarmupCalls);
        Assert.Equal("en", warmup.Language);
        Assert.Equal(1, warmup.BeamSize);
        FakeWhisperEngine.Call call = Assert.Single(engine.TranscribeCalls);
        Assert.Equal("en", call.Language);
        Assert.Equal(1, call.BeamSize);
        Assert.Equal("test prompt", call.Prompt);
        Assert.Same(audio, call.Audio);
    }

    [Fact]
    public void Transcribe_uses_beam_size_when_greater_than_one_and_allows_empty_language_and_prompt()
    {
        var config = new AppConfig();
        config.Stt.Language = "";
        config.Stt.BeamSize = 3;
        var engine = new FakeWhisperEngine { Result = "ok" };
        using var stt = new WhisperSpeechToText(config.Stt, engine);

        string text = stt.Transcribe(SpeechAudio(), "   ");

        Assert.Equal("ok", text);
        FakeWhisperEngine.Call call = Assert.Single(engine.TranscribeCalls);
        Assert.Equal("", call.Language);
        Assert.Equal(3, call.BeamSize);
        Assert.Equal("", call.Prompt);
    }

    [Fact]
    public void Warmup_runs_once_and_sets_ready()
    {
        var config = new AppConfig();
        config.Stt.Language = "en";
        config.Stt.BeamSize = 2;
        var engine = new FakeWhisperEngine();
        using var stt = new WhisperSpeechToText(config.Stt, engine);

        stt.Warmup();
        stt.Warmup();

        Assert.True(stt.IsReady);
        (string Language, int BeamSize) warmup = Assert.Single(engine.WarmupCalls);
        Assert.Equal("en", warmup.Language);
        Assert.Equal(2, warmup.BeamSize);
    }

    [Fact]
    public void Transcribe_returns_empty_for_silent_audio_without_decoding()
    {
        var config = new AppConfig();
        var engine = new FakeWhisperEngine { Result = "Thank you." };
        var logger = new TestListLogger();
        using var stt = new WhisperSpeechToText(config.Stt, engine, logger);
        var silent = new float[WhisperSpeechToText.MinAudioSamples * 4];

        string text = stt.Transcribe(silent, "");

        Assert.Equal("", text);
        Assert.Empty(engine.WarmupCalls);
        Assert.Empty(engine.TranscribeCalls);
        Assert.True(logger.HasEntry(LogLevel.Debug, "Skipping Whisper decode for silent audio"));
    }

    [Fact]
    public void Transcribe_returns_empty_for_flat_noise_floor_below_threshold()
    {
        var config = new AppConfig();
        var engine = new FakeWhisperEngine { Result = "Thank you." };
        using var stt = new WhisperSpeechToText(config.Stt, engine);
        var quiet = new float[WhisperSpeechToText.MinAudioSamples];
        Array.Fill(quiet, 0.0005f);

        string text = stt.Transcribe(quiet, "");

        Assert.Equal("", text);
        Assert.Empty(engine.WarmupCalls);
        Assert.Empty(engine.TranscribeCalls);
    }

    [Fact]
    public void Transcribe_routes_speech_amplitude_audio_through_engine()
    {
        var config = new AppConfig();
        var engine = new FakeWhisperEngine { Result = "hello" };
        using var stt = new WhisperSpeechToText(config.Stt, engine);
        float[] audio = SpeechAudio(amplitude: 0.02f);

        string text = stt.Transcribe(audio, "");

        Assert.Equal("hello", text);
        FakeWhisperEngine.Call call = Assert.Single(engine.TranscribeCalls);
        Assert.Same(audio, call.Audio);
    }

    [Fact]
    public void Warmup_does_not_apply_silence_gate()
    {
        var config = new AppConfig();
        var engine = new FakeWhisperEngine();
        using var stt = new WhisperSpeechToText(config.Stt, engine);

        stt.Warmup();

        Assert.True(stt.IsReady);
        Assert.Single(engine.WarmupCalls);
    }

    [Fact]
    public void Reports_cpu_configured_and_active_device_cleanly()
    {
        var config = new AppConfig();
        config.Stt.Device = " CPU ";
        var engine = new FakeWhisperEngine { ActiveDevice = "cpu" };
        using var stt = new WhisperSpeechToText(config.Stt, engine);

        Assert.Equal("cpu", stt.ConfiguredDevice);
        Assert.Equal("cpu", stt.ActiveDevice);
    }

    [Fact]
    public void Reports_configured_and_active_devices_and_model_name()
    {
        var config = new AppConfig();
        config.Stt.Model = "base.en";
        config.Stt.Device = "cuda";
        var engine = new FakeWhisperEngine { ActiveDevice = "cpu" };
        using var stt = new WhisperSpeechToText(config.Stt, engine);

        Assert.Equal("base.en", stt.ModelName);
        Assert.Equal("cuda", stt.ConfiguredDevice);
        Assert.Equal("cpu", stt.ActiveDevice);
    }

    [Fact]
    public void Transcribe_serializes_concurrent_processor_execution()
    {
        var config = new AppConfig();
        var engine = new FakeWhisperEngine { Result = "ok", DelayMilliseconds = 15 };
        using var stt = new WhisperSpeechToText(config.Stt, engine);
        float[] audio = SpeechAudio();

        Parallel.For(0, 4, _ => stt.Transcribe(audio, ""));

        Assert.Equal(1, engine.MaxConcurrentTranscribes);
        Assert.Equal(4, engine.TranscribeCalls.Count);
    }

    [Fact]
    public void Dispose_is_idempotent_and_blocks_further_transcription()
    {
        var config = new AppConfig();
        var engine = new FakeWhisperEngine();
        var stt = new WhisperSpeechToText(config.Stt, engine);

        stt.Dispose();
        stt.Dispose();

        Assert.Equal(1, engine.DisposeCount);
        Assert.Throws<ObjectDisposedException>(() => stt.Transcribe(new float[WhisperSpeechToText.MinAudioSamples], ""));
    }


    [Fact]
    public void Transcribe_cpu_mode_reports_active_cpu_after_warmup()
    {
        var config = new AppConfig();
        config.Stt.Device = "cpu";
        var engine = new FakeWhisperEngine { ActiveDevice = "cpu", Result = "ok" };
        using var stt = new WhisperSpeechToText(config.Stt, engine);

        stt.Warmup();

        Assert.True(stt.IsReady);
        Assert.Equal("cpu", stt.ConfiguredDevice);
        Assert.Equal("cpu", stt.ActiveDevice);
        Assert.Single(engine.WarmupCalls);
    }

    [Fact]
    public async Task Dispose_during_first_run_download_cancels_promptly_and_cleans_part_file()
    {
        using var temp = new TempDirectory();
        var handler = new CancellationProbeHandler();
        using var client = new HttpClient(handler);
        var store = new WhisperModelStore(temp.Path, client);
        var config = new AppConfig();
        config.Stt.Model = "custom-hung";
        var stt = new WhisperSpeechToText(config, new TestListLogger(), store);
        Task warmup = Task.Run(() => stt.Warmup());
        await handler.Started.WaitAsync(SlowCiTimeout);
        Assert.NotEmpty(Directory.GetFiles(temp.Path, "*.part"));
        Task dispose = Task.Run(() => stt.Dispose());
        await dispose.WaitAsync(SlowCiTimeout);

        OperationCanceledException error = await Assert.ThrowsAnyAsync<OperationCanceledException>(
            () => warmup.WaitAsync(SlowCiTimeout));
        Assert.True(handler.ObservedCancellation);
        Assert.Equal(handler.ObservedToken, error.CancellationToken);
        Assert.True(error.CancellationToken.IsCancellationRequested);
        Assert.Empty(Directory.GetFiles(temp.Path, "*.part"));
        Assert.False(File.Exists(Path.Combine(temp.Path, "ggml-custom-hung.bin")));
    }

    [Fact]
    public void Warmup_progress_overload_forwards_to_engine_creation_and_ready_once()
    {
        var config = new AppConfig();
        var engine = new FakeWhisperEngine();
        IProgress<double>? seen = null;
        int factoryCalls = 0;
        using var stt = new WhisperSpeechToText(config.Stt, progress =>
        {
            factoryCalls++;
            seen = progress;
            return engine;
        });
        var progress = new ProgressRecorder();

        stt.Warmup(progress);
        stt.Warmup(progress);

        Assert.Same(progress, seen);
        Assert.Equal(1, factoryCalls);
        Assert.Single(engine.WarmupCalls);
        Assert.True(stt.IsReady);
    }

    [Fact]
    public void Parameterless_Warmup_forwards_null_progress()
    {
        var config = new AppConfig();
        var engine = new FakeWhisperEngine();
        IProgress<double>? seen = new ProgressRecorder();
        using var stt = new WhisperSpeechToText(config.Stt, progress =>
        {
            seen = progress;
            return engine;
        });

        stt.Warmup();

        Assert.Null(seen);
        Assert.True(stt.IsReady);
        Assert.Single(engine.WarmupCalls);
    }

    [Fact]
    public async Task Warmup_progress_overload_forwards_download_progress_to_model_store()
    {
        using var temp = new TempDirectory();
        byte[] firstChunk = new byte[2_048];
        "lmgg"u8.CopyTo(firstChunk);
        var handler = new FirstChunkHangHandler(firstChunk, contentLength: 100_000);
        using var client = new HttpClient(handler);
        var store = new WhisperModelStore(temp.Path, client);
        var config = new AppConfig();
        config.Stt.Model = "custom-progress";
        var recorder = new ProgressRecorder();
        TaskCompletionSource<bool> reported = new(TaskCreationOptions.RunContinuationsAsynchronously);
        recorder.OnReport = value =>
        {
            if (value > 0)
            {
                reported.TrySetResult(true);
            }
        };
        using var stt = new WhisperSpeechToText(config, new TestListLogger(), store);
        Task warmup = Task.Run(() => stt.Warmup(recorder));
        await reported.Task.WaitAsync(TimeSpan.FromSeconds(2));
        List<double> during = recorder.Snapshot();

        stt.Dispose();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => warmup);
        Assert.NotEmpty(during);
        Assert.All(during, value => Assert.InRange(value, 0.0, 1.0));
        Assert.Empty(Directory.GetFiles(temp.Path, "*.part"));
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

    private static float[] SpeechAudio(float amplitude = 0.2f)
    {
        var samples = new float[WhisperSpeechToText.MinAudioSamples];
        for (int i = 0; i < samples.Length; i++)
        {
            samples[i] = amplitude * (float)Math.Sin(2.0 * Math.PI * 440.0 * i / WhisperSpeechToText.SampleRate);
        }

        return samples;
    }

    internal sealed class FakeWhisperEngine : IWhisperEngine
    {
        private int _active;
        private int _maxConcurrent;

        public string ActiveDevice { get; init; } = "cpu";

        public string Result { get; init; } = "";

        public int DelayMilliseconds { get; init; }

        public List<(string Language, int BeamSize)> WarmupCalls { get; } = [];

        public List<Call> TranscribeCalls { get; } = [];

        public int MaxConcurrentTranscribes => Volatile.Read(ref _maxConcurrent);

        public int DisposeCount { get; private set; }

        public void Warmup(string language, int beamSize)
        {
            WarmupCalls.Add((language, beamSize));
        }

        public string Transcribe(float[] audio16kMono, string language, int beamSize, string prompt)
        {
            int active = Interlocked.Increment(ref _active);
            int observed;
            while (active > (observed = Volatile.Read(ref _maxConcurrent)))
            {
                Interlocked.CompareExchange(ref _maxConcurrent, active, observed);
            }

            try
            {
                if (DelayMilliseconds > 0)
                {
                    Thread.Sleep(DelayMilliseconds);
                }

                lock (TranscribeCalls)
                {
                    TranscribeCalls.Add(new Call(audio16kMono, language, beamSize, prompt));
                }

                return Result;
            }
            finally
            {
                Interlocked.Decrement(ref _active);
            }
        }

        public void Dispose() => DisposeCount++;

        internal sealed record Call(float[] Audio, string Language, int BeamSize, string Prompt);
    }
}
