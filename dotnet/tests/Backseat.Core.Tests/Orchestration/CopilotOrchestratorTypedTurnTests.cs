using System.Runtime.CompilerServices;
using System.Text;
using Backseat.Core.Contracts;
using Backseat.Core.Orchestration;
using Xunit;

namespace Backseat.Core.Tests.Orchestration;

public sealed class CopilotOrchestratorTypedTurnTests
{
    private static ContextUsageInfo Usage(long input = 14_200) => new()
    {
        InputTokens = input,
        OutputTokens = 500,
        CacheReadTokens = 100,
        CacheCreationTokens = 50,
        ThinkingTokens = 25,
        TotalTokens = input + 650,
        ContextWindowTokens = 1_048_576,
        IsEstimatedWindow = true,
        Model = "gemini-4-neon-low",
    };

    private static async Task WaitUntilAsync(Func<bool> condition, string message)
    {
        DateTime deadline = DateTime.UtcNow.AddSeconds(3);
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

    [Fact]
    public async Task Mark_ready_is_idempotent_and_typed_submit_requires_ready()
    {
        var h = new OrchestratorHarness();
        try
        {
            Assert.Equal(UiState.Starting, h.Orch.Snapshot.State);
            Assert.False(await h.Orch.SubmitTextTurnAsync("hello", false));
            Assert.Empty(((FakeLlm)h.Llm).Requests);

            h.Orch.MarkReady();
            Assert.Equal(UiState.Ready, h.Orch.Snapshot.State);
            h.Orch.MarkReady();
            Assert.Equal(UiState.Ready, h.Orch.Snapshot.State);

            Assert.True(await h.Orch.SubmitTextTurnAsync("hello", false));
            await h.Orch.WaitForTurnIdleAsync();
            Assert.Single(((FakeLlm)h.Llm).Requests);
            Assert.Equal(1, h.Orch.TurnCount);
        }
        finally
        {
            await h.Orch.CloseAsync();
        }

        h.Orch.MarkReady();
        Assert.False(await h.Orch.SubmitTextTurnAsync("closed", false));
    }

    [Fact]
    public async Task Submit_rejects_empty_text_cancelled_token_and_closed_orchestrator()
    {
        var h = new OrchestratorHarness();
        try
        {
            h.Orch.MarkReady();
            Assert.False(await h.Orch.SubmitTextTurnAsync("", false));
            Assert.False(await h.Orch.SubmitTextTurnAsync("   \t\r\n", false));
            Assert.False(await h.Orch.SubmitTextTurnAsync(null!, false));

            using var cts = new CancellationTokenSource();
            cts.Cancel();
            Assert.False(await h.Orch.SubmitTextTurnAsync("hello", false, cts.Token));

            Assert.Empty(((FakeLlm)h.Llm).Requests);
            Assert.Equal(CopilotState.Idle, h.Orch.State);
            Assert.Equal(0, h.Orch.TurnCount);

            await h.Orch.CloseAsync();
            Assert.False(await h.Orch.SubmitTextTurnAsync("hello", false));
        }
        finally
        {
            await h.Orch.CloseAsync();
        }
    }

    [Fact]
    public async Task Submit_rejects_while_recording_without_stranding_state()
    {
        var h = new OrchestratorHarness();
        try
        {
            h.Orch.MarkReady();
            await h.Orch.HandlePttAsync(new PttEvent(PttMode.Vision, PttAction.Press, 1.0));
            Assert.Equal(CopilotState.Recording, h.Orch.State);

            Assert.False(await h.Orch.SubmitTextTurnAsync("typed", false));
            Assert.Equal(CopilotState.Recording, h.Orch.State);
            Assert.Equal(PttMode.Vision, h.Orch.ActiveMode);
            Assert.Empty(((FakeLlm)h.Llm).Requests);
            Assert.Empty(h.Stt.Calls);

            await h.Orch.HandlePttAsync(new PttEvent(PttMode.Vision, PttAction.Release, 2.0));
            await h.Orch.WaitForTurnIdleAsync();
            Assert.Equal(1, h.Orch.TurnCount);
            Assert.Equal(PttMode.Vision, ((FakeLlm)h.Llm).Requests[0].Mode);
        }
        finally
        {
            await h.Orch.CloseAsync();
        }
    }

    [Fact]
    public async Task Submit_rejects_while_processing()
    {
        var llm = new StallingLlm();
        var h = new OrchestratorHarness(llm: llm);
        try
        {
            h.Orch.MarkReady();
            Assert.True(await h.Orch.SubmitTextTurnAsync("first", false));
            await llm.Stalled.Task.WaitAsync(TimeSpan.FromSeconds(2));
            Assert.Equal(CopilotState.Processing, h.Orch.State);

            Assert.False(await h.Orch.SubmitTextTurnAsync("second", false));
            Assert.Single(llm.Requests);
            Assert.Equal("first", llm.Requests[0].Transcript);

            await h.Orch.CancelCurrentTurnAsync();
            await h.Orch.WaitForTurnIdleAsync();
            Assert.Equal(CopilotState.Idle, h.Orch.State);
        }
        finally
        {
            await h.Orch.CloseAsync();
        }
    }

    [Fact]
    public async Task Submit_rejects_while_compaction_is_running()
    {
        var h = new CompactionHarness();
        try
        {
            h.Orch.MarkReady();
            await h.TwoTurnsAsync();
            Assert.Equal(2, h.Llm.Requests.Count);

            h.Llm.Mode = "block_done";
            h.Llm.CompactGate = new TaskCompletionSource<bool>(
                TaskCreationOptions.RunContinuationsAsynchronously);
            Assert.Equal(
                "started",
                await h.Orch.RequestCompactionAsync(CompactionReason.Manual, "now"));
            await h.Llm.CompactStarted.Task.WaitAsync(TimeSpan.FromSeconds(2));
            Assert.True(h.Orch.CompactionRunning);

            Assert.False(await h.Orch.SubmitTextTurnAsync("typed", false));
            Assert.Equal(2, h.Llm.Requests.Count);
            Assert.True(h.Orch.CompactionRunning);

            h.Llm.CompactGate.TrySetResult(true);
            await h.WaitCompactionIdleAsync();
            Assert.False(h.Orch.CompactionRunning);
        }
        finally
        {
            h.Llm.CompactGate?.TrySetResult(true);
            await h.Orch.CloseAsync();
        }
    }

    [Fact]
    public async Task Typed_submit_while_speaking_barges_in_and_does_not_emit_stale_ready()
    {
        var llm = new BargeInLlm();
        var h = new OrchestratorHarness(llm: llm, blockPlayer: true);
        try
        {
            h.Orch.MarkReady();
            Assert.True(await h.Orch.SubmitTextTurnAsync("first", true));
            await h.Player.WaitStarted.Task.WaitAsync(TimeSpan.FromSeconds(2));
            Assert.Equal(CopilotState.Speaking, h.Orch.State);
            Task? firstTask = h.Orch.ActiveTurnTask;
            Assert.NotNull(firstTask);

            Assert.True(await h.Orch.SubmitTextTurnAsync("second", false));
            await llm.SecondStarted.Task.WaitAsync(TimeSpan.FromSeconds(2));
            Assert.Equal(CopilotState.Processing, h.Orch.State);
            Assert.True(h.Player.CancelCalls >= 1);

            await firstTask!.WaitAsync(TimeSpan.FromSeconds(2));
            Assert.Equal(CopilotState.Processing, h.Orch.State);
            Assert.Equal(2, llm.Requests.Count);
            Assert.Equal(["first", "second"], llm.Requests.Select(r => r.Transcript).ToArray());
            Assert.Equal(PttMode.Typed, llm.Requests[1].Mode);

            llm.SecondGate.TrySetResult(true);
            await h.Orch.WaitForTurnIdleAsync();
            Assert.Equal(CopilotState.Idle, h.Orch.State);
            Assert.Equal(1, h.Orch.TurnCount);
        }
        finally
        {
            llm.SecondGate.TrySetResult(true);
            await h.Orch.CloseAsync();
        }
    }

    [Fact]
    public async Task Typed_turn_happy_path_skips_stt_and_tts_and_uses_staged_context()
    {
        var sink = new FakeSink();
        var memory = new FakeMemory();
        var h = new OrchestratorHarness(eventSink: sink, memory: memory);
        try
        {
            h.Orch.MarkReady();
            h.Clipboard.Image = TestItems.Shot(Encoding.UTF8.GetBytes("image-bytes"));
            Assert.True(await h.Orch.StageClipboardImageAsync());
            Assert.Equal(1, h.Orch.StageClipboardText("RARE BOOTS\n+30% movement speed"));
            h.Orch.Context.Enqueue("[GEAR UPDATE]");

            Assert.True(await h.Orch.SubmitTextTurnAsync("  what is my build?  ", false));
            await h.Orch.WaitForTurnIdleAsync();

            Assert.Empty(h.Stt.Calls);
            Assert.Empty(h.Tts.Synthesized);
            Assert.Empty(h.Player.Enqueued);

            FakeLlm llm = Assert.IsType<FakeLlm>(h.Llm);
            CopilotRequest request = Assert.Single(llm.Requests);
            Assert.Equal("what is my build?", request.Transcript);
            Assert.Equal(PttMode.Typed, request.Mode);
            Assert.Single(request.Images);
            Assert.Equal(["RARE BOOTS\n+30% movement speed"], request.ClipboardItems);
            Assert.Equal("[GEAR UPDATE]", request.ExtraContext);

            Assert.Empty(h.Staging.ListItems().Images);
            Assert.Empty(h.Staging.ListItems().Clips);
            Assert.Equal(0, h.Staging.ImageCount);
            Assert.Equal(0, h.Staging.ClipCount);
            Assert.Empty(h.Orch.GetStagingState().Images);
            Assert.Empty(h.Orch.GetStagingState().Clips);

            (string turnId, string text, PttMode mode, IReadOnlyList<AttachmentSummary> attachments) =
                Assert.Single(sink.Transcripts);
            Assert.Equal("what is my build?", text);
            Assert.Equal(PttMode.Typed, mode);
            Assert.Equal(2, attachments.Count);
            Assert.Equal("image", attachments[0].Kind);
            Assert.Equal("clipboard", attachments[1].Kind);

            (string doneId, string answer, TurnTimings timings, string model, int turnCount, int maxTurns) =
                Assert.Single(sink.TurnDone);
            Assert.Equal(turnId, doneId);
            Assert.Equal("Hello there. Next sentence.", answer);
            Assert.Null(timings.SttMs);
            Assert.Null(timings.TtsMs);
            Assert.NotNull(timings.TtftMs);
            Assert.Equal(h.Cfg.Llm.Model, model);
            Assert.Equal(1, turnCount);
            Assert.Equal(h.Cfg.Llm.MaxTurns, maxTurns);
            Assert.Equal(1, h.Orch.TurnCount);

            Assert.DoesNotContain(sink.States, state => state.State == UiState.Speaking);
            Assert.Contains(
                sink.States,
                state => state.State == UiState.Thinking
                    && state.Mode == PttMode.Typed
                    && state.Detail == "Thinking");
            Assert.Equal(UiState.Ready, sink.States[^1].State);
            Assert.Equal(UiState.Ready, h.Orch.Snapshot.State);

            TurnContext began = Assert.Single(memory.Turns);
            Assert.Equal(PttMode.Typed, began.Mode);
            Assert.Equal(["RARE BOOTS\n+30% movement speed"], began.ClipboardItems);
            Assert.Equal(1, began.ImageCount);
            Assert.Equal([turnId], memory.Ended);
            Assert.Equal(["poe2"], memory.Reconciles);
        }
        finally
        {
            await h.Orch.CloseAsync();
        }
    }

    [Fact]
    public async Task Typed_turn_with_speak_reply_enabled_runs_tts_and_emits_speaking_state()
    {
        var sink = new FakeSink();
        var h = new OrchestratorHarness(eventSink: sink);
        try
        {
            h.Orch.MarkReady();
            Assert.True(await h.Orch.SubmitTextTurnAsync("read this aloud", true));
            await h.Orch.WaitForTurnIdleAsync();

            Assert.Empty(h.Stt.Calls);
            Assert.Equal(
                ["Hello there.", "Next sentence."],
                h.Tts.Synthesized);
            Assert.Equal(
                ["Hello there.", "Next sentence."],
                h.Tts.SpokenTexts(h.Player.Enqueued));
            Assert.Contains(sink.States, state => state.State == UiState.Speaking);

            (_, string answer, TurnTimings timings, _, int turnCount, _) = Assert.Single(sink.TurnDone);
            Assert.Equal("Hello there. Next sentence.", answer);
            Assert.Null(timings.SttMs);
            Assert.NotNull(timings.TtsMs);
            Assert.Equal(1, turnCount);
        }
        finally
        {
            await h.Orch.CloseAsync();
        }
    }

    [Fact]
    public async Task Typed_turn_with_speak_reply_disabled_never_calls_tts_or_player()
    {
        var sink = new FakeSink();
        var h = new OrchestratorHarness(eventSink: sink);
        try
        {
            h.Orch.MarkReady();
            Assert.True(await h.Orch.SubmitTextTurnAsync("do not speak", false));
            await h.Orch.WaitForTurnIdleAsync();

            Assert.Empty(h.Tts.Synthesized);
            Assert.Empty(h.Player.Enqueued);
            Assert.False(h.Player.WaitStarted.Task.IsCompleted);
            Assert.DoesNotContain(sink.States, state => state.State == UiState.Speaking);
            (_, _, TurnTimings timings, _, _, _) = Assert.Single(sink.TurnDone);
            Assert.Null(timings.SttMs);
            Assert.Null(timings.TtsMs);
        }
        finally
        {
            await h.Orch.CloseAsync();
        }
    }

    [Fact]
    public async Task Typed_and_voice_turns_emit_context_usage_once_even_without_answer()
    {
        var sink = new FakeSink();
        var llm = new FakeLlm();
        var h = new OrchestratorHarness(llm: llm, eventSink: sink);
        try
        {
            h.Orch.MarkReady();
            ContextUsageInfo firstUsage = Usage(14_200);
            llm.LastContextUsage = firstUsage;
            Assert.True(await h.Orch.SubmitTextTurnAsync("first", false));
            await h.Orch.WaitForTurnIdleAsync();
            Assert.Single(sink.ContextUsages);
            Assert.Same(firstUsage, sink.ContextUsages[0]);

            llm.Deltas = [];
            ContextUsageInfo secondUsage = Usage(15_000);
            llm.LastContextUsage = secondUsage;
            Assert.True(await h.Orch.SubmitTextTurnAsync("second", false));
            await h.Orch.WaitForTurnIdleAsync();
            Assert.Equal(2, sink.ContextUsages.Count);
            Assert.Same(secondUsage, sink.ContextUsages[1]);
            Assert.Single(sink.TurnDone);

            llm.Deltas = ["Hello there."];
            llm.LastContextUsage = null;
            Assert.True(await h.Orch.SubmitTextTurnAsync("third", false));
            await h.Orch.WaitForTurnIdleAsync();
            Assert.Equal(2, sink.ContextUsages.Count);
            Assert.Equal(2, h.Orch.TurnCount);
        }
        finally
        {
            await h.Orch.CloseAsync();
        }

        var voiceSink = new FakeSink();
        var voiceLlm = new FakeLlm { LastContextUsage = Usage(16_000) };
        var voice = new OrchestratorHarness(llm: voiceLlm, eventSink: voiceSink);
        try
        {
            await voice.RunPttAsync(PttMode.Voice);
            Assert.Single(voiceSink.ContextUsages);
            Assert.Equal(16_000, voiceSink.ContextUsages[0]!.InputTokens);
        }
        finally
        {
            await voice.Orch.CloseAsync();
        }
    }

    [Fact]
    public async Task Cancelled_typed_turn_emits_partial_turn_done_and_no_context_usage()
    {
        var sink = new FakeSink();
        var llm = new PartialStallLlm { LastContextUsage = Usage(17_000) };
        var h = new OrchestratorHarness(llm: llm, eventSink: sink);
        try
        {
            h.Orch.MarkReady();
            Assert.True(await h.Orch.SubmitTextTurnAsync("cancel me", false));
            await llm.Yielded.Task.WaitAsync(TimeSpan.FromSeconds(2));

            await h.Orch.CancelCurrentTurnAsync();
            await h.Orch.WaitForTurnIdleAsync();

            Assert.Empty(sink.ContextUsages);
            (_, string answer, TurnTimings timings, _, int turnCount, _) =
                Assert.Single(sink.TurnDone);
            Assert.Equal("Partial", answer);
            Assert.Null(timings.SttMs);
            Assert.Null(timings.TtsMs);
            Assert.Equal(0, turnCount);
            Assert.Equal(0, h.Orch.TurnCount);
            Assert.Equal(CopilotState.Idle, h.Orch.State);
            Assert.Equal(UiState.Ready, sink.States[^1].State);
        }
        finally
        {
            await h.Orch.CloseAsync();
        }
    }

    [Fact]
    public async Task Typed_turn_failure_sets_error_state_and_next_submit_recovers()
    {
        var sink = new FakeSink();
        var llm = new FailOnceLlm();
        var h = new OrchestratorHarness(llm: llm, eventSink: sink);
        try
        {
            h.Orch.MarkReady();
            Assert.True(await h.Orch.SubmitTextTurnAsync("fail", false));
            await h.Orch.WaitForTurnIdleAsync();

            Assert.Equal(CopilotState.Idle, h.Orch.State);
            Assert.Equal(UiState.Error, h.Orch.Snapshot.State);
            UiErrorInfo? error = Assert.Single(sink.Errors);
            Assert.NotNull(error);
            Assert.Equal("turn_failed", error!.Code);
            Assert.Equal(0, h.Orch.TurnCount);

            Assert.True(await h.Orch.SubmitTextTurnAsync("recover", false));
            await h.Orch.WaitForTurnIdleAsync();
            Assert.Equal(CopilotState.Idle, h.Orch.State);
            Assert.Equal(UiState.Ready, h.Orch.Snapshot.State);
            Assert.Equal(2, llm.Requests.Count);
            Assert.Equal("Recovered.", Assert.Single(sink.TurnDone).Answer);
            Assert.Equal(1, h.Orch.TurnCount);
        }
        finally
        {
            await h.Orch.CloseAsync();
        }
    }

    [Fact]
    public async Task Typed_turn_notifies_compaction_idle_timer()
    {
        var cfg = new AppConfig();
        cfg.Profiles["poe2"].HandoffFile = "profiles/poe2_handoff.md";
        cfg.Llm.CompactIdleSeconds = 5;
        var h = new OrchestratorHarness(cfg: cfg, memory: new FakeMemory());
        try
        {
            h.Orch.MarkReady();
            Assert.True(await h.Orch.SubmitTextTurnAsync("one", false));
            await h.Orch.WaitForTurnIdleAsync();
            Assert.Equal(1, h.Orch.TurnCount);
            Assert.False(h.Orch.IdleCompactionArmed);

            Assert.True(await h.Orch.SubmitTextTurnAsync("two", false));
            await h.Orch.WaitForTurnIdleAsync();
            Assert.Equal(2, h.Orch.TurnCount);
            Assert.True(h.Orch.IdleCompactionArmed);
        }
        finally
        {
            await h.Orch.CloseAsync();
        }
    }

    [Fact]
    public async Task Typed_turn_can_trigger_auto_compaction_at_turn_limit()
    {
        var cfg = new AppConfig();
        cfg.Profiles["poe2"].HandoffFile = "profiles/poe2_handoff.md";
        cfg.Llm.CompactAtTurns = 2;
        cfg.Llm.CompactIdleSeconds = 0;
        var order = new List<string>();
        var llm = new CompactingFakeLlm(order);
        var memory = new FakeMemory();
        var h = new OrchestratorHarness(cfg: cfg, llm: llm, memory: memory);
        try
        {
            h.Orch.MarkReady();
            Assert.True(await h.Orch.SubmitTextTurnAsync("one", false));
            await h.Orch.WaitForTurnIdleAsync();
            Assert.Empty(llm.CompactCalls);

            Assert.True(await h.Orch.SubmitTextTurnAsync("two", false));
            await WaitUntilAsync(
                () => llm.CompactCalls.Count == 1 && !h.Orch.CompactionRunning,
                "typed turn limit auto-compaction did not run");
            Assert.Single(llm.CompactCalls);
            Assert.Single(memory.WriteCalls);
            Assert.Equal(0, h.Orch.TurnCount);
        }
        finally
        {
            await h.Orch.CloseAsync();
        }
    }

    [Fact]
    public async Task Stage_clipboard_image_reads_and_stages_with_snap_chime()
    {
        var sink = new FakeSink();
        var h = new OrchestratorHarness(eventSink: sink);
        try
        {
            CapturedImage image = TestItems.Shot(
                Encoding.UTF8.GetBytes("clipboard-image"),
                dhash: 7,
                width: 320,
                height: 200);
            h.Clipboard.Image = image;

            Assert.True(await h.Orch.StageClipboardImageAsync());

            Assert.Equal(1, h.Clipboard.ReadImageCalls);
            Assert.Same(h.Cfg.Screen, h.Clipboard.LastImageConfig);
            (IReadOnlyList<StagedItemInfo> images, IReadOnlyList<StagedItemInfo> clips) =
                h.Staging.ListItems();
            StagedItemInfo staged = Assert.Single(images);
            Assert.Equal("Screenshot 1", staged.Label);
            Assert.Contains("320x200", staged.Detail);
            Assert.Empty(clips);
            Assert.Equal(1, h.Staging.ImageCount);
            Assert.NotEmpty(sink.Stagings);
            Assert.Single(sink.Stagings[^1].Images);
            Assert.Contains("snap:1", h.Chimes.Cues);
        }
        finally
        {
            await h.Orch.CloseAsync();
        }
    }

    [Fact]
    public async Task Stage_clipboard_image_returns_false_for_null_image_and_errors()
    {
        var h = new OrchestratorHarness();
        try
        {
            Assert.False(await h.Orch.StageClipboardImageAsync());
            Assert.Equal(1, h.Clipboard.ReadImageCalls);
            Assert.Equal(0, h.Staging.ImageCount);
            Assert.Empty(h.Chimes.Cues);

            h.Clipboard.ImageError = new InvalidOperationException("clipboard denied");
            Assert.False(await h.Orch.StageClipboardImageAsync());
            Assert.Equal(2, h.Clipboard.ReadImageCalls);
            Assert.Equal(0, h.Staging.ImageCount);
            Assert.Empty(h.Chimes.Cues);
        }
        finally
        {
            await h.Orch.CloseAsync();
        }
    }

    [Fact]
    public async Task Stage_clipboard_image_returns_false_when_closed_and_propagates_cancellation()
    {
        var h = new OrchestratorHarness();
        h.Clipboard.Image = TestItems.Shot([1]);
        await h.Orch.CloseAsync();
        Assert.False(await h.Orch.StageClipboardImageAsync());
        Assert.Equal(0, h.Clipboard.ReadImageCalls);

        var h2 = new OrchestratorHarness();
        try
        {
            h2.Clipboard.Image = TestItems.Shot([1]);
            h2.Clipboard.ImageGate = new ManualResetEventSlim(false);
            using var cts = new CancellationTokenSource();
            cts.Cancel();
            await Assert.ThrowsAnyAsync<OperationCanceledException>(
                () => h2.Orch.StageClipboardImageAsync(cts.Token));
        }
        finally
        {
            h2.Clipboard.ImageGate?.Set();
            await h2.Orch.CloseAsync();
        }
    }

    private sealed class BargeInLlm : FakeLlm
    {
        public TaskCompletionSource<bool> SecondStarted { get; } =
            new(TaskCreationOptions.RunContinuationsAsynchronously);

        public TaskCompletionSource<bool> SecondGate { get; } =
            new(TaskCreationOptions.RunContinuationsAsynchronously);

        public override async IAsyncEnumerable<string> AskStreamAsync(
            CopilotRequest request,
            [EnumeratorCancellation] CancellationToken ct = default)
        {
            int count;
            lock (Requests)
            {
                Requests.Add(request);
                count = Requests.Count;
            }

            if (count == 1)
            {
                await Task.Yield();
                yield return "First answer.";
                yield break;
            }

            SecondStarted.TrySetResult(true);
            await SecondGate.Task.WaitAsync(ct).ConfigureAwait(false);
            yield return "Second answer.";
        }
    }

    private sealed class FailOnceLlm : FakeLlm
    {
        public override async IAsyncEnumerable<string> AskStreamAsync(
            CopilotRequest request,
            [EnumeratorCancellation] CancellationToken ct = default)
        {
            int count;
            lock (Requests)
            {
                Requests.Add(request);
                count = Requests.Count;
            }

            await Task.Yield();
            if (count == 1)
            {
                throw new InvalidOperationException("backend down");
            }

            yield return "Recovered.";
        }
    }

    private sealed class PartialStallLlm : FakeLlm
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
}
