using System.Runtime.CompilerServices;
using Backseat.Core.Contracts;
using Backseat.Core.Events;
using Backseat.Core.Orchestration;
using Xunit;

namespace Backseat.Core.Tests.Orchestration;

public sealed class CancelTurnTests
{
    [Fact]
    public async Task Stop_speaking_cancels_typed_turn_blocked_before_first_token_and_allows_next_turn()
    {
        var bus = new UiEventBus();
        using var recorder = new EventRecorder(bus);
        var llm = new BlockingBeforeTokenLlm();
        var h = new OrchestratorHarness(llm: llm, eventSink: bus);
        try
        {
            h.Orch.MarkReady();
            Assert.True(await h.Orch.SubmitTextTurnAsync("cancel while thinking", false));
            await llm.FirstStarted.Task.WaitAsync(TimeSpan.FromSeconds(2));
            Assert.Equal(CopilotState.Processing, h.Orch.State);
            Assert.Equal(UiState.Thinking, bus.GetSnapshot().State);

            await h.Orch.StopSpeakingAsync().WaitAsync(TimeSpan.FromSeconds(2));
            await llm.CancellationObserved.Task.WaitAsync(TimeSpan.FromSeconds(2));
            await h.Orch.WaitForTurnIdleAsync().WaitAsync(TimeSpan.FromSeconds(2));
            recorder.Drain();

            UiTurnDoneEvent cancelled = Assert.Single(recorder.Events.OfType<UiTurnDoneEvent>());
            Assert.True(cancelled.Cancelled);
            Assert.Equal("", cancelled.Answer);
            Assert.Equal(0, cancelled.TurnCount);

            UiSnapshot snapshot = bus.GetSnapshot();
            TurnRecord cancelledTurn = Assert.Single(snapshot.Turns);
            Assert.Equal("cancelled", cancelledTurn.Status);
            Assert.Equal("", cancelledTurn.Answer);
            Assert.Equal(UiState.Ready, snapshot.State);
            Assert.Equal(0, snapshot.TurnCount);
            Assert.Equal(0, h.Orch.TurnCount);
            Assert.Equal(CopilotState.Idle, h.Orch.State);
            Assert.Empty(recorder.Events.OfType<UiErrorEvent>());

            recorder.Clear();
            Assert.True(await h.Orch.SubmitTextTurnAsync("next question", false));
            await h.Orch.WaitForTurnIdleAsync().WaitAsync(TimeSpan.FromSeconds(2));
            recorder.Drain();

            UiTurnDoneEvent completed = Assert.Single(recorder.Events.OfType<UiTurnDoneEvent>());
            Assert.False(completed.Cancelled);
            Assert.Equal("Second answer.", completed.Answer);
            Assert.Equal(1, completed.TurnCount);
            Assert.Equal(1, h.Orch.TurnCount);
            Assert.Equal("done", bus.GetSnapshot().Turns[^1].Status);
            Assert.Equal(UiState.Ready, bus.GetSnapshot().State);
        }
        finally
        {
            await h.Orch.CloseAsync();
        }
    }

    [Fact]
    public async Task Stop_speaking_mid_stream_preserves_partial_answer_in_cancelled_turn()
    {
        var bus = new UiEventBus();
        using var recorder = new EventRecorder(bus);
        var llm = new PartialStreamLlm();
        var h = new OrchestratorHarness(llm: llm, eventSink: bus);
        try
        {
            h.Orch.MarkReady();
            Assert.True(await h.Orch.SubmitTextTurnAsync("cancel midstream", false));
            await llm.Yielded.Task.WaitAsync(TimeSpan.FromSeconds(2));
            Assert.Equal("Partial", Assert.Single(bus.GetSnapshot().Turns).Answer.Trim());

            await h.Orch.StopSpeakingAsync().WaitAsync(TimeSpan.FromSeconds(2));
            await h.Orch.WaitForTurnIdleAsync().WaitAsync(TimeSpan.FromSeconds(2));
            recorder.Drain();

            Assert.Contains(
                recorder.Events.OfType<UiTokenEvent>(),
                token => token.Text.Trim() == "Partial");

            UiTurnDoneEvent cancelled = Assert.Single(recorder.Events.OfType<UiTurnDoneEvent>());
            Assert.True(cancelled.Cancelled);
            Assert.Equal("Partial", cancelled.Answer);
            Assert.Equal(0, cancelled.TurnCount);

            UiSnapshot snapshot = bus.GetSnapshot();
            TurnRecord turn = Assert.Single(snapshot.Turns);
            Assert.Equal("Partial", turn.Answer);
            Assert.Equal("cancelled", turn.Status);
            Assert.Equal(UiState.Ready, snapshot.State);
            Assert.Equal(0, snapshot.TurnCount);
            Assert.Equal(0, h.Orch.TurnCount);
            Assert.Equal(CopilotState.Idle, h.Orch.State);
            Assert.Empty(recorder.Events.OfType<UiErrorEvent>());
        }
        finally
        {
            await h.Orch.CloseAsync();
        }
    }

    [Fact]
    public async Task Cancel_current_turn_cancels_blocked_turn_cleanly()
    {
        var bus = new UiEventBus();
        using var recorder = new EventRecorder(bus);
        var llm = new BlockingBeforeTokenLlm();
        var h = new OrchestratorHarness(llm: llm, eventSink: bus);
        try
        {
            h.Orch.MarkReady();
            Assert.True(await h.Orch.SubmitTextTurnAsync("cancel via cancel current", false));
            await llm.FirstStarted.Task.WaitAsync(TimeSpan.FromSeconds(2));

            await h.Orch.CancelCurrentTurnAsync().WaitAsync(TimeSpan.FromSeconds(2));
            await llm.CancellationObserved.Task.WaitAsync(TimeSpan.FromSeconds(2));
            await h.Orch.WaitForTurnIdleAsync().WaitAsync(TimeSpan.FromSeconds(2));
            recorder.Drain();

            UiTurnDoneEvent cancelled = Assert.Single(recorder.Events.OfType<UiTurnDoneEvent>());
            Assert.True(cancelled.Cancelled);
            Assert.Equal("", cancelled.Answer);
            Assert.Equal(0, cancelled.TurnCount);

            UiSnapshot snapshot = bus.GetSnapshot();
            Assert.Equal("cancelled", Assert.Single(snapshot.Turns).Status);
            Assert.Equal(UiState.Ready, snapshot.State);
            Assert.Equal(0, snapshot.TurnCount);
            Assert.Equal(0, h.Orch.TurnCount);
            Assert.Equal(CopilotState.Idle, h.Orch.State);
            Assert.Empty(recorder.Events.OfType<UiErrorEvent>());
        }
        finally
        {
            await h.Orch.CloseAsync();
        }
    }

    [Fact]
    public async Task Stop_speaking_during_speaking_cancels_turn_without_incrementing_turn_count()
    {
        var bus = new UiEventBus();
        using var recorder = new EventRecorder(bus);
        var h = new OrchestratorHarness(eventSink: bus, blockPlayer: true);
        try
        {
            h.Orch.MarkReady();
            Assert.True(await h.Orch.SubmitTextTurnAsync("speak this", true));
            await h.Player.WaitStarted.Task.WaitAsync(TimeSpan.FromSeconds(2));
            Assert.Equal(CopilotState.Speaking, h.Orch.State);
            Assert.Equal(UiState.Speaking, bus.GetSnapshot().State);

            await h.Orch.StopSpeakingAsync().WaitAsync(TimeSpan.FromSeconds(2));
            await h.Orch.WaitForTurnIdleAsync().WaitAsync(TimeSpan.FromSeconds(2));
            recorder.Drain();

            UiTurnDoneEvent cancelled = Assert.Single(recorder.Events.OfType<UiTurnDoneEvent>());
            Assert.True(cancelled.Cancelled);
            Assert.Equal("Hello there. Next sentence.", cancelled.Answer);
            Assert.Equal(0, cancelled.TurnCount);

            UiSnapshot snapshot = bus.GetSnapshot();
            Assert.Equal("cancelled", Assert.Single(snapshot.Turns).Status);
            Assert.Equal(UiState.Ready, snapshot.State);
            Assert.Equal(0, snapshot.TurnCount);
            Assert.Equal(0, h.Orch.TurnCount);
            Assert.Equal(CopilotState.Idle, h.Orch.State);
            Assert.True(h.Player.CancelCalls >= 1);
            Assert.Empty(recorder.Events.OfType<UiErrorEvent>());
        }
        finally
        {
            await h.Orch.CloseAsync();
        }
    }

    [Fact]
    public void Emit_turn_cancelled_updates_snapshot_and_emits_cancelled_event()
    {
        var bus = new UiEventBus();
        using var recorder = new EventRecorder(bus);
        bus.EmitTranscript("turn-1", "Question?", PttMode.Typed, []);
        recorder.Drain();
        recorder.Clear();

        bus.EmitTurnCancelled(
            "turn-1",
            "Partial answer",
            new TurnTimings { SttMs = 12, TtftMs = 34, TtsMs = 56, TotalMs = 78 },
            "gemini-4-neon-low",
            3,
            20);
        recorder.Drain();

        UiSnapshot snapshot = bus.GetSnapshot();
        TurnRecord turn = Assert.Single(snapshot.Turns);
        Assert.Equal("Partial answer", turn.Answer);
        Assert.Equal(12, turn.SttMs);
        Assert.Equal(34, turn.TtftMs);
        Assert.Equal(56, turn.TtsMs);
        Assert.Equal(78, turn.TotalMs);
        Assert.Equal("gemini-4-neon-low", turn.Model);
        Assert.Equal("cancelled", turn.Status);
        Assert.Equal(3, snapshot.TurnCount);
        Assert.Equal(20, snapshot.MaxTurns);

        UiTurnDoneEvent evt = Assert.Single(recorder.Events.OfType<UiTurnDoneEvent>());
        Assert.True(evt.Cancelled);
        Assert.Equal("turn-1", evt.TurnId);
        Assert.Equal("Partial answer", evt.Answer);
        Assert.Equal(12, evt.Timings.SttMs);
        Assert.Equal(34, evt.Timings.TtftMs);
        Assert.Equal(56, evt.Timings.TtsMs);
        Assert.Equal(78, evt.Timings.TotalMs);
        Assert.Equal("gemini-4-neon-low", evt.Model);
        Assert.Equal(3, evt.TurnCount);
        Assert.Equal(20, evt.MaxTurns);
    }

    [Fact]
    public void Emit_turn_done_keeps_done_status_and_not_cancelled()
    {
        var bus = new UiEventBus();
        using var recorder = new EventRecorder(bus);
        bus.EmitTranscript("turn-2", "Question?", PttMode.Typed, []);
        recorder.Drain();
        recorder.Clear();

        bus.EmitTurnDone(
            "turn-2",
            "Complete answer",
            new TurnTimings { SttMs = 1, TtftMs = 2, TtsMs = 3, TotalMs = 4 },
            "gemini-4-neon-low",
            1,
            20);
        recorder.Drain();

        UiSnapshot snapshot = bus.GetSnapshot();
        TurnRecord turn = Assert.Single(snapshot.Turns);
        Assert.Equal("done", turn.Status);
        Assert.Equal("Complete answer", turn.Answer);
        Assert.Equal(1, snapshot.TurnCount);

        UiTurnDoneEvent evt = Assert.Single(recorder.Events.OfType<UiTurnDoneEvent>());
        Assert.False(evt.Cancelled);
        Assert.Equal("Complete answer", evt.Answer);
        Assert.Equal(1, evt.TurnCount);
    }

    [Fact]
    public void Emit_turn_cancelled_default_interface_method_forwards_to_turn_done()
    {
        var sink = new FakeSink();
        IUiEventSink legacy = sink;
        legacy.EmitTurnCancelled(
            "turn-9",
            "partial",
            new TurnTimings { TotalMs = 5 },
            "model",
            0,
            20);

        (string turnId, string answer, TurnTimings timings, string model, int turnCount, int maxTurns) =
            Assert.Single(sink.TurnDone);
        Assert.Equal("turn-9", turnId);
        Assert.Equal("partial", answer);
        Assert.Equal(5, timings.TotalMs);
        Assert.Equal("model", model);
        Assert.Equal(0, turnCount);
        Assert.Equal(20, maxTurns);
    }

    private sealed class EventRecorder : IDisposable
    {
        private readonly List<UiEvent> _events = [];
        private readonly QueuedSynchronizationContext _context = new();
        private readonly IDisposable _subscription;

        public EventRecorder(UiEventBus bus)
        {
            _subscription = bus.Subscribe(_events.Add, _context);
            _context.RunAll();
            _events.Clear();
        }

        public List<UiEvent> Events => _events;

        public void Drain() => _context.RunAll();

        public void Clear() => _events.Clear();

        public void Dispose() => _subscription.Dispose();
    }

    private sealed class BlockingBeforeTokenLlm : FakeLlm
    {
        public TaskCompletionSource<bool> FirstStarted { get; } =
            new(TaskCreationOptions.RunContinuationsAsynchronously);

        public TaskCompletionSource<bool> CancellationObserved { get; } =
            new(TaskCreationOptions.RunContinuationsAsynchronously);

        public override async IAsyncEnumerable<string> AskStreamAsync(
            CopilotRequest request,
            [EnumeratorCancellation] CancellationToken ct = default)
        {
            int call;
            lock (Requests)
            {
                Requests.Add(request);
                call = Requests.Count;
            }

            if (call == 1)
            {
                FirstStarted.TrySetResult(true);
                bool cancelled = false;
                try
                {
                    await Task.Delay(Timeout.Infinite, ct).ConfigureAwait(false);
                }
                catch (OperationCanceledException) when (ct.IsCancellationRequested)
                {
                    cancelled = true;
                }

                if (cancelled)
                {
                    CancellationObserved.TrySetResult(true);
                    yield break;
                }
            }

            await Task.Yield();
            yield return "Second answer.";
        }
    }

    private sealed class PartialStreamLlm : FakeLlm
    {
        public TaskCompletionSource<bool> Yielded { get; } =
            new(TaskCreationOptions.RunContinuationsAsynchronously);

        public override async IAsyncEnumerable<string> AskStreamAsync(
            CopilotRequest request,
            [EnumeratorCancellation] CancellationToken ct = default)
        {
            lock (Requests)
            {
                Requests.Add(request);
            }

            await Task.Yield();
            yield return "Partial ";
            Yielded.TrySetResult(true);
            await Task.Delay(Timeout.Infinite, ct).ConfigureAwait(false);
        }
    }

    private sealed class QueuedSynchronizationContext : SynchronizationContext
    {
        private readonly Queue<(SendOrPostCallback Callback, object? State)> _queue = [];

        public override void Post(SendOrPostCallback d, object? state)
        {
            lock (_queue)
            {
                _queue.Enqueue((d, state));
            }
        }

        public void RunAll()
        {
            while (true)
            {
                (SendOrPostCallback Callback, object? State) item;
                lock (_queue)
                {
                    if (_queue.Count == 0)
                    {
                        return;
                    }

                    item = _queue.Dequeue();
                }

                item.Callback(item.State);
            }
        }
    }
}
