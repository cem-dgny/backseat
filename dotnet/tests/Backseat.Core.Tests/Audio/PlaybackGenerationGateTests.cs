using Backseat.Core.Audio;
using Backseat.Core.Contracts;
using Xunit;

namespace Backseat.Core.Tests.Audio;

public sealed class PlaybackGenerationGateTests
{
    [Fact]
    public async Task Enqueue_take_complete_tracks_pending_and_completion()
    {
        var gate = new PlaybackGenerationGate();
        var pcm = new SpeechPcm([0.1f, 0.2f], 24000);

        Assert.False(gate.Enqueue(null));
        Assert.False(gate.Enqueue(new SpeechPcm([], 24000)));
        Assert.True(gate.Enqueue(pcm));
        Assert.Equal(1, gate.PendingCount);

        Assert.True(gate.TryTake(TimeSpan.Zero, out PlaybackChunk chunk));
        Assert.Equal(gate.CurrentGeneration, chunk.Generation);
        Assert.Same(pcm, chunk.Pcm);
        Assert.Equal(1, gate.PendingCount);

        Task<bool> waitTask = gate.WaitUntilDoneAsync();
        Assert.False(waitTask.IsCompleted);
        gate.Complete(chunk.Generation);
        Assert.True(await waitTask);
        Assert.Equal(0, gate.PendingCount);
        Assert.True(await gate.WaitUntilDoneAsync());
    }

    [Fact]
    public async Task Cancel_advances_generation_drains_queue_and_wakes_worker()
    {
        var gate = new PlaybackGenerationGate();
        long firstGen = gate.Capture();
        Assert.True(gate.Enqueue(new SpeechPcm([0.5f], 24000)));
        Assert.True(gate.Enqueue(new SpeechPcm([0.6f], 24000)));
        Task<bool> waitTask = gate.WaitUntilDoneAsync();
        Assert.False(waitTask.IsCompleted);

        long cancelledGen = gate.Cancel();

        Assert.Equal(firstGen + 1, cancelledGen);
        Assert.Equal(cancelledGen, gate.CurrentGeneration);
        Assert.False(gate.IsCurrent(firstGen));
        Assert.True(gate.IsCurrent(cancelledGen));
        Assert.Equal(0, gate.PendingCount);
        Assert.True(await waitTask);

        Assert.True(gate.TryTake(TimeSpan.Zero, out PlaybackChunk sentinel));
        Assert.Equal(cancelledGen, sentinel.Generation);
        Assert.Null(sentinel.Pcm);
        Assert.False(gate.TryTake(TimeSpan.Zero, out _));
    }

    [Fact]
    public void Stale_complete_after_cancel_does_not_decrement_new_pending()
    {
        var gate = new PlaybackGenerationGate();
        long oldGen = gate.Capture();
        Assert.True(gate.Enqueue(new SpeechPcm([0.1f], 24000)));
        Assert.True(gate.TryTake(TimeSpan.FromSeconds(1), out PlaybackChunk oldChunk));
        Assert.Equal(oldGen, oldChunk.Generation);

        long newGen = gate.Cancel();
        Assert.True(gate.Enqueue(new SpeechPcm([0.2f], 24000)));
        Assert.Equal(1, gate.PendingCount);

        gate.Complete(oldChunk.Generation);
        Assert.Equal(1, gate.PendingCount);

        Assert.True(gate.TryTake(TimeSpan.Zero, out PlaybackChunk newChunk));
        Assert.Equal(newGen, newChunk.Generation);
        gate.Complete(newChunk.Generation);
        Assert.Equal(0, gate.PendingCount);
    }

    [Fact]
    public async Task New_enqueues_after_cancel_carry_new_generation()
    {
        var gate = new PlaybackGenerationGate();
        gate.Cancel();
        long gen = gate.Capture();

        Assert.True(gate.Enqueue(new SpeechPcm([0.3f], 24000)));
        Assert.True(gate.TryTake(TimeSpan.Zero, out PlaybackChunk sentinel));
        Assert.Equal(gen, sentinel.Generation);
        Assert.Null(sentinel.Pcm);
        Assert.True(gate.TryTake(TimeSpan.Zero, out PlaybackChunk chunk));
        Assert.Equal(gen, chunk.Generation);
        Assert.NotNull(chunk.Pcm);
        Assert.Equal(1, gate.PendingCount);
        gate.Complete(gen);
        Assert.True(await gate.WaitUntilDoneAsync());
    }

    [Fact]
    public async Task WaitUntilDone_returns_false_on_timeout()
    {
        var gate = new PlaybackGenerationGate();
        Assert.True(gate.Enqueue(new SpeechPcm([0.1f], 24000)));

        bool completed = await gate.WaitUntilDoneAsync(TimeSpan.FromMilliseconds(20));

        Assert.False(completed);
        Assert.Equal(1, gate.PendingCount);
    }

    [Fact]
    public async Task WaitUntilDone_throws_when_cancellation_token_cancels()
    {
        var gate = new PlaybackGenerationGate();
        Assert.True(gate.Enqueue(new SpeechPcm([0.1f], 24000)));

        using var cts = new CancellationTokenSource();
        cts.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(
            () => gate.WaitUntilDoneAsync(cancellationToken: cts.Token));

        using var timeoutCts = new CancellationTokenSource();
        timeoutCts.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(
            () => gate.WaitUntilDoneAsync(TimeSpan.FromSeconds(5), timeoutCts.Token));
    }

    [Fact]
    public void TryTake_returns_false_on_timeout()
    {
        var gate = new PlaybackGenerationGate();
        Assert.False(gate.TryTake(TimeSpan.FromMilliseconds(20), out _));
    }

    [Fact]
    public async Task Close_rejects_enqueues_and_wakes_waiters_and_worker()
    {
        var gate = new PlaybackGenerationGate();
        Assert.True(gate.Enqueue(new SpeechPcm([0.1f], 24000)));
        Task<bool> waitTask = gate.WaitUntilDoneAsync();

        gate.Close();

        Assert.True(gate.IsClosed);
        Assert.False(gate.Enqueue(new SpeechPcm([0.2f], 24000)));
        Assert.Equal(0, gate.PendingCount);
        Assert.True(await waitTask);
        Assert.True(gate.TryTake(TimeSpan.Zero, out PlaybackChunk sentinel));
        Assert.Null(sentinel.Pcm);
        Assert.False(gate.TryTake(TimeSpan.FromMilliseconds(20), out _));
    }

    [Fact]
    public async Task Enqueue_and_cancel_are_serialized_under_lock()
    {
        var gate = new PlaybackGenerationGate();
        const int chunks = 500;
        var enqueueTask = Task.Run(() =>
        {
            for (int i = 0; i < chunks; i++)
            {
                gate.Enqueue(new SpeechPcm([0.1f], 24000));
            }
        });
        var cancelTask = Task.Run(() =>
        {
            for (int i = 0; i < 50; i++)
            {
                gate.Cancel();
            }
        });

        await Task.WhenAll(enqueueTask, cancelTask);

        // Every remaining queued chunk either matches the current generation
        // or is a null sentinel; pending never exceeds the enqueue count.
        Assert.InRange(gate.PendingCount, 0, chunks);
        long current = gate.CurrentGeneration;
        while (gate.TryTake(TimeSpan.Zero, out PlaybackChunk chunk))
        {
            if (chunk.Pcm is not null)
            {
                Assert.Equal(current, chunk.Generation);
            }
        }
    }
}
