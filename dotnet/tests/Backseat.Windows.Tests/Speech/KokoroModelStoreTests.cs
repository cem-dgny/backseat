using System.Diagnostics;
using System.IO.Compression;
using System.Net;
using System.Net.Http;
using Backseat.Speech.Kokoro;
using Xunit;

namespace Backseat.Windows.Tests.Speech;

public sealed class KokoroModelStoreTests
{
    private static readonly TimeSpan SlowCiTimeout = TimeSpan.FromSeconds(30);
    private static readonly TimeSpan CancellationBudget = TimeSpan.FromSeconds(10);

    [Fact]
    public void Download_urls_match_python_reference()
    {
        Assert.Equal(
            "https://github.com/thewh1teagle/kokoro-onnx/releases/download/model-files-v1.0/kokoro-v1.0.onnx",
            KokoroModelStore.ModelUrl);
        Assert.Equal(
            "https://github.com/thewh1teagle/kokoro-onnx/releases/download/model-files-v1.0/voices-v1.0.bin",
            KokoroModelStore.VoicesUrl);
        Assert.Equal("kokoro-v1.0.onnx", KokoroModelStore.ModelFileName);
        Assert.Equal("voices-v1.0.bin", KokoroModelStore.VoicesFileName);
    }

    [Fact]
    public void ExtractVoicesZip_extracts_npy_files_flat_and_skips_other_entries()
    {
        using var temp = new TempDirectory();
        string archivePath = temp.Combine("voices-v1.0.bin");
        WriteVoicesArchive(archivePath, [
            ("af_heart.npy", "HEART"u8.ToArray()),
            ("nested/af_bella.npy", "BELLA"u8.ToArray()),
            ("../af_sky.npy", "SKY"u8.ToArray()),
            ("README.md", "ignore me"u8.ToArray()),
        ]);
        string voicesDir = temp.Combine("voices");

        int extracted = KokoroModelStore.ExtractVoicesZip(archivePath, voicesDir);

        Assert.Equal(3, extracted);
        Assert.True(KokoroModelStore.HasVoiceFiles(voicesDir));
        Assert.Equal("HEART", File.ReadAllText(Path.Combine(voicesDir, "af_heart.npy")));
        Assert.Equal("BELLA", File.ReadAllText(Path.Combine(voicesDir, "af_bella.npy")));
        Assert.Equal("SKY", File.ReadAllText(Path.Combine(voicesDir, "af_sky.npy")));
        Assert.False(File.Exists(Path.Combine(temp.Path, "af_sky.npy")));
        Assert.False(File.Exists(Path.Combine(voicesDir, "README.md")));
        Assert.Empty(Directory.GetDirectories(temp.Path, "voices.tmp-*"));
    }

    [Fact]
    public void ExtractVoicesZip_is_idempotent()
    {
        using var temp = new TempDirectory();
        string archivePath = temp.Combine("voices-v1.0.bin");
        WriteVoicesArchive(archivePath, [("af_heart.npy", "HEART"u8.ToArray())]);
        string voicesDir = temp.Combine("voices");

        int first = KokoroModelStore.ExtractVoicesZip(archivePath, voicesDir);
        int second = KokoroModelStore.ExtractVoicesZip(archivePath, voicesDir);

        Assert.Equal(1, first);
        Assert.Equal(1, second);
        Assert.Equal("HEART", File.ReadAllText(Path.Combine(voicesDir, "af_heart.npy")));
    }

    [Fact]
    public void ExtractVoicesZip_throws_when_archive_has_no_npy_files()
    {
        using var temp = new TempDirectory();
        string archivePath = temp.Combine("voices-v1.0.bin");
        WriteVoicesArchive(archivePath, [("README.md", "no voices"u8.ToArray())]);
        string voicesDir = temp.Combine("voices");

        Assert.Throws<InvalidDataException>(() => KokoroModelStore.ExtractVoicesZip(archivePath, voicesDir));
        Assert.False(Directory.Exists(voicesDir));
    }

    [Fact]
    public void EnsureModels_extracts_existing_archive_without_network()
    {
        using var temp = new TempDirectory();
        string modelDir = temp.Combine("kokoro");
        Directory.CreateDirectory(modelDir);
        File.WriteAllBytes(Path.Combine(modelDir, "kokoro-v1.0.onnx"), "ONNX"u8.ToArray());
        WriteVoicesArchive(Path.Combine(modelDir, "voices-v1.0.bin"), [("af_heart.npy", "HEART"u8.ToArray())]);
        var handler = new StubHttpMessageHandler(StubHttpMessageHandler.Throwing);
        using var client = new HttpClient(handler);
        var store = new KokoroModelStore(modelDir, client, bundledVoicesDirectory: temp.Combine("missing-bundled"));

        KokoroModelPaths paths = store.EnsureModels();

        Assert.Equal(Path.Combine(modelDir, "kokoro-v1.0.onnx"), paths.ModelPath);
        Assert.Equal(Path.Combine(modelDir, "voices"), paths.VoicesDirectory);
        Assert.True(File.Exists(Path.Combine(paths.VoicesDirectory, "af_heart.npy")));
        Assert.Empty(handler.Requests);
    }

    [Fact]
    public void EnsureModels_uses_bundled_voices_when_archive_is_absent()
    {
        using var temp = new TempDirectory();
        string modelDir = temp.Combine("kokoro");
        string bundledDir = temp.Combine("bundled-voices");
        Directory.CreateDirectory(modelDir);
        Directory.CreateDirectory(bundledDir);
        File.WriteAllBytes(Path.Combine(modelDir, "kokoro-v1.0.onnx"), "ONNX"u8.ToArray());
        File.WriteAllBytes(Path.Combine(bundledDir, "af_heart.npy"), "HEART"u8.ToArray());
        using var client = new HttpClient(new StubHttpMessageHandler(StubHttpMessageHandler.Throwing));
        var store = new KokoroModelStore(modelDir, client, bundledVoicesDirectory: bundledDir);

        KokoroModelPaths paths = store.EnsureModels();

        Assert.Equal(bundledDir, paths.VoicesDirectory);
        Assert.False(File.Exists(Path.Combine(modelDir, "voices-v1.0.bin")));
    }

    [Fact]
    public void EnsureModels_falls_back_to_bundled_voices_when_archive_is_corrupt()
    {
        using var temp = new TempDirectory();
        string modelDir = temp.Combine("kokoro");
        string bundledDir = temp.Combine("bundled-voices");
        Directory.CreateDirectory(modelDir);
        Directory.CreateDirectory(bundledDir);
        File.WriteAllBytes(Path.Combine(modelDir, "kokoro-v1.0.onnx"), "ONNX"u8.ToArray());
        File.WriteAllBytes(Path.Combine(modelDir, "voices-v1.0.bin"), "not a zip"u8.ToArray());
        File.WriteAllBytes(Path.Combine(bundledDir, "af_heart.npy"), "HEART"u8.ToArray());
        using var client = new HttpClient(new StubHttpMessageHandler(StubHttpMessageHandler.Throwing));
        var store = new KokoroModelStore(modelDir, client, bundledVoicesDirectory: bundledDir);

        KokoroModelPaths paths = store.EnsureModels();

        Assert.Equal(bundledDir, paths.VoicesDirectory);
    }

    [Fact]
    public void EnsureModels_downloads_missing_model_and_voices_from_python_urls()
    {
        using var temp = new TempDirectory();
        string modelDir = temp.Combine("kokoro");
        byte[] voicesZip = BuildVoicesArchiveBytes([("af_heart.npy", "HEART"u8.ToArray())]);
        var handler = new StubHttpMessageHandler(request =>
        {
            string url = request.RequestUri!.ToString();
            if (url == KokoroModelStore.ModelUrl)
            {
                return StubHttpMessageHandler.Bytes("ONNXMODEL"u8.ToArray());
            }

            if (url == KokoroModelStore.VoicesUrl)
            {
                return StubHttpMessageHandler.Bytes(voicesZip);
            }

            return StubHttpMessageHandler.Bytes([], HttpStatusCode.NotFound);
        });
        using var client = new HttpClient(handler);
        var store = new KokoroModelStore(modelDir, client, bundledVoicesDirectory: temp.Combine("missing-bundled"));

        KokoroModelPaths paths = store.EnsureModels();

        Assert.Equal("ONNXMODEL", File.ReadAllText(paths.ModelPath));
        Assert.True(File.Exists(Path.Combine(paths.VoicesDirectory, "af_heart.npy")));
        string[] expectedUrls = [KokoroModelStore.ModelUrl, KokoroModelStore.VoicesUrl];
        Assert.Equal(expectedUrls, handler.Requests.Select(request => request.RequestUri!.ToString()).ToArray());
        Assert.Empty(Directory.GetFiles(modelDir, "*.part"));
    }

    [Fact]
    public void EnsureModels_cleans_part_file_when_model_download_fails()
    {
        using var temp = new TempDirectory();
        string modelDir = temp.Combine("kokoro");
        var handler = new StubHttpMessageHandler(_ => new HttpResponseMessage(HttpStatusCode.InternalServerError));
        using var client = new HttpClient(handler);
        var store = new KokoroModelStore(modelDir, client, bundledVoicesDirectory: temp.Combine("missing-bundled"));

        Assert.Throws<HttpRequestException>(() => store.EnsureModels());
        Assert.False(File.Exists(Path.Combine(modelDir, "kokoro-v1.0.onnx")));
        Assert.Empty(Directory.GetFiles(modelDir, "*.part"));
    }

    [Fact]
    public async Task EnsureModels_concurrent_downloads_to_same_target_succeed_without_collision()
    {
        using var temp = new TempDirectory();
        string modelDir = temp.Combine("kokoro");
        byte[] voicesZip = BuildVoicesArchiveBytes([("af_heart.npy", "HEART"u8.ToArray())]);
        var handler = new BarrierResponseHandler(2, request =>
        {
            string url = request.RequestUri!.ToString();
            if (url == KokoroModelStore.ModelUrl)
            {
                return "ONNXMODEL"u8.ToArray();
            }

            if (url == KokoroModelStore.VoicesUrl)
            {
                return voicesZip;
            }

            return [];
        });
        using var client = new HttpClient(handler);
        var first = new KokoroModelStore(modelDir, client, bundledVoicesDirectory: temp.Combine("missing-bundled"));
        var second = new KokoroModelStore(modelDir, client, bundledVoicesDirectory: temp.Combine("missing-bundled"));

        KokoroModelPaths[] results = await Task.WhenAll(
            first.EnsureModelsAsync(),
            second.EnsureModelsAsync());

        Assert.All(results, result =>
        {
            Assert.Equal("ONNXMODEL", File.ReadAllText(result.ModelPath));
            Assert.True(File.Exists(Path.Combine(result.VoicesDirectory, "af_heart.npy")));
        });
        Assert.InRange(handler.Requests, 3, 4);
        Assert.Empty(Directory.GetFiles(modelDir, "*.part"));
        Assert.Empty(Directory.GetDirectories(modelDir, "voices.tmp-*"));
    }

    [Fact]
    public async Task EnsureModels_cancellation_aborts_hung_download_and_removes_part_file()
    {
        using var temp = new TempDirectory();
        string modelDir = temp.Combine("kokoro");
        var handler = new HangingDownloadHandler();
        using var client = new HttpClient(handler);
        var store = new KokoroModelStore(modelDir, client, bundledVoicesDirectory: temp.Combine("missing-bundled"));
        using var cts = new CancellationTokenSource();

        Task<KokoroModelPaths> download = store.EnsureModelsAsync(cts.Token);
        await handler.Started.WaitAsync(SlowCiTimeout);
        Assert.NotEmpty(Directory.GetFiles(modelDir, "*.part"));
        var stopwatch = Stopwatch.StartNew();
        cts.Cancel();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => download.WaitAsync(SlowCiTimeout));
        Assert.True(
            stopwatch.Elapsed < CancellationBudget,
            $"Canceled download took {stopwatch.Elapsed.TotalMilliseconds:0}ms to abort.");
        Assert.Empty(Directory.GetFiles(modelDir, "*.part"));
    }

    [Fact]
    public void EnsureModels_reports_aggregated_monotonic_progress_across_missing_files()
    {
        using var temp = new TempDirectory();
        string modelDir = temp.Combine("kokoro");
        byte[] modelBytes = new byte[200_000];
        byte[] voicesZip = BuildVoicesArchiveBytes([("af_heart.npy", "HEART"u8.ToArray())]);
        var handler = new StubHttpMessageHandler(request =>
        {
            string url = request.RequestUri!.ToString();
            if (url == KokoroModelStore.ModelUrl)
            {
                return new HttpResponseMessage(HttpStatusCode.OK)
                {
                    Content = ChunkedContent(modelBytes, chunkSize: 1000),
                };
            }

            if (url == KokoroModelStore.VoicesUrl)
            {
                return new HttpResponseMessage(HttpStatusCode.OK)
                {
                    Content = ChunkedContent(voicesZip, chunkSize: 16),
                };
            }

            return new HttpResponseMessage(HttpStatusCode.NotFound);
        });
        using var client = new HttpClient(handler);
        var store = new KokoroModelStore(modelDir, client, bundledVoicesDirectory: temp.Combine("missing-bundled"));
        var recorder = new ProgressRecorder();

        KokoroModelPaths paths = store.EnsureModels(progress: recorder);

        Assert.True(File.Exists(paths.ModelPath));
        Assert.True(File.Exists(Path.Combine(paths.VoicesDirectory, "af_heart.npy")));
        Assert.Empty(Directory.GetFiles(modelDir, "*.part"));
        List<double> values = recorder.Snapshot();
        Assert.NotEmpty(values);
        Assert.All(values, value => Assert.InRange(value, 0.0, 1.0));
        for (int i = 1; i < values.Count; i++)
        {
            Assert.True(values[i] > values[i - 1], "Aggregated progress must be strictly monotonic.");
        }

        Assert.Contains(values, value => value > 0.0 && value < 0.5);
        Assert.Contains(values, value => value > 0.5);
        Assert.Equal(1.0, values[^1]);
    }

    [Fact]
    public void EnsureModels_reports_progress_only_for_single_missing_file()
    {
        using var temp = new TempDirectory();
        string modelDir = temp.Combine("kokoro");
        Directory.CreateDirectory(modelDir);
        File.WriteAllBytes(Path.Combine(modelDir, "kokoro-v1.0.onnx"), "ONNX"u8.ToArray());
        byte[] voicesZip = BuildVoicesArchiveBytes([("af_heart.npy", "HEART"u8.ToArray())]);
        var handler = new StubHttpMessageHandler(request =>
        {
            string url = request.RequestUri!.ToString();
            if (url == KokoroModelStore.VoicesUrl)
            {
                return new HttpResponseMessage(HttpStatusCode.OK)
                {
                    Content = ChunkedContent(voicesZip, chunkSize: 16),
                };
            }

            return new HttpResponseMessage(HttpStatusCode.NotFound);
        });
        using var client = new HttpClient(handler);
        var store = new KokoroModelStore(modelDir, client, bundledVoicesDirectory: temp.Combine("missing-bundled"));
        var recorder = new ProgressRecorder();

        KokoroModelPaths paths = store.EnsureModels(progress: recorder);

        Assert.True(File.Exists(Path.Combine(paths.VoicesDirectory, "af_heart.npy")));
        Assert.Single(handler.Requests);
        Assert.Equal(KokoroModelStore.VoicesUrl, handler.Requests[0].RequestUri!.ToString());
        List<double> values = recorder.Snapshot();
        Assert.NotEmpty(values);
        Assert.All(values, value => Assert.InRange(value, 0.0, 1.0));
        Assert.Equal(1.0, values[^1]);
    }

    [Fact]
    public void EnsureModels_reports_no_progress_when_cached_bundled_or_extracted()
    {
        using var bundledTemp = new TempDirectory();
        string bundledModelDir = bundledTemp.Combine("kokoro");
        string bundledDir = bundledTemp.Combine("bundled-voices");
        Directory.CreateDirectory(bundledModelDir);
        Directory.CreateDirectory(bundledDir);
        File.WriteAllBytes(Path.Combine(bundledModelDir, "kokoro-v1.0.onnx"), "ONNX"u8.ToArray());
        File.WriteAllBytes(Path.Combine(bundledDir, "af_heart.npy"), "HEART"u8.ToArray());
        using var throwingClient = new HttpClient(new StubHttpMessageHandler(StubHttpMessageHandler.Throwing));
        var bundledStore = new KokoroModelStore(bundledModelDir, throwingClient, bundledVoicesDirectory: bundledDir);
        var bundledRecorder = new ProgressRecorder();

        bundledStore.EnsureModels(progress: bundledRecorder);
        Assert.Empty(bundledRecorder.Snapshot());

        using var archiveTemp = new TempDirectory();
        string archiveModelDir = archiveTemp.Combine("kokoro");
        Directory.CreateDirectory(archiveModelDir);
        File.WriteAllBytes(Path.Combine(archiveModelDir, "kokoro-v1.0.onnx"), "ONNX"u8.ToArray());
        WriteVoicesArchive(Path.Combine(archiveModelDir, "voices-v1.0.bin"), [("af_heart.npy", "HEART"u8.ToArray())]);
        var archiveStore = new KokoroModelStore(archiveModelDir, throwingClient, bundledVoicesDirectory: archiveTemp.Combine("missing-bundled"));
        var archiveRecorder = new ProgressRecorder();

        KokoroModelPaths paths = archiveStore.EnsureModels(progress: archiveRecorder);
        Assert.True(File.Exists(Path.Combine(paths.VoicesDirectory, "af_heart.npy")));
        Assert.Empty(archiveRecorder.Snapshot());
    }

    [Fact]
    public async Task EnsureModels_cancellation_stops_progress_and_cleans_part_file()
    {
        using var temp = new TempDirectory();
        string modelDir = temp.Combine("kokoro");
        var handler = new FirstChunkHangHandler(new byte[2_048], contentLength: 100_000);
        using var client = new HttpClient(handler);
        var store = new KokoroModelStore(modelDir, client, bundledVoicesDirectory: temp.Combine("missing-bundled"));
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

        Task<KokoroModelPaths> download = store.EnsureModelsAsync(cts.Token, recorder);
        await reported.Task.WaitAsync(TimeSpan.FromSeconds(2));
        int countBeforeCancel = recorder.Snapshot().Count;
        cts.Cancel();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => download);
        List<double> values = recorder.Snapshot();
        Assert.Equal(countBeforeCancel, values.Count);
        Assert.NotEmpty(values);
        Assert.All(values, value => Assert.InRange(value, 0.0, 1.0));
        Assert.DoesNotContain(values, value => value >= 1.0);
        Assert.False(File.Exists(Path.Combine(modelDir, "kokoro-v1.0.onnx")));
        Assert.Empty(Directory.GetFiles(modelDir, "*.part"));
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

    private static void WriteVoicesArchive(string path, IReadOnlyList<(string Name, byte[] Data)> entries)
    {
        using FileStream stream = File.Create(path);
        WriteZip(stream, entries);
    }

    private static byte[] BuildVoicesArchiveBytes(IReadOnlyList<(string Name, byte[] Data)> entries)
    {
        using var stream = new MemoryStream();
        WriteZip(stream, entries);
        return stream.ToArray();
    }

    private static void WriteZip(Stream stream, IReadOnlyList<(string Name, byte[] Data)> entries)
    {
        using var archive = new ZipArchive(stream, ZipArchiveMode.Create, leaveOpen: true);
        foreach ((string name, byte[] data) in entries)
        {
            ZipArchiveEntry entry = archive.CreateEntry(name);
            using Stream entryStream = entry.Open();
            entryStream.Write(data);
        }
    }
}
