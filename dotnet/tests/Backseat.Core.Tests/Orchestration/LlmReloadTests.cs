using System.Runtime.CompilerServices;
using Backseat.Core.Contracts;
using Backseat.Core.Events;
using Backseat.Core.Orchestration;
using Xunit;

namespace Backseat.Core.Tests.Orchestration;

public sealed class LlmReloadTests
{
    private static UiEventBus CreateBus(AppConfig cfg) =>
        new(SnapshotBuilder.CreateInitial(cfg, SnapshotBuilder.DefaultEngine(cfg)));

    private static ContextUsageInfo Usage(string model = "gemini-4-neon-low") => new()
    {
        InputTokens = 5_000,
        TotalTokens = 5_000,
        ContextWindowTokens = 1_048_576,
        IsEstimatedWindow = false,
        Model = model,
    };

    [Fact]
    public async Task Reload_clears_pending_context_resets_turns_and_emits_llm_config()
    {
        var cfg = new AppConfig();
        cfg.Llm.Model = "gemini-4-neon-low";
        cfg.Llm.Effort = "";
        cfg.Llm.MaxTurns = 18;
        var llm = new FakeLlm();
        UiEventBus bus = CreateBus(cfg);
        var context = new QueuedSynchronizationContext();
        var events = new List<UiEvent>();
        using IDisposable subscription = bus.Subscribe(events.Add, context);
        context.RunAll();
        events.Clear();
        var h = new OrchestratorHarness(cfg: cfg, llm: llm, eventSink: bus);
        try
        {
            h.Orch.MarkReady();
            Assert.True(await h.Orch.SubmitTextTurnAsync("first question", false));
            await h.Orch.WaitForTurnIdleAsync();
            Assert.Equal(1, h.Orch.TurnCount);
            Assert.Single(bus.GetSnapshot().Turns);

            h.Staging.AddClipboard("Item A");
            h.Orch.Context.Enqueue("[GEAR UPDATE]");
            bus.EmitContextUsage(Usage());
            context.RunAll();
            events.Clear();

            cfg.Llm.Model = "claude-opus-5-5";
            cfg.Llm.Effort = " HIGH ";

            await h.Orch.ReloadLlmConfigurationAsync();
            context.RunAll();

            Assert.Single(llm.Resets);
            Assert.Equal(cfg.ActiveProfile().Key, llm.Resets[0].Key);
            Assert.Single(llm.Requests);
            Assert.Equal(0, h.Orch.TurnCount);
            Assert.Empty(h.Orch.PendingContextUpdates);
            Assert.Single(h.Orch.GetStagingState().Clips);
            Assert.Equal(CopilotState.Idle, h.Orch.State);

            UiSnapshot snapshot = bus.GetSnapshot();
            Assert.Equal("agy", snapshot.Engine.LlmProvider);
            Assert.Equal("claude-opus-5-5", snapshot.Engine.LlmModel);
            Assert.Equal("high", snapshot.Engine.LlmEffort);
            Assert.True(snapshot.Engine.LlmReady);
            Assert.Equal(0, snapshot.TurnCount);
            Assert.Equal(18, snapshot.MaxTurns);
            Assert.Single(snapshot.Turns);
            Assert.NotNull(snapshot.ContextUsage);
            Assert.Equal("claude-opus-5-5", snapshot.ContextUsage!.Model);
            Assert.Equal(200_000, snapshot.ContextUsage.ContextWindowTokens);
            Assert.True(snapshot.ContextUsage.IsEstimatedWindow);
            Assert.Equal(5_000, snapshot.ContextUsage.TotalTokens);

            UiLlmConfigEvent evt = Assert.Single(events.OfType<UiLlmConfigEvent>());
            Assert.Equal("claude-opus-5-5", evt.Model);
            Assert.Equal("high", evt.Effort);
            Assert.Equal("agy", evt.Provider);
            Assert.Equal(0, evt.TurnCount);
            Assert.Equal(18, evt.MaxTurns);
            Assert.NotNull(evt.ContextUsage);
            Assert.Equal(200_000, evt.ContextUsage!.ContextWindowTokens);
        }
        finally
        {
            await h.Orch.CloseAsync();
        }
    }

    [Fact]
    public async Task Reload_discards_recording_and_returns_to_ready()
    {
        var cfg = new AppConfig();
        UiEventBus bus = CreateBus(cfg);
        var h = new OrchestratorHarness(cfg: cfg, eventSink: bus);
        try
        {
            h.Orch.MarkReady();
            await h.Orch.HandlePttAsync(new PttEvent(PttMode.Vision, PttAction.Press, 1.0));
            Assert.Equal(CopilotState.Recording, h.Orch.State);

            cfg.Llm.Model = "gemini-4-hydrogen";
            cfg.Llm.Effort = "max";
            await h.Orch.ReloadLlmConfigurationAsync();

            Assert.Equal(CopilotState.Idle, h.Orch.State);
            Assert.Null(h.Orch.ActiveMode);
            Assert.Equal("gemini-4-hydrogen", bus.GetSnapshot().Engine.LlmModel);
            Assert.Equal("max", bus.GetSnapshot().Engine.LlmEffort);
            Assert.Equal(UiState.Ready, bus.GetSnapshot().State);
        }
        finally
        {
            await h.Orch.CloseAsync();
        }
    }

    [Fact]
    public async Task Reload_cancels_active_turn_and_waits_for_idle()
    {
        var cfg = new AppConfig();
        var llm = new StallingLlm();
        UiEventBus bus = CreateBus(cfg);
        var h = new OrchestratorHarness(cfg: cfg, llm: llm, eventSink: bus);
        try
        {
            h.Orch.MarkReady();
            Assert.True(await h.Orch.SubmitTextTurnAsync("long question", false));
            await llm.Stalled.Task.WaitAsync(TimeSpan.FromSeconds(2));

            cfg.Llm.Model = "claude-sonnet-5-5-high";
            await h.Orch.ReloadLlmConfigurationAsync();

            await h.Orch.WaitForTurnIdleAsync();
            Assert.Equal(CopilotState.Idle, h.Orch.State);
            Assert.Null(h.Orch.ActiveTurnTask);
            Assert.Single(llm.Resets);
            Assert.Equal(0, h.Orch.TurnCount);
            Assert.Equal("claude-sonnet-5-5-high", bus.GetSnapshot().Engine.LlmModel);
            Assert.Equal(0, bus.GetSnapshot().TurnCount);
        }
        finally
        {
            await h.Orch.CloseAsync();
        }
    }

    [Fact]
    public async Task Reload_cancels_running_compaction_before_reset()
    {
        var h = new CompactionHarness();
        try
        {
            await h.TwoTurnsAsync();
            h.Llm.Mode = "hang";
            Assert.Equal(
                "started",
                await h.Orch.RequestCompactionAsync(CompactionReason.Manual, "now"));
            await h.Llm.CompactStarted.Task.WaitAsync(TimeSpan.FromSeconds(2));
            Task? compactionTask = h.Orch.CurrentCompactionTask;
            Assert.NotNull(compactionTask);

            h.Cfg.Llm.Model = "gemini-4-carbon";
            h.Cfg.Llm.Effort = "low";
            await h.Orch.ReloadLlmConfigurationAsync().WaitAsync(TimeSpan.FromSeconds(3));
            await h.WaitCompactionIdleAsync();

            Assert.True(compactionTask!.IsCompleted);
            Assert.Equal("cancelled", h.Sink.LastCompaction.State.LastOutcome);
            Assert.Single(h.Llm.Resets);
            Assert.Equal(0, h.Orch.TurnCount);
        }
        finally
        {
            await h.Orch.CloseAsync();
        }
    }

    [Fact]
    public async Task Reload_failure_emits_llm_reload_failed_and_rethrows_without_config_event()
    {
        var cfg = new AppConfig();
        var llm = new FakeLlm { ResetError = new InvalidOperationException("agy missing") };
        UiEventBus bus = CreateBus(cfg);
        var context = new QueuedSynchronizationContext();
        var events = new List<UiEvent>();
        using IDisposable subscription = bus.Subscribe(events.Add, context);
        context.RunAll();
        events.Clear();
        var h = new OrchestratorHarness(cfg: cfg, llm: llm, eventSink: bus);
        try
        {
            h.Orch.MarkReady();
            cfg.Llm.Model = "bad-model";

            InvalidOperationException thrown = await Assert.ThrowsAsync<InvalidOperationException>(
                () => h.Orch.ReloadLlmConfigurationAsync());
            context.RunAll();

            Assert.Equal("agy missing", thrown.Message);
            Assert.Equal(CopilotState.Idle, h.Orch.State);
            UiSnapshot snapshot = bus.GetSnapshot();
            Assert.Equal(UiState.Error, snapshot.State);
            Assert.NotNull(snapshot.Error);
            Assert.Equal("llm_reload_failed", snapshot.Error!.Code);
            Assert.Equal("Could not switch models", snapshot.Error.Title);
            Assert.Equal("agy missing", snapshot.Error.Message);
            Assert.True(snapshot.Error.Recoverable);
            Assert.Equal(
                "Check agy sign-in, then retry or reset the session.",
                snapshot.Error.Hint);
            Assert.Empty(events.OfType<UiLlmConfigEvent>());
            Assert.Equal("gemini-4-neon-low", snapshot.Engine.LlmModel);
            Assert.Equal("agy", snapshot.Engine.LlmProvider);
            Assert.Contains("error", h.Chimes.Cues);
        }
        finally
        {
            await h.Orch.CloseAsync();
        }
    }

    [Fact]
    public async Task Reload_switches_provider_retargets_context_and_preserves_staging()
    {
        var cfg = new AppConfig();
        cfg.Llm.Provider = "agy";
        cfg.Llm.Model = "gemini-4-neon-low";
        cfg.Llm.Effort = "";
        cfg.Llm.MaxTurns = 20;
        var llm = new FakeLlm();
        UiEventBus bus = CreateBus(cfg);
        var context = new QueuedSynchronizationContext();
        var events = new List<UiEvent>();
        using IDisposable subscription = bus.Subscribe(events.Add, context);
        context.RunAll();
        var h = new OrchestratorHarness(cfg: cfg, llm: llm, eventSink: bus);
        try
        {
            h.Orch.MarkReady();
            Assert.True(await h.Orch.SubmitTextTurnAsync("first", false));
            await h.Orch.WaitForTurnIdleAsync();
            context.RunAll();
            h.Staging.AddImage(TestItems.Shot([1]));
            h.Staging.AddClipboard("Item A");
            h.Orch.Context.Enqueue("[GEAR UPDATE]");
            bus.EmitContextUsage(Usage());
            context.RunAll();
            events.Clear();

            cfg.Llm.Provider = "claude";
            cfg.Llm.Model = "claude-opus-5-5";
            cfg.Llm.Effort = " HIGH ";

            await h.Orch.ReloadLlmConfigurationAsync();
            context.RunAll();

            Assert.Single(llm.Resets);
            Assert.Equal(cfg.ActiveProfile().Key, llm.Resets[0].Key);
            Assert.Equal(0, h.Orch.TurnCount);
            Assert.Empty(h.Orch.PendingContextUpdates);
            StagingState staging = h.Orch.GetStagingState();
            Assert.Single(staging.Images);
            Assert.Single(staging.Clips);

            UiSnapshot snapshot = bus.GetSnapshot();
            Assert.Equal("claude", snapshot.Engine.LlmProvider);
            Assert.Equal("claude-opus-5-5", snapshot.Engine.LlmModel);
            Assert.Equal("high", snapshot.Engine.LlmEffort);
            Assert.True(snapshot.Engine.LlmReady);
            Assert.Equal(0, snapshot.TurnCount);
            Assert.NotNull(snapshot.ContextUsage);
            Assert.Equal("claude-opus-5-5", snapshot.ContextUsage!.Model);
            Assert.Equal(200_000, snapshot.ContextUsage.ContextWindowTokens);
            Assert.True(snapshot.ContextUsage.IsEstimatedWindow);
            Assert.Equal(5_000, snapshot.ContextUsage.TotalTokens);

            UiLlmConfigEvent evt = Assert.Single(events.OfType<UiLlmConfigEvent>());
            Assert.Equal("claude-opus-5-5", evt.Model);
            Assert.Equal("high", evt.Effort);
            Assert.Equal("claude", evt.Provider);
            Assert.Equal(0, evt.TurnCount);
            Assert.Equal(20, evt.MaxTurns);
            Assert.NotNull(evt.ContextUsage);
            Assert.Equal(200_000, evt.ContextUsage!.ContextWindowTokens);
            Assert.True(evt.ContextUsage.IsEstimatedWindow);
        }
        finally
        {
            await h.Orch.CloseAsync();
        }
    }

    [Fact]
    public async Task Reload_switches_to_omp_and_codex_models_with_expected_windows()
    {
        var cfg = new AppConfig();
        var llm = new FakeLlm();
        UiEventBus bus = CreateBus(cfg);
        var context = new QueuedSynchronizationContext();
        var events = new List<UiEvent>();
        using IDisposable subscription = bus.Subscribe(events.Add, context);
        context.RunAll();
        events.Clear();
        var h = new OrchestratorHarness(cfg: cfg, llm: llm, eventSink: bus);
        try
        {
            h.Orch.MarkReady();
            bus.EmitContextUsage(Usage());
            context.RunAll();
            events.Clear();

            cfg.Llm.Provider = "pi";
            cfg.Llm.Model = "opencode-go/deepseek-v4.1-flash";
            cfg.Llm.Effort = "high";
            await h.Orch.ReloadLlmConfigurationAsync();
            context.RunAll();

            UiLlmConfigEvent ompEvent = Assert.Single(events.OfType<UiLlmConfigEvent>());
            Assert.Equal("pi", ompEvent.Provider);
            Assert.Equal("opencode-go/deepseek-v4.1-flash", ompEvent.Model);
            Assert.Equal("high", ompEvent.Effort);
            Assert.NotNull(ompEvent.ContextUsage);
            Assert.Equal(1_048_576, ompEvent.ContextUsage!.ContextWindowTokens);
            Assert.True(ompEvent.ContextUsage.IsEstimatedWindow);
            Assert.Equal(5_000, ompEvent.ContextUsage.TotalTokens);

            events.Clear();
            cfg.Llm.Provider = "codex";
            cfg.Llm.Model = "gpt-5.4";
            cfg.Llm.Effort = "none";
            await h.Orch.ReloadLlmConfigurationAsync();
            context.RunAll();

            UiLlmConfigEvent codexEvent = Assert.Single(events.OfType<UiLlmConfigEvent>());
            Assert.Equal("codex", codexEvent.Provider);
            Assert.Equal("gpt-5.4", codexEvent.Model);
            Assert.Equal("none", codexEvent.Effort);
            Assert.NotNull(codexEvent.ContextUsage);
            Assert.Equal("gpt-5.4", codexEvent.ContextUsage!.Model);
            Assert.Null(codexEvent.ContextUsage.ContextWindowTokens);
            Assert.False(codexEvent.ContextUsage.IsEstimatedWindow);
            Assert.Equal(5_000, codexEvent.ContextUsage.TotalTokens);
            UiSnapshot snapshot = bus.GetSnapshot();
            Assert.Equal("codex", snapshot.Engine.LlmProvider);
            Assert.Null(snapshot.ContextUsage!.ContextWindowTokens);
        }
        finally
        {
            await h.Orch.CloseAsync();
        }
    }

    [Fact]
    public async Task Reload_failure_keeps_old_provider_state_and_next_turn_still_works()
    {
        var cfg = new AppConfig();
        var llm = new FakeLlm { ResetError = new InvalidOperationException("claude missing") };
        UiEventBus bus = CreateBus(cfg);
        var context = new QueuedSynchronizationContext();
        var events = new List<UiEvent>();
        using IDisposable subscription = bus.Subscribe(events.Add, context);
        context.RunAll();
        events.Clear();
        var h = new OrchestratorHarness(cfg: cfg, llm: llm, eventSink: bus);
        try
        {
            h.Orch.MarkReady();
            cfg.Llm.Provider = "claude";
            cfg.Llm.Model = "sonnet";

            await Assert.ThrowsAsync<InvalidOperationException>(
                () => h.Orch.ReloadLlmConfigurationAsync());
            context.RunAll();

            Assert.Empty(events.OfType<UiLlmConfigEvent>());
            UiSnapshot afterFailure = bus.GetSnapshot();
            Assert.Equal("agy", afterFailure.Engine.LlmProvider);
            Assert.Equal("gemini-4-neon-low", afterFailure.Engine.LlmModel);
            Assert.Equal(UiState.Error, afterFailure.State);
            Assert.Equal("llm_reload_failed", afterFailure.Error!.Code);

            cfg.Llm.Provider = "agy";
            cfg.Llm.Model = "gemini-4-neon-low";
            llm.ResetError = null;
            events.Clear();

            Assert.True(await h.Orch.SubmitTextTurnAsync("still here", false));
            await h.Orch.WaitForTurnIdleAsync();
            context.RunAll();

            Assert.Single(llm.Requests);
            Assert.Single(llm.Resets);
            Assert.Equal(1, h.Orch.TurnCount);
            UiTurnDoneEvent done = Assert.Single(events.OfType<UiTurnDoneEvent>());
            Assert.Equal("gemini-4-neon-low", done.Model);
        }
        finally
        {
            await h.Orch.CloseAsync();
        }
    }

    [Fact]
    public async Task Reload_serializes_typed_turn_and_ptt_until_reset_completes()
    {
        var cfg = new AppConfig();
        var llm = new FakeLlm();
        var resetStarted = new TaskCompletionSource<bool>(
            TaskCreationOptions.RunContinuationsAsynchronously);
        var releaseReset = new TaskCompletionSource<bool>(
            TaskCreationOptions.RunContinuationsAsynchronously);
        llm.ResetHandler = async _ =>
        {
            resetStarted.TrySetResult(true);
            await releaseReset.Task.ConfigureAwait(false);
        };
        var sink = new FakeSink();
        var h = new OrchestratorHarness(cfg: cfg, llm: llm, eventSink: sink);
        try
        {
            h.Orch.MarkReady();
            Task reload = h.Orch.ReloadLlmConfigurationAsync();
            await resetStarted.Task.WaitAsync(TimeSpan.FromSeconds(2));

            Task<bool> submit = h.Orch.SubmitTextTurnAsync("during reload", false);
            Task ptt = h.Orch.HandlePttAsync(new PttEvent(PttMode.Voice, PttAction.Press, 1.0));
            await Task.Delay(100);

            Assert.False(submit.IsCompleted);
            Assert.False(ptt.IsCompleted);
            Assert.Empty(llm.Requests);
            Assert.Equal(0, h.Recorder.Begins);
            Assert.Equal(CopilotState.Idle, h.Orch.State);
            Assert.DoesNotContain(sink.States, state => state.State == UiState.Listening);

            releaseReset.TrySetResult(true);
            await reload.WaitAsync(TimeSpan.FromSeconds(2));
            Assert.True(await submit.WaitAsync(TimeSpan.FromSeconds(2)));
            await ptt.WaitAsync(TimeSpan.FromSeconds(2));
            await h.Orch.WaitForTurnIdleAsync();

            Assert.Equal(1, h.Recorder.Begins);
            Assert.True(submit.IsCompletedSuccessfully);
        }
        finally
        {
            releaseReset.TrySetResult(true);
            await h.Orch.CloseAsync();
        }
    }

    [Fact]
    public async Task Switch_profile_and_reset_session_serialize_with_typed_turn()
    {
        var cfg = new AppConfig();
        var llm = new OrderingLlm();
        var switchStarted = new TaskCompletionSource<bool>(
            TaskCreationOptions.RunContinuationsAsynchronously);
        var releaseSwitch = new TaskCompletionSource<bool>(
            TaskCreationOptions.RunContinuationsAsynchronously);
        var resetStarted = new TaskCompletionSource<bool>(
            TaskCreationOptions.RunContinuationsAsynchronously);
        var releaseReset = new TaskCompletionSource<bool>(
            TaskCreationOptions.RunContinuationsAsynchronously);
        int call = 0;
        llm.ResetHandler = async _ =>
        {
            int current = Interlocked.Increment(ref call);
            if (current == 1)
            {
                llm.Record("switch_start");
                switchStarted.TrySetResult(true);
                await releaseSwitch.Task.ConfigureAwait(false);
                llm.Record("switch_end");
            }
            else
            {
                llm.Record("reset_start");
                resetStarted.TrySetResult(true);
                await releaseReset.Task.ConfigureAwait(false);
                llm.Record("reset_end");
            }
        };
        var h = new OrchestratorHarness(cfg: cfg, llm: llm);
        try
        {
            h.Orch.MarkReady();
            Task<GameProfile> switching = h.Orch.SwitchProfileToAsync("general");
            await switchStarted.Task.WaitAsync(TimeSpan.FromSeconds(2));
            Task<bool> blockedBySwitch = h.Orch.SubmitTextTurnAsync("blocked by switch", false);
            Assert.False(blockedBySwitch.IsCompleted);
            Assert.Empty(llm.Requests);
            releaseSwitch.TrySetResult(true);
            Assert.Equal("general", (await switching.WaitAsync(TimeSpan.FromSeconds(2))).Key);
            Assert.True(await blockedBySwitch.WaitAsync(TimeSpan.FromSeconds(2)));
            await h.Orch.WaitForTurnIdleAsync();
            Assert.Single(llm.Requests);
            Assert.Equal(["switch_start", "switch_end", "request"], llm.Order);

            Task resetting = h.Orch.ResetSessionAsync();
            await resetStarted.Task.WaitAsync(TimeSpan.FromSeconds(2));
            Task<bool> blockedByReset = h.Orch.SubmitTextTurnAsync("blocked by reset", false);
            Assert.False(blockedByReset.IsCompleted);
            Assert.Single(llm.Requests);
            releaseReset.TrySetResult(true);
            await resetting.WaitAsync(TimeSpan.FromSeconds(2));
            Assert.True(await blockedByReset.WaitAsync(TimeSpan.FromSeconds(2)));
            await h.Orch.WaitForTurnIdleAsync();
            Assert.Equal(2, llm.Requests.Count);
            Assert.Equal(
                ["switch_start", "switch_end", "request", "reset_start", "reset_end", "request"],
                llm.Order);
        }
        finally
        {
            releaseSwitch.TrySetResult(true);
            releaseReset.TrySetResult(true);
            await h.Orch.CloseAsync();
        }
    }

    [Fact]
    public async Task Reset_memory_hotkey_does_not_deadlock_on_dispatch_lease()
    {
        var cfg = new AppConfig();
        var llm = new FakeLlm();
        var resetStarted = new TaskCompletionSource<bool>(
            TaskCreationOptions.RunContinuationsAsynchronously);
        var releaseReset = new TaskCompletionSource<bool>(
            TaskCreationOptions.RunContinuationsAsynchronously);
        llm.ResetHandler = async _ =>
        {
            resetStarted.TrySetResult(true);
            await releaseReset.Task.ConfigureAwait(false);
        };
        var h = new OrchestratorHarness(cfg: cfg, llm: llm);
        try
        {
            h.Orch.MarkReady();
            Task action = h.Orch.HandleActionAsync(
                new ActionEvent(HotkeyActionKind.ResetMemory, 1.0));
            await resetStarted.Task.WaitAsync(TimeSpan.FromSeconds(2));
            releaseReset.TrySetResult(true);
            await action.WaitAsync(TimeSpan.FromSeconds(2));
            Assert.Single(llm.Resets);
        }
        finally
        {
            releaseReset.TrySetResult(true);
            await h.Orch.CloseAsync();
        }
    }

    [Fact]
    public async Task Reload_cancellation_propagates_without_error_event()
    {
        var cfg = new AppConfig();
        var llm = new FakeLlm();
        UiEventBus bus = CreateBus(cfg);
        using var cts = new CancellationTokenSource();
        var h = new OrchestratorHarness(cfg: cfg, llm: llm, eventSink: bus);
        try
        {
            h.Orch.MarkReady();
            llm.ResetHandler = _ =>
            {
                cts.Cancel();
                return Task.FromException(new OperationCanceledException(cts.Token));
            };

            await Assert.ThrowsAnyAsync<OperationCanceledException>(
                () => h.Orch.ReloadLlmConfigurationAsync(cts.Token));

            Assert.Null(bus.GetSnapshot().Error);
        }
        finally
        {
            await h.Orch.CloseAsync();
        }
    }

    [Fact]
    public async Task Reload_on_closed_orchestrator_is_a_no_op()
    {
        var cfg = new AppConfig();
        var llm = new FakeLlm();
        UiEventBus bus = CreateBus(cfg);
        var h = new OrchestratorHarness(cfg: cfg, llm: llm, eventSink: bus);
        await h.Orch.CloseAsync();

        await h.Orch.ReloadLlmConfigurationAsync();

        Assert.Empty(llm.Resets);
        Assert.Equal("gemini-4-neon-low", bus.GetSnapshot().Engine.LlmModel);
    }

    private sealed class OrderingLlm : FakeLlm
    {
        private readonly object _gate = new();
        private readonly List<string> _order = [];

        public IReadOnlyList<string> Order
        {
            get
            {
                lock (_gate)
                {
                    return [.. _order];
                }
            }
        }

        public void Record(string entry)
        {
            lock (_gate)
            {
                _order.Add(entry);
            }
        }

        public override async IAsyncEnumerable<string> AskStreamAsync(
            CopilotRequest request,
            [EnumeratorCancellation] CancellationToken ct = default)
        {
            Record("request");
            await foreach (string delta in base.AskStreamAsync(request, ct))
            {
                yield return delta;
            }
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
