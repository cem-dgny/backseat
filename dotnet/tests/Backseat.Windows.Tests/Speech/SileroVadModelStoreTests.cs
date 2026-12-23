using System.Net;
using System.Net.Http;
using System.Security.Cryptography;
using Backseat.Speech;
using Backseat.Speech.Vad;
using Backseat.Windows.Tests.Audio;
using Microsoft.Extensions.Logging;
using Xunit;

namespace Backseat.Windows.Tests.Speech;

public sealed class SileroVadModelStoreTests
{
    [Fact]
    public void Constants_pin_verified_silero_vad_v5_1_2_artifact()
    {
        Assert.Equal("silero_vad.onnx", SileroVadModelStore.ModelFileName);
        Assert.Equal(
            "https://github.com/snakers4/silero-vad/raw/v5.1.2/src/silero_vad/data/silero_vad.onnx",
            SileroVadModelStore.ModelUrl);
        Assert.Equal(
            "2623a2953f6ff3d2c1e61740c6cdb7168133479b267dfef114a4a3cc5bdd788f",
            SileroVadModelStore.ExpectedSha256);
        Assert.Equal(2327524L, SileroVadModelStore.ExpectedSizeBytes);

        var store = new SileroVadModelStore();
        Assert.Equal(SpeechPaths.VadModelsDirectory, store.ModelDirectory);
        Assert.Equal(Path.Combine(SpeechPaths.VadModelsDirectory, SileroVadModelStore.ModelFileName), store.ModelPath);
        Assert.EndsWith(
            Path.Combine("models", "vad"),
            SpeechPaths.VadModelsDirectory,
            StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task EnsureModelAsync_downloads_verifies_publishes_and_reports_progress()
    {
        using var temp = new TempDirectory();
        string modelDir = temp.Combine("models", "vad");
        byte[] content = TestPayload(300_000);
        var handler = new StubHttpMessageHandler(request => new HttpResponseMessage(HttpStatusCode.OK)
        {
            Content = ChunkedContent(content, chunkSize: 4096),
        });
        using var client = new HttpClient(handler);
        var logger = new TestListLogger();
        var store = CreateStore(modelDir, client, content, logger);
        var recorder = new ProgressRecorder();

        string path = await store.EnsureModelAsync(recorder);

        Assert.Equal(store.ModelPath, path);
        Assert.Equal(content, File.ReadAllBytes(path));
        Assert.Single(handler.Requests);
        Assert.Equal(SileroVadModelStore.ModelUrl, handler.Requests[0].RequestUri!.ToString());
        List<double> values = recorder.Snapshot();
        Assert.NotEmpty(values);
        Assert.All(values, value => Assert.InRange(value, 0.0, 1.0));
        for (int i = 1; i < values.Count; i++)
        {
            Assert.True(values[i] > values[i - 1], "Progress must be strictly monotonic.");
        }

        Assert.Contains(values, value => value > 0.0 && value < 1.0);
        Assert.Equal(1.0, values[^1]);
        Assert.Empty(Directory.GetFiles(modelDir, "*.part"));
        Assert.True(logger.HasEntry(LogLevel.Information, "Downloaded silero_vad.onnx"));
    }

    [Fact]
    public async Task EnsureModelAsync_cached_valid_model_skips_http()
    {
        using var temp = new TempDirectory();
        string modelDir = temp.Combine("vad");
        byte[] content = TestPayload(4096);
        Directory.CreateDirectory(modelDir);
        string path = Path.Combine(modelDir, SileroVadModelStore.ModelFileName);
        File.WriteAllBytes(path, content);
        var handler = new StubHttpMessageHandler(StubHttpMessageHandler.Throwing);
        using var client = new HttpClient(handler);
        var store = CreateStore(modelDir, client, content);

        string result = await store.EnsureModelAsync();

        Assert.Equal(path, result);
        Assert.Empty(handler.Requests);
        Assert.Equal(content, File.ReadAllBytes(path));
        Assert.Empty(Directory.GetFiles(modelDir, "*.part"));
    }

    [Fact]
    public async Task EnsureModelAsync_cached_wrong_size_model_redownloads_and_replaces()
    {
        using var temp = new TempDirectory();
        string modelDir = temp.Combine("vad");
        byte[] content = TestPayload(4096);
        Directory.CreateDirectory(modelDir);
        string path = Path.Combine(modelDir, SileroVadModelStore.ModelFileName);
        File.WriteAllBytes(path, TestPayload(128));
        var handler = new StubHttpMessageHandler(_ => new HttpResponseMessage(HttpStatusCode.OK)
        {
            Content = new ByteArrayContent(content),
        });
        using var client = new HttpClient(handler);
        var logger = new TestListLogger();
        var store = CreateStore(modelDir, client, content, logger);

        string result = await store.EnsureModelAsync();

        Assert.Equal(path, result);
        Assert.Single(handler.Requests);
        Assert.Equal(content, File.ReadAllBytes(path));
        Assert.True(logger.HasEntry(LogLevel.Warning, "failed verification"));
        Assert.Empty(Directory.GetFiles(modelDir, "*.part"));
    }

    [Fact]
    public async Task EnsureModelAsync_cached_wrong_hash_model_redownloads_and_replaces()
    {
        using var temp = new TempDirectory();
        string modelDir = temp.Combine("vad");
        byte[] content = TestPayload(4096);
        byte[] corrupt = (byte[])content.Clone();
        corrupt[0] ^= 0xFF;
        Directory.CreateDirectory(modelDir);
        string path = Path.Combine(modelDir, SileroVadModelStore.ModelFileName);
        File.WriteAllBytes(path, corrupt);
        var handler = new StubHttpMessageHandler(_ => new HttpResponseMessage(HttpStatusCode.OK)
        {
            Content = new ByteArrayContent(content),
        });
        using var client = new HttpClient(handler);
        var logger = new TestListLogger();
        var store = CreateStore(modelDir, client, content, logger);

        string result = await store.EnsureModelAsync();

        Assert.Equal(path, result);
        Assert.Single(handler.Requests);
        Assert.Equal(content, File.ReadAllBytes(path));
        Assert.True(logger.HasEntry(LogLevel.Warning, "failed verification"));
        Assert.Empty(Directory.GetFiles(modelDir, "*.part"));
    }

    [Fact]
    public async Task EnsureModelAsync_status_failure_throws_and_cleans_part()
    {
        using var temp = new TempDirectory();
        string modelDir = temp.Combine("vad");
        byte[] content = TestPayload(1024);
        var handler = new StubHttpMessageHandler(_ => new HttpResponseMessage(HttpStatusCode.InternalServerError));
        using var client = new HttpClient(handler);
        var store = CreateStore(modelDir, client, content);

        await Assert.ThrowsAsync<HttpRequestException>(() => store.EnsureModelAsync());

        Assert.False(File.Exists(store.ModelPath));
        Assert.Empty(Directory.GetFiles(modelDir, "*.part"));
    }

    [Fact]
    public async Task EnsureModelAsync_transport_failure_throws_and_cleans_part()
    {
        using var temp = new TempDirectory();
        string modelDir = temp.Combine("vad");
        byte[] content = TestPayload(1024);
        var handler = new StubHttpMessageHandler(_ => throw new HttpRequestException("network down"));
        using var client = new HttpClient(handler);
        var store = CreateStore(modelDir, client, content);

        await Assert.ThrowsAsync<HttpRequestException>(() => store.EnsureModelAsync());

        Assert.False(File.Exists(store.ModelPath));
        Assert.Empty(Directory.GetFiles(modelDir, "*.part"));
    }

    [Fact]
    public async Task EnsureModelAsync_truncated_stream_throws_and_cleans_part()
    {
        using var temp = new TempDirectory();
        string modelDir = temp.Combine("vad");
        byte[] content = TestPayload(4096);
        var truncated = new ByteArrayContent(TestPayload(100));
        truncated.Headers.ContentLength = content.Length;
        var handler = new StubHttpMessageHandler(_ => new HttpResponseMessage(HttpStatusCode.OK)
        {
            Content = truncated,
        });
        using var client = new HttpClient(handler);
        var store = CreateStore(modelDir, client, content);

        InvalidDataException error = await Assert.ThrowsAsync<InvalidDataException>(() => store.EnsureModelAsync());

        Assert.Contains("truncated", error.Message, StringComparison.Ordinal);
        Assert.False(File.Exists(store.ModelPath));
        Assert.Empty(Directory.GetFiles(modelDir, "*.part"));
    }

    [Fact]
    public async Task EnsureModelAsync_empty_download_throws_and_cleans_part()
    {
        using var temp = new TempDirectory();
        string modelDir = temp.Combine("vad");
        byte[] content = TestPayload(4096);
        var handler = new StubHttpMessageHandler(_ => new HttpResponseMessage(HttpStatusCode.OK)
        {
            Content = new ByteArrayContent([]),
        });
        using var client = new HttpClient(handler);
        var store = CreateStore(modelDir, client, content);

        InvalidDataException error = await Assert.ThrowsAsync<InvalidDataException>(() => store.EnsureModelAsync());

        Assert.Contains("was empty", error.Message, StringComparison.Ordinal);
        Assert.False(File.Exists(store.ModelPath));
        Assert.Empty(Directory.GetFiles(modelDir, "*.part"));
    }

    [Fact]
    public async Task EnsureModelAsync_size_mismatch_throws_and_leaves_no_model()
    {
        using var temp = new TempDirectory();
        string modelDir = temp.Combine("vad");
        byte[] content = TestPayload(4096);
        var handler = new StubHttpMessageHandler(_ => new HttpResponseMessage(HttpStatusCode.OK)
        {
            Content = new ByteArrayContent(TestPayload(2048)),
        });
        using var client = new HttpClient(handler);
        var store = CreateStore(modelDir, client, content);

        InvalidDataException error = await Assert.ThrowsAsync<InvalidDataException>(() => store.EnsureModelAsync());

        Assert.Contains("size mismatch", error.Message, StringComparison.Ordinal);
        Assert.Contains(content.Length.ToString(System.Globalization.CultureInfo.InvariantCulture), error.Message, StringComparison.Ordinal);
        Assert.False(File.Exists(store.ModelPath));
        Assert.Empty(Directory.GetFiles(modelDir, "*.part"));
    }

    [Fact]
    public async Task EnsureModelAsync_sha_mismatch_throws_and_leaves_no_model()
    {
        using var temp = new TempDirectory();
        string modelDir = temp.Combine("vad");
        byte[] content = TestPayload(4096);
        byte[] wrong = (byte[])content.Clone();
        wrong[^1] ^= 0x01;
        var handler = new StubHttpMessageHandler(_ => new HttpResponseMessage(HttpStatusCode.OK)
        {
            Content = new ByteArrayContent(wrong),
        });
        using var client = new HttpClient(handler);
        string expectedSha = Sha256Hex(content);
        var store = new SileroVadModelStore(modelDir, client, null, expectedSha, content.Length);

        InvalidDataException error = await Assert.ThrowsAsync<InvalidDataException>(() => store.EnsureModelAsync());

        Assert.Contains("SHA256 mismatch", error.Message, StringComparison.Ordinal);
        Assert.Contains(expectedSha, error.Message, StringComparison.Ordinal);
        Assert.False(File.Exists(store.ModelPath));
        Assert.Empty(Directory.GetFiles(modelDir, "*.part"));
    }

    [Fact]
    public async Task EnsureModelAsync_cancellation_cleans_part_and_propagates()
    {
        using var temp = new TempDirectory();
        string modelDir = temp.Combine("vad");
        byte[] content = TestPayload(4096);
        var handler = new HangingDownloadHandler();
        using var client = new HttpClient(handler);
        var store = CreateStore(modelDir, client, content);
        using var cts = new CancellationTokenSource();

        Task<string> download = store.EnsureModelAsync(ct: cts.Token);
        await handler.Started.WaitAsync(TimeSpan.FromSeconds(2));
        Assert.NotEmpty(Directory.GetFiles(modelDir, "*.part"));
        cts.Cancel();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => download);
        Assert.False(File.Exists(store.ModelPath));
        Assert.Empty(Directory.GetFiles(modelDir, "*.part"));
    }

    [Fact]
    public async Task EnsureModelAsync_concurrent_downloads_publish_atomically()
    {
        using var temp = new TempDirectory();
        string modelDir = temp.Combine("vad");
        byte[] content = TestPayload(8192);
        var handler = new BarrierResponseHandler(2, _ => content);
        using var client = new HttpClient(handler);
        var first = CreateStore(modelDir, client, content);
        var second = CreateStore(modelDir, client, content);

        string[] results = await Task.WhenAll(first.EnsureModelAsync(), second.EnsureModelAsync());

        Assert.Equal(first.ModelPath, results[0]);
        Assert.Equal(first.ModelPath, results[1]);
        Assert.Equal(content, File.ReadAllBytes(first.ModelPath));
        Assert.Equal(2, handler.Requests);
        Assert.Empty(Directory.GetFiles(modelDir, "*.part"));
    }

    [Fact]
    public async Task EnsureModelAsync_sweeps_stale_part_files_and_keeps_recent_ones()
    {
        using var temp = new TempDirectory();
        string modelDir = temp.Combine("vad");
        Directory.CreateDirectory(modelDir);
        byte[] content = TestPayload(4096);
        string stale = Path.Combine(
            modelDir,
            $"{SileroVadModelStore.ModelFileName}.stale.{Guid.NewGuid():N}.part");
        string recent = Path.Combine(
            modelDir,
            $"{SileroVadModelStore.ModelFileName}.recent.{Guid.NewGuid():N}.part");
        File.WriteAllBytes(stale, [1, 2, 3]);
        File.WriteAllBytes(recent, [1, 2, 3]);
        File.SetLastWriteTimeUtc(stale, DateTime.UtcNow - TimeSpan.FromMinutes(11));
        File.SetLastWriteTimeUtc(recent, DateTime.UtcNow.AddMinutes(-1));
        var handler = new StubHttpMessageHandler(_ => new HttpResponseMessage(HttpStatusCode.OK)
        {
            Content = new ByteArrayContent(content),
        });
        using var client = new HttpClient(handler);
        var store = CreateStore(modelDir, client, content);

        string result = await store.EnsureModelAsync();

        Assert.Equal(store.ModelPath, result);
        Assert.False(File.Exists(stale));
        Assert.True(File.Exists(recent));
    }

    [Fact]
    public void IsUsable_requires_non_empty_existing_file()
    {
        using var temp = new TempDirectory();
        Assert.False(SileroVadModelStore.IsUsable(null));
        Assert.False(SileroVadModelStore.IsUsable(""));
        Assert.False(SileroVadModelStore.IsUsable(temp.Combine("missing.onnx")));

        string empty = temp.Combine("empty.onnx");
        File.WriteAllBytes(empty, []);
        Assert.False(SileroVadModelStore.IsUsable(empty));

        string nonEmpty = temp.Combine("model.onnx");
        File.WriteAllBytes(nonEmpty, [1]);
        Assert.True(SileroVadModelStore.IsUsable(nonEmpty));
    }

    private static SileroVadModelStore CreateStore(
        string modelDir,
        HttpClient client,
        byte[] expectedContent,
        ILogger? logger = null) =>
        new(modelDir, client, logger, Sha256Hex(expectedContent), expectedContent.Length);

    private static string Sha256Hex(byte[] data) =>
        Convert.ToHexString(SHA256.HashData(data)).ToLowerInvariant();

    private static byte[] TestPayload(int length)
    {
        var data = new byte[length];
        for (int i = 0; i < length; i++)
        {
            data[i] = (byte)((i * 31 + 7) & 0xFF);
        }

        return data;
    }

    private static HttpContent ChunkedContent(byte[] data, int chunkSize)
    {
        var content = new StreamContent(new ChunkedReadStream(data, chunkSize));
        content.Headers.ContentLength = data.Length;
        return content;
    }

    private sealed class ProgressRecorder : IProgress<double>
    {
        private readonly object _gate = new();
        private readonly List<double> _values = [];

        public void Report(double value)
        {
            lock (_gate)
            {
                _values.Add(value);
            }
        }

        public List<double> Snapshot()
        {
            lock (_gate)
            {
                return [.. _values];
            }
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
}
