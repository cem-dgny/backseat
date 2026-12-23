using System.Text;
using Backseat.Core.Contracts;
using Backseat.Core.Imaging;
using Backseat.Core.Orchestration;
using Microsoft.Extensions.Logging;
using Xunit;

namespace Backseat.Core.Tests.Orchestration;

public sealed class BatchDOrchestratorTests
{
    private sealed class FixedClock : IClock
    {
        public double MonotonicSeconds { get; set; } = 100.0;

        public double UnixSeconds { get; set; } = 12345.0;

        public DateTimeOffset UtcNow => DateTimeOffset.UnixEpoch.AddSeconds(UnixSeconds);
    }

    private sealed class ListLogger : ILogger
    {
        public List<(LogLevel Level, string Message)> Entries { get; } = [];

        public IDisposable? BeginScope<TState>(TState state)
            where TState : notnull => null;

        public bool IsEnabled(LogLevel logLevel) => true;

        public void Log<TState>(
            LogLevel logLevel,
            EventId eventId,
            TState state,
            Exception? exception,
            Func<TState, Exception?, string> formatter)
        {
            Entries.Add((logLevel, formatter(state, exception)));
        }
    }

    [Fact]
    public async Task Muted_voice_turn_skips_tts_but_keeps_chimes()
    {
        var cfg = new AppConfig();
        cfg.Audio.TtsMuted = true;
        var sink = new FakeSink();
        var h = new OrchestratorHarness(cfg: cfg, eventSink: sink);
        try
        {
            await h.RunPttAsync(PttMode.Voice, 0.0, 1.0);

            Assert.Empty(h.Tts.Synthesized);
            Assert.Empty(h.Player.Enqueued);
            Assert.DoesNotContain(sink.States, state => state.State == UiState.Speaking);
            Assert.Equal(1, h.Orch.TurnCount);
            Assert.Equal(CopilotState.Idle, h.Orch.State);
            Assert.Equal(UiState.Ready, sink.States[^1].State);
            Assert.Contains("ptt_voice_start", h.Chimes.Cues);
            Assert.Contains("ptt_stop", h.Chimes.Cues);
        }
        finally
        {
            await h.Orch.CloseAsync();
        }
    }

    [Fact]
    public async Task Muted_typed_turn_with_speak_reply_skips_tts()
    {
        var cfg = new AppConfig();
        cfg.Audio.TtsMuted = true;
        var sink = new FakeSink();
        var h = new OrchestratorHarness(cfg: cfg, eventSink: sink);
        try
        {
            h.Orch.MarkReady();
            Assert.True(await h.Orch.SubmitTextTurnAsync("say this", true));
            await h.Orch.WaitForTurnIdleAsync();

            Assert.Empty(h.Tts.Synthesized);
            Assert.Empty(h.Player.Enqueued);
            Assert.DoesNotContain(sink.States, state => state.State == UiState.Speaking);
            Assert.Equal("Hello there. Next sentence.", Assert.Single(sink.TurnDone).Answer);
            Assert.Equal(1, h.Orch.TurnCount);
            Assert.Equal(UiState.Ready, sink.States[^1].State);
        }
        finally
        {
            await h.Orch.CloseAsync();
        }
    }

    [Fact]
    public async Task Announcement_honors_tts_mute()
    {
        var cfg = new AppConfig();
        cfg.Audio.TtsMuted = true;
        var h = new OrchestratorHarness(cfg: cfg);
        try
        {
            await h.Orch.HandleActionAsync(
                new ActionEvent(HotkeyActionKind.SwitchProfile, 1.0));
            Assert.Equal("general", h.Cfg.ActiveProfileKey);
            Assert.Empty(h.Tts.Synthesized);
            Assert.Empty(h.Player.Enqueued);
            Assert.Contains("profile_switch", h.Chimes.Cues);
        }
        finally
        {
            await h.Orch.CloseAsync();
        }

        var unmuted = new OrchestratorHarness();
        try
        {
            await unmuted.Orch.HandleActionAsync(
                new ActionEvent(HotkeyActionKind.SwitchProfile, 1.0));
            Assert.Equal("general", unmuted.Cfg.ActiveProfileKey);
            Assert.Equal(
                ["Switched to General Gaming."],
                unmuted.Tts.Synthesized);
            Assert.Equal(
                ["Switched to General Gaming."],
                unmuted.Tts.SpokenTexts(unmuted.Player.Enqueued));
        }
        finally
        {
            await unmuted.Orch.CloseAsync();
        }
    }

    [Fact]
    public async Task Replay_rejects_invalid_states_text_and_cancellation_without_mutation()
    {
        var sink = new FakeSink();
        var h = new OrchestratorHarness(eventSink: sink);
        try
        {
            Assert.False(await h.Orch.ReplayTurnAudioAsync("hello"));
            Assert.Equal(UiState.Starting, h.Orch.Snapshot.State);
            Assert.Empty(h.Tts.Synthesized);

            h.Orch.MarkReady();
            Assert.False(await h.Orch.ReplayTurnAudioAsync(null!));
            Assert.False(await h.Orch.ReplayTurnAudioAsync("   "));
            Assert.False(await h.Orch.ReplayTurnAudioAsync("*** ... ---"));

            using var cts = new CancellationTokenSource();
            cts.Cancel();
            Assert.False(await h.Orch.ReplayTurnAudioAsync("hello", cts.Token));

            await h.Orch.HandlePttAsync(new PttEvent(PttMode.Voice, PttAction.Press, 1.0));
            Assert.Equal(CopilotState.Recording, h.Orch.State);
            Assert.False(await h.Orch.ReplayTurnAudioAsync("hello"));
            Assert.Equal(CopilotState.Recording, h.Orch.State);
            Assert.Equal(UiState.Listening, h.Orch.Snapshot.State);
            await h.Orch.HandleActionAsync(
                new ActionEvent(HotkeyActionKind.StopSpeaking, 1.5));

            Assert.Empty(h.Tts.Synthesized);
            Assert.Empty(h.Player.Enqueued);
            Assert.Empty(sink.TurnDone);
            Assert.Equal(0, h.Orch.TurnCount);
        }
        finally
        {
            await h.Orch.CloseAsync();
        }

        Assert.False(await h.Orch.ReplayTurnAudioAsync("hello"));
    }

    [Fact]
    public async Task Replay_rejects_while_processing_and_does_not_interrupt_turn()
    {
        var llm = new StallingLlm();
        var h = new OrchestratorHarness(llm: llm);
        try
        {
            h.Orch.MarkReady();
            Assert.True(await h.Orch.SubmitTextTurnAsync("first", false));
            await llm.Stalled.Task.WaitAsync(TimeSpan.FromSeconds(2));
            Assert.Equal(CopilotState.Processing, h.Orch.State);
            Assert.Equal(UiState.Thinking, h.Orch.Snapshot.State);

            Assert.False(await h.Orch.ReplayTurnAudioAsync("replay me"));
            Assert.Equal(CopilotState.Processing, h.Orch.State);
            Assert.Empty(h.Tts.Synthesized);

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
    public async Task Replay_speaks_cleaned_chunked_text_while_muted_without_turn_side_effects()
    {
        var cfg = new AppConfig();
        cfg.Audio.TtsMuted = true;
        cfg.Llm.CompactIdleSeconds = 5;
        cfg.Profiles["poe2"].HandoffFile = "profiles/poe2_handoff.md";
        var sink = new FakeSink();
        var memory = new FakeMemory();
        var h = new OrchestratorHarness(cfg: cfg, eventSink: sink, memory: memory);
        try
        {
            h.Orch.MarkReady();
            h.Orch.Context.Enqueue("[PENDING CONTEXT]");

            Assert.True(await h.Orch.ReplayTurnAudioAsync("  **Hello** there. Next `sentence`.\n"));
            await h.Orch.WaitForTurnIdleAsync();

            Assert.Equal(["Hello there.", "Next sentence."], h.Tts.Synthesized);
            Assert.Equal(
                ["Hello there.", "Next sentence."],
                h.Tts.SpokenTexts(h.Player.Enqueued));
            Assert.Equal(0, h.Orch.TurnCount);
            Assert.Equal(CopilotState.Idle, h.Orch.State);
            Assert.Equal(UiState.Ready, h.Orch.Snapshot.State);
            Assert.Null(h.Orch.ActiveTurnTask);
            Assert.Contains(
                sink.States,
                state => state.State == UiState.Speaking && state.Detail == "Replaying");
            Assert.All(
                sink.States.Where(state => state.State == UiState.Speaking),
                state => Assert.Equal("Replaying", state.Detail));
            Assert.Equal(UiState.Ready, sink.States[^1].State);

            Assert.Empty(((FakeLlm)h.Llm).Requests);
            Assert.Empty(sink.Transcripts);
            Assert.Empty(sink.Tokens);
            Assert.Empty(sink.TurnDone);
            Assert.Empty(sink.Errors);
            Assert.Empty(memory.Turns);
            Assert.Empty(memory.Ended);
            Assert.Empty(memory.Reconciles);
            Assert.Equal(["[PENDING CONTEXT]"], h.Orch.PendingContextUpdates);
            Assert.Equal(0, h.Staging.ImageCount);
            Assert.Equal(0, h.Staging.ClipCount);
            Assert.False(h.Orch.IdleCompactionArmed);
        }
        finally
        {
            await h.Orch.CloseAsync();
        }
    }

    [Fact]
    public async Task Replay_barges_in_on_speaking_turn_and_emits_partial_turn_done()
    {
        var sink = new FakeSink();
        var h = new OrchestratorHarness(eventSink: sink, blockPlayer: true);
        try
        {
            h.Orch.MarkReady();
            Assert.True(await h.Orch.SubmitTextTurnAsync("first", true));
            await h.Player.WaitStarted.Task.WaitAsync(TimeSpan.FromSeconds(2));
            Assert.Equal(CopilotState.Speaking, h.Orch.State);
            Task? firstTask = h.Orch.ActiveTurnTask;
            Assert.NotNull(firstTask);

            h.Player.Block = false;
            Assert.True(await h.Orch.ReplayTurnAudioAsync("Replay this."));
            await h.Orch.WaitForTurnIdleAsync();

            Assert.True(firstTask!.IsCompleted);
            Assert.True(h.Player.CancelCalls >= 1);
            Assert.Contains("Replay this.", h.Tts.Synthesized);
            Assert.Equal(0, h.Orch.TurnCount);
            Assert.Equal(CopilotState.Idle, h.Orch.State);
            Assert.Equal(UiState.Ready, h.Orch.Snapshot.State);
            Assert.Null(h.Orch.ActiveTurnTask);
            Assert.Single(sink.TurnDone);
            Assert.Contains(
                sink.States,
                state => state.State == UiState.Speaking && state.Detail == "Replaying");
        }
        finally
        {
            await h.Orch.CloseAsync();
        }
    }

    [Fact]
    public async Task Stop_speaking_cancels_replay_and_returns_ready()
    {
        var sink = new FakeSink();
        var h = new OrchestratorHarness(eventSink: sink, blockPlayer: true);
        try
        {
            h.Orch.MarkReady();
            Assert.True(await h.Orch.ReplayTurnAudioAsync("Hello there."));
            await h.Player.WaitStarted.Task.WaitAsync(TimeSpan.FromSeconds(2));
            Assert.Equal(CopilotState.Speaking, h.Orch.State);

            await h.Orch.StopSpeakingAsync();
            await h.Orch.WaitForTurnIdleAsync();

            Assert.Equal(CopilotState.Idle, h.Orch.State);
            Assert.Equal(UiState.Ready, h.Orch.Snapshot.State);
            Assert.Equal(UiState.Ready, sink.States[^1].State);
            Assert.Null(h.Orch.ActiveTurnTask);
            Assert.True(h.Player.CancelCalls >= 1);
            Assert.Equal(0, h.Orch.TurnCount);
        }
        finally
        {
            await h.Orch.CloseAsync();
        }
    }

    [Fact]
    public async Task Ptt_press_barges_in_on_replay_and_starts_recording()
    {
        var h = new OrchestratorHarness(blockPlayer: true);
        try
        {
            h.Orch.MarkReady();
            Assert.True(await h.Orch.ReplayTurnAudioAsync("Hello there."));
            await h.Player.WaitStarted.Task.WaitAsync(TimeSpan.FromSeconds(2));
            Assert.Equal(CopilotState.Speaking, h.Orch.State);

            await h.Orch.HandlePttAsync(
                new PttEvent(PttMode.Voice, PttAction.Press, 2.0));
            Assert.Equal(CopilotState.Recording, h.Orch.State);
            Assert.Equal(UiState.Listening, h.Orch.Snapshot.State);
            Assert.True(h.Player.CancelCalls >= 1);

            h.Player.Block = false;
            await h.Orch.HandlePttAsync(
                new PttEvent(PttMode.Voice, PttAction.Release, 3.0));
            await h.Orch.WaitForTurnIdleAsync();

            Assert.Equal(CopilotState.Idle, h.Orch.State);
            Assert.Equal(1, h.Orch.TurnCount);
            FakeLlm llm = Assert.IsType<FakeLlm>(h.Llm);
            Assert.Single(llm.Requests);
        }
        finally
        {
            await h.Orch.CloseAsync();
        }
    }

    [Fact]
    public async Task Replay_synthesis_and_playback_failures_do_not_strand_speaking()
    {
        var h = new OrchestratorHarness();
        try
        {
            h.Orch.MarkReady();
            h.Tts.Handler = _ => throw new InvalidOperationException("synth failed");
            Assert.True(await h.Orch.ReplayTurnAudioAsync("Hello there."));
            await h.Orch.WaitForTurnIdleAsync().WaitAsync(TimeSpan.FromSeconds(2));

            Assert.Equal(CopilotState.Idle, h.Orch.State);
            Assert.Equal(UiState.Ready, h.Orch.Snapshot.State);
            Assert.Null(h.Orch.ActiveTurnTask);
            Assert.Empty(h.Player.Enqueued);
        }
        finally
        {
            await h.Orch.CloseAsync();
        }

        var playback = new OrchestratorHarness();
        try
        {
            playback.Orch.MarkReady();
            playback.Player.WaitError = new IOException("device lost");
            Assert.True(await playback.Orch.ReplayTurnAudioAsync("Hello there."));
            await playback.Orch.WaitForTurnIdleAsync().WaitAsync(TimeSpan.FromSeconds(2));

            Assert.Equal(CopilotState.Idle, playback.Orch.State);
            Assert.Equal(UiState.Ready, playback.Orch.Snapshot.State);
            Assert.Null(playback.Orch.ActiveTurnTask);
        }
        finally
        {
            await playback.Orch.CloseAsync();
        }
    }

    [Fact]
    public async Task Replay_does_not_arm_idle_compaction_or_increment_turn_count()
    {
        var cfg = new AppConfig();
        cfg.Llm.CompactIdleSeconds = 5;
        cfg.Profiles["poe2"].HandoffFile = "profiles/poe2_handoff.md";
        var h = new OrchestratorHarness(cfg: cfg, memory: new FakeMemory());
        try
        {
            h.Orch.MarkReady();
            Assert.True(await h.Orch.ReplayTurnAudioAsync("First. Second."));
            await h.Orch.WaitForTurnIdleAsync();
            Assert.False(h.Orch.IdleCompactionArmed);
            Assert.Equal(0, h.Orch.TurnCount);

            Assert.True(await h.Orch.ReplayTurnAudioAsync("Third."));
            await h.Orch.WaitForTurnIdleAsync();
            Assert.Equal(0, h.Orch.TurnCount);
            Assert.False(h.Orch.IdleCompactionArmed);
        }
        finally
        {
            await h.Orch.CloseAsync();
        }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Replay_speaking_enqueue_is_atomic_with_barge_in_cancellation(bool pttPress)
    {
        using var synthEntered = new ManualResetEventSlim(false);
        using var synthRelease = new ManualResetEventSlim(false);
        using var synthReturned = new ManualResetEventSlim(false);
        var bargeTriggered = new TaskCompletionSource<Task>(
            TaskCreationOptions.RunContinuationsAsynchronously);
        var triggered = 0;
        int enqueuedAtStop = -1;
        int cancelCallsAtStop = 0;
        OrchestratorHarness? harness = null;
        var sink = new StateHookSink((state, _) =>
        {
            if (state != UiState.Speaking
                || !synthReturned.IsSet
                || Interlocked.Exchange(ref triggered, 1) != 0)
            {
                return;
            }

            OrchestratorHarness runner = harness
                ?? throw new InvalidOperationException("Harness was not initialized.");
            Task barge = pttPress
                ? runner.Orch.HandlePttAsync(new PttEvent(PttMode.Voice, PttAction.Press, 2.0))
                : runner.Orch.StopSpeakingAsync();
            enqueuedAtStop = runner.Player.Enqueued.Count;
            cancelCallsAtStop = runner.Player.CancelCalls;
            bargeTriggered.TrySetResult(barge);
        });
        harness = new OrchestratorHarness(eventSink: sink);
        try
        {
            harness.Tts.Handler = _ =>
            {
                synthEntered.Set();
                synthRelease.Wait(TimeSpan.FromSeconds(5));
                synthReturned.Set();
                return new SpeechPcm([0.25f], 24000);
            };

            harness.Orch.MarkReady();
            Assert.True(await harness.Orch.ReplayTurnAudioAsync("Hello there. Next sentence."));
            Assert.True(synthEntered.Wait(TimeSpan.FromSeconds(2)));

            synthRelease.Set();
            Task bargeTask = await bargeTriggered.Task.WaitAsync(TimeSpan.FromSeconds(2));
            await bargeTask.WaitAsync(TimeSpan.FromSeconds(2));

            Assert.True(cancelCallsAtStop >= 1);
            Assert.Equal(1, enqueuedAtStop);
            Assert.Equal(enqueuedAtStop, harness.Player.Enqueued.Count);
            if (pttPress)
            {
                Assert.Equal(CopilotState.Recording, harness.Orch.State);
                Assert.Equal(UiState.Listening, harness.Orch.Snapshot.State);
            }
            else
            {
                Assert.Equal(CopilotState.Idle, harness.Orch.State);
                Assert.Equal(UiState.Ready, harness.Orch.Snapshot.State);
            }
        }
        finally
        {
            synthRelease.Set();
            await harness.Orch.CloseAsync();
        }
    }

    [Fact]
    public async Task Stage_image_bytes_uses_importer_trims_label_and_emits_preview()
    {
        var clock = new FixedClock();
        var importer = new FakeImageImporter
        {
            Result = TestItems.Shot(
                Encoding.UTF8.GetBytes("dropped-bytes"),
                dhash: 9,
                width: 640,
                height: 480),
        };
        var sink = new FakeSink();
        var h = new OrchestratorHarness(
            eventSink: sink,
            clock: clock,
            imageImporter: importer);
        try
        {
            h.Orch.MarkReady();
            byte[] payload = [1, 2, 3, 4];

            Assert.True(await h.Orch.StageImageBytesAsync(payload, "image/png", "  My Photo  "));

            Assert.Equal(1, importer.Calls);
            (byte[] bytes, ScreenConfig config, double capturedAt) =
                Assert.Single(importer.Requests);
            Assert.Same(payload, bytes);
            Assert.Same(h.Cfg.Screen, config);
            Assert.Equal(12345.0, capturedAt);

            StagedItemInfo staged = Assert.Single(h.Orch.GetStagingState().Images);
            Assert.Equal("My Photo", staged.Label);
            Assert.Contains("640x480", staged.Detail);
            Assert.NotNull(staged.Preview);
            Assert.Equal("image/jpeg", staged.Preview!.Mime);
            Assert.Equal(640, staged.Preview.Width);
            Assert.Equal(480, staged.Preview.Height);
            Assert.Equal("dropped-bytes", Encoding.UTF8.GetString(staged.Preview.Data));
            Assert.Contains("snap:1", h.Chimes.Cues);
            Assert.NotEmpty(sink.Stagings);
            Assert.Equal("My Photo", Assert.Single(sink.Stagings[^1].Images).Label);
        }
        finally
        {
            await h.Orch.CloseAsync();
        }
    }

    [Fact]
    public async Task Stage_image_bytes_truncates_labels_and_falls_back_to_screenshot_numbers()
    {
        var importer = new FakeImageImporter
        {
            Result = TestItems.Shot([9], width: 100, height: 80),
        };
        var h = new OrchestratorHarness(imageImporter: importer);
        try
        {
            h.Orch.MarkReady();
            string longLabel = new('x', 80);
            Assert.True(await h.Orch.StageImageBytesAsync([1], "image/png", longLabel));
            Assert.True(await h.Orch.StageImageBytesAsync([2], "image/png", null));
            Assert.True(await h.Orch.StageImageBytesAsync([3], "image/png", "   "));

            IReadOnlyList<StagedItemInfo> images = h.Orch.GetStagingState().Images;
            Assert.Equal(3, images.Count);
            Assert.Equal(new string('x', 60), images[0].Label);
            Assert.Equal("Screenshot 2", images[1].Label);
            Assert.Equal("Screenshot 3", images[2].Label);
        }
        finally
        {
            await h.Orch.CloseAsync();
        }
    }

    [Fact]
    public async Task Stage_image_bytes_rejects_invalid_input_and_missing_importer()
    {
        var importer = new FakeImageImporter { Result = TestItems.Shot([1]) };
        var logger = new ListLogger();
        var h = new OrchestratorHarness(imageImporter: importer, logger: logger);
        try
        {
            h.Orch.MarkReady();
            Assert.False(await h.Orch.StageImageBytesAsync([], "image/png", null));
            Assert.False(await h.Orch.StageImageBytesAsync(null!, "image/png", null));
            Assert.False(await h.Orch.StageImageBytesAsync(
                new byte[ImageImportLimits.MaxStageImageBytes + 1],
                "image/png",
                null));

            using var cts = new CancellationTokenSource();
            cts.Cancel();
            Assert.False(await h.Orch.StageImageBytesAsync([1], "image/png", null, cts.Token));
            Assert.Equal(0, importer.Calls);
            Assert.Equal(0, h.Staging.ImageCount);
            Assert.Empty(h.Chimes.Cues);
        }
        finally
        {
            await h.Orch.CloseAsync();
        }

        var missingLogger = new ListLogger();
        var missing = new OrchestratorHarness(logger: missingLogger);
        try
        {
            missing.Orch.MarkReady();
            Assert.False(await missing.Orch.StageImageBytesAsync([1], "image/png", "label"));
            Assert.Contains(
                missingLogger.Entries,
                entry => entry.Level == LogLevel.Warning
                    && entry.Message.Contains("Image import is not configured", StringComparison.Ordinal));
        }
        finally
        {
            await missing.Orch.CloseAsync();
        }
    }

    [Fact]
    public async Task Stage_image_bytes_handles_import_failure_null_result_and_cancellation()
    {
        var logger = new ListLogger();
        var importer = new FakeImageImporter();
        var h = new OrchestratorHarness(imageImporter: importer, logger: logger);
        try
        {
            h.Orch.MarkReady();
            importer.Error = new InvalidOperationException("decode failed");
            Assert.False(await h.Orch.StageImageBytesAsync([1], "image/png", "bad"));
            Assert.Contains(logger.Entries, entry => entry.Level == LogLevel.Error);
            Assert.Equal(0, h.Staging.ImageCount);
            Assert.Empty(h.Chimes.Cues);

            importer.Error = null;
            importer.Result = null;
            Assert.False(await h.Orch.StageImageBytesAsync([1], "image/png", "empty"));
            Assert.Equal(0, h.Staging.ImageCount);
            Assert.Empty(h.Chimes.Cues);

            importer.Result = TestItems.Shot([2]);
            importer.Gate = new ManualResetEventSlim(false);
            using var cts = new CancellationTokenSource();
            Task<bool> pending = h.Orch.StageImageBytesAsync(
                [1],
                "image/png",
                "slow",
                cts.Token);
            await Task.Run(() => importer.GateEntered.Wait(5000))
                .WaitAsync(TimeSpan.FromSeconds(2));
            cts.Cancel();
            await Assert.ThrowsAnyAsync<OperationCanceledException>(() => pending);
            Assert.Equal(0, h.Staging.ImageCount);
            Assert.Empty(h.Chimes.Cues);
        }
        finally
        {
            importer.Gate?.Set();
            await h.Orch.CloseAsync();
        }

        var closedImporter = new FakeImageImporter { Result = TestItems.Shot([3]) };
        var closed = new OrchestratorHarness(imageImporter: closedImporter);
        await closed.Orch.CloseAsync();
        Assert.False(await closed.Orch.StageImageBytesAsync([1], "image/png", "late"));
        Assert.Equal(0, closedImporter.Calls);
    }

    [Fact]
    public async Task Build_attachments_includes_bounded_image_previews_and_clipboard_null_preview()
    {
        var sink = new FakeSink();
        var h = new OrchestratorHarness(eventSink: sink);
        try
        {
            h.Orch.MarkReady();
            h.Clipboard.Image = TestItems.Shot(
                Encoding.UTF8.GetBytes("small-image"),
                dhash: 3,
                width: 200,
                height: 100);
            Assert.True(await h.Orch.StageClipboardImageAsync());
            Assert.Equal(1, h.Orch.StageClipboardText("RARE BOOTS\n+30% movement speed"));
            Assert.True(await h.Orch.SubmitTextTurnAsync("describe", false));
            await h.Orch.WaitForTurnIdleAsync();

            IReadOnlyList<AttachmentSummary> attachments =
                Assert.Single(sink.Transcripts).Attachments;
            Assert.Equal(2, attachments.Count);
            Assert.Equal("image", attachments[0].Kind);
            ImagePreview preview = Assert.IsType<ImagePreview>(attachments[0].Preview);
            Assert.Equal("image/jpeg", preview.Mime);
            Assert.Equal(200, preview.Width);
            Assert.Equal(100, preview.Height);
            Assert.Equal(
                "small-image",
                Encoding.UTF8.GetString(preview.Data));
            Assert.Equal("clipboard", attachments[1].Kind);
            Assert.Null(attachments[1].Preview);
        }
        finally
        {
            await h.Orch.CloseAsync();
        }

        var largeSink = new FakeSink();
        var large = new OrchestratorHarness(eventSink: largeSink);
        try
        {
            large.Orch.MarkReady();
            large.Clipboard.Image = TestItems.Shot(
                new byte[ImageImportLimits.MaxPreviewBytes + 1],
                dhash: 4,
                width: 400,
                height: 300);
            Assert.True(await large.Orch.StageClipboardImageAsync());
            Assert.Null(Assert.Single(large.Orch.GetStagingState().Images).Preview);
            Assert.True(await large.Orch.SubmitTextTurnAsync("describe", false));
            await large.Orch.WaitForTurnIdleAsync();

            AttachmentSummary attachment =
                Assert.Single(Assert.Single(largeSink.Transcripts).Attachments);
            Assert.Equal("image", attachment.Kind);
            Assert.Null(attachment.Preview);
        }
        finally
        {
            await large.Orch.CloseAsync();
        }
    }

    private sealed class StateHookSink : IUiEventSink
    {
        private readonly FakeSink _inner = new();
        private readonly Action<UiState, string> _onState;

        public StateHookSink(Action<UiState, string> onState)
        {
            _onState = onState;
        }

        public void EmitState(
            UiState state,
            PttMode? mode = null,
            string detail = "",
            double? startedAt = null)
        {
            _inner.EmitState(state, mode, detail, startedAt);
            _onState(state, detail);
        }

        public void EmitMicLevel(double level, double elapsedSeconds) =>
            _inner.EmitMicLevel(level, elapsedSeconds);

        public void EmitTranscript(
            string turnId,
            string text,
            PttMode mode,
            IReadOnlyList<AttachmentSummary> attachments) =>
            _inner.EmitTranscript(turnId, text, mode, attachments);

        public void EmitToolStep(string turnId, string label, bool done) =>
            _inner.EmitToolStep(turnId, label, done);

        public void EmitToken(string turnId, string text) =>
            _inner.EmitToken(turnId, text);

        public void EmitTurnDone(
            string turnId,
            string answer,
            TurnTimings timings,
            string model,
            int turnCount,
            int maxTurns) =>
            _inner.EmitTurnDone(turnId, answer, timings, model, turnCount, maxTurns);

        public void EmitStaging(StagingState staging) => _inner.EmitStaging(staging);

        public void EmitClientLog(ClientLogState state) => _inner.EmitClientLog(state);

        public void EmitGearUpdated(IReadOnlyList<GearSlotInfo> slots, string? savedSlot = null) =>
            _inner.EmitGearUpdated(slots, savedSlot);

        public void EmitProfileChanged(
            string activeKey,
            IReadOnlyList<ProfileSummary> profiles,
            int turnCount,
            int maxTurns) =>
            _inner.EmitProfileChanged(activeKey, profiles, turnCount, maxTurns);

        public void EmitEngine(EngineStatus engine) => _inner.EmitEngine(engine);

        public void EmitError(UiErrorInfo? error) => _inner.EmitError(error);

        public void EmitSessionReset(int turnCount, int maxTurns) =>
            _inner.EmitSessionReset(turnCount, maxTurns);

        public void EmitMemoryUpdated(
            MemoryView memory,
            IReadOnlyList<MemoryChangeInfo> changes,
            string? turnId = null,
            bool handoffProvided = false,
            HandoffInfo? handoff = null) =>
            _inner.EmitMemoryUpdated(memory, changes, turnId, handoffProvided, handoff);

        public void EmitCompaction(
            CompactionState state,
            HandoffInfo? handoff = null,
            int? turnCount = null,
            int? maxTurns = null,
            CompactionMarker? marker = null) =>
            _inner.EmitCompaction(state, handoff, turnCount, maxTurns, marker);
    }
}
