using System.Buffers.Binary;
using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Security.Cryptography;
using System.Diagnostics;
using Backseat.Core.Contracts;
using Backseat.Speech.Zonos;
using Microsoft.Extensions.Logging;

namespace Backseat.Windows.Tests.Speech;

internal sealed class ZonosProgressRecorder : IProgress<double>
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

internal sealed record ZonosCapturedRequest(
    HttpMethod Method,
    Uri RequestUri,
    string? Body,
    string? ContentType);

internal sealed class ZonosAsyncHttpMessageHandler : HttpMessageHandler
{
    private readonly Func<HttpRequestMessage, CancellationToken, Task<HttpResponseMessage>> _handler;
    private readonly object _gate = new();
    private readonly List<ZonosCapturedRequest> _requests = [];

    public ZonosAsyncHttpMessageHandler(
        Func<HttpRequestMessage, CancellationToken, Task<HttpResponseMessage>> handler)
    {
        _handler = handler;
    }

    public IReadOnlyList<ZonosCapturedRequest> Requests
    {
        get
        {
            lock (_gate)
            {
                return [.. _requests];
            }
        }
    }

    protected override async Task<HttpResponseMessage> SendAsync(
        HttpRequestMessage request,
        CancellationToken cancellationToken)
    {
        string? body = null;
        if (request.Content is not null)
        {
            body = await request.Content.ReadAsStringAsync(cancellationToken).ConfigureAwait(false);
        }

        string? mediaType = request.Content?.Headers.ContentType?.MediaType;
        lock (_gate)
        {
            _requests.Add(new ZonosCapturedRequest(
                request.Method,
                request.RequestUri!,
                body,
                mediaType));
        }

        return await _handler(request, cancellationToken).ConfigureAwait(false);
    }
}

internal sealed class ZonosChunkedStream : Stream
{
    private readonly byte[][] _chunks;
    private readonly Func<int, CancellationToken, Task>? _beforeChunk;
    private int _index;
    private int _offset;

    public ZonosChunkedStream(
        IEnumerable<byte[]> chunks,
        Func<int, CancellationToken, Task>? beforeChunk = null)
    {
        _chunks = chunks.Where(static chunk => chunk.Length > 0).ToArray();
        _beforeChunk = beforeChunk;
    }

    public override bool CanRead => true;

    public override bool CanSeek => false;

    public override bool CanWrite => false;

    public override long Length => throw new NotSupportedException();

    public override long Position
    {
        get => throw new NotSupportedException();
        set => throw new NotSupportedException();
    }

    public override void Flush()
    {
    }

    public override int Read(byte[] buffer, int offset, int count) =>
        ReadAsync(buffer.AsMemory(offset, count), CancellationToken.None).AsTask().GetAwaiter().GetResult();

    public override async ValueTask<int> ReadAsync(
        Memory<byte> buffer,
        CancellationToken cancellationToken = default)
    {
        if (_index >= _chunks.Length)
        {
            return 0;
        }

        if (_beforeChunk is not null)
        {
            await _beforeChunk(_index, cancellationToken).ConfigureAwait(false);
        }

        byte[] chunk = _chunks[_index];
        int remaining = chunk.Length - _offset;
        int count = Math.Min(buffer.Length, remaining);
        chunk.AsSpan(_offset, count).CopyTo(buffer.Span);
        _offset += count;
        if (_offset >= chunk.Length)
        {
            _index++;
            _offset = 0;
        }

        return count;
    }

    public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();

    public override void SetLength(long value) => throw new NotSupportedException();

    public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
}

internal sealed class ZonosFakeClock : IClock
{
    private readonly object _gate = new();
    private double _monotonicSeconds;

    public ZonosFakeClock(double startSeconds = 1000.0)
    {
        _monotonicSeconds = startSeconds;
    }

    public double MonotonicSeconds
    {
        get
        {
            lock (_gate)
            {
                return _monotonicSeconds;
            }
        }
    }

    public double UnixSeconds => 1_700_000_000.0 + MonotonicSeconds;

    public DateTimeOffset UtcNow => DateTimeOffset.FromUnixTimeMilliseconds((long)(UnixSeconds * 1000.0));

    public void Advance(double seconds)
    {
        lock (_gate)
        {
            _monotonicSeconds += seconds;
        }
    }
}

internal static class ZonosFakeDelay
{
    public static Func<TimeSpan, CancellationToken, Task> AdvancingClock(ZonosFakeClock clock) =>
        (delay, token) =>
        {
            token.ThrowIfCancellationRequested();
            if (delay > TimeSpan.Zero && delay != Timeout.InfiniteTimeSpan)
            {
                clock.Advance(delay.TotalSeconds);
            }

            return Task.CompletedTask;
        };
}

internal sealed class ZonosFakeProcessHandle : IZonosProcessHandle
{
    private readonly TaskCompletionSource<bool> _exited = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private readonly TaskCompletionSource<bool> _disposedCompletion = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private readonly TaskCompletionSource<bool> _gracefulStopEntered = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private int _exitedFlag;
    private int _killCalls;
    private int _gracefulStopCalls;
    private int _disposedFlag;

    public int Id { get; init; } = 4242;

    public bool ExitOnGracefulStop { get; set; } = true;

    public bool ExitOnKill { get; set; } = true;

    public string StandardErrorTail { get; set; } = string.Empty;

    public bool HasExited => Volatile.Read(ref _exitedFlag) != 0;

    public bool IsDisposed => Volatile.Read(ref _disposedFlag) != 0;

    public int KillCalls => Volatile.Read(ref _killCalls);

    public int GracefulStopCalls => Volatile.Read(ref _gracefulStopCalls);

    public Task Exited => _exited.Task;

    public Task DisposedTask => _disposedCompletion.Task;

    public Task GracefulStopEntered => _gracefulStopEntered.Task;

    public void TriggerExit()
    {
        if (Interlocked.Exchange(ref _exitedFlag, 1) == 0)
        {
            _exited.TrySetResult(true);
        }
    }

    public bool TryGracefulStop()
    {
        Interlocked.Increment(ref _gracefulStopCalls);
        _gracefulStopEntered.TrySetResult(true);
        if (ExitOnGracefulStop)
        {
            TriggerExit();
        }

        return true;
    }

    public void Kill()
    {
        Interlocked.Increment(ref _killCalls);
        if (ExitOnKill)
        {
            TriggerExit();
        }
    }

    public Task WaitForExitAsync(CancellationToken cancellationToken = default)
    {
        if (HasExited)
        {
            return Task.CompletedTask;
        }

        return _exited.Task.WaitAsync(cancellationToken);
    }

    public void Dispose()
    {
        Interlocked.Exchange(ref _disposedFlag, 1);
        _disposedCompletion.TrySetResult(true);
    }
}

internal sealed class ZonosFakeProcessLauncher : IZonosProcessLauncher
{
    private readonly Func<ZonosServerLaunchRequest, IZonosProcessHandle> _factory;
    private readonly object _gate = new();
    private readonly List<ZonosServerLaunchRequest> _requests = [];

    public ZonosFakeProcessLauncher(Func<ZonosServerLaunchRequest, IZonosProcessHandle> factory)
    {
        _factory = factory;
    }

    public int StartCount
    {
        get
        {
            lock (_gate)
            {
                return _requests.Count;
            }
        }
    }

    public IReadOnlyList<ZonosServerLaunchRequest> Requests
    {
        get
        {
            lock (_gate)
            {
                return [.. _requests];
            }
        }
    }

    public IZonosProcessHandle Start(ZonosServerLaunchRequest request)
    {
        lock (_gate)
        {
            _requests.Add(request);
        }

        return _factory(request);
    }
}

internal sealed class ZonosSyntheticManifest
{
    public const string BaseUrl = ZonosModelManifest.RepoBaseUrl;

    public ZonosSyntheticManifest(
        IReadOnlyList<ZonosModelArtifact> coreFiles,
        IReadOnlyDictionary<string, ZonosModelArtifact> voices,
        IReadOnlyDictionary<string, byte[]> contentByRelativePath,
        IReadOnlyDictionary<string, byte[]> urlContent)
    {
        CoreFiles = coreFiles;
        Voices = voices;
        ContentByRelativePath = contentByRelativePath;
        UrlContent = urlContent;
    }

    public IReadOnlyList<ZonosModelArtifact> CoreFiles { get; }

    public IReadOnlyDictionary<string, ZonosModelArtifact> Voices { get; }

    public IReadOnlyDictionary<string, byte[]> ContentByRelativePath { get; }

    public IReadOnlyDictionary<string, byte[]> UrlContent { get; }

    public long TotalBytes =>
        CoreFiles.Sum(static file => file.SizeBytes) + Voices.Values.Sum(static voice => voice.SizeBytes);

    public static ZonosSyntheticManifest CreateDefault(
        bool pinHashes = true,
        bool mirrorCore = false,
        string[]? voiceIds = null)
    {
        string[] ids = voiceIds ?? ["savannah", "rupert"];
        var core = new List<ZonosModelArtifact>();
        var voices = new Dictionary<string, ZonosModelArtifact>(StringComparer.OrdinalIgnoreCase);
        var content = new Dictionary<string, byte[]>(StringComparer.Ordinal);
        var urlContent = new Dictionary<string, byte[]>(StringComparer.Ordinal);

        void AddArtifact(
            List<ZonosModelArtifact>? targetList,
            Dictionary<string, ZonosModelArtifact>? targetMap,
            string relativePath,
            string? voiceId,
            byte[] payload,
            bool fallback)
        {
            string primaryUrl = BaseUrl + relativePath;
            string? fallbackUrl = fallback ? BaseUrl + "fallback/" + relativePath : null;
            var artifact = new ZonosModelArtifact(
                relativePath,
                primaryUrl,
                fallbackUrl,
                payload.Length,
                pinHashes ? Sha256Hex(payload) : null);
            content[relativePath] = payload;
            urlContent[primaryUrl] = payload;
            if (fallbackUrl is not null)
            {
                urlContent[fallbackUrl] = payload;
            }

            if (targetList is not null)
            {
                targetList.Add(artifact);
            }
            else if (targetMap is not null && voiceId is not null)
            {
                targetMap[voiceId] = artifact;
            }
        }

        AddArtifact(core, null, "gguf/backbone-ptq.gguf", null, MakePayload(96, 1), mirrorCore);
        AddArtifact(core, null, "gguf/zac-keep2.gguf", null, MakePayload(64, 2), mirrorCore);
        AddArtifact(core, null, "gguf/steer.gguf", null, MakePayload(32, 3), mirrorCore);
        foreach (string rawId in ids)
        {
            string id = rawId.Trim().ToLowerInvariant();
            string fileName = char.ToUpperInvariant(id[0]) + id[1..] + ".safetensors";
            AddArtifact(
                null,
                voices,
                "voices/" + fileName,
                id,
                ZonosSyntheticVoice.BuildSafetensors(id),
                fallback: false);
        }

        return new ZonosSyntheticManifest(core, voices, content, urlContent);
    }

    public static byte[] MakePayload(int length, int seed)
    {
        var data = new byte[length];
        for (int index = 0; index < length; index++)
        {
            data[index] = (byte)((index * 37 + seed * 11 + 3) & 0xFF);
        }

        return data;
    }

    public static string Sha256Hex(byte[] data) =>
        Convert.ToHexString(SHA256.HashData(data)).ToLowerInvariant();
}

internal static class ZonosSyntheticVoice
{
    public const int EmbeddingLength = 192;
    public const int CodebookCount = 10;
    public const int FrameCount = 2;

    public static int[][] ExpectedCodes(string voiceId)
    {
        int seed = Seed(voiceId);
        int[][] codes = new int[FrameCount][];
        for (int frame = 0; frame < FrameCount; frame++)
        {
            int[] row = new int[CodebookCount];
            for (int codebook = 0; codebook < CodebookCount; codebook++)
            {
                row[codebook] = (seed + (frame * 97) + (codebook * 13)) % 4096;
            }

            codes[frame] = row;
        }

        return codes;
    }

    public static byte[] BuildSafetensors(string voiceId)
    {
        int[][] codes = ExpectedCodes(voiceId);
        int[] flatCodes = new int[FrameCount * CodebookCount];
        for (int frame = 0; frame < FrameCount; frame++)
        {
            Array.Copy(codes[frame], 0, flatCodes, frame * CodebookCount, CodebookCount);
        }

        int seed = Seed(voiceId);
        float[] embedding = new float[EmbeddingLength];
        for (int index = 0; index < embedding.Length; index++)
        {
            embedding[index] = ((seed + index) % 101) / 100f;
        }

        return SafetensorsTestBuilder.Build(
            new Dictionary<string, (string DType, long[] Shape, byte[] Data)>
            {
                ["embedding"] = ("F32", [EmbeddingLength], SafetensorsTestBuilder.Float32Bytes(embedding)),
                ["codes"] = (
                    "I32",
                    [FrameCount, CodebookCount],
                    SafetensorsTestBuilder.Int32Bytes(flatCodes)),
            });
    }

    private static int Seed(string voiceId)
    {
        int seed = 17;
        foreach (char c in voiceId.Trim().ToLowerInvariant())
        {
            seed = ((seed * 31) + c) & 0x7FF;
        }

        return seed;
    }
}

internal static class ZonosTestFactory
{
    public static ZonosServerOptions CreateOptions(
        TempDirectory temp,
        string? modelsSubdirectory = null,
        ZonosComputeMode computeMode = ZonosComputeMode.CpuOnly,
        TimeSpan? idleUnloadTimeout = null,
        TimeSpan? startupTimeout = null,
        TimeSpan? requestTimeout = null,
        int? maxAudioChunkBytes = null,
        long? maxTotalResponseBytes = null)
    {
        string modelsDirectory = modelsSubdirectory is null
            ? temp.Combine("models", "zonos3-mini")
            : temp.Combine(modelsSubdirectory);
        return new ZonosServerOptions(
            modelsDirectory: modelsDirectory,
            computeMode: computeMode,
            idleUnloadTimeout: idleUnloadTimeout ?? Timeout.InfiniteTimeSpan,
            startupTimeout: startupTimeout,
            requestTimeout: requestTimeout,
            maxAudioChunkBytes: maxAudioChunkBytes ?? ZonosServerOptions.DefaultMaxAudioChunkBytes,
            maxTotalResponseBytes: maxTotalResponseBytes ?? ZonosServerOptions.DefaultMaxTotalResponseBytes);
    }

    public static ZonosModelStore CreateStore(
        ZonosServerOptions options,
        ZonosSyntheticManifest manifest,
        HttpMessageHandler? handler = null,
        ILogger? logger = null) =>
        new(options, manifest.CoreFiles, manifest.Voices, handler, logger);

    public static void WriteArtifacts(ZonosSyntheticManifest manifest, string modelsDirectory)
    {
        foreach (KeyValuePair<string, byte[]> pair in manifest.ContentByRelativePath)
        {
            string path = Path.Combine(
                modelsDirectory,
                pair.Key.Replace('/', Path.DirectorySeparatorChar));
            string? directory = Path.GetDirectoryName(path);
            if (!string.IsNullOrEmpty(directory))
            {
                Directory.CreateDirectory(directory);
            }

            File.WriteAllBytes(path, pair.Value);
        }
    }

    public static void WriteServerBinary(ZonosServerOptions options, string content = "fake-zonos3-server")
    {
        string? directory = Path.GetDirectoryName(options.ServerExecutablePath);
        if (!string.IsNullOrEmpty(directory))
        {
            Directory.CreateDirectory(directory);
        }

        File.WriteAllText(options.ServerExecutablePath, content);
    }

    public static void WriteReadyWorkspace(ZonosSyntheticManifest manifest, ZonosServerOptions options)
    {
        WriteArtifacts(manifest, options.ModelsDirectory);
        WriteServerBinary(options);
    }

    public static HttpResponseMessage PcmResponse(
        IEnumerable<byte[]> chunks,
        Func<int, CancellationToken, Task>? beforeChunk = null,
        HttpStatusCode status = HttpStatusCode.OK)
    {
        var stream = new ZonosChunkedStream(chunks, beforeChunk);
        var content = new StreamContent(stream);
        content.Headers.ContentType = new MediaTypeHeaderValue("audio/pcm");
        var response = new HttpResponseMessage(status)
        {
            Content = content,
        };
        response.Headers.TryAddWithoutValidation("X-Audio-Sample-Rate", "44100");
        response.Headers.TryAddWithoutValidation("X-Audio-Channels", "1");
        response.Headers.TryAddWithoutValidation("X-Audio-Format", "float32");
        return response;
    }

    public static byte[] PcmFloat32(params float[] samples)
    {
        var bytes = new byte[samples.Length * sizeof(float)];
        for (int index = 0; index < samples.Length; index++)
        {
            BinaryPrimitives.WriteSingleLittleEndian(
                bytes.AsSpan(index * sizeof(float), sizeof(float)),
                samples[index]);
        }

        return bytes;
    }
}

internal static class ZonosJunction
{
    public static void Create(string junctionPath, string targetPath)
    {
        var startInfo = new ProcessStartInfo
        {
            FileName = "cmd.exe",
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
        };
        startInfo.ArgumentList.Add("/d");
        startInfo.ArgumentList.Add("/c");
        startInfo.ArgumentList.Add("mklink");
        startInfo.ArgumentList.Add("/J");
        startInfo.ArgumentList.Add(junctionPath);
        startInfo.ArgumentList.Add(targetPath);

        using Process process = Process.Start(startInfo)
            ?? throw new InvalidOperationException("Could not start cmd.exe to create a directory junction.");
        string output = process.StandardOutput.ReadToEnd();
        string error = process.StandardError.ReadToEnd();
        if (!process.WaitForExit(15000) || process.ExitCode != 0)
        {
            throw new InvalidOperationException(
                $"mklink /J failed with exit code {process.ExitCode}: {output} {error}");
        }

        if (!Directory.Exists(junctionPath))
        {
            throw new InvalidOperationException("mklink /J reported success but the junction was not created.");
        }
    }

    public static void Delete(string junctionPath)
    {
        if (!Directory.Exists(junctionPath))
        {
            return;
        }

        try
        {
            Directory.Delete(junctionPath, recursive: false);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            var startInfo = new ProcessStartInfo
            {
                FileName = "cmd.exe",
                UseShellExecute = false,
                CreateNoWindow = true,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
            };
            startInfo.ArgumentList.Add("/d");
            startInfo.ArgumentList.Add("/c");
            startInfo.ArgumentList.Add("rmdir");
            startInfo.ArgumentList.Add(junctionPath);
            using Process? process = Process.Start(startInfo);
            process?.WaitForExit(15000);
        }
    }
}
