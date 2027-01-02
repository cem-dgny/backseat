namespace Backseat.Windows.Tests.Speech;

internal sealed class CancellationProbeStream : Stream
{
    private readonly object _gate = new();
    private readonly TaskCompletionSource<bool> _started = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private CancellationToken _observedToken;
    private bool _observedCancellation;
    private int _entered;

    public Task Started => _started.Task;

    public CancellationToken ObservedToken
    {
        get
        {
            lock (_gate)
            {
                return _observedToken;
            }
        }
    }

    public bool ObservedCancellation
    {
        get
        {
            lock (_gate)
            {
                return _observedCancellation;
            }
        }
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

    public override int Read(byte[] buffer, int offset, int count) => throw new NotSupportedException();

    public override async ValueTask<int> ReadAsync(
        Memory<byte> buffer,
        CancellationToken cancellationToken = default)
    {
        if (Interlocked.Exchange(ref _entered, 1) == 0)
        {
            lock (_gate)
            {
                _observedToken = cancellationToken;
            }

            _started.TrySetResult(true);
            try
            {
                await Task.Delay(Timeout.InfiniteTimeSpan, cancellationToken).ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                lock (_gate)
                {
                    _observedCancellation = true;
                }

                throw new OperationCanceledException("Simulated hung download canceled.", cancellationToken);
            }
        }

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
