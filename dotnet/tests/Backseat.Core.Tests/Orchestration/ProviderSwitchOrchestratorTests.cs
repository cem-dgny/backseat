using Backseat.Core.Contracts;
using Backseat.Core.Events;
using Backseat.Core.Orchestration;
using Xunit;

namespace Backseat.Core.Tests.Orchestration;

public sealed class ProviderSwitchOrchestratorTests
{
    private static ContextUsageInfo Usage(
        string model = "gemini-4-neon-low",
        long window = 1_048_576) => new()
    {
        InputTokens = 2_000,
        OutputTokens = 300,
        CacheReadTokens = 100,
        CacheCreationTokens = 50,
        ThinkingTokens = 40,
        TotalTokens = 2_490,
        ContextWindowTokens = window,
        IsEstimatedWindow = false,
        Model = model,
    };

    private static UiEventBus CreateBus(AppConfig cfg) =>
        new(SnapshotBuilder.CreateInitial(cfg, SnapshotBuilder.DefaultEngine(cfg)));

    [Fact]
    public async Task Provider_switch_preserves_profile_prompt_staging_and_character_memory()
    {
        var cfg = new AppConfig();
        cfg.Llm.Provider = "agy";
        cfg.Llm.Model = "gemini-4-neon-low";
        cfg.Llm.Effort = "";
        cfg.Profiles["poe2"].SystemPrompt = "CUSTOM POE2 PROMPT";
        var memory = new FakeMemory
        {
            HandoffValue = new HandoffInfo
            {
                Profile = "poe2",
                TurnsSummarized = 2,
                Reason = CompactionReason.Manual,
                CurrentGoal = ["Reach level 45"],
            },
            PromptPartsData = ["[CHARACTER MEMORY] name: Exile"],
        };
        var llm = new FakeLlm();
        UiEventBus bus = CreateBus(cfg);
        var context = new QueuedSynchronizationContext();
        var events = new List<UiEvent>();
        using IDisposable subscription = bus.Subscribe(events.Add, context);
        context.RunAll();
        var h = new OrchestratorHarness(cfg: cfg, llm: llm, memory: memory, eventSink: bus);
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

            cfg.Llm.Provider = "omp";
            cfg.Llm.Model = "opencode-go/deepseek-v4.1-flash";
            cfg.Llm.Effort = "high";

            await h.Orch.ReloadLlmConfigurationAsync();
            context.RunAll();

            Assert.Equal("poe2", cfg.ActiveProfileKey);
            Assert.Equal("CUSTOM POE2 PROMPT", cfg.ActiveProfile().SystemPrompt);
            GameProfile resetProfile = Assert.Single(llm.Resets);
            Assert.Equal("poe2", resetProfile.Key);
            Assert.Equal("CUSTOM POE2 PROMPT", resetProfile.SystemPrompt);
            Assert.Empty(memory.ClearHandoffs);
            Assert.NotNull(memory.HandoffValue);
            Assert.Equal(["Reach level 45"], memory.HandoffValue!.CurrentGoal);

            Assert.Equal(0, h.Orch.TurnCount);
            Assert.Empty(h.Orch.PendingContextUpdates);
            StagingState staging = h.Orch.GetStagingState();
            Assert.Single(staging.Images);
            Assert.Single(staging.Clips);

            UiSnapshot snapshot = bus.GetSnapshot();
            Assert.Equal("omp", snapshot.Engine.LlmProvider);
            Assert.Equal("opencode-go/deepseek-v4.1-flash", snapshot.Engine.LlmModel);
            Assert.Equal("high", snapshot.Engine.LlmEffort);
            Assert.Equal(1_048_576, snapshot.ContextUsage!.ContextWindowTokens);
            Assert.True(snapshot.ContextUsage.IsEstimatedWindow);
            Assert.Equal(2_490, snapshot.ContextUsage.TotalTokens);

            UiLlmConfigEvent evt = Assert.Single(events.OfType<UiLlmConfigEvent>());
            Assert.Equal("omp", evt.Provider);
            Assert.Equal("opencode-go/deepseek-v4.1-flash", evt.Model);
            Assert.Equal("high", evt.Effort);
            Assert.Equal(0, evt.TurnCount);

            Assert.True(await h.Orch.SubmitTextTurnAsync("after switch", false));
            await h.Orch.WaitForTurnIdleAsync();
            context.RunAll();

            Assert.Equal(2, llm.Requests.Count);
            CopilotRequest next = llm.Requests[^1];
            Assert.Equal("after switch", next.Transcript);
            Assert.Single(next.Images);
            Assert.Equal(["Item A"], next.ClipboardItems);
            Assert.Equal(1, h.Orch.TurnCount);
        }
        finally
        {
            await h.Orch.CloseAsync();
        }
    }

    [Fact]
    public async Task Provider_switch_back_to_agy_emits_provider_and_retargets_gemini_window()
    {
        var cfg = new AppConfig();
        cfg.Llm.Provider = "claude";
        cfg.Llm.Model = "claude-opus-5-5";
        cfg.Llm.Effort = "high";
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
            bus.EmitContextUsage(Usage("claude-opus-5-5", 200_000));
            context.RunAll();
            h.Staging.AddClipboard("Item A");
            events.Clear();

            cfg.Llm.Provider = "agy";
            cfg.Llm.Model = "gemini-4-hydrogen-high";
            cfg.Llm.Effort = "low";

            await h.Orch.ReloadLlmConfigurationAsync();
            context.RunAll();

            Assert.Single(llm.Resets);
            Assert.Equal("poe2", llm.Resets[0].Key);
            Assert.Single(h.Orch.GetStagingState().Clips);

            UiSnapshot snapshot = bus.GetSnapshot();
            Assert.Equal("agy", snapshot.Engine.LlmProvider);
            Assert.Equal("gemini-4-hydrogen-high", snapshot.Engine.LlmModel);
            Assert.Equal(1_048_576, snapshot.ContextUsage!.ContextWindowTokens);
            Assert.True(snapshot.ContextUsage.IsEstimatedWindow);
            Assert.Equal("gemini-4-hydrogen-high", snapshot.ContextUsage.Model);
            Assert.Equal(2_490, snapshot.ContextUsage.TotalTokens);

            UiLlmConfigEvent evt = Assert.Single(events.OfType<UiLlmConfigEvent>());
            Assert.Equal("agy", evt.Provider);
            Assert.Equal("gemini-4-hydrogen-high", evt.Model);
            Assert.Equal("low", evt.Effort);
            Assert.Equal(1_048_576, evt.ContextUsage!.ContextWindowTokens);
        }
        finally
        {
            await h.Orch.CloseAsync();
        }
    }

    [Fact]
    public async Task Auto_compaction_turn_limit_still_fires_after_provider_switch()
    {
        var cfg = new AppConfig();
        cfg.Llm.CompactAtTurns = 2;
        cfg.Llm.CompactIdleSeconds = 0;
        var h = new CompactionHarness(cfg: cfg);
        try
        {
            await h.RunPttAsync(PttMode.Voice, 1.0, 2.0);
            Assert.Equal(1, h.Orch.TurnCount);
            Assert.Empty(h.Llm.CompactCalls);

            h.Cfg.Llm.Provider = "omp";
            h.Cfg.Llm.Model = "opencode-go/deepseek-v4.1-flash";
            h.Cfg.Llm.Effort = "high";
            await h.Orch.ReloadLlmConfigurationAsync();
            Assert.Equal(0, h.Orch.TurnCount);
            GameProfile resetProfile = Assert.Single(h.Llm.Resets);
            Assert.Equal("poe2", resetProfile.Key);

            await h.RunPttAsync(PttMode.Voice, 3.0, 4.0);
            Assert.Equal(1, h.Orch.TurnCount);
            Assert.Empty(h.Llm.CompactCalls);

            await h.RunPttAsync(PttMode.Voice, 5.0, 6.0);
            await h.WaitCompactionIdleAsync();

            Assert.Single(h.Llm.CompactCalls);
            (CompactionState state, _, _, _, CompactionMarker? marker) = h.Sink.LastCompaction;
            Assert.Equal("idle", state.Status);
            Assert.Equal("done", state.LastOutcome);
            Assert.Equal(CompactionReason.TurnLimit, state.Reason);
            Assert.NotNull(marker);
            Assert.Equal("turn_limit", marker.Reason);
            Assert.Equal(0, h.Orch.TurnCount);
        }
        finally
        {
            await h.Orch.CloseAsync();
        }
    }

    [Fact]
    public async Task Provider_switch_cancels_in_flight_compaction_before_reset()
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

            h.Cfg.Llm.Provider = "claude";
            h.Cfg.Llm.Model = "claude-sonnet-5-5-high";
            h.Cfg.Llm.Effort = "high";
            await h.Orch.ReloadLlmConfigurationAsync().WaitAsync(TimeSpan.FromSeconds(3));
            await h.WaitCompactionIdleAsync();

            Assert.True(compactionTask!.IsCompleted);
            Assert.Equal("cancelled", h.Sink.LastCompaction.State.LastOutcome);
            Assert.Single(h.Llm.Resets);
            Assert.Equal("poe2", h.Llm.Resets[0].Key);
            Assert.Equal(0, h.Orch.TurnCount);
        }
        finally
        {
            await h.Orch.CloseAsync();
        }
    }

    [Fact]
    public async Task Failed_provider_switch_preserves_turn_count_and_pending_context()
    {
        var cfg = new AppConfig();
        cfg.Llm.Provider = "agy";
        cfg.Llm.Model = "gemini-4-neon-low";
        var llm = new FakeLlm();
        var h = new OrchestratorHarness(cfg: cfg, llm: llm);
        try
        {
            h.Orch.MarkReady();
            Assert.True(await h.Orch.SubmitTextTurnAsync("turn one", false));
            await h.Orch.WaitForTurnIdleAsync();
            Assert.True(await h.Orch.SubmitTextTurnAsync("turn two", false));
            await h.Orch.WaitForTurnIdleAsync();
            Assert.Equal(2, h.Orch.TurnCount);

            int epoch = h.Orch.ContextEpoch;
            h.Orch.Context.Enqueue("[GEAR UPDATE] keep me");
            llm.ResetError = new InvalidOperationException("switch failed");
            cfg.Llm.Provider = "omp";
            cfg.Llm.Model = "opencode-go/deepseek-v4.1-flash";
            cfg.Llm.Effort = "high";

            InvalidOperationException error = await Assert.ThrowsAsync<InvalidOperationException>(
                () => h.Orch.ReloadLlmConfigurationAsync());
            Assert.Equal("switch failed", error.Message);

            Assert.Equal(2, h.Orch.TurnCount);
            Assert.Equal(epoch, h.Orch.ContextEpoch);
            Assert.Equal(["[GEAR UPDATE] keep me"], h.Orch.PendingContextUpdates);
            Assert.Single(llm.Resets);

            llm.ResetError = null;
            Assert.True(await h.Orch.SubmitTextTurnAsync("turn three", false));
            await h.Orch.WaitForTurnIdleAsync();

            Assert.Equal(3, h.Orch.TurnCount);
            Assert.Equal(3, llm.Requests.Count);
            Assert.Contains("[GEAR UPDATE] keep me", llm.Requests[^1].ExtraContext);
            Assert.Empty(h.Orch.PendingContextUpdates);
        }
        finally
        {
            await h.Orch.CloseAsync();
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
