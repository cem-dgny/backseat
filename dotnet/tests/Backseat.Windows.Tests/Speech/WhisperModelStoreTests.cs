using System.Net;
using System.Net.Http;
using Backseat.Speech.Whisper;
using Whisper.net.Ggml;
using Xunit;

namespace Backseat.Windows.Tests.Speech;

public sealed class WhisperModelStoreTests
{
    private static readonly TimeSpan SlowCiTimeout = TimeSpan.FromSeconds(15);

    [Theory]
    [InlineData(null, "ggml-large-v3-turbo-q5_0.bin", GgmlType.LargeV3Turbo, QuantizationType.Q5_0)]
    [InlineData("", "ggml-large-v3-turbo-q5_0.bin", GgmlType.LargeV3Turbo, QuantizationType.Q5_0)]
    [InlineData("large-v3-turbo", "ggml-large-v3-turbo-q5_0.bin", GgmlType.LargeV3Turbo, QuantizationType.Q5_0)]
    [InlineData("large-v3-turbo-q5_0", "ggml-large-v3-turbo-q5_0.bin", GgmlType.LargeV3Turbo, QuantizationType.Q5_0)]
    [InlineData("LARGE-V3-TURBO", "ggml-large-v3-turbo-q5_0.bin", GgmlType.LargeV3Turbo, QuantizationType.Q5_0)]
    [InlineData("base.en", "ggml-base.en.bin", GgmlType.BaseEn, QuantizationType.NoQuantization)]
    [InlineData("tiny.en", "ggml-tiny.en.bin", GgmlType.TinyEn, QuantizationType.NoQuantization)]
    [InlineData("small.en-q8_0", "ggml-small.en-q8_0.bin", GgmlType.SmallEn, QuantizationType.Q8_0)]
    [InlineData("ggml-base.en", "ggml-base.en.bin", GgmlType.BaseEn, QuantizationType.NoQuantization)]
    public void ResolveSpec_maps_known_model_names_to_ggml_filenames(
        string? modelName,
        string expectedFileName,
        GgmlType expectedType,
        QuantizationType expectedQuantization)
    {
        WhisperModelSpec spec = WhisperModelStore.ResolveSpec(modelName);

        Assert.Equal(expectedFileName, spec.FileName);
        Assert.Equal(expectedType, spec.ModelType);
        Assert.Equal(expectedQuantization, spec.Quantization);
        Assert.Equal(WhisperModelStore.HuggingFaceBaseUrl + expectedFileName, spec.DownloadUrl);
        Assert.Null(spec.ExplicitPath);
    }

    [Fact]
    public void ResolveSpec_keeps_explicit_bin_path_and_known_type()
    {
        string explicitPath = Path.Combine(Path.GetTempPath(), "models", "ggml-base.en.bin");

        WhisperModelSpec spec = WhisperModelStore.ResolveSpec(explicitPath);

        Assert.Equal(explicitPath, spec.ExplicitPath);
        Assert.Equal("ggml-base.en.bin", spec.FileName);
        Assert.Equal(GgmlType.BaseEn, spec.ModelType);
        Assert.Equal(QuantizationType.NoQuantization, spec.Quantization);
    }

    [Fact]
    public void ResolveSpec_maps_unknown_model_to_hugging_face_url()
    {
        WhisperModelSpec spec = WhisperModelStore.ResolveSpec("distil-large-v3");

        Assert.Equal("ggml-distil-large-v3.bin", spec.FileName);
        Assert.Null(spec.ModelType);
        Assert.Equal("https://huggingface.co/ggerganov/whisper.cpp/resolve/main/ggml-distil-large-v3.bin", spec.DownloadUrl);
    }

    [Fact]
    public void GetModelPath_resolves_relative_names_and_explicit_paths()
    {
        using var temp = new TempDirectory();
        var store = new WhisperModelStore(temp.Path);

        Assert.Equal(Path.Combine(temp.Path, "ggml-large-v3-turbo-q5_0.bin"), store.GetModelPath("large-v3-turbo"));
        Assert.Equal(Path.Combine(temp.Path, "ggml-base.en.bin"), store.GetModelPath("ggml-base.en.bin"));

        string rooted = temp.Combine("custom", "model.bin");
        Assert.Equal(rooted, store.GetModelPath(rooted));
    }

    [Fact]
    public void HasValidGgmlMagic_accepts_lmgg_and_rejects_other_headers()
    {
        Assert.True(WhisperModelStore.HasValidGgmlMagic("lmgg"u8));
        Assert.True(WhisperModelStore.HasValidGgmlMagic("lmggrest"u8));
        Assert.False(WhisperModelStore.HasValidGgmlMagic("ggml"u8));
        Assert.False(WhisperModelStore.HasValidGgmlMagic("zip!"u8));
        Assert.False(WhisperModelStore.HasValidGgmlMagic("lmg"u8));
        Assert.False(WhisperModelStore.HasValidGgmlMagic(ReadOnlySpan<byte>.Empty));
    }

    [Fact]
    public void HasValidGgmlMagic_checks_file_contents()
    {
        using var temp = new TempDirectory();
        string valid = temp.Combine("valid.bin");
        string invalid = temp.Combine("invalid.bin");
        File.WriteAllBytes(valid, "lmggpayload"u8.ToArray());
        File.WriteAllBytes(invalid, "ggmlpayload"u8.ToArray());

        Assert.True(WhisperModelStore.HasValidGgmlMagic(valid));
        Assert.False(WhisperModelStore.HasValidGgmlMagic(invalid));
        Assert.False(WhisperModelStore.HasValidGgmlMagic(temp.Combine("missing.bin")));
    }

    [Fact]
    public void EnsureModel_returns_existing_valid_model_without_network()
    {
        using var temp = new TempDirectory();
        string path = Path.Combine(temp.Path, "ggml-base.en.bin");
        File.WriteAllBytes(path, "lmggalready-cached"u8.ToArray());
        using var client = new HttpClient(new StubHttpMessageHandler(StubHttpMessageHandler.Throwing));
        var store = new WhisperModelStore(temp.Path, client);

        string resolved = store.EnsureModel("base.en");

        Assert.Equal(path, resolved);
    }

    [Fact]
    public void EnsureModel_rejects_existing_explicit_file_with_invalid_magic()
    {
        using var temp = new TempDirectory();
        string path = temp.Combine("custom.bin");
        File.WriteAllBytes(path, "not-a-ggml-file"u8.ToArray());
        using var client = new HttpClient(new StubHttpMessageHandler(StubHttpMessageHandler.Throwing));
        var store = new WhisperModelStore(temp.Path, client);

        Assert.Throws<InvalidDataException>(() => store.EnsureModel(path));
    }

    [Fact]
    public void EnsureModel_throws_when_missing_unknown_explicit_file_has_no_download_source()
    {
        using var temp = new TempDirectory();
        string path = temp.Combine("custom.bin");
        using var client = new HttpClient(new StubHttpMessageHandler(StubHttpMessageHandler.Throwing));
        var store = new WhisperModelStore(temp.Path, client);

        Assert.Throws<FileNotFoundException>(() => store.EnsureModel(path));
        Assert.False(File.Exists(path));
        Assert.Empty(Directory.GetFiles(temp.Path, "*.part"));
    }

    [Fact]
    public void EnsureModel_downloads_to_unique_temp_and_atomically_installs_model()
    {
        using var temp = new TempDirectory();
        string destination = Path.Combine(temp.Path, "ggml-custom-model.bin");
        var handler = new StubHttpMessageHandler(_ => StubHttpMessageHandler.Bytes("lmggDOWNLOADED"u8.ToArray()));
        using var client = new HttpClient(handler);
        var store = new WhisperModelStore(temp.Path, client);

        string resolved = store.EnsureModel("custom-model");

        Assert.Equal(destination, resolved);
        Assert.Equal("lmggDOWNLOADED", File.ReadAllText(destination));
        Assert.Empty(Directory.GetFiles(temp.Path, "*.part"));
        Assert.Equal(WhisperModelStore.HuggingFaceBaseUrl + "ggml-custom-model.bin", handler.Requests.Single().RequestUri!.ToString());
    }

    [Fact]
    public async Task EnsureModel_concurrent_downloads_to_same_target_succeed_without_collision()
    {
        using var temp = new TempDirectory();
        string destination = Path.Combine(temp.Path, "ggml-custom-concurrent.bin");
        var handler = new BarrierResponseHandler(2, _ => "lmggCONCURRENT"u8.ToArray());
        using var client = new HttpClient(handler);
        var first = new WhisperModelStore(temp.Path, client);
        var second = new WhisperModelStore(temp.Path, client);

        string[] results = await Task.WhenAll(
            first.EnsureModelAsync("custom-concurrent"),
            second.EnsureModelAsync("custom-concurrent"));

        Assert.Equal([destination, destination], results);
        Assert.Equal("lmggCONCURRENT", File.ReadAllText(destination));
        Assert.Equal(2, handler.Requests);
        Assert.Empty(Directory.GetFiles(temp.Path, "*.part"));
    }

    [Fact]
    public async Task EnsureModel_cancellation_aborts_hung_download_and_removes_part_file()
    {
        using var temp = new TempDirectory();
        var handler = new CancellationProbeHandler();
        using var client = new HttpClient(handler);
        var store = new WhisperModelStore(temp.Path, client);
        using var cts = new CancellationTokenSource();

        Task<string> download = store.EnsureModelAsync("custom-hung", cts.Token);
        await handler.Started.WaitAsync(SlowCiTimeout);
        Assert.NotEmpty(Directory.GetFiles(temp.Path, "*.part"));
        cts.Cancel();

        OperationCanceledException error = await Assert.ThrowsAnyAsync<OperationCanceledException>(
            () => download.WaitAsync(SlowCiTimeout));
        Assert.Equal(cts.Token, handler.ObservedToken);
        Assert.True(handler.ObservedCancellation);
        Assert.Equal(handler.ObservedToken, error.CancellationToken);
        Assert.True(error.CancellationToken.IsCancellationRequested);
        Assert.Empty(Directory.GetFiles(temp.Path, "*.part"));
        Assert.False(File.Exists(Path.Combine(temp.Path, "ggml-custom-hung.bin")));
    }

    [Fact]
    public void EnsureModel_rejects_download_without_ggml_magic_and_cleans_part()
    {
        using var temp = new TempDirectory();
        var handler = new StubHttpMessageHandler(_ => StubHttpMessageHandler.Bytes("NOTGGML"u8.ToArray()));
        using var client = new HttpClient(handler);
        var store = new WhisperModelStore(temp.Path, client);

        Assert.Throws<InvalidDataException>(() => store.EnsureModel("custom-model"));
        Assert.False(File.Exists(Path.Combine(temp.Path, "ggml-custom-model.bin")));
        Assert.Empty(Directory.GetFiles(temp.Path, "*.part"));
    }

    [Fact]
    public async Task EnsureModel_reports_monotonic_throttled_progress_ending_at_one_when_length_known()
    {
        using var temp = new TempDirectory();
        string destination = Path.Combine(temp.Path, "ggml-custom-progress.bin");
        byte[] content = BuildModelContent(200_000);
        using var client = new HttpClient(new ContentLengthHandler(content, chunkSize: 1000));
        var store = new WhisperModelStore(temp.Path, client);
        var recorder = new ProgressRecorder();

        string resolved = await store.EnsureModelAsync("custom-progress", progress: recorder);

        Assert.Equal(destination, resolved);
        Assert.True(WhisperModelStore.HasValidGgmlMagic(destination));
        Assert.Empty(Directory.GetFiles(temp.Path, "*.part"));
        List<double> values = recorder.Snapshot();
        Assert.NotEmpty(values);
        Assert.InRange(values.Count, 10, 110);
        for (int i = 0; i < values.Count; i++)
        {
            Assert.InRange(values[i], 0.0, 1.0);
            if (i > 0)
            {
                Assert.True(values[i] > values[i - 1], "Progress must be strictly monotonic.");
            }
        }

        Assert.Equal(1.0, values[^1]);
    }

    [Fact]
    public void EnsureModel_reports_no_progress_when_content_length_is_missing()
    {
        using var temp = new TempDirectory();
        byte[] content = BuildModelContent(4_096);
        var handler = new StubHttpMessageHandler(_ =>
        {
            var response = new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StreamContent(new ChunkedReadStream(content, chunkSize: 512)),
            };
            response.Content.Headers.ContentLength = null;
            return response;
        });
        using var client = new HttpClient(handler);
        var store = new WhisperModelStore(temp.Path, client);
        var recorder = new ProgressRecorder();

        string resolved = store.EnsureModel("custom-no-length", progress: recorder);

        Assert.True(File.Exists(resolved));
        Assert.Empty(recorder.Snapshot());
    }

    [Fact]
    public void EnsureModel_reports_no_progress_when_model_is_cached()
    {
        using var temp = new TempDirectory();
        string path = Path.Combine(temp.Path, "ggml-base.en.bin");
        File.WriteAllBytes(path, "lmggalready-cached"u8.ToArray());
        using var client = new HttpClient(new StubHttpMessageHandler(StubHttpMessageHandler.Throwing));
        var store = new WhisperModelStore(temp.Path, client);
        var recorder = new ProgressRecorder();

        string resolved = store.EnsureModel("base.en", progress: recorder);

        Assert.Equal(path, resolved);
        Assert.Empty(recorder.Snapshot());
    }

    [Fact]
    public async Task EnsureModel_cancellation_stops_progress_and_cleans_part_file()
    {
        using var temp = new TempDirectory();
        byte[] firstChunk = BuildModelContent(2_048);
        var handler = new FirstChunkHangHandler(firstChunk, contentLength: 100_000);
        using var client = new HttpClient(handler);
        var store = new WhisperModelStore(temp.Path, client);
        using var cts = new CancellationTokenSource();
        TaskCompletionSource<bool> reported = new(TaskCreationOptions.RunContinuationsAsynchronously);
        var recorder = new ProgressRecorder
        {
            OnReport = value =>
            {
                if (value > 0)
                {
                    reported.TrySetResult(true);
                }
            },
        };

        Task<string> download = store.EnsureModelAsync("custom-progress-cancel", cts.Token, recorder);
        await reported.Task.WaitAsync(TimeSpan.FromSeconds(2));
        int countBeforeCancel = recorder.Snapshot().Count;
        cts.Cancel();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => download);
        List<double> values = recorder.Snapshot();
        Assert.Equal(countBeforeCancel, values.Count);
        Assert.NotEmpty(values);
        Assert.All(values, value => Assert.InRange(value, 0.0, 1.0));
        Assert.DoesNotContain(values, value => value >= 1.0);
        Assert.False(File.Exists(Path.Combine(temp.Path, "ggml-custom-progress-cancel.bin")));
        Assert.Empty(Directory.GetFiles(temp.Path, "*.part"));
    }

    private static byte[] BuildModelContent(int length)
    {
        byte[] content = new byte[length];
        "lmgg"u8.CopyTo(content);
        return content;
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

    private sealed class ContentLengthHandler(byte[] content, int chunkSize) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(
            HttpRequestMessage request,
            CancellationToken cancellationToken)
        {
            var response = new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StreamContent(new ChunkedReadStream(content, chunkSize)),
            };
            response.Content.Headers.ContentLength = content.Length;
            return Task.FromResult(response);
        }
    }

    private sealed class FirstChunkHangHandler(byte[] firstChunk, long contentLength) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(
            HttpRequestMessage request,
            CancellationToken cancellationToken)
        {
            var response = new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StreamContent(new FirstChunkHangStream(firstChunk)),
            };
            response.Content.Headers.ContentLength = contentLength;
            return Task.FromResult(response);
        }
    }

    private sealed class ChunkedReadStream(byte[] data, int chunkSize) : Stream
    {
        private int _position;

        public override bool CanRead => true;

        public override bool CanSeek => false;

        public override bool CanWrite => false;

        public override long Length => throw new NotSupportedException();

        public override long Position
        {
            get => throw new NotSupportedException();
            set => throw new NotSupportedException();
        }

        public override int Read(byte[] buffer, int offset, int count)
        {
            int remaining = data.Length - _position;
            if (remaining <= 0)
            {
                return 0;
            }

            int toCopy = Math.Min(Math.Min(chunkSize, count), remaining);
            Buffer.BlockCopy(data, _position, buffer, offset, toCopy);
            _position += toCopy;
            return toCopy;
        }

        public override ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
        {
            cancellationToken.ThrowIfCancellationRequested();
            int remaining = data.Length - _position;
            if (remaining <= 0)
            {
                return ValueTask.FromResult(0);
            }

            int toCopy = Math.Min(Math.Min(chunkSize, buffer.Length), remaining);
            data.AsSpan(_position, toCopy).CopyTo(buffer.Span);
            _position += toCopy;
            return ValueTask.FromResult(toCopy);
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
            var response = new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StreamContent(_stream),
            };
            return Task.FromResult(response);
        }
    }
}
