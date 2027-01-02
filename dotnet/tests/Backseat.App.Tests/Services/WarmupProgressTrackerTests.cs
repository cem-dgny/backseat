using Backseat.App.Services;
using Backseat.Core.Contracts;
using Xunit;

namespace Backseat.App.Tests.Services;

public sealed class WarmupProgressTrackerTests
{
    [Fact]
    public void Constructor_initializes_five_steps_in_order_with_defaults()
    {
        var tracker = new WarmupProgressTracker();

        WarmupProgress current = tracker.Current;
        Assert.Equal(
            [
                WarmupStepIds.Cuda,
                WarmupStepIds.ClientLog,
                WarmupStepIds.Whisper,
                WarmupStepIds.Kokoro,
                WarmupStepIds.Agy,
            ],
            current.Steps.Select(step => step.Id).ToArray());
        Assert.Equal(
            [
                "Checking CUDA runtime & cuDNN",
                "Watching Client.txt",
                "Loading Whisper STT",
                "Loading Kokoro TTS",
                "Warming agy session",
            ],
            current.Steps.Select(step => step.Label).ToArray());
        Assert.Equal(
            [
                "CUDA 13 runtime and cuDNN 9",
                "Path of Exile 2 zone and character tracking",
                "Whisper model cache",
                "Kokoro voice cache",
                "agy subscription session",
            ],
            current.Steps.Select(step => step.Detail).ToArray());
        Assert.All(current.Steps, step =>
        {
            Assert.Equal(WarmupStepState.Waiting, step.State);
            Assert.Null(step.ProgressPercent);
        });
    }

    [Fact]
    public void Constructor_uses_provider_specific_warmup_label()
    {
        var agy = new WarmupProgressTracker(provider: "agy");
        var claude = new WarmupProgressTracker(provider: "claude");
        var codex = new WarmupProgressTracker(sink: null, provider: "codex");

        Assert.Equal("Warming agy session", agy.Current.Steps[4].Label);
        Assert.Equal("Warming claude session", claude.Current.Steps[4].Label);
        Assert.Equal("Warming codex session", codex.Current.Steps[4].Label);
        Assert.Equal("agy subscription session", agy.Current.Steps[4].Detail);
        Assert.Equal("Claude subscription session", claude.Current.Steps[4].Detail);
        Assert.Equal("Codex subscription session", codex.Current.Steps[4].Detail);
    }

    [Fact]
    public void Running_progress_done_updates_steps_and_emits_clones()
    {
        var sink = new RecordingSink();
        var tracker = new WarmupProgressTracker(sink);

        tracker.SetRunning(WarmupStepIds.Whisper, "Preparing base.en");
        tracker.SetProgress(WarmupStepIds.Whisper, 42.4);
        tracker.SetProgress(WarmupStepIds.Whisper, 42.4);
        tracker.SetProgress(WarmupStepIds.Whisper, 42.6);
        tracker.SetDone(WarmupStepIds.Whisper, "base.en on cuda");

        Assert.Equal(4, sink.Emitted.Count);
        Assert.Equal(WarmupStepState.Running, sink.Emitted[0].Steps[2].State);
        Assert.Equal("Preparing base.en", sink.Emitted[0].Steps[2].Detail);
        Assert.Null(sink.Emitted[0].Steps[2].ProgressPercent);

        Assert.Equal(42.0, sink.Emitted[1].Steps[2].ProgressPercent);
        Assert.Equal(43.0, sink.Emitted[2].Steps[2].ProgressPercent);

        WarmupStepInfo done = sink.Emitted[3].Steps[2];
        Assert.Equal(WarmupStepState.Done, done.State);
        Assert.Equal("base.en on cuda", done.Detail);
        Assert.Null(done.ProgressPercent);

        Assert.Equal(42.0, sink.Emitted[1].Steps[2].ProgressPercent);
        Assert.Equal(WarmupStepState.Running, sink.Emitted[1].Steps[2].State);
    }

    [Fact]
    public void SetProgress_clamps_rounds_and_ignores_non_finite_and_non_running_steps()
    {
        var sink = new RecordingSink();
        var tracker = new WarmupProgressTracker(sink);

        tracker.SetProgress(WarmupStepIds.Kokoro, 50.0);
        Assert.Empty(sink.Emitted);

        tracker.SetRunning(WarmupStepIds.Kokoro);
        tracker.SetProgress(WarmupStepIds.Kokoro, double.NaN);
        tracker.SetProgress(WarmupStepIds.Kokoro, double.PositiveInfinity);
        tracker.SetProgress(WarmupStepIds.Kokoro, double.NegativeInfinity);
        Assert.Single(sink.Emitted);

        tracker.SetProgress(WarmupStepIds.Kokoro, -12.5);
        tracker.SetProgress(WarmupStepIds.Kokoro, 150.0);
        tracker.SetProgress(WarmupStepIds.Kokoro, 12.5);

        Assert.Equal(4, sink.Emitted.Count);
        Assert.Equal(0.0, sink.Emitted[1].Steps[3].ProgressPercent);
        Assert.Equal(100.0, sink.Emitted[2].Steps[3].ProgressPercent);
        Assert.Equal(13.0, sink.Emitted[3].Steps[3].ProgressPercent);
    }

    [Fact]
    public void Failed_waiting_and_running_transitions_clear_progress_and_keep_detail_when_null()
    {
        var sink = new RecordingSink();
        var tracker = new WarmupProgressTracker(sink);
        tracker.SetRunning(WarmupStepIds.Agy, "custom detail");
        tracker.SetProgress(WarmupStepIds.Agy, 20);
        sink.Emitted.Clear();

        tracker.SetFailed(WarmupStepIds.Agy);
        tracker.SetWaiting(WarmupStepIds.Agy);
        tracker.SetRunning(WarmupStepIds.Agy);

        Assert.Equal(3, sink.Emitted.Count);
        Assert.Equal(WarmupStepState.Failed, sink.Emitted[0].Steps[4].State);
        Assert.Equal("custom detail", sink.Emitted[0].Steps[4].Detail);
        Assert.Null(sink.Emitted[0].Steps[4].ProgressPercent);
        Assert.Equal(WarmupStepState.Waiting, sink.Emitted[1].Steps[4].State);
        Assert.Null(sink.Emitted[1].Steps[4].ProgressPercent);
        Assert.Equal(WarmupStepState.Running, sink.Emitted[2].Steps[4].State);
        Assert.Null(sink.Emitted[2].Steps[4].ProgressPercent);
    }

    [Fact]
    public void Unknown_ids_are_ignored_without_throwing_or_emitting()
    {
        var sink = new RecordingSink();
        var tracker = new WarmupProgressTracker(sink);

        tracker.SetRunning("unknown");
        tracker.SetProgress("unknown", 10);
        tracker.SetDone("unknown");
        tracker.SetFailed("unknown");
        tracker.SetWaiting("unknown");
        tracker.SetProgress(null!, 10);
        tracker.SetRunning("");

        Assert.Empty(sink.Emitted);
        Assert.All(tracker.Current.Steps, step => Assert.Equal(WarmupStepState.Waiting, step.State));
    }

    [Fact]
    public void FailRunning_fails_first_running_step_and_is_noop_when_none_running()
    {
        var sink = new RecordingSink();
        var tracker = new WarmupProgressTracker(sink);
        tracker.SetRunning(WarmupStepIds.Cuda);
        tracker.SetProgress(WarmupStepIds.Cuda, 10);
        tracker.SetRunning(WarmupStepIds.Whisper);
        sink.Emitted.Clear();

        tracker.FailRunning("first boom");
        WarmupProgress emitted = Assert.Single(sink.Emitted);
        Assert.Equal(WarmupStepState.Failed, emitted.Steps[0].State);
        Assert.Equal("first boom", emitted.Steps[0].Detail);
        Assert.Null(emitted.Steps[0].ProgressPercent);
        Assert.Equal(WarmupStepState.Running, emitted.Steps[2].State);

        tracker.SetFailed(WarmupStepIds.Whisper);
        sink.Emitted.Clear();
        tracker.FailRunning("again");
        Assert.Empty(sink.Emitted);
    }

    [Fact]
    public void Current_returns_deep_clone_isolated_from_later_updates()
    {
        var tracker = new WarmupProgressTracker();
        WarmupProgress before = tracker.Current;

        tracker.SetRunning(WarmupStepIds.Cuda, "changed");
        tracker.SetProgress(WarmupStepIds.Cuda, 55);

        Assert.Equal(WarmupStepState.Waiting, before.Steps[0].State);
        Assert.Equal("CUDA 13 runtime and cuDNN 9", before.Steps[0].Detail);
        Assert.Null(before.Steps[0].ProgressPercent);
        Assert.NotSame(before, tracker.Current);
        Assert.NotSame(before.Steps, tracker.Current.Steps);
        Assert.NotSame(before.Steps[0], tracker.Current.Steps[0]);
    }

    [Fact]
    public void Emit_runs_outside_lock()
    {
        WarmupProgressTracker? tracker = null;
        WarmupProgress? observedFromOtherThread = null;
        var sink = new RecordingSink(_ =>
        {
            Task<WarmupProgress> read = Task.Run(() => tracker!.Current);
            Assert.True(read.Wait(TimeSpan.FromSeconds(2)), "Current blocked while EmitWarmup ran");
            observedFromOtherThread = read.Result;
        });
        tracker = new WarmupProgressTracker(sink);

        tracker.SetRunning(WarmupStepIds.Cuda);

        Assert.NotNull(observedFromOtherThread);
        Assert.Equal(WarmupStepState.Running, observedFromOtherThread!.Steps[0].State);
    }

    [Fact]
    public async Task Tracker_is_thread_safe_under_concurrent_updates_and_reads()
    {
        var sink = new RecordingSink();
        var tracker = new WarmupProgressTracker(sink);
        tracker.SetRunning(WarmupStepIds.Kokoro);
        sink.Emitted.Clear();

        await Task.WhenAll(Enumerable.Range(0, 32).Select(worker => Task.Run(async () =>
        {
            for (int i = 0; i < 50; i++)
            {
                double value = (worker * 3 + i) % 120 - 10;
                tracker.SetProgress(WarmupStepIds.Kokoro, value);
                _ = tracker.Current;
                await Task.Yield();
            }
        })));

        Assert.NotEmpty(sink.Emitted);
        Assert.All(sink.Emitted, progress =>
        {
            double? percent = progress.Steps[3].ProgressPercent;
            Assert.NotNull(percent);
            Assert.InRange(percent!.Value, 0.0, 100.0);
            Assert.Equal(Math.Round(percent.Value), percent.Value);
        });
        WarmupStepInfo kokoro = tracker.Current.Steps[3];
        Assert.Equal(WarmupStepState.Running, kokoro.State);
        Assert.NotNull(kokoro.ProgressPercent);
        Assert.InRange(kokoro.ProgressPercent!.Value, 0.0, 100.0);
        Assert.Equal(Math.Round(kokoro.ProgressPercent.Value), kokoro.ProgressPercent.Value);
    }

    private sealed class RecordingSink(Action<WarmupProgress>? onEmit = null) : IUiEventSink
    {
        private readonly object _gate = new();

        public List<WarmupProgress> Emitted { get; } = [];

        public void EmitWarmup(WarmupProgress progress)
        {
            lock (_gate)
            {
                Emitted.Add(progress);
            }

            onEmit?.Invoke(progress);
        }

        public void EmitState(UiState state, PttMode? mode = null, string detail = "", double? startedAt = null) =>
            throw new NotSupportedException();

        public void EmitMicLevel(double level, double elapsedSeconds) => throw new NotSupportedException();

        public void EmitTranscript(
            string turnId,
            string text,
            PttMode mode,
            IReadOnlyList<AttachmentSummary> attachments) => throw new NotSupportedException();

        public void EmitToolStep(string turnId, string label, bool done) => throw new NotSupportedException();

        public void EmitToken(string turnId, string text) => throw new NotSupportedException();

        public void EmitTurnDone(
            string turnId,
            string answer,
            TurnTimings timings,
            string model,
            int turnCount,
            int maxTurns) => throw new NotSupportedException();

        public void EmitStaging(StagingState staging) => throw new NotSupportedException();

        public void EmitClientLog(ClientLogState state) => throw new NotSupportedException();

        public void EmitGearUpdated(IReadOnlyList<GearSlotInfo> slots, string? savedSlot = null) =>
            throw new NotSupportedException();

        public void EmitProfileChanged(
            string activeKey,
            IReadOnlyList<ProfileSummary> profiles,
            int turnCount,
            int maxTurns) => throw new NotSupportedException();

        public void EmitEngine(EngineStatus engine) => throw new NotSupportedException();

        public void EmitError(UiErrorInfo? error) => throw new NotSupportedException();

        public void EmitSessionReset(int turnCount, int maxTurns) => throw new NotSupportedException();

        public void EmitMemoryUpdated(
            MemoryView memory,
            IReadOnlyList<MemoryChangeInfo> changes,
            string? turnId = null,
            bool handoffProvided = false,
            HandoffInfo? handoff = null) => throw new NotSupportedException();

        public void EmitCompaction(
            CompactionState state,
            HandoffInfo? handoff = null,
            int? turnCount = null,
            int? maxTurns = null,
            CompactionMarker? marker = null) => throw new NotSupportedException();
    }
}
