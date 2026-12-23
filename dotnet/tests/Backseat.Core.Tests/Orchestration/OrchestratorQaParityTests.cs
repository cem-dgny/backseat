using Backseat.Core.Contracts;
using Backseat.Core.Events;
using Backseat.Core.Orchestration;
using Xunit;

namespace Backseat.Core.Tests.Orchestration;

public sealed class OrchestratorQaParityTests
{
    [Fact]
    public async Task Recorder_level_changes_forward_to_ui_sink_and_stop_after_close()
    {
        var bus = new UiEventBus();
        var h = new OrchestratorHarness(eventSink: bus);
        try
        {
            h.Recorder.RaiseLevel(0.75, 2.5);
            UiSnapshot snapshot = bus.GetSnapshot();
            Assert.Equal(0.75, snapshot.MicLevel);
            Assert.Equal(2.5, snapshot.RecordingElapsedS);

            await h.Orch.CloseAsync();
            UiSnapshot afterClose = bus.GetSnapshot();
            h.Recorder.RaiseLevel(0.25, 3.5);
            snapshot = bus.GetSnapshot();
            Assert.Equal(afterClose.MicLevel, snapshot.MicLevel);
            Assert.Equal(afterClose.RecordingElapsedS, snapshot.RecordingElapsedS);
        }
        finally
        {
            await h.Orch.CloseAsync();
        }
    }

    [Fact]
    public async Task Profile_switch_commits_only_after_reset_and_refreshes_ui_memory_and_handoff()
    {
        var bus = new UiEventBus();
        var memory = new FakeMemory
        {
            HandoffValue = new HandoffInfo
            {
                Profile = "general",
                CreatedAt = "2026-12-16T12:00:00Z",
                TurnsSummarized = 3,
                Reason = CompactionReason.Manual,
                CurrentGoal = ["Reach Whiterun"],
            },
        };
        var llm = new FakeLlm();
        var h = new OrchestratorHarness(llm: llm, memory: memory, eventSink: bus);
        string? keyDuringReset = null;
        llm.ResetHandler = _ =>
        {
            keyDuringReset = h.Cfg.ActiveProfileKey;
            return Task.CompletedTask;
        };
        try
        {
            await h.Orch.SwitchProfileToAsync("general");

            Assert.Equal("poe2", keyDuringReset);
            Assert.Equal("general", h.Cfg.ActiveProfileKey);
            UiSnapshot snapshot = bus.GetSnapshot();
            Assert.Equal("general", snapshot.ActiveProfile);
            Assert.NotNull(snapshot.Memory);
            Assert.Equal("general", snapshot.Memory.Profile);
            Assert.NotNull(snapshot.Handoff);
            Assert.Equal("general", snapshot.Handoff.Profile);
            Assert.Equal(["Reach Whiterun"], snapshot.Handoff.CurrentGoal);
        }
        finally
        {
            await h.Orch.CloseAsync();
        }
    }

    [Fact]
    public async Task Failed_profile_switch_keeps_active_profile_ui_state_and_emits_no_change()
    {
        var bus = new UiEventBus();
        var memory = new FakeMemory
        {
            HandoffValue = new HandoffInfo
            {
                Profile = "poe2",
                CreatedAt = "2026-12-16T12:00:00Z",
                TurnsSummarized = 1,
                CurrentGoal = ["Finish Act 3"],
            },
        };
        var llm = new FakeLlm { ResetError = new InvalidOperationException("Failed to launch agy") };
        var h = new OrchestratorHarness(llm: llm, memory: memory, eventSink: bus);
        try
        {
            bus.EmitMemoryUpdated(
                memory.View("poe2"),
                [],
                handoffProvided: true,
                handoff: memory.HandoffValue);
            await Assert.ThrowsAsync<InvalidOperationException>(
                () => h.Orch.SwitchProfileToAsync("general"));

            UiSnapshot snapshot = bus.GetSnapshot();
            Assert.Equal("poe2", h.Cfg.ActiveProfileKey);
            Assert.Equal("poe2", snapshot.ActiveProfile);
            Assert.Equal("poe2", snapshot.Handoff!.Profile);

            await h.Orch.HandleActionAsync(
                new ActionEvent(HotkeyActionKind.SwitchProfile, 1.0));
            Assert.Equal("poe2", h.Cfg.ActiveProfileKey);
            Assert.Equal("poe2", bus.GetSnapshot().ActiveProfile);
            Assert.Equal("poe2", bus.GetSnapshot().Handoff!.Profile);
        }
        finally
        {
            await h.Orch.CloseAsync();
        }
    }

    [Fact]
    public async Task Session_reset_clears_failed_compaction_state_and_preserves_auto_turns_in_bus()
    {
        var bus = new UiEventBus();
        bus.SetCompactionAutoAtTurns(12);
        bus.EmitCompaction(
            new CompactionState
            {
                Status = "failed",
                Reason = CompactionReason.Manual,
                LastOutcome = "failed",
                LastError = "invalid summary format",
                AutoAtTurns = 12,
            },
            marker: new CompactionMarker { AfterTurnId = "t1", At = 1.0, Reason = "manual" });
        var h = new OrchestratorHarness(eventSink: bus);
        try
        {
            await h.Orch.ResetSessionAsync();
            UiSnapshot snapshot = bus.GetSnapshot();
            Assert.Equal("idle", snapshot.Compaction.Status);
            Assert.Null(snapshot.Compaction.LastOutcome);
            Assert.Null(snapshot.Compaction.LastError);
            Assert.Null(snapshot.Compaction.Reason);
            Assert.Equal(12, snapshot.Compaction.AutoAtTurns);
            Assert.Empty(snapshot.CompactionMarkers);
        }
        finally
        {
            await h.Orch.CloseAsync();
        }
    }

    [Fact]
    public async Task Start_async_is_idempotent_and_starts_audio_once()
    {
        var h = new OrchestratorHarness();
        try
        {
            await h.Orch.StartAsync(CancellationToken.None);
            await h.Orch.StartAsync(CancellationToken.None);
            Assert.Equal(1, h.Recorder.StartStreamCalls);
            Assert.True(h.Player.Started);
        }
        finally
        {
            await h.Orch.CloseAsync();
        }
    }
}
