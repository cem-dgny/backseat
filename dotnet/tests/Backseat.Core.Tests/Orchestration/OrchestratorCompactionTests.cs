using Backseat.Core.Contracts;
using Backseat.Core.Orchestration;
using Backseat.Core.Sessions;
using Backseat.Core.Tests.Infrastructure;
using Xunit;

namespace Backseat.Core.Tests.Orchestration;

public sealed class OrchestratorCompactionTests
{
    private static async Task WaitUntilAsync(Func<bool> condition, string message)
    {
        DateTime deadline = DateTime.UtcNow.AddSeconds(5);
        while (DateTime.UtcNow < deadline)
        {
            if (condition())
            {
                return;
            }

            await Task.Delay(10);
        }

        Assert.True(condition(), message);
    }

    private static async Task AssertSessionActionCancelsCompaction(
        CompactionHarness h,
        Func<Task> action)
    {
        await h.TwoTurnsAsync();
        h.Llm.Mode = "hang";
        Assert.Equal(
            "started",
            await h.Orch.RequestCompactionAsync(CompactionReason.Manual, "now"));
        await h.Llm.CompactStarted.Task.WaitAsync(TimeSpan.FromSeconds(2));
        Task? task = h.Orch.CurrentCompactionTask;
        Assert.NotNull(task);

        Task actionTask = action();
        await actionTask.WaitAsync(TimeSpan.FromSeconds(3));
        await h.WaitCompactionIdleAsync();

        Assert.True(task!.IsCompleted);
        Assert.Single(h.Llm.CompactCalls);
        Assert.Null(h.Orch.CurrentCompactionTask);
        Assert.Equal("cancelled", h.Sink.LastCompaction.State.LastOutcome);
    }

    [Fact]
    public async Task Manual_compaction_resets_counter_keeps_staging_and_chimes()
    {
        var h = new CompactionHarness();
        try
        {
            await h.TwoTurnsAsync();
            Assert.Equal(2, h.Orch.TurnCount);
            string? turnTwoId = h.Orch.LastCompletedTurnId;
            Assert.NotNull(turnTwoId);
            h.Staging.AddImage(TestItems.Shot([1]));
            h.Staging.AddClipboard("Item A");
            h.Orch.Context.Enqueue("[GEAR UPDATE]");
            int epochBefore = h.Orch.ContextEpoch;
            int cuesBefore = h.Chimes.Cues.Count;

            string status = await h.Orch.RequestCompactionAsync(
                CompactionReason.Manual,
                "now");
            Assert.Equal("started", status);
            await h.WaitCompactionIdleAsync();

            Assert.Equal(0, h.Orch.TurnCount);
            Assert.Equal(epochBefore + 1, h.Orch.ContextEpoch);
            Assert.Empty(h.Orch.Context.Snapshot());
            Assert.Single(h.Orch.GetStagingState().Images);
            Assert.Single(h.Orch.GetStagingState().Clips);
            (string RequestText, double TimeoutSeconds) call = Assert.Single(h.Llm.CompactCalls);
            Assert.Contains("[BACKSEAT COMPACTION REQUEST]", call.RequestText, StringComparison.Ordinal);
            Assert.Equal((double)h.Cfg.Llm.CompactTimeoutSeconds, call.TimeoutSeconds);
            Assert.Equal(60.0, call.TimeoutSeconds);
            (string profileKey, Handoff handoff, MemoryOrigin origin) =
                Assert.Single(h.Memory!.WriteCalls);
            Assert.Equal("poe2", profileKey);
            Assert.Equal(MemoryOrigin.Compaction, origin);
            Assert.Equal(["Reach level 45"], handoff.CurrentGoal);

            (CompactionState state, HandoffInfo? handoffInfo, int? turnCount, int? maxTurns, CompactionMarker? marker) =
                h.Sink.LastCompaction;
            Assert.Equal("idle", state.Status);
            Assert.Equal(CompactionReason.Manual, state.Reason);
            Assert.Equal("done", state.LastOutcome);
            Assert.Equal(h.Cfg.Llm.CompactAtTurns, state.AutoAtTurns);
            Assert.Equal(0, turnCount);
            Assert.Equal(h.Cfg.Llm.MaxTurns, maxTurns);
            Assert.NotNull(handoffInfo);
            Assert.Equal("poe2", handoffInfo.Profile);
            Assert.NotNull(marker);
            Assert.Equal(turnTwoId, marker.AfterTurnId);
            Assert.Equal("manual", marker.Reason);
            Assert.Equal(
                ["memory_reset"],
                h.Chimes.Cues.Skip(cuesBefore).ToList());
        }
        finally
        {
            await h.Orch.CloseAsync();
        }
    }

    [Fact]
    public async Task Manual_compaction_skips_with_fewer_than_two_turns()
    {
        var h = new CompactionHarness();
        try
        {
            string status = await h.Orch.RequestCompactionAsync(
                CompactionReason.Manual,
                "now");
            Assert.Equal("skipped", status);
            (CompactionState state, _, _, _, _) = h.Sink.LastCompaction;
            Assert.Equal("idle", state.Status);
            Assert.Equal("skipped", state.LastOutcome);
            Assert.Equal(CompactionReason.Manual, state.Reason);
            Assert.Empty(h.Llm.CompactCalls);

            await h.RunPttAsync(PttMode.Voice, 1.0, 2.0);
            Assert.Equal(1, h.Orch.TurnCount);
            Assert.Equal(
                "skipped",
                await h.Orch.RequestCompactionAsync(CompactionReason.Manual, "now"));
        }
        finally
        {
            await h.Orch.CloseAsync();
        }
    }

    [Fact]
    public async Task Compaction_gate_conditions_skip()
    {
        AppConfig disabledCfg = new();
        disabledCfg.Memory.Enabled = false;
        disabledCfg.Llm.CompactIdleSeconds = 0;
        var disabled = new CompactionHarness(cfg: disabledCfg);
        try
        {
            await disabled.TwoTurnsAsync();
            Assert.Equal(
                "skipped",
                await disabled.Orch.RequestCompactionAsync(CompactionReason.Manual, "now"));
            Assert.Empty(disabled.Llm.CompactCalls);
        }
        finally
        {
            await disabled.Orch.CloseAsync();
        }

        AppConfig noHandoffCfg = new();
        noHandoffCfg.Llm.CompactIdleSeconds = 0;
        var noHandoff = new CompactionHarness(cfg: noHandoffCfg);
        noHandoff.Cfg.Profiles["poe2"].HandoffFile = "";
        try
        {
            await noHandoff.TwoTurnsAsync();
            Assert.Equal(
                "skipped",
                await noHandoff.Orch.RequestCompactionAsync(CompactionReason.Manual, "now"));
        }
        finally
        {
            await noHandoff.Orch.CloseAsync();
        }

        var noMemory = new CompactionHarness(memory: false);
        try
        {
            await noMemory.TwoTurnsAsync();
            Assert.Equal(
                "skipped",
                await noMemory.Orch.RequestCompactionAsync(CompactionReason.Manual, "now"));
        }
        finally
        {
            await noMemory.Orch.CloseAsync();
        }

        var noCompact = new CompactionHarness(compactCapable: false);
        try
        {
            await noCompact.TwoTurnsAsync();
            Assert.Equal(
                "skipped",
                await noCompact.Orch.RequestCompactionAsync(CompactionReason.Manual, "now"));
        }
        finally
        {
            await noCompact.Orch.CloseAsync();
        }
    }

    [Fact]
    public async Task Manual_compaction_returns_busy_while_running_or_recording()
    {
        var h = new CompactionHarness();
        try
        {
            await h.TwoTurnsAsync();
            h.Llm.Mode = "block_done";
            h.Llm.CompactGate = new TaskCompletionSource<bool>(
                TaskCreationOptions.RunContinuationsAsynchronously);
            Assert.Equal(
                "started",
                await h.Orch.RequestCompactionAsync(CompactionReason.Manual, "now"));
            await h.Llm.CompactStarted.Task.WaitAsync(TimeSpan.FromSeconds(2));

            Assert.Equal(
                "busy",
                await h.Orch.RequestCompactionAsync(CompactionReason.Manual, "now"));

            h.Llm.CompactGate.TrySetResult(true);
            await h.WaitCompactionIdleAsync();
            Assert.Equal("done", h.Sink.LastCompaction.State.LastOutcome);

            await h.TwoTurnsAsync();
            Assert.Equal(2, h.Orch.TurnCount);
            await h.Orch.HandlePttAsync(
                new PttEvent(PttMode.Voice, PttAction.Press, 5.0));
            Assert.Equal(CopilotState.Recording, h.Orch.State);
            Assert.Equal(
                "busy",
                await h.Orch.RequestCompactionAsync(CompactionReason.Manual, "now"));
        }
        finally
        {
            await h.Orch.CloseAsync();
        }
    }

    [Fact]
    public async Task Compaction_request_and_acceptor_callbacks_are_used()
    {
        var seenRequests = new List<string>();
        var seenReplies = new List<string>();
        string RequestProvider()
        {
            seenRequests.Add("requested");
            return "CUSTOM COMPACT REQUEST";
        }

        ApplyResult Acceptor(string reply)
        {
            seenReplies.Add(reply);
            return new ApplyResult();
        }

        var h = new CompactionHarness(
            compactionRequestProvider: RequestProvider,
            compactionAcceptor: Acceptor);
        try
        {
            await h.TwoTurnsAsync();
            h.Llm.Reply = "custom reply";
            Assert.Equal(
                "started",
                await h.Orch.RequestCompactionAsync(CompactionReason.Manual, "now"));
            await h.WaitCompactionIdleAsync();
            Assert.Equal(["requested"], seenRequests);
            Assert.Equal("CUSTOM COMPACT REQUEST", h.Llm.CompactCalls[0].RequestText);
            Assert.Equal(["custom reply"], seenReplies);
            Assert.Equal("done", h.Sink.LastCompaction.State.LastOutcome);
        }
        finally
        {
            await h.Orch.CloseAsync();
        }
    }

    [Fact]
    public async Task Voice_after_turn_schedules_during_turn_and_runs_after_playback()
    {
        var h = new CompactionHarness();
        var results = new List<string>();
        try
        {
            await h.RunPttAsync(PttMode.Voice, 1.0, 2.0);
            Assert.Equal(1, h.Orch.TurnCount);

            h.Llm.OnAsk = async _ =>
            {
                results.Add(await h.Orch.RequestCompactionAsync(
                    CompactionReason.Voice,
                    "after_turn"));
            };
            await h.RunPttAsync(PttMode.Voice, 3.0, 4.0);
            await h.WaitCompactionIdleAsync();

            Assert.Equal(["scheduled"], results);
            Assert.Null(h.Orch.ScheduledCompactionReason);
            Assert.Equal(0, h.Orch.TurnCount);
            Assert.True(
                h.Order.IndexOf("playback_done") < h.Order.IndexOf("compact_start"));
            (CompactionState state, _, _, _, CompactionMarker? marker) = h.Sink.LastCompaction;
            Assert.Equal("idle", state.Status);
            Assert.Equal("done", state.LastOutcome);
            Assert.Equal(CompactionReason.Voice, state.Reason);
            Assert.NotNull(marker);
            Assert.Equal("voice", marker.Reason);
            Assert.Equal(h.Orch.LastCompletedTurnId, marker.AfterTurnId);
            Assert.Contains("memory_reset", h.Chimes.Cues);
            var scheduledEvents = h.Sink.Compactions
                .Where(evt => evt.State.Status == "scheduled")
                .ToList();
            Assert.Single(scheduledEvents);
            Assert.Equal(CompactionReason.Voice, scheduledEvents[0].State.Reason);
        }
        finally
        {
            await h.Orch.CloseAsync();
        }
    }

    [Fact]
    public async Task Voice_after_turn_when_idle_starts_immediately()
    {
        var h = new CompactionHarness();
        try
        {
            await h.TwoTurnsAsync();
            Assert.Equal(
                "started",
                await h.Orch.RequestCompactionAsync(
                    CompactionReason.Voice,
                    "after_turn"));
            await h.WaitCompactionIdleAsync();
            Assert.Equal("done", h.Sink.LastCompaction.State.LastOutcome);
            Assert.Equal(CompactionReason.Voice, h.Sink.LastCompaction.State.Reason);
        }
        finally
        {
            await h.Orch.CloseAsync();
        }
    }

    [Fact]
    public async Task Auto_turn_limit_compaction_is_silent()
    {
        AppConfig cfg = new();
        cfg.Llm.CompactAtTurns = 2;
        cfg.Llm.CompactIdleSeconds = 0;
        var h = new CompactionHarness(cfg: cfg);
        try
        {
            await h.RunPttAsync(PttMode.Voice, 1.0, 2.0);
            Assert.Equal(1, h.Orch.TurnCount);
            Assert.Empty(h.Llm.CompactCalls);

            await h.RunPttAsync(PttMode.Voice, 3.0, 4.0);
            await h.WaitCompactionIdleAsync();

            Assert.Single(h.Llm.CompactCalls);
            (CompactionState state, _, _, _, CompactionMarker? marker) = h.Sink.LastCompaction;
            Assert.Equal("idle", state.Status);
            Assert.Equal("done", state.LastOutcome);
            Assert.Equal(CompactionReason.TurnLimit, state.Reason);
            Assert.NotNull(marker);
            Assert.Equal("turn_limit", marker.Reason);
            Assert.DoesNotContain("memory_reset", h.Chimes.Cues);
        }
        finally
        {
            await h.Orch.CloseAsync();
        }
    }

    [Fact]
    public async Task Auto_idle_compaction_fires_after_idle_seconds()
    {
        AppConfig cfg = new();
        cfg.Llm.CompactIdleSeconds = 1;
        cfg.Llm.CompactAtTurns = 16;
        var h = new CompactionHarness(cfg: cfg);
        try
        {
            await h.TwoTurnsAsync();
            Assert.True(h.Orch.IdleCompactionArmed);
            await h.Llm.CompactFinished.Task.WaitAsync(TimeSpan.FromSeconds(3));
            await h.WaitCompactionIdleAsync();

            Assert.Single(h.Llm.CompactCalls);
            (CompactionState state, _, _, _, _) = h.Sink.LastCompaction;
            Assert.Equal("done", state.LastOutcome);
            Assert.Equal(CompactionReason.Idle, state.Reason);
            Assert.DoesNotContain("memory_reset", h.Chimes.Cues);
        }
        finally
        {
            await h.Orch.CloseAsync();
        }
    }

    [Fact]
    public async Task Two_active_turns_do_not_compact_before_compact_idle_seconds()
    {
        AppConfig cfg = new();
        cfg.Llm.CompactIdleSeconds = 30;
        cfg.Llm.CompactAtTurns = 16;
        var h = new CompactionHarness(cfg: cfg);
        try
        {
            await h.TwoTurnsAsync();
            Assert.Equal(2, h.Orch.TurnCount);
            Assert.True(h.Orch.IdleCompactionArmed);
            Assert.Empty(h.Llm.CompactCalls);
            Assert.Null(h.Orch.CurrentCompactionTask);
            Assert.True(h.Orch.IdleCompactionArmed);
            Assert.Equal(2, h.Orch.TurnCount);
        }
        finally
        {
            await h.Orch.CloseAsync();
        }
    }

    [Fact]
    public async Task Restored_old_session_does_not_arm_idle_compaction_without_new_turns()
    {
        using var temp = new TempDirectory();
        var store = new FileChatSessionStore(temp.Combine(".backseat-sessions"));
        const string sessionId = "20261218-094512-a1b2c3d4";
        string oldTimestamp = ChatSessionPath.FormatTimestamp(
            new DateTimeOffset(2026, 12, 18, 9, 45, 12, TimeSpan.Zero));
        Assert.True(store.AppendTurn(
            "poe2",
            sessionId,
            new ChatSessionTurnRecord
            {
                TurnId = "turn-1",
                Question = "Old question",
                Answer = "Old answer",
                Mode = "voice",
                Status = "done",
                Model = "gemini-4-neon-low",
                CreatedAt = oldTimestamp,
            }));
        Assert.True(store.AppendTurn(
            "poe2",
            sessionId,
            new ChatSessionTurnRecord
            {
                TurnId = "turn-2",
                Question = "Older question",
                Answer = "Older answer",
                Mode = "voice",
                Status = "done",
                Model = "gemini-4-neon-low",
                CreatedAt = oldTimestamp,
            }));

        AppConfig cfg = new();
        cfg.Llm.CompactIdleSeconds = 1;
        cfg.Llm.CompactAtTurns = 16;
        var h = new CompactionHarness(cfg: cfg, sessions: store);
        try
        {
            await h.Orch.StartAsync(CancellationToken.None);

            Assert.Equal(0, h.Orch.TurnCount);
            Assert.False(h.Orch.IdleCompactionArmed);
            Assert.Empty(h.Llm.CompactCalls);
            Assert.Null(h.Orch.CurrentCompactionTask);
            Assert.False(h.Orch.IdleCompactionArmed);
            Assert.Equal(0, h.Orch.TurnCount);
        }
        finally
        {
            await h.Orch.CloseAsync();
        }
    }

    [Fact]
    public async Task Auto_idle_compaction_fires_once_per_turn_batch()
    {
        AppConfig cfg = new();
        cfg.Llm.CompactIdleSeconds = 1;
        cfg.Llm.CompactAtTurns = 16;
        var h = new CompactionHarness(cfg: cfg);
        try
        {
            await h.TwoTurnsAsync();
            await WaitUntilAsync(() => h.Llm.CompactCalls.Count == 1, "idle compaction did not fire");
            await h.WaitCompactionIdleAsync();
            Assert.Single(h.Llm.CompactCalls);
            await h.WaitCompactionIdleAsync();

            Assert.Single(h.Llm.CompactCalls);
            Assert.Equal(0, h.Orch.TurnCount);
            Assert.Null(h.Orch.CurrentCompactionTask);
            Assert.False(h.Orch.IdleCompactionArmed);

            await h.TwoTurnsAsync();
            Assert.True(h.Orch.IdleCompactionArmed);
            await WaitUntilAsync(() => h.Llm.CompactCalls.Count == 2, "idle compaction did not re-fire after new turns");
            await h.WaitCompactionIdleAsync();
            Assert.Equal(2, h.Llm.CompactCalls.Count);
        }
        finally
        {
            await h.Orch.CloseAsync();
        }
    }

    [Fact]
    public async Task Auto_idle_compaction_clears_trigger_after_skip_until_new_turn()
    {
        AppConfig cfg = new();
        cfg.Llm.CompactIdleSeconds = 1;
        cfg.Llm.CompactAtTurns = 16;
        var h = new CompactionHarness(cfg: cfg);
        try
        {
            await h.TwoTurnsAsync();
            h.Llm.Mode = "skip";
            await WaitUntilAsync(() => h.Llm.CompactCalls.Count == 1, "idle compaction did not fire");
            await h.WaitCompactionIdleAsync();
            Assert.Equal("skipped", h.Sink.LastCompaction.State.LastOutcome);
            Assert.Single(h.Llm.CompactCalls);
            Assert.Null(h.Orch.CurrentCompactionTask);
            Assert.False(h.Orch.IdleCompactionArmed);

            h.Llm.Mode = "done";
            await h.TwoTurnsAsync();
            Assert.True(h.Orch.IdleCompactionArmed);
            await WaitUntilAsync(() => h.Llm.CompactCalls.Count == 2, "idle compaction did not re-fire after new turns");
            await h.WaitCompactionIdleAsync();
            Assert.Equal("done", h.Sink.LastCompaction.State.LastOutcome);
        }
        finally
        {
            await h.Orch.CloseAsync();
        }
    }

    [Fact]
    public async Task Ptt_press_cancels_idle_compaction_timer()
    {
        AppConfig cfg = new();
        cfg.Llm.CompactIdleSeconds = 1;
        cfg.Llm.CompactAtTurns = 16;
        var h = new CompactionHarness(cfg: cfg);
        try
        {
            await h.TwoTurnsAsync();
            Assert.True(h.Orch.IdleCompactionArmed);
            await h.Orch.HandlePttAsync(
                new PttEvent(PttMode.Voice, PttAction.Press, 5.0));
            Assert.False(h.Orch.IdleCompactionArmed);
            Assert.Empty(h.Llm.CompactCalls);
            Assert.Null(h.Orch.CurrentCompactionTask);
        }
        finally
        {
            await h.Orch.CloseAsync();
        }
    }

    [Fact]
    public async Task Ptt_press_does_not_cancel_compaction_and_barge_wait_finishes()
    {
        var h = new CompactionHarness();
        try
        {
            h.Cfg.Llm.CompactBargeWaitMs = 2000;
            await h.TwoTurnsAsync();
            int requestsBefore = h.Llm.Requests.Count;
            h.Llm.Mode = "block_done";
            h.Llm.CompactGate = new TaskCompletionSource<bool>(
                TaskCreationOptions.RunContinuationsAsynchronously);
            Assert.Equal(
                "started",
                await h.Orch.RequestCompactionAsync(CompactionReason.Manual, "now"));
            await h.Llm.CompactStarted.Task.WaitAsync(TimeSpan.FromSeconds(2));
            Task? compactionTask = h.Orch.CurrentCompactionTask;
            Assert.NotNull(compactionTask);

            await h.Orch.HandlePttAsync(
                new PttEvent(PttMode.Voice, PttAction.Press, 1.0));
            Assert.Equal(CopilotState.Recording, h.Orch.State);
            Assert.False(h.Llm.CancelledSeen);
            Assert.False(compactionTask!.IsCompleted);

            await h.Orch.HandlePttAsync(
                new PttEvent(PttMode.Voice, PttAction.Release, 2.0));
            Task? turnTask = h.Orch.ActiveTurnTask;
            Assert.NotNull(turnTask);
            h.Llm.CompactGate.TrySetResult(true);
            await turnTask!.WaitAsync(TimeSpan.FromSeconds(3));
            await h.WaitCompactionIdleAsync();

            Assert.False(h.Llm.CancelledSeen);
            int compactEnd = h.Order.IndexOf("compact_end");
            int lastAsk = h.Order.LastIndexOf("ask");
            Assert.True(compactEnd >= 0 && compactEnd < lastAsk);
            Assert.Equal(requestsBefore + 1, h.Llm.Requests.Count);
            Assert.Equal("done", h.Sink.LastCompaction.State.LastOutcome);
        }
        finally
        {
            await h.Orch.CloseAsync();
        }
    }

    [Fact]
    public async Task Ptt_release_cancels_compaction_after_barge_budget_and_answers()
    {
        var h = new CompactionHarness();
        try
        {
            h.Cfg.Llm.CompactBargeWaitMs = 20;
            await h.TwoTurnsAsync();
            int requestsBefore = h.Llm.Requests.Count;
            h.Llm.Mode = "hang";
            Assert.Equal(
                "started",
                await h.Orch.RequestCompactionAsync(CompactionReason.Manual, "now"));
            await h.Llm.CompactStarted.Task.WaitAsync(TimeSpan.FromSeconds(2));

            await h.Orch.HandlePttAsync(
                new PttEvent(PttMode.Voice, PttAction.Press, 1.0));
            Assert.False(h.Llm.CancelledSeen);
            await h.Orch.HandlePttAsync(
                new PttEvent(PttMode.Voice, PttAction.Release, 2.0));
            Task? turnTask = h.Orch.ActiveTurnTask;
            Assert.NotNull(turnTask);
            await turnTask!.WaitAsync(TimeSpan.FromSeconds(2));
            await h.WaitCompactionIdleAsync();

            Assert.True(h.Llm.CancelledSeen);
            Assert.Equal(requestsBefore + 1, h.Llm.Requests.Count);
            Assert.True(h.Order.IndexOf("compact_end") < h.Order.LastIndexOf("ask"));
            var cancelledEvents = h.Sink.Compactions
                .Where(entry => entry.State.LastOutcome == "cancelled")
                .ToList();
            Assert.Single(cancelledEvents);
            Assert.Equal("idle", cancelledEvents[0].State.Status);
            Assert.Equal(CompactionReason.Manual, cancelledEvents[0].State.Reason);
            Assert.DoesNotContain("memory_reset", h.Chimes.Cues);
            Assert.Equal(1, h.Orch.TurnCount);
        }
        finally
        {
            await h.Orch.CloseAsync();
        }
    }

    [Fact]
    public async Task Stop_speaking_does_not_cancel_compaction()
    {
        var h = new CompactionHarness();
        try
        {
            await h.TwoTurnsAsync();
            h.Llm.Mode = "block_done";
            h.Llm.CompactGate = new TaskCompletionSource<bool>(
                TaskCreationOptions.RunContinuationsAsynchronously);
            Assert.Equal(
                "started",
                await h.Orch.RequestCompactionAsync(CompactionReason.Manual, "now"));
            await h.Llm.CompactStarted.Task.WaitAsync(TimeSpan.FromSeconds(2));
            Task? task = h.Orch.CurrentCompactionTask;
            Assert.NotNull(task);

            await h.Orch.HandleActionAsync(
                new ActionEvent(HotkeyActionKind.StopSpeaking, 1.0));

            Assert.False(h.Llm.CancelledSeen);
            Assert.False(task!.IsCompleted);
            h.Llm.CompactGate.TrySetResult(true);
            await h.WaitCompactionIdleAsync();
            Assert.Equal("done", h.Sink.LastCompaction.State.LastOutcome);
        }
        finally
        {
            await h.Orch.CloseAsync();
        }
    }

    [Fact]
    public async Task Reset_session_cancels_compaction_before_taking_lock()
    {
        var h = new CompactionHarness();
        try
        {
            await AssertSessionActionCancelsCompaction(h, h.Orch.ResetSessionAsync);
            Assert.Equal(
                [("poe2", MemoryOrigin.Reset)],
                h.Memory!.ClearHandoffs);
            Assert.Equal(
                ["poe2"],
                h.Llm.Resets.Select(profile => profile.Key).ToList());
        }
        finally
        {
            await h.Orch.CloseAsync();
        }
    }

    [Fact]
    public async Task Switch_profile_cancels_compaction_and_never_triggers_one()
    {
        var h = new CompactionHarness();
        try
        {
            await AssertSessionActionCancelsCompaction(
                h,
                () => h.Orch.SwitchProfileToAsync("general"));
            Assert.Equal("general", h.Cfg.ActiveProfileKey);
            Assert.Equal(
                ["general"],
                h.Llm.Resets.Select(profile => profile.Key).ToList());
            Assert.Single(h.Llm.CompactCalls);
        }
        finally
        {
            await h.Orch.CloseAsync();
        }
    }

    [Fact]
    public async Task Close_cancels_compaction_and_never_triggers_one()
    {
        var h = new CompactionHarness();
        await AssertSessionActionCancelsCompaction(h, h.Orch.CloseAsync);
        Assert.True(h.Llm.Closed);
        Assert.Single(h.Llm.CompactCalls);
    }

    [Fact]
    public async Task Failed_compaction_keeps_session_intact()
    {
        var h = new CompactionHarness();
        try
        {
            await h.TwoTurnsAsync();
            h.Orch.Context.Enqueue("[GEAR UPDATE]");
            h.Staging.AddImage(TestItems.Shot([1]));
            int epochBefore = h.Orch.ContextEpoch;
            h.Llm.Mode = "fail";
            h.Llm.Error = "Reply is not valid JSON";

            Assert.Equal(
                "started",
                await h.Orch.RequestCompactionAsync(CompactionReason.Manual, "now"));
            await h.WaitCompactionIdleAsync();

            Assert.Equal(2, h.Orch.TurnCount);
            Assert.Equal(epochBefore, h.Orch.ContextEpoch);
            Assert.Equal(["[GEAR UPDATE]"], h.Orch.Context.Snapshot());
            Assert.Single(h.Orch.GetStagingState().Images);
            (CompactionState state, _, int? turnCount, int? maxTurns, CompactionMarker? marker) =
                h.Sink.LastCompaction;
            Assert.Equal("failed", state.Status);
            Assert.Equal("failed", state.LastOutcome);
            Assert.Equal("Reply is not valid JSON", state.LastError);
            Assert.Equal(CompactionReason.Manual, state.Reason);
            Assert.Null(turnCount);
            Assert.Null(maxTurns);
            Assert.Null(marker);
            Assert.DoesNotContain("memory_reset", h.Chimes.Cues);
            Assert.Empty(h.Memory!.WriteCalls);
        }
        finally
        {
            await h.Orch.CloseAsync();
        }
    }

    [Fact]
    public async Task Compaction_exception_is_reported_as_failed()
    {
        var h = new CompactionHarness();
        try
        {
            await h.TwoTurnsAsync();
            h.Llm.Mode = "raise";
            h.Llm.Error = "subprocess exploded";
            Assert.Equal(
                "started",
                await h.Orch.RequestCompactionAsync(CompactionReason.Manual, "now"));
            await h.WaitCompactionIdleAsync();

            (CompactionState state, _, _, _, _) = h.Sink.LastCompaction;
            Assert.Equal("failed", state.Status);
            Assert.Equal("failed", state.LastOutcome);
            Assert.Equal("subprocess exploded", state.LastError);
            Assert.Equal(2, h.Orch.TurnCount);
        }
        finally
        {
            await h.Orch.CloseAsync();
        }
    }

    [Fact]
    public async Task Manual_compaction_retry_after_timeout_failure_succeeds()
    {
        var h = new CompactionHarness();
        try
        {
            await h.TwoTurnsAsync();
            h.Llm.Mode = "fail";
            h.Llm.Error = "agy compaction timed out after 60s";

            Assert.Equal(
                "started",
                await h.Orch.RequestCompactionAsync(CompactionReason.Manual, "now"));
            await h.WaitCompactionIdleAsync();

            (CompactionState failedState, _, _, _, _) = h.Sink.LastCompaction;
            Assert.Equal("failed", failedState.Status);
            Assert.Equal("failed", failedState.LastOutcome);
            Assert.Equal("agy compaction timed out after 60s", failedState.LastError);
            Assert.Equal(2, h.Orch.TurnCount);

            h.Llm.Mode = "done";
            Assert.Equal(
                "started",
                await h.Orch.RequestCompactionAsync(CompactionReason.Manual, "now"));
            await h.WaitCompactionIdleAsync();

            (CompactionState doneState, _, int? turnCount, _, CompactionMarker? marker) =
                h.Sink.LastCompaction;
            Assert.Equal("idle", doneState.Status);
            Assert.Equal("done", doneState.LastOutcome);
            Assert.Equal(0, h.Orch.TurnCount);
            Assert.Equal(0, turnCount);
            Assert.NotNull(marker);
            Assert.Equal(2, h.Llm.CompactCalls.Count);
        }
        finally
        {
            await h.Orch.CloseAsync();
        }
    }

    [Fact]
    public async Task Compaction_backend_skipped_emits_skipped()
    {
        var h = new CompactionHarness();
        try
        {
            await h.TwoTurnsAsync();
            h.Llm.Mode = "skip";
            Assert.Equal(
                "started",
                await h.Orch.RequestCompactionAsync(CompactionReason.Manual, "now"));
            await h.WaitCompactionIdleAsync();
            (CompactionState state, _, int? turnCount, int? maxTurns, CompactionMarker? marker) =
                h.Sink.LastCompaction;
            Assert.Equal("idle", state.Status);
            Assert.Equal("skipped", state.LastOutcome);
            Assert.Null(turnCount);
            Assert.Null(maxTurns);
            Assert.Null(marker);
            Assert.Equal(2, h.Orch.TurnCount);
        }
        finally
        {
            await h.Orch.CloseAsync();
        }
    }

    [Fact]
    public async Task Handle_backend_recycle_resets_turn_count_and_emits()
    {
        var h = new CompactionHarness();
        try
        {
            await h.TwoTurnsAsync();
            h.Orch.Context.Enqueue("[GEAR UPDATE]");
            int epochBefore = h.Orch.ContextEpoch;

            h.Orch.HandleBackendRecycle("reached max_turns=20");

            Assert.Equal(0, h.Orch.TurnCount);
            Assert.Equal(epochBefore + 1, h.Orch.ContextEpoch);
            Assert.Empty(h.Orch.Context.Snapshot());
            (CompactionState state, _, int? turnCount, int? maxTurns, CompactionMarker? marker) =
                h.Sink.LastCompaction;
            Assert.Equal("idle", state.Status);
            Assert.Equal(0, turnCount);
            Assert.Equal(h.Cfg.Llm.MaxTurns, maxTurns);
            Assert.Null(marker);
        }
        finally
        {
            await h.Orch.CloseAsync();
        }
    }

    [Fact]
    public async Task Handle_backend_recycle_emits_zero_auto_at_turns_when_auto_compact_off()
    {
        var cfg = new AppConfig();
        cfg.Llm.AutoCompact = false;
        cfg.Llm.CompactAtTurns = 16;
        cfg.Llm.CompactIdleSeconds = 0;
        var h = new CompactionHarness(cfg: cfg);
        try
        {
            await h.TwoTurnsAsync();
            h.Orch.HandleBackendRecycle("reached max_turns=20");

            (CompactionState state, _, _, _, _) = h.Sink.LastCompaction;
            Assert.Equal("idle", state.Status);
            Assert.Equal(0, state.AutoAtTurns);
        }
        finally
        {
            await h.Orch.CloseAsync();
        }
    }

    [Fact]
    public async Task Manual_compaction_with_auto_compact_off_emits_zero_auto_at_turns()
    {
        var cfg = new AppConfig();
        cfg.Llm.AutoCompact = false;
        cfg.Llm.CompactAtTurns = 16;
        cfg.Llm.CompactIdleSeconds = 0;
        var h = new CompactionHarness(cfg: cfg);
        try
        {
            await h.TwoTurnsAsync();
            Assert.Equal(
                "started",
                await h.Orch.RequestCompactionAsync(CompactionReason.Manual, "now"));
            await h.WaitCompactionIdleAsync();

            (CompactionState state, _, _, _, _) = h.Sink.LastCompaction;
            Assert.Equal("idle", state.Status);
            Assert.Equal("done", state.LastOutcome);
            Assert.Equal(0, state.AutoAtTurns);
        }
        finally
        {
            await h.Orch.CloseAsync();
        }
    }

    [Fact]
    public async Task Compact_session_action_triggers_manual_compaction()
    {
        var h = new CompactionHarness();
        try
        {
            await h.TwoTurnsAsync();
            int cuesBefore = h.Chimes.Cues.Count;

            await h.Orch.HandleActionAsync(
                new ActionEvent(HotkeyActionKind.CompactSession, 5.0));
            await h.WaitCompactionIdleAsync();

            Assert.Single(h.Llm.CompactCalls);
            (CompactionState state, _, _, _, CompactionMarker? marker) = h.Sink.LastCompaction;
            Assert.Equal("idle", state.Status);
            Assert.Equal("done", state.LastOutcome);
            Assert.Equal(CompactionReason.Manual, state.Reason);
            Assert.NotNull(marker);
            Assert.Equal("manual", marker.Reason);
            Assert.Equal(
                ["memory_reset"],
                h.Chimes.Cues.Skip(cuesBefore).ToList());
        }
        finally
        {
            await h.Orch.CloseAsync();
        }
    }

    [Fact]
    public async Task Huge_compact_idle_seconds_clamps_timer_and_does_not_fault()
    {
        var cfg = new AppConfig();
        cfg.Llm.CompactIdleSeconds = 5_000_000;
        var h = new CompactionHarness(cfg: cfg);
        var unobserved = new List<Exception>();
        EventHandler<UnobservedTaskExceptionEventArgs> handler = (_, args) =>
        {
            lock (unobserved)
            {
                unobserved.AddRange(args.Exception.Flatten().InnerExceptions);
            }

            args.SetObserved();
        };
        TaskScheduler.UnobservedTaskException += handler;
        try
        {
            await h.TwoTurnsAsync();
            Assert.True(h.Orch.IdleCompactionArmed);
            Assert.Equal(
                CompactionController.MaxIdleDelay,
                CompactionController.ClampIdleDelay(h.Cfg.Llm.CompactIdleSeconds));
            await Task.Yield();
            for (int index = 0; index < 3; index++)
            {
                GC.Collect();
                GC.WaitForPendingFinalizers();
                GC.Collect();
            }

            lock (unobserved)
            {
                Assert.DoesNotContain(
                    unobserved,
                    ex => ex is ArgumentOutOfRangeException);
            }

            Assert.True(h.Orch.IdleCompactionArmed);
            Assert.Empty(h.Llm.CompactCalls);
        }
        finally
        {
            TaskScheduler.UnobservedTaskException -= handler;
            await h.Orch.CloseAsync();
        }
    }
}
