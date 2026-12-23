using Backseat.Core.Contracts;
using Backseat.Core.Events;
using Xunit;

namespace Backseat.Core.Tests.Events;

public sealed class LlmConfigAndWarmupEventTests
{
    private static ContextUsageInfo Usage(
        string model = "gemini-4-neon-low",
        long? window = 1_000_000,
        bool estimated = false) => new()
    {
        InputTokens = 100,
        OutputTokens = 50,
        CacheReadTokens = 10,
        CacheCreationTokens = 5,
        ThinkingTokens = 20,
        TotalTokens = 185,
        ContextWindowTokens = window,
        IsEstimatedWindow = estimated,
        Model = model,
    };

    private static WarmupProgress Warmup() => new()
    {
        Steps =
        [
            new WarmupStepInfo
            {
                Id = WarmupStepIds.Cuda,
                Label = "Checking CUDA runtime & cuDNN",
                Detail = "Checking CUDA 13 and cuDNN 9",
                State = WarmupStepState.Done,
                ProgressPercent = 100,
            },
            new WarmupStepInfo
            {
                Id = WarmupStepIds.Whisper,
                Label = "Loading Whisper STT",
                Detail = "Preparing large-v3-turbo",
                State = WarmupStepState.Running,
                ProgressPercent = 42,
            },
            new WarmupStepInfo
            {
                Id = WarmupStepIds.Agy,
                Label = "Warming agy session",
                Detail = "gemini-4-neon-low",
                State = WarmupStepState.Waiting,
                ProgressPercent = null,
            },
        ],
    };

    [Fact]
    public void Warmup_step_ids_are_stable()
    {
        Assert.Equal("cuda", WarmupStepIds.Cuda);
        Assert.Equal("client_log", WarmupStepIds.ClientLog);
        Assert.Equal("whisper", WarmupStepIds.Whisper);
        Assert.Equal("kokoro", WarmupStepIds.Kokoro);
        Assert.Equal("agy", WarmupStepIds.Agy);
    }

    [Fact]
    public void EmitLlmConfig_updates_engine_context_turn_counts_and_broadcasts()
    {
        var bus = new UiEventBus();
        var context = new QueuedSynchronizationContext();
        var events = new List<UiEvent>();
        using IDisposable subscription = bus.Subscribe(events.Add, context);
        bus.EmitContextUsage(Usage("gemini-4-neon-low", 1_000_000, estimated: false));
        context.RunAll();
        events.Clear();

        bus.EmitLlmConfig("  claude-sonnet-5-5-high  ", "  HIGH  ", 0, 12);
        context.RunAll();

        UiSnapshot snapshot = bus.GetSnapshot();
        Assert.Equal("claude-sonnet-5-5-high", snapshot.Engine.LlmModel);
        Assert.Equal("high", snapshot.Engine.LlmEffort);
        Assert.Equal("agy", snapshot.Engine.LlmProvider);
        Assert.True(snapshot.Engine.LlmReady);
        Assert.Equal(0, snapshot.TurnCount);
        Assert.Equal(12, snapshot.MaxTurns);
        Assert.Equal("claude-sonnet-5-5-high", snapshot.ContextUsage!.Model);
        Assert.Equal(200_000, snapshot.ContextUsage.ContextWindowTokens);
        Assert.True(snapshot.ContextUsage.IsEstimatedWindow);
        Assert.Equal(185, snapshot.ContextUsage.TotalTokens);

        UiLlmConfigEvent evt = Assert.Single(events.OfType<UiLlmConfigEvent>());
        Assert.Equal("claude-sonnet-5-5-high", evt.Model);
        Assert.Equal("high", evt.Effort);
        Assert.Equal("agy", evt.Provider);
        Assert.Equal(0, evt.TurnCount);
        Assert.Equal(12, evt.MaxTurns);
        Assert.Equal("claude-sonnet-5-5-high", evt.ContextUsage!.Model);
        Assert.Equal(200_000, evt.ContextUsage.ContextWindowTokens);
        Assert.True(evt.ContextUsage.IsEstimatedWindow);
    }

    [Fact]
    public void EmitLlmConfig_preserves_turn_counts_when_omitted_and_handles_null_usage()
    {
        UiSnapshot initial = new()
        {
            TurnCount = 7,
            MaxTurns = 20,
            ContextUsage = null,
        };
        var bus = new UiEventBus(initial);

        bus.EmitLlmConfig("gemini-4-hydrogen-low", null!);

        UiSnapshot snapshot = bus.GetSnapshot();
        Assert.Equal("gemini-4-hydrogen-low", snapshot.Engine.LlmModel);
        Assert.Equal("", snapshot.Engine.LlmEffort);
        Assert.True(snapshot.Engine.LlmReady);
        Assert.Null(snapshot.ContextUsage);
        Assert.Equal(7, snapshot.TurnCount);
        Assert.Equal(20, snapshot.MaxTurns);
    }

    [Fact]
    public void EmitLlmConfig_effort_only_change_preserves_exact_context_window()
    {
        var bus = new UiEventBus();
        bus.EmitContextUsage(Usage("gemini-4-neon-low", 1_000_000, estimated: false));

        bus.EmitLlmConfig("gemini-4-neon-low", "max");

        ContextUsageInfo usage = bus.GetSnapshot().ContextUsage!;
        Assert.Equal("gemini-4-neon-low", usage.Model);
        Assert.Equal(1_000_000, usage.ContextWindowTokens);
        Assert.False(usage.IsEstimatedWindow);
    }

    [Fact]
    public void EmitLlmConfig_isolates_event_and_snapshot_usage()
    {
        var bus = new UiEventBus();
        bus.EmitContextUsage(Usage("gemini-4-neon-low", 1_000_000, estimated: false));
        var events = new List<UiEvent>();
        var context = new QueuedSynchronizationContext();
        using IDisposable subscription = bus.Subscribe(events.Add, context);

        bus.EmitLlmConfig("claude-opus-5-5-high", "low", 0, 20);
        context.RunAll();

        UiLlmConfigEvent first = Assert.Single(events.OfType<UiLlmConfigEvent>());
        Assert.NotSame(bus.GetSnapshot().ContextUsage, first.ContextUsage);

        bus.EmitLlmConfig("mystery-model", "", 1, 20);
        context.RunAll();

        Assert.Equal("claude-opus-5-5-high", first.Model);
        Assert.Equal(200_000, first.ContextUsage!.ContextWindowTokens);
        UiSnapshot snapshot = bus.GetSnapshot();
        Assert.Equal("mystery-model", snapshot.Engine.LlmModel);
        Assert.Null(snapshot.ContextUsage!.ContextWindowTokens);
        Assert.False(snapshot.ContextUsage.IsEstimatedWindow);
    }

    [Fact]
    public void EmitWarmup_clones_steps_and_broadcasts_event()
    {
        var bus = new UiEventBus();
        var context = new QueuedSynchronizationContext();
        var events = new List<UiEvent>();
        using IDisposable subscription = bus.Subscribe(events.Add, context);
        context.RunAll();
        events.Clear();

        var steps = new List<WarmupStepInfo>
        {
            new()
            {
                Id = WarmupStepIds.Cuda,
                Label = "Checking CUDA runtime & cuDNN",
                Detail = "Checking CUDA 13 and cuDNN 9",
                State = WarmupStepState.Done,
                ProgressPercent = 100,
            },
            new()
            {
                Id = WarmupStepIds.Whisper,
                Label = "Loading Whisper STT",
                Detail = "Preparing large-v3-turbo",
                State = WarmupStepState.Running,
                ProgressPercent = 42,
            },
        };
        var progress = new WarmupProgress { Steps = steps };

        bus.EmitWarmup(progress);
        context.RunAll();

        steps.Clear();
        UiSnapshot snapshot = bus.GetSnapshot();
        Assert.NotNull(snapshot.Warmup);
        Assert.Equal(2, snapshot.Warmup!.Steps.Count);
        Assert.Equal("cuda", snapshot.Warmup.Steps[0].Id);
        Assert.Equal("Checking CUDA runtime & cuDNN", snapshot.Warmup.Steps[0].Label);
        Assert.Equal("Checking CUDA 13 and cuDNN 9", snapshot.Warmup.Steps[0].Detail);
        Assert.Equal(WarmupStepState.Done, snapshot.Warmup.Steps[0].State);
        Assert.Equal(100, snapshot.Warmup.Steps[0].ProgressPercent);
        Assert.Equal(WarmupStepState.Running, snapshot.Warmup.Steps[1].State);
        Assert.Equal(42, snapshot.Warmup.Steps[1].ProgressPercent);

        UiWarmupEvent evt = Assert.Single(events.OfType<UiWarmupEvent>());
        Assert.Equal(2, evt.Progress.Steps.Count);
        Assert.NotSame(snapshot.Warmup, evt.Progress);
        Assert.NotSame(snapshot.Warmup.Steps[0], evt.Progress.Steps[0]);
        Assert.NotSame(snapshot.Warmup.Steps, evt.Progress.Steps);

        UiSnapshot clone = bus.GetSnapshot();
        Assert.NotSame(snapshot.Warmup, clone.Warmup);
        Assert.NotSame(snapshot.Warmup.Steps, clone.Warmup!.Steps);
    }

    [Fact]
    public void EmitWarmup_rejects_null()
    {
        var bus = new UiEventBus();

        Assert.Throws<ArgumentNullException>(() => bus.EmitWarmup(null!));
    }

    [Fact]
    public void EmitState_preserves_warmup_while_starting_and_clears_when_leaving_starting()
    {
        var bus = new UiEventBus();
        bus.EmitWarmup(Warmup());
        Assert.Equal(3, bus.GetSnapshot().Warmup!.Steps.Count);

        bus.EmitState(UiState.Starting, detail: "Loading Whisper STT");
        Assert.Equal(3, bus.GetSnapshot().Warmup!.Steps.Count);

        bus.EmitState(UiState.Ready);
        Assert.Null(bus.GetSnapshot().Warmup);
    }

    [Theory]
    [InlineData(UiState.Ready)]
    [InlineData(UiState.Listening)]
    [InlineData(UiState.Thinking)]
    [InlineData(UiState.Speaking)]
    [InlineData(UiState.Error)]
    public void EmitState_transitioning_to_non_starting_clears_warmup(UiState state)
    {
        var bus = new UiEventBus();
        bus.EmitWarmup(Warmup());

        bus.EmitState(state);

        Assert.Null(bus.GetSnapshot().Warmup);
    }

    [Fact]
    public void EmitSessionReset_clears_warmup()
    {
        var bus = new UiEventBus();
        bus.EmitWarmup(Warmup());

        bus.EmitSessionReset(0, 20);

        Assert.Null(bus.GetSnapshot().Warmup);
    }

    [Fact]
    public void EmitError_clears_warmup_when_error_is_non_null()
    {
        var bus = new UiEventBus();
        bus.EmitWarmup(Warmup());
        Assert.NotNull(bus.GetSnapshot().Warmup);

        bus.EmitError(new UiErrorInfo { Code = "E", Title = "Error", Message = "Boom" });

        UiSnapshot snapshot = bus.GetSnapshot();
        Assert.Equal(UiState.Error, snapshot.State);
        Assert.Null(snapshot.Warmup);
    }

    [Fact]
    public void EmitError_with_null_keeps_warmup()
    {
        var bus = new UiEventBus();
        bus.EmitWarmup(Warmup());

        bus.EmitError(null);

        Assert.NotNull(bus.GetSnapshot().Warmup);
    }

    [Fact]
    public void EmitProfileChanged_clears_warmup()
    {
        var bus = new UiEventBus();
        bus.EmitWarmup(Warmup());

        bus.EmitProfileChanged(
            "general",
            [new ProfileSummary { Key = "general", DisplayName = "General Gaming" }],
            0,
            20);

        Assert.Null(bus.GetSnapshot().Warmup);
    }

    [Fact]
    public void SnapshotBuilder_defaults_engine_effort_and_copies_warmup()
    {
        var cfg = new AppConfig();
        cfg.Llm.Model = "gemini-4-hydrogen";
        cfg.Llm.Effort = "xhigh";
        cfg.Llm.Provider = "  OMP  ";

        EngineStatus engine = SnapshotBuilder.DefaultEngine(cfg);
        Assert.Equal("gemini-4-hydrogen", engine.LlmModel);
        Assert.Equal("xhigh", engine.LlmEffort);
        Assert.Equal("omp", engine.LlmProvider);

        EngineStatus clonedEngine = SnapshotBuilder.CloneEngine(engine);
        Assert.Equal("gemini-4-hydrogen", clonedEngine.LlmModel);
        Assert.Equal("xhigh", clonedEngine.LlmEffort);
        Assert.Equal("omp", clonedEngine.LlmProvider);
        Assert.NotSame(engine, clonedEngine);

        UiSnapshot initial = SnapshotBuilder.CreateInitial(cfg);
        Assert.Null(initial.Warmup);

        WarmupProgress progress = Warmup();
        UiSnapshot withWarmup = initial with { Warmup = progress };
        UiSnapshot cloned = SnapshotBuilder.Clone(withWarmup);
        Assert.NotNull(cloned.Warmup);
        Assert.NotSame(progress, cloned.Warmup);
        Assert.NotSame(progress.Steps, cloned.Warmup!.Steps);
        Assert.NotSame(progress.Steps[0], cloned.Warmup.Steps[0]);
        Assert.Equal(progress.Steps[1], cloned.Warmup.Steps[1]);
        Assert.Null(SnapshotBuilder.CloneWarmup(null));
    }

    [Fact]
    public void EmitLlmConfig_with_provider_sets_normalized_provider_on_engine_and_event()
    {
        var bus = new UiEventBus();
        bus.EmitContextUsage(Usage("gemini-4-neon-low", 1_000_000, estimated: false));
        var events = new List<UiEvent>();
        var context = new QueuedSynchronizationContext();
        using IDisposable subscription = bus.Subscribe(events.Add, context);
        context.RunAll();
        events.Clear();

        bus.EmitLlmConfig("  sonnet  ", "  LOW  ", 0, 20, "  Claude  ");
        context.RunAll();

        UiSnapshot snapshot = bus.GetSnapshot();
        Assert.Equal("sonnet", snapshot.Engine.LlmModel);
        Assert.Equal("low", snapshot.Engine.LlmEffort);
        Assert.Equal("claude", snapshot.Engine.LlmProvider);
        Assert.True(snapshot.Engine.LlmReady);

        UiLlmConfigEvent evt = Assert.Single(events.OfType<UiLlmConfigEvent>());
        Assert.Equal("sonnet", evt.Model);
        Assert.Equal("low", evt.Effort);
        Assert.Equal("claude", evt.Provider);
        Assert.Equal(0, evt.TurnCount);
        Assert.Equal(20, evt.MaxTurns);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    public void EmitLlmConfig_normalizes_missing_provider_to_agy(string? provider)
    {
        var bus = new UiEventBus();
        var events = new List<UiEvent>();
        var context = new QueuedSynchronizationContext();
        using IDisposable subscription = bus.Subscribe(events.Add, context);
        context.RunAll();
        events.Clear();

        bus.EmitLlmConfig("gemini-4-neon-low", "", provider: provider!);
        context.RunAll();

        Assert.Equal("agy", bus.GetSnapshot().Engine.LlmProvider);
        UiLlmConfigEvent evt = Assert.Single(events.OfType<UiLlmConfigEvent>());
        Assert.Equal("agy", evt.Provider);
    }

    [Fact]
    public void SnapshotBuilder_normalizes_and_preserves_engine_provider()
    {
        var cfg = new AppConfig { Llm = new LlmConfig { Provider = null! } };
        Assert.Equal("agy", SnapshotBuilder.DefaultEngine(cfg).LlmProvider);

        var engine = new EngineStatus { LlmProvider = "  CODEX  " };
        Assert.Equal("codex", SnapshotBuilder.CloneEngine(engine).LlmProvider);

        var legacy = new EngineStatus { LlmProvider = "" };
        Assert.Equal("agy", SnapshotBuilder.CloneEngine(legacy).LlmProvider);

        var snapshot = new UiSnapshot { Engine = new EngineStatus { LlmProvider = "omp" } };
        Assert.Equal("omp", SnapshotBuilder.Clone(snapshot).Engine.LlmProvider);
    }

    [Fact]
    public async Task New_interface_members_have_defaults_for_pre_existing_fakes()
    {
        var stt = new LegacyStt();
        ISpeechToText sttContract = stt;
        sttContract.Warmup(progress: null);
        Assert.Equal(1, stt.WarmupCalls);

        var tts = new LegacyTts();
        ITextToSpeech ttsContract = tts;
        ttsContract.Warmup(progress: null);
        Assert.Equal(1, tts.WarmupCalls);

        IUiEventSink sink = new LegacySink();
        sink.EmitLlmConfig("gemini-4-neon-low", "low");
        sink.EmitLlmConfig("gemini-4-neon-low", "low", 0, 20);
        sink.EmitWarmup(Warmup());

        IOrchestrator orchestrator = new LegacyOrchestrator();
        await orchestrator.ReloadLlmConfigurationAsync();
        await orchestrator.ReloadLlmConfigurationAsync(CancellationToken.None);

        ILlmBackend backend = new LegacyLlmBackend();
        Assert.Null(backend.LastContextUsage);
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

    private sealed class LegacyStt : ISpeechToText
    {
        public int WarmupCalls { get; private set; }

        public string ModelName => "large-v3-turbo";

        public string ConfiguredDevice => "cuda";

        public string ActiveDevice => "cuda";

        public void Warmup() => WarmupCalls++;

        public string Transcribe(float[] audio16kMono, string initialPrompt) => "";
    }

    private sealed class LegacyTts : ITextToSpeech
    {
        public int WarmupCalls { get; private set; }

        public string Voice => "af_heart";

        public string ConfiguredDevice => "cuda";

        public string ActiveDevice => "cuda";

        public void Warmup() => WarmupCalls++;

        public SpeechPcm Synthesize(string text) => new([], 16000);
    }

    private sealed class LegacyLlmBackend : ILlmBackend
    {
        public bool SupportsCompaction => false;

        public Task StartAsync(GameProfile profile, CancellationToken ct = default) => Task.CompletedTask;

        public IAsyncEnumerable<string> AskStreamAsync(CopilotRequest request, CancellationToken ct) =>
            throw new NotSupportedException();

        public Task ResetAsync(GameProfile profile, CancellationToken ct = default) => Task.CompletedTask;

        public Task<CompactResult> CompactAsync(
            string requestText,
            Func<string, ApplyResult> accept,
            CancellationToken ct,
            double timeoutSeconds) => Task.FromResult(new CompactResult(CompactOutcomes.Skipped));

        public Task CloseAsync() => Task.CompletedTask;

        public ValueTask DisposeAsync() => ValueTask.CompletedTask;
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

    private sealed class LegacyOrchestrator : IOrchestrator
    {
        public CopilotOrchestratorSnapshot Snapshot { get; } = new();

        public Task StartAsync(CancellationToken ct) => Task.CompletedTask;

        public Task HandlePttAsync(PttEvent evt) => Task.CompletedTask;

        public Task HandleActionAsync(ActionEvent evt) => Task.CompletedTask;

        public int StageClipboardText(string text) => 0;

        public bool RemoveStagedItem(string itemId) => false;

        public void ClearStaging()
        {
        }

        public StagingState GetStagingState() => new();

        public IReadOnlyList<GearSlotInfo> GetGearSlots() => [];

        public Task<string> RequestCompactionAsync(CompactionReason reason, string when = "now") =>
            Task.FromResult(CompactOutcomes.Skipped);

        public Task<GameProfile> SwitchProfileToAsync(string key) => Task.FromResult(new GameProfile(key, key));

        public Task ResetSessionAsync() => Task.CompletedTask;

        public Task StopSpeakingAsync() => Task.CompletedTask;

        public Task CancelCurrentTurnAsync() => Task.CompletedTask;

        public Task ReloadProfilePromptAsync(string key, string content) => Task.CompletedTask;

        public void HandleBackendRecycle(string reason)
        {
        }

        public Task CloseAsync() => Task.CompletedTask;

        public ValueTask DisposeAsync() => ValueTask.CompletedTask;
    }
}
