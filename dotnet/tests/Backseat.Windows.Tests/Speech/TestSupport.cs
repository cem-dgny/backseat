using System.Net;
using System.Net.Http;

namespace Backseat.Windows.Tests.Speech;

internal sealed class TempDirectory : IDisposable
{
    public TempDirectory(string prefix = "backseat-speech-test")
    {
        Path = System.IO.Path.Combine(System.IO.Path.GetTempPath(), $"{prefix}-{Guid.NewGuid():N}");
        Directory.CreateDirectory(Path);
    }

    public string Path { get; }

    public string Combine(params string[] parts)
    {
        string result = Path;
        foreach (string part in parts)
        {
            result = System.IO.Path.Combine(result, part);
        }

        return result;
    }

    public void Dispose()
    {
        try
        {
            if (Directory.Exists(Path))
            {
                Directory.Delete(Path, recursive: true);
            }
        }
        catch (IOException)
        {
            // Best effort cleanup of test temp files.
        }
        catch (UnauthorizedAccessException)
        {
            // Best effort cleanup of test temp files.
        }
    }
}

internal sealed class StubHttpMessageHandler : HttpMessageHandler
{
    private readonly Func<HttpRequestMessage, HttpResponseMessage> _handler;

    public StubHttpMessageHandler(Func<HttpRequestMessage, HttpResponseMessage> handler)
    {
        _handler = handler;
    }

    public List<HttpRequestMessage> Requests { get; } = [];

    protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        Requests.Add(request);
        return Task.FromResult(_handler(request));
    }

    public static HttpResponseMessage Bytes(byte[] content, HttpStatusCode status = HttpStatusCode.OK) =>
        new(status)
        {
            Content = new ByteArrayContent(content),
        };

    public static HttpResponseMessage Throwing(HttpRequestMessage request) =>
        throw new InvalidOperationException($"Unexpected HTTP request to {request.RequestUri}.");
}

internal sealed class HangingDownloadHandler : HttpMessageHandler
{
    private readonly TaskCompletionSource<bool> _started = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private int _requests;

    public Task Started => _started.Task;

    public int Requests => Volatile.Read(ref _requests);

    protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        Interlocked.Increment(ref _requests);
        var response = new HttpResponseMessage(HttpStatusCode.OK)
        {
            Content = new StreamContent(new HangingReadStream(_started)),
        };
        return Task.FromResult(response);
    }

    private sealed class HangingReadStream : Stream
    {
        private readonly TaskCompletionSource<bool> _started;

        public HangingReadStream(TaskCompletionSource<bool> started)
        {
            _started = started;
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

        public override int Read(byte[] buffer, int offset, int count)
        {
            _started.TrySetResult(true);
            throw new OperationCanceledException("Simulated hung download.");
        }

        public override async ValueTask<int> ReadAsync(
            Memory<byte> buffer,
            CancellationToken cancellationToken = default)
        {
            _started.TrySetResult(true);
            await Task.Delay(Timeout.Infinite, cancellationToken).ConfigureAwait(false);
            return 0;
        }

        public override Task<int> ReadAsync(
            byte[] buffer,
            int offset,
            int count,
            CancellationToken cancellationToken) =>
            ReadAsync(buffer.AsMemory(offset, count), cancellationToken).AsTask();

        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();

        public override void SetLength(long value) => throw new NotSupportedException();

        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
    }
}

internal sealed class BarrierResponseHandler : HttpMessageHandler
{
    private readonly int _participants;
    private readonly Func<HttpRequestMessage, byte[]> _content;
    private readonly TaskCompletionSource<bool> _barrier = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private int _arrivals;
    private int _requests;

    public BarrierResponseHandler(int participants, Func<HttpRequestMessage, byte[]> content)
    {
        _participants = participants;
        _content = content;
    }

    public int Requests => Volatile.Read(ref _requests);

    protected override async Task<HttpResponseMessage> SendAsync(
        HttpRequestMessage request,
        CancellationToken cancellationToken)
    {
        Interlocked.Increment(ref _requests);
        int arrival = Interlocked.Increment(ref _arrivals);
        if (arrival >= _participants)
        {
            _barrier.TrySetResult(true);
        }

        if (arrival <= _participants)
        {
            await _barrier.Task.WaitAsync(TimeSpan.FromSeconds(5), cancellationToken).ConfigureAwait(false);
        }

        byte[] content = _content(request);
        return new HttpResponseMessage(HttpStatusCode.OK)
        {
            Content = new ByteArrayContent(content),
        };
    }
}
