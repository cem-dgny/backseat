using Backseat.Core.Contracts;
using Backseat.Core.Events;
using Xunit;

namespace Backseat.Core.Tests.Events;

public sealed class UiEventBusSessionRestoreTests
{
    private static TurnRecord Turn(int index, ImagePreview? preview = null) => new()
    {
        TurnId = $"turn-{index}",
        Question = $"Question {index}",
        Answer = $"Answer {index}",
        Mode = PttMode.Vision,
        Attachments = preview is null
            ? []
            :
            [
                new AttachmentSummary
                {
                    Kind = "image",
                    Label = $"Screenshot {index}",
                    Detail = "1600x900",
                    Preview = preview,
                },
            ],
        Model = "gemini-4-neon-low",
        CreatedAt = 1000 + index,
        Status = "done",
    };

    private static CompactionMarker Marker(int index) => new()
    {
        AfterTurnId = $"turn-{index}",
        At = 2000 + index,
        Reason = "compaction",
    };

    [Fact]
    public void EmitSessionRestored_updates_snapshot_and_emits_single_cloned_event()
    {
        var bus = new UiEventBus();
        bus.EmitState(UiState.Ready, PttMode.Vision, "Warm");
        bus.EmitContextUsage(new ContextUsageInfo
        {
            InputTokens = 500,
            TotalTokens = 500,
            ContextWindowTokens = 200000,
            Model = "gemini-4-neon-low",
        });
        var context = new QueuedSynchronizationContext();
        var events = new List<UiEvent>();
        using IDisposable subscription = bus.Subscribe(events.Add, context);

        TurnRecord[] turns = [Turn(1), Turn(2)];
        CompactionMarker[] markers = [Marker(1)];
        bus.EmitSessionRestored("session-1", "Where should I go next?", "2026-12-18T09:45:12.1234567+00:00", turns, markers);

        UiSnapshot snapshot = bus.GetSnapshot();
        Assert.Equal(new[] { "turn-1", "turn-2" }, snapshot.Turns.Select(turn => turn.TurnId).ToArray());
        Assert.Equal(markers, snapshot.CompactionMarkers);
        Assert.Equal(0, snapshot.TurnCount);
        Assert.Null(snapshot.ContextUsage);
        UiSessionRestoredInfo restored = Assert.IsType<UiSessionRestoredInfo>(snapshot.SessionRestored);
        Assert.Equal("session-1", restored.SessionId);
        Assert.Equal("Where should I go next?", restored.Title);
        Assert.Equal("2026-12-18T09:45:12.1234567+00:00", restored.UpdatedAt);
        Assert.Equal(2, restored.TurnCount);
        Assert.Equal(UiState.Ready, snapshot.State);
        Assert.Equal("Warm", snapshot.Detail);

        context.RunAll();
        Assert.Equal(2, events.Count);
        Assert.IsType<UiSnapshotEvent>(events[0]);
        UiSessionRestoredEvent restoredEvent = Assert.IsType<UiSessionRestoredEvent>(events[1]);
        Assert.Equal(restored, restoredEvent.Restored);
        Assert.NotSame(snapshot.SessionRestored, restoredEvent.Restored);
    }

    [Fact]
    public void EmitSessionRestored_defaults_blank_title_and_null_metadata()
    {
        var bus = new UiEventBus();

        bus.EmitSessionRestored("session-1", "   ", null!, [], []);

        UiSessionRestoredInfo restored = Assert.IsType<UiSessionRestoredInfo>(bus.GetSnapshot().SessionRestored);
        Assert.Equal("session-1", restored.SessionId);
        Assert.Equal("Previous session", restored.Title);
        Assert.Equal("", restored.UpdatedAt);
        Assert.Equal(0, restored.TurnCount);
    }

    [Fact]
    public void Persistent_subscriber_receives_one_event_for_50_turn_restore_without_dropping_queue()
    {
        var bus = new UiEventBus(subscriberQueueSize: 8);
        var context = new QueuedSynchronizationContext();
        var events = new List<UiEvent>();
        using IDisposable subscription = bus.Subscribe(events.Add, context);

        for (int index = 1; index <= 4; index++)
        {
            bus.EmitMicLevel(0.25, index);
        }

        TurnRecord[] turns = Enumerable.Range(1, 50).Select(index => Turn(index)).ToArray();
        bus.EmitSessionRestored("session-50", "Long session", "", turns, []);
        bus.EmitMicLevel(0.75, 5);

        context.RunAll();

        Assert.Equal(1 + 4 + 1 + 1, events.Count);
        Assert.IsType<UiSnapshotEvent>(events[0]);
        Assert.Equal(
            new[] { 1.0, 2.0, 3.0, 4.0 },
            events.Skip(1).Take(4).Cast<UiMicLevelEvent>().Select(evt => evt.ElapsedSeconds).ToArray());
        UiSessionRestoredEvent restoredEvent = Assert.IsType<UiSessionRestoredEvent>(events[5]);
        Assert.Equal(50, restoredEvent.Restored.TurnCount);
        UiMicLevelEvent last = Assert.IsType<UiMicLevelEvent>(events[6]);
        Assert.Equal(5.0, last.ElapsedSeconds);
    }

    [Fact]
    public void Restored_turns_are_capped_to_newest_50_and_markers_to_newest_10()
    {
        var bus = new UiEventBus();
        TurnRecord[] turns = Enumerable.Range(1, 60).Select(index => Turn(index)).ToArray();
        CompactionMarker[] markers = Enumerable.Range(1, 15).Select(index => Marker(index)).ToArray();

        bus.EmitSessionRestored("session-60", "Capped session", "", turns, markers);

        UiSnapshot snapshot = bus.GetSnapshot();
        Assert.Equal(50, snapshot.Turns.Count);
        Assert.Equal("turn-11", snapshot.Turns[0].TurnId);
        Assert.Equal("turn-60", snapshot.Turns[^1].TurnId);
        Assert.Equal(50, snapshot.SessionRestored!.TurnCount);
        Assert.Equal(10, snapshot.CompactionMarkers.Count);
        Assert.Equal("turn-6", snapshot.CompactionMarkers[0].AfterTurnId);
        Assert.Equal("turn-15", snapshot.CompactionMarkers[^1].AfterTurnId);
    }

    [Fact]
    public void Restored_turns_respect_custom_history_cap()
    {
        var bus = new UiEventBus(maxTurnsHistory: 3);
        TurnRecord[] turns = Enumerable.Range(1, 5).Select(index => Turn(index)).ToArray();

        bus.EmitSessionRestored("session-5", "Short history", "", turns, []);

        UiSnapshot snapshot = bus.GetSnapshot();
        Assert.Equal(new[] { "turn-3", "turn-4", "turn-5" }, snapshot.Turns.Select(turn => turn.TurnId).ToArray());
        Assert.Equal(3, snapshot.SessionRestored!.TurnCount);
    }

    [Fact]
    public void Restored_turn_attachment_previews_are_stripped()
    {
        var bus = new UiEventBus();
        TurnRecord[] turns = Enumerable.Range(1, 10)
            .Select(index => Turn(index, new ImagePreview([(byte)index], "image/png", 1600, 900)))
            .ToArray();

        bus.EmitSessionRestored("session-10", "Previews", "", turns, []);

        UiSnapshot snapshot = bus.GetSnapshot();
        Assert.Equal(10, snapshot.Turns.Count);
        for (int i = 0; i < snapshot.Turns.Count; i++)
        {
            int n = i + 1;
            AttachmentSummary attachment = Assert.Single(snapshot.Turns[i].Attachments);
            Assert.Equal("image", attachment.Kind);
            Assert.Equal($"Screenshot {n}", attachment.Label);
            Assert.Equal("1600x900", attachment.Detail);
            Assert.Null(attachment.Preview);
        }

        Assert.All(turns, turn => Assert.NotNull(Assert.Single(turn.Attachments).Preview));
    }

    [Fact]
    public void EmitSessionReset_and_EmitProfileChanged_clear_session_restored()
    {
        var bus = new UiEventBus();
        TurnRecord[] turns = [Turn(1)];

        bus.EmitSessionRestored("session-1", "Title", "", turns, []);
        Assert.NotNull(bus.GetSnapshot().SessionRestored);

        bus.EmitSessionReset(0, 20);
        Assert.Null(bus.GetSnapshot().SessionRestored);
        Assert.Empty(bus.GetSnapshot().Turns);

        bus.EmitSessionRestored("session-2", "Title", "", turns, []);
        Assert.NotNull(bus.GetSnapshot().SessionRestored);

        bus.EmitProfileChanged(
            "general",
            [new ProfileSummary { Key = "general", DisplayName = "General" }],
            0,
            20);
        Assert.Null(bus.GetSnapshot().SessionRestored);
        Assert.Empty(bus.GetSnapshot().Turns);
    }

    [Fact]
    public void SnapshotBuilder_Clone_deep_copies_session_restored()
    {
        var info = new UiSessionRestoredInfo
        {
            SessionId = "session-1",
            Title = "Title",
            UpdatedAt = "2026-12-18T09:45:12.1234567+00:00",
            TurnCount = 3,
        };
        var snapshot = new UiSnapshot { SessionRestored = info };

        UiSnapshot clone = SnapshotBuilder.Clone(snapshot);

        Assert.Equal(info, clone.SessionRestored);
        Assert.NotSame(info, clone.SessionRestored);
        Assert.Null(SnapshotBuilder.CloneSessionRestored(null));
    }

    [Fact]
    public void Default_interface_implementation_allows_legacy_sink_without_member()
    {
        IUiEventSink sink = new LegacySink();

        sink.EmitSessionRestored("session-1", "Title", "", [Turn(1)], [Marker(1)]);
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

    private sealed class LegacySink : IUiEventSink
    {
        public void EmitState(UiState state, PttMode? mode = null, string detail = "", double? startedAt = null)
        {
        }

        public void EmitMicLevel(double level, double elapsedSeconds)
        {
        }

        public void EmitTranscript(
            string turnId,
            string text,
            PttMode mode,
            IReadOnlyList<AttachmentSummary> attachments)
        {
        }

        public void EmitToolStep(string turnId, string label, bool done)
        {
        }

        public void EmitToken(string turnId, string text)
        {
        }

        public void EmitTurnDone(
            string turnId,
            string answer,
            TurnTimings timings,
            string model,
            int turnCount,
            int maxTurns)
        {
        }

        public void EmitStaging(StagingState staging)
        {
        }

        public void EmitClientLog(ClientLogState state)
        {
        }

        public void EmitGearUpdated(IReadOnlyList<GearSlotInfo> slots, string? savedSlot = null)
        {
        }

        public void EmitProfileChanged(
            string activeKey,
            IReadOnlyList<ProfileSummary> profiles,
            int turnCount,
            int maxTurns)
        {
        }

        public void EmitEngine(EngineStatus engine)
        {
        }

        public void EmitError(UiErrorInfo? error)
        {
        }

        public void EmitSessionReset(int turnCount, int maxTurns)
        {
        }

        public void EmitMemoryUpdated(
            MemoryView memory,
            IReadOnlyList<MemoryChangeInfo> changes,
            string? turnId = null,
            bool handoffProvided = false,
            HandoffInfo? handoff = null)
        {
        }

        public void EmitCompaction(
            CompactionState state,
            HandoffInfo? handoff = null,
            int? turnCount = null,
            int? maxTurns = null,
            CompactionMarker? marker = null)
        {
        }
    }
}
