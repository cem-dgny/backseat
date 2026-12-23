using System.Diagnostics;
using Backseat.Core.Contracts;

namespace Backseat.Core.Audio;

/// <summary>A queued playback item tagged with the generation it was enqueued under.</summary>
public readonly record struct PlaybackChunk(long Generation, SpeechPcm? Pcm);

/// <summary>
/// Thread-safe generation counter and pending-chunk state machine shared by
/// the streaming audio player. <see cref="Cancel"/> bumps the generation and
/// wakes the worker so stale TTS chunks are dropped immediately on
/// StopSpeaking / barge-in.
/// </summary>
public sealed class PlaybackGenerationGate
{
    private readonly object _lock = new();
    private readonly Queue<PlaybackChunk> _queue = new();
    private long _generation;
    private int _pending;
    private bool _closed;
    private TaskCompletionSource<bool>? _done;

    public long CurrentGeneration
    {
        get
        {
            lock (_lock)
            {
                return _generation;
            }
        }
    }

    public int PendingCount
    {
        get
        {
            lock (_lock)
            {
                return _pending;
            }
        }
    }

    public bool IsClosed
    {
        get
        {
            lock (_lock)
            {
                return _closed;
            }
        }
    }

    /// <summary>Returns the generation new chunks should be tagged with.</summary>
    public long Capture()
    {
        lock (_lock)
        {
            return _generation;
        }
    }

    /// <summary>
    /// Enqueues a chunk under the current generation atomically with respect
    /// to <see cref="Cancel"/>. Empty audio or a closed gate is ignored.
    /// </summary>
    public bool Enqueue(SpeechPcm? pcm)
    {
        if (pcm is null || pcm.Samples.Length == 0)
        {
            return false;
        }

        lock (_lock)
        {
            if (_closed)
            {
                return false;
            }

            _pending++;
            _queue.Enqueue(new PlaybackChunk(_generation, pcm));
            Monitor.PulseAll(_lock);
            return true;
        }
    }

    /// <summary>
    /// Invalidates all queued and in-flight chunks: bumps the generation,
    /// clears pending count, drains queued chunks, and enqueues a null wake
    /// sentinel for the worker.
    /// </summary>
    public long Cancel()
    {
        lock (_lock)
        {
            return Invalidate();
        }
    }

    /// <summary>Stops the gate permanently; further enqueues are ignored.</summary>
    public void Close()
    {
        lock (_lock)
        {
            if (_closed)
            {
                return;
            }

            _closed = true;
            Invalidate();
        }
    }

    private long Invalidate()
    {
        _generation++;
        _pending = 0;
        _queue.Clear();
        _queue.Enqueue(new PlaybackChunk(_generation, null));
        TaskCompletionSource<bool>? done = _done;
        _done = null;
        done?.TrySetResult(true);
        Monitor.PulseAll(_lock);
        return _generation;
    }

    public bool IsCurrent(long generation)
    {
        lock (_lock)
        {
            return generation == _generation;
        }
    }

    /// <summary>
    /// Blocks the worker until a chunk is available or <paramref name="timeout"/>
    /// elapses. Returns false on timeout.
    /// </summary>
    public bool TryTake(
        TimeSpan timeout,
        out PlaybackChunk chunk,
        CancellationToken cancellationToken = default)
    {
        long start = Stopwatch.GetTimestamp();
        lock (_lock)
        {
            while (_queue.Count == 0)
            {
                cancellationToken.ThrowIfCancellationRequested();
                if (timeout != Timeout.InfiniteTimeSpan)
                {
                    TimeSpan remaining = timeout - Stopwatch.GetElapsedTime(start);
                    if (remaining <= TimeSpan.Zero)
                    {
                        chunk = default;
                        return false;
                    }

                    Monitor.Wait(_lock, remaining);
                }
                else
                {
                    Monitor.Wait(_lock);
                }
            }

            chunk = _queue.Dequeue();
            return true;
        }
    }

    /// <summary>
    /// Called by the worker after a chunk is fully handed to the device.
    /// Completes waiters once pending drops to zero for the current generation.
    /// </summary>
    public void Complete(long generation)
    {
        lock (_lock)
        {
            if (generation != _generation || _pending == 0)
            {
                return;
            }

            _pending--;
            if (_pending == 0)
            {
                TaskCompletionSource<bool>? done = _done;
                _done = null;
                done?.TrySetResult(true);
            }
        }
    }

    /// <summary>
    /// Completes when all queued chunks have been handed to the device or the
    /// gate is cancelled/closed. Returns false on timeout; throws
    /// <see cref="OperationCanceledException"/> when the token cancels.
    /// </summary>
    public async Task<bool> WaitUntilDoneAsync(
        TimeSpan? timeout = null,
        CancellationToken cancellationToken = default)
    {
        Task<bool> doneTask;
        lock (_lock)
        {
            if (_pending == 0 || _closed)
            {
                return true;
            }

            _done ??= new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            doneTask = _done.Task;
        }

        if (timeout.HasValue)
        {
            using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            Task delayTask;
            try
            {
                delayTask = Task.Delay(timeout.Value, timeoutCts.Token);
            }
            catch (OperationCanceledException)
            {
                cancellationToken.ThrowIfCancellationRequested();
                return false;
            }

            Task first = await Task.WhenAny(doneTask, delayTask).ConfigureAwait(false);
            if (first == doneTask)
            {
                timeoutCts.Cancel();
                return await doneTask.ConfigureAwait(false);
            }

            cancellationToken.ThrowIfCancellationRequested();
            return false;
        }

        if (cancellationToken.CanBeCanceled)
        {
            var cancelTcs = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            using CancellationTokenRegistration registration = cancellationToken.Register(
                static state => ((TaskCompletionSource<bool>)state!).TrySetResult(true),
                cancelTcs);
            Task first = await Task.WhenAny(doneTask, cancelTcs.Task).ConfigureAwait(false);
            if (first == doneTask)
            {
                return await doneTask.ConfigureAwait(false);
            }

            cancellationToken.ThrowIfCancellationRequested();
            return await doneTask.ConfigureAwait(false);
        }

        return await doneTask.ConfigureAwait(false);
    }
}
