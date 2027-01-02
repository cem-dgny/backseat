using Backseat.Core.Contracts;
using Backseat.Core.Orchestration;
using Xunit;

namespace Backseat.Core.Tests.Orchestration;

public sealed class CopilotOrchestratorTapTests
{
    private static float[] Frame(float amplitude)
    {
        var frame = new float[480];
        if (amplitude != 0.0f)
        {
            Array.Fill(frame, amplitude);
        }

        return frame;
    }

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

    private sealed class FrameSentinel
    {
        private readonly TaskCompletionSource<bool> _processed =
            new(TaskCreationOptions.RunContinuationsAsynchronously);

        public Task Processed => _processed.Task;

        public void OnFrame(ReadOnlySpan<float> frame) => _processed.TrySetResult(true);
    }

    private static async Task RaiseFrameAndWaitAsync(FakeRecorder recorder, float[] frame)
    {
        var sentinel = new FrameSentinel();
        recorder.FrameCaptured += sentinel.OnFrame;
        try
        {
            recorder.RaiseFrame(frame);
            await sentinel.Processed.WaitAsync(TimeSpan.FromSeconds(3));
        }
        finally
        {
            recorder.FrameCaptured -= sentinel.OnFrame;
        }
    }

    private static AppConfig TapConfig(Action<AudioConfig>? configure = null)
    {
        var cfg = new AppConfig();
        cfg.Audio.RecordingMode = "tap_silence";
        configure?.Invoke(cfg.Audio);
        return cfg;
    }

    [Fact]
    public async Task Tap_press_normalizes_mode_shows_tap_detail_and_ignores_release()
    {
        var cfg = TapConfig();
        cfg.Audio.RecordingMode = " TAP_SILENCE ";
        var sink = new FakeSink();
        var h = new OrchestratorHarness(cfg: cfg, eventSink: sink);
        try
        {
            await h.Orch.HandlePttAsync(new PttEvent(PttMode.Vision, PttAction.Press, 10.0));

            Assert.Equal(CopilotState.Recording, h.Orch.State);
            Assert.Equal(PttMode.Vision, h.Orch.ActiveMode);
            Assert.Equal(1, h.Recorder.Begins);
            Assert.Equal(0, h.Recorder.Ends);
            Assert.Equal(UiState.Listening, h.Orch.Snapshot.State);
            (UiState state, PttMode? mode, string detail, _) = sink.States[^1];
            Assert.Equal(UiState.Listening, state);
            Assert.Equal(PttMode.Vision, mode);
            Assert.Equal("Pause to send or tap to finish", detail);

            int stateCount = sink.States.Count;
            await h.Orch.HandlePttAsync(new PttEvent(PttMode.Vision, PttAction.Release, 10.2));

            Assert.Equal(CopilotState.Recording, h.Orch.State);
            Assert.Equal(0, h.Recorder.Ends);
            Assert.Equal(stateCount, sink.States.Count);
            Assert.Empty(h.Stt.Calls);
            Assert.Empty(((FakeLlm)h.Llm).Requests);
        }
        finally
        {
            await h.Orch.CloseAsync();
        }
    }

    [Fact]
    public async Task Unknown_recording_mode_falls_back_to_hold()
    {
        var cfg = new AppConfig();
        cfg.Audio.RecordingMode = "bogus-mode";
        var sink = new FakeSink();
        var h = new OrchestratorHarness(cfg: cfg, eventSink: sink);
        try
        {
            await h.Orch.HandlePttAsync(new PttEvent(PttMode.Vision, PttAction.Press, 0.0));
            Assert.Equal("Hold vision PTT", sink.States[^1].Detail);

            await h.Orch.HandlePttAsync(new PttEvent(PttMode.Vision, PttAction.Release, 1.0));
            await h.Orch.WaitForTurnIdleAsync();

            Assert.Equal(1, h.Recorder.Ends);
            Assert.Single(((FakeLlm)h.Llm).Requests);
            Assert.Equal(1, h.Orch.TurnCount);
        }
        finally
        {
            await h.Orch.CloseAsync();
        }
    }

    [Theory]
    [InlineData(PttMode.Vision, PttMode.Clipboard)]
    [InlineData(PttMode.Clipboard, PttMode.Voice)]
    [InlineData(PttMode.Voice, PttMode.Vision)]
    public async Task Tap_second_press_of_any_hotkey_finalizes_original_mode(
        PttMode activeMode,
        PttMode secondPressMode)
    {
        var cfg = TapConfig();
        var sink = new FakeSink();
        var h = new OrchestratorHarness(cfg: cfg, clipboard: TestItems.Item("Item A"), eventSink: sink);
        try
        {
            await h.Orch.HandlePttAsync(new PttEvent(activeMode, PttAction.Press, 0.0));
            await h.Orch.HandlePttAsync(new PttEvent(activeMode, PttAction.Release, 0.2));

            Assert.Equal(CopilotState.Recording, h.Orch.State);
            Assert.Equal(1, h.Recorder.Begins);
            Assert.Equal(0, h.Recorder.Ends);

            await h.Orch.HandlePttAsync(new PttEvent(secondPressMode, PttAction.Press, 1.0));
            await WaitUntilAsync(
                () => h.Orch.TurnCount == 1 && h.Orch.State == CopilotState.Idle,
                "tap second press did not finish the turn");

            Assert.Equal(1, h.Recorder.Begins);
            Assert.Equal(1, h.Recorder.Ends);
            Assert.Single(h.Stt.Calls);
            Assert.Equal(h.Recorder.Audio, h.Stt.Calls[0].Audio);
            CopilotRequest request = Assert.Single(((FakeLlm)h.Llm).Requests);
            Assert.Equal(activeMode, request.Mode);
            Assert.Equal("what is this?", request.Transcript);
            Assert.Equal(activeMode == PttMode.Vision ? 1 : 0, h.Screen.Calls.Count);
            Assert.Equal(activeMode == PttMode.Clipboard ? 1 : 0, h.Clipboard.ReadCalls);
            Assert.Contains(
                sink.States,
                state => state.State == UiState.Thinking
                    && state.Mode == activeMode
                    && state.Detail == "Transcribing audio");
            Assert.Single(sink.TurnDone);
        }
        finally
        {
            await h.Orch.CloseAsync();
        }
    }

    [Fact]
    public async Task Tap_second_press_respects_min_hold_guard()
    {
        var cfg = TapConfig();
        var sink = new FakeSink();
        var h = new OrchestratorHarness(cfg: cfg, eventSink: sink);
        try
        {
            await h.Orch.HandlePttAsync(new PttEvent(PttMode.Vision, PttAction.Press, 0.0));
            await h.Orch.HandlePttAsync(new PttEvent(PttMode.Vision, PttAction.Release, 0.05));
            await h.Orch.HandlePttAsync(new PttEvent(PttMode.Vision, PttAction.Press, 0.2));

            Assert.Equal(CopilotState.Idle, h.Orch.State);
            Assert.Null(h.Orch.ActiveMode);
            Assert.Equal(1, h.Recorder.Begins);
            Assert.Equal(1, h.Recorder.Ends);
            Assert.Empty(h.Stt.Calls);
            Assert.Empty(((FakeLlm)h.Llm).Requests);
            Assert.Equal(UiState.Ready, sink.States[^1].State);
            Assert.DoesNotContain(sink.States, state => state.State == UiState.Thinking);
            Assert.Equal(0, h.Orch.TurnCount);
        }
        finally
        {
            await h.Orch.CloseAsync();
        }
    }

    [Fact]
    public async Task Tap_no_speech_timeout_stops_with_chime_detail_and_no_stt_or_llm()
    {
        var cfg = TapConfig(audio => audio.NoSpeechTimeoutMs = 1000);
        var sink = new FakeSink();
        var h = new OrchestratorHarness(cfg: cfg, eventSink: sink);
        try
        {
            await h.Orch.HandlePttAsync(new PttEvent(PttMode.Vision, PttAction.Press, 0.0));

            float[] silence = Frame(0.0f);
            for (int i = 0; i < 33; i++)
            {
                h.Recorder.RaiseFrame(silence);
            }

            Assert.Equal(CopilotState.Recording, h.Orch.State);
            Assert.Equal(0, h.Recorder.Ends);

            h.Recorder.RaiseFrame(silence);
            await WaitUntilAsync(
                () => h.Orch.State == CopilotState.Idle && h.Recorder.Ends == 1,
                "no-speech timeout did not stop the recording");

            Assert.Null(h.Orch.ActiveMode);
            Assert.Equal(UiState.Ready, h.Orch.Snapshot.State);
            Assert.Equal(UiState.Ready, sink.States[^1].State);
            Assert.Null(sink.States[^1].Mode);
            Assert.Equal("No speech detected", sink.States[^1].Detail);
            Assert.Equal(["ptt_vision_start", "ptt_stop"], h.Chimes.Cues);
            Assert.Empty(h.Stt.Calls);
            Assert.Empty(((FakeLlm)h.Llm).Requests);
            Assert.Empty(sink.TurnDone);
            Assert.Equal(0, h.Orch.TurnCount);

            await RaiseFrameAndWaitAsync(h.Recorder, silence);
            Assert.Equal(1, h.Recorder.Ends);
            Assert.Equal(0, h.Orch.TurnCount);
            Assert.Empty(((FakeLlm)h.Llm).Requests);
        }
        finally
        {
            await h.Orch.CloseAsync();
        }
    }

    [Fact]
    public async Task Tap_auto_stop_finalizes_audio_and_submits_turn()
    {
        var cfg = TapConfig();
        var sink = new FakeSink();
        var h = new OrchestratorHarness(cfg: cfg, eventSink: sink);
        try
        {
            await h.Orch.HandlePttAsync(new PttEvent(PttMode.Vision, PttAction.Press, 0.0));

            float[] speech = Frame(0.05f);
            for (int i = 0; i < 9; i++)
            {
                h.Recorder.RaiseFrame(speech);
            }

            float[] silence = Frame(0.0f);
            for (int i = 0; i < 29; i++)
            {
                h.Recorder.RaiseFrame(silence);
            }

            Assert.Equal(CopilotState.Recording, h.Orch.State);
            Assert.Equal(0, h.Recorder.Ends);

            h.Recorder.RaiseFrame(silence);
            await WaitUntilAsync(
                () => h.Orch.TurnCount == 1 && h.Orch.State == CopilotState.Idle,
                "auto-stop did not submit the turn");

            Assert.Equal(1, h.Recorder.Ends);
            Assert.Single(h.Stt.Calls);
            Assert.Equal(h.Recorder.Audio, h.Stt.Calls[0].Audio);
            Assert.Single(h.Screen.Calls);
            CopilotRequest request = Assert.Single(((FakeLlm)h.Llm).Requests);
            Assert.Equal(PttMode.Vision, request.Mode);
            Assert.Equal("what is this?", request.Transcript);
            Assert.Single(sink.TurnDone);
            Assert.Contains("ptt_vision_start", h.Chimes.Cues);
            Assert.Contains("ptt_stop", h.Chimes.Cues);

            await h.Orch.HandlePttAsync(new PttEvent(PttMode.Vision, PttAction.Release, 5.0));
            await RaiseFrameAndWaitAsync(h.Recorder, silence);
            Assert.Equal(1, h.Orch.TurnCount);
            Assert.Equal(1, h.Recorder.Ends);
        }
        finally
        {
            await h.Orch.CloseAsync();
        }
    }

    [Fact]
    public async Task Tap_max_duration_finalizes_and_submits_recorded_audio()
    {
        var cfg = TapConfig(audio => audio.MaxRecordS = 1);
        var h = new OrchestratorHarness(cfg: cfg);
        try
        {
            await h.Orch.HandlePttAsync(new PttEvent(PttMode.Voice, PttAction.Press, 0.0));

            float[] speech = Frame(0.05f);
            for (int i = 0; i < 34; i++)
            {
                h.Recorder.RaiseFrame(speech);
            }

            await WaitUntilAsync(
                () => h.Orch.TurnCount == 1 && h.Orch.State == CopilotState.Idle,
                "max-duration stop did not submit the turn");

            Assert.Equal(1, h.Recorder.Ends);
            Assert.Equal(1, h.Recorder.Begins);
            Assert.Single(h.Stt.Calls);
            Assert.Equal(h.Recorder.Audio, h.Stt.Calls[0].Audio);
            Assert.Empty(h.Screen.Calls);
            Assert.Equal(0, h.Clipboard.ReadCalls);
            CopilotRequest request = Assert.Single(((FakeLlm)h.Llm).Requests);
            Assert.Equal(PttMode.Voice, request.Mode);
            Assert.Equal("what is this?", request.Transcript);
        }
        finally
        {
            await h.Orch.CloseAsync();
        }
    }

    [Fact]
    public async Task Tap_stop_speaking_cancels_recording_and_invalidates_detector()
    {
        var cfg = TapConfig();
        var sink = new FakeSink();
        var h = new OrchestratorHarness(cfg: cfg, eventSink: sink);
        try
        {
            await h.Orch.HandlePttAsync(new PttEvent(PttMode.Vision, PttAction.Press, 0.0));
            float[] speech = Frame(0.05f);
            for (int i = 0; i < 9; i++)
            {
                h.Recorder.RaiseFrame(speech);
            }

            Assert.Equal(CopilotState.Recording, h.Orch.State);
            await h.Orch.HandleActionAsync(new ActionEvent(HotkeyActionKind.StopSpeaking, 1.0));

            Assert.Equal(CopilotState.Idle, h.Orch.State);
            Assert.Null(h.Orch.ActiveMode);
            Assert.Equal(1, h.Recorder.Ends);
            Assert.Equal(UiState.Ready, h.Orch.Snapshot.State);
            Assert.Equal(UiState.Ready, sink.States[^1].State);
            Assert.Empty(h.Stt.Calls);
            Assert.Empty(((FakeLlm)h.Llm).Requests);
            Assert.Empty(sink.TurnDone);

            float[] silence = Frame(0.0f);
            for (int i = 0; i < 34; i++)
            {
                h.Recorder.RaiseFrame(silence);
            }

            await RaiseFrameAndWaitAsync(h.Recorder, silence);
            Assert.Equal(CopilotState.Idle, h.Orch.State);
            Assert.Equal(1, h.Recorder.Ends);
            Assert.Empty(h.Stt.Calls);
            Assert.Empty(((FakeLlm)h.Llm).Requests);
            Assert.Equal(0, h.Orch.TurnCount);
        }
        finally
        {
            await h.Orch.CloseAsync();
        }
    }

    [Fact]
    public async Task Tap_hot_reload_mode_applies_to_next_take_only()
    {
        var cfg = TapConfig();
        var sink = new FakeSink();
        var h = new OrchestratorHarness(cfg: cfg, eventSink: sink);
        try
        {
            await h.Orch.HandlePttAsync(new PttEvent(PttMode.Vision, PttAction.Press, 0.0));
            Assert.Equal("Pause to send or tap to finish", sink.States[^1].Detail);

            cfg.Audio.RecordingMode = "hold";
            await h.Orch.HandlePttAsync(new PttEvent(PttMode.Vision, PttAction.Release, 0.2));
            Assert.Equal(CopilotState.Recording, h.Orch.State);
            Assert.Equal(0, h.Recorder.Ends);

            await h.Orch.HandlePttAsync(new PttEvent(PttMode.Vision, PttAction.Press, 1.0));
            await WaitUntilAsync(
                () => h.Orch.TurnCount == 1 && h.Orch.State == CopilotState.Idle,
                "mid-take mode change changed the active take");

            await h.Orch.HandlePttAsync(new PttEvent(PttMode.Vision, PttAction.Press, 2.0));
            Assert.Equal("Hold vision PTT", sink.States[^1].Detail);
            await h.Orch.HandlePttAsync(new PttEvent(PttMode.Vision, PttAction.Release, 3.0));
            await WaitUntilAsync(
                () => h.Orch.TurnCount == 2 && h.Orch.State == CopilotState.Idle,
                "hold mode next take did not submit on release");

            Assert.Equal(2, h.Recorder.Begins);
            Assert.Equal(2, h.Recorder.Ends);
            Assert.Equal(2, ((FakeLlm)h.Llm).Requests.Count);
            Assert.Equal(2, h.Stt.Calls.Count);
        }
        finally
        {
            await h.Orch.CloseAsync();
        }
    }

    [Fact]
    public async Task Tap_hot_reload_silence_options_apply_to_next_take_only()
    {
        var cfg = TapConfig(audio =>
        {
            audio.SilenceStopMs = 900;
            audio.MinSpeechMs = 250;
        });
        var h = new OrchestratorHarness(cfg: cfg);
        try
        {
            await h.Orch.HandlePttAsync(new PttEvent(PttMode.Vision, PttAction.Press, 0.0));
            cfg.Audio.SilenceStopMs = 300;
            cfg.Audio.MinSpeechMs = 90;

            float[] speech = Frame(0.05f);
            float[] silence = Frame(0.0f);
            for (int i = 0; i < 9; i++)
            {
                h.Recorder.RaiseFrame(speech);
            }

            for (int i = 0; i < 10; i++)
            {
                h.Recorder.RaiseFrame(silence);
            }

            Assert.Equal(CopilotState.Recording, h.Orch.State);
            Assert.Equal(0, h.Recorder.Ends);
            Assert.Equal(0, h.Orch.TurnCount);

            await h.Orch.HandlePttAsync(new PttEvent(PttMode.Vision, PttAction.Press, 1.0));
            await WaitUntilAsync(
                () => h.Orch.TurnCount == 1 && h.Orch.State == CopilotState.Idle,
                "second press after mid-take hot reload did not submit");

            await h.Orch.HandlePttAsync(new PttEvent(PttMode.Vision, PttAction.Press, 2.0));
            for (int i = 0; i < 3; i++)
            {
                h.Recorder.RaiseFrame(speech);
            }

            for (int i = 0; i < 10; i++)
            {
                h.Recorder.RaiseFrame(silence);
            }

            await WaitUntilAsync(
                () => h.Orch.TurnCount == 2 && h.Orch.State == CopilotState.Idle,
                "next tap take did not use reloaded silence options");

            Assert.Equal(2, h.Stt.Calls.Count);
            Assert.Equal(2, ((FakeLlm)h.Llm).Requests.Count);
            Assert.Equal(2, h.Recorder.Ends);
        }
        finally
        {
            await h.Orch.CloseAsync();
        }
    }

    [Fact]
    public async Task Tap_frame_handler_ignores_empty_frames_and_hold_mode_frames()
    {
        var cfg = TapConfig();
        var h = new OrchestratorHarness(cfg: cfg);
        try
        {
            await h.Orch.HandlePttAsync(new PttEvent(PttMode.Vision, PttAction.Press, 0.0));
            h.Recorder.RaiseFrame(ReadOnlySpan<float>.Empty);
            Assert.Equal(CopilotState.Recording, h.Orch.State);
        }
        finally
        {
            await h.Orch.CloseAsync();
        }

        var holdCfg = new AppConfig();
        var hold = new OrchestratorHarness(cfg: holdCfg);
        try
        {
            await hold.Orch.HandlePttAsync(new PttEvent(PttMode.Voice, PttAction.Press, 0.0));
            float[] speech = Frame(0.05f);
            for (int i = 0; i < 500; i++)
            {
                hold.Recorder.RaiseFrame(speech);
            }

            Assert.Equal(CopilotState.Recording, hold.Orch.State);
            Assert.Equal(0, hold.Recorder.Ends);
        }
        finally
        {
            await hold.Orch.CloseAsync();
        }
    }

    [Fact]
    public async Task Tap_no_frames_wall_clock_no_speech_timeout_stops_and_returns_ready()
    {
        var cfg = TapConfig(audio => audio.NoSpeechTimeoutMs = 1000);
        var sink = new FakeSink();
        var h = new OrchestratorHarness(cfg: cfg, eventSink: sink);
        try
        {
            await h.Orch.HandlePttAsync(new PttEvent(PttMode.Vision, PttAction.Press, 0.0));
            Assert.Equal(CopilotState.Recording, h.Orch.State);
            Assert.Equal(1, h.Recorder.Begins);
            Assert.Equal(0, h.Recorder.Ends);

            await WaitUntilAsync(
                () => h.Orch.State == CopilotState.Idle && h.Recorder.Ends == 1,
                "wall-clock no-speech timeout did not stop the recording");

            Assert.Null(h.Orch.ActiveMode);
            Assert.Equal(UiState.Ready, h.Orch.Snapshot.State);
            Assert.Equal(UiState.Ready, sink.States[^1].State);
            Assert.Null(sink.States[^1].Mode);
            Assert.Equal("No speech detected", sink.States[^1].Detail);
            Assert.Equal(["ptt_vision_start", "ptt_stop"], h.Chimes.Cues);
            Assert.Empty(h.Stt.Calls);
            Assert.Empty(((FakeLlm)h.Llm).Requests);
            Assert.Equal(0, h.Orch.TurnCount);
        }
        finally
        {
            await h.Orch.CloseAsync();
        }
    }

    [Fact]
    public async Task Tap_no_frames_wall_clock_max_duration_finalizes_turn()
    {
        var cfg = TapConfig(audio =>
        {
            audio.MaxRecordS = 1;
            audio.NoSpeechTimeoutMs = 30000;
        });
        var h = new OrchestratorHarness(cfg: cfg);
        try
        {
            await h.Orch.HandlePttAsync(new PttEvent(PttMode.Voice, PttAction.Press, 0.0));

            await WaitUntilAsync(
                () => h.Orch.TurnCount == 1 && h.Orch.State == CopilotState.Idle,
                "wall-clock max-duration watchdog did not finalize the turn");

            Assert.Equal(1, h.Recorder.Begins);
            Assert.Equal(1, h.Recorder.Ends);
            Assert.Single(h.Stt.Calls);
            Assert.Single(((FakeLlm)h.Llm).Requests);
        }
        finally
        {
            await h.Orch.CloseAsync();
        }
    }

    [Fact]
    public async Task Tap_begin_recording_failure_keeps_idle_and_never_emits_listening()
    {
        var cfg = TapConfig();
        var sink = new FakeSink();
        var h = new OrchestratorHarness(cfg: cfg, eventSink: sink);
        h.Recorder.BeginError = new InvalidOperationException("audio stream failed to start");
        try
        {
            await h.Orch.HandlePttAsync(new PttEvent(PttMode.Voice, PttAction.Press, 0.0));

            Assert.Equal(CopilotState.Idle, h.Orch.State);
            Assert.Null(h.Orch.ActiveMode);
            Assert.Equal(1, h.Recorder.Begins);
            Assert.Equal(0, h.Recorder.Ends);
            Assert.Equal(UiState.Ready, h.Orch.Snapshot.State);
            Assert.Equal(UiState.Ready, sink.States[^1].State);
            Assert.DoesNotContain(sink.States, state => state.State == UiState.Listening);
            Assert.Contains("error", h.Chimes.Cues);
            Assert.Empty(h.Stt.Calls);
            Assert.Empty(((FakeLlm)h.Llm).Requests);
            Assert.Equal(0, h.Orch.TurnCount);
        }
        finally
        {
            await h.Orch.CloseAsync();
        }
    }

    [Fact]
    public async Task Tap_stop_speaking_cancels_wall_clock_watchdog()
    {
        var cfg = TapConfig(audio => audio.NoSpeechTimeoutMs = 1000);
        var sink = new FakeSink();
        var h = new OrchestratorHarness(cfg: cfg, eventSink: sink);
        try
        {
            await h.Orch.HandlePttAsync(new PttEvent(PttMode.Vision, PttAction.Press, 0.0));
            await h.Orch.HandleActionAsync(new ActionEvent(HotkeyActionKind.StopSpeaking, 1.0));
            int stateCount = sink.States.Count;
            Assert.Equal(CopilotState.Idle, h.Orch.State);
            Assert.Equal(1, h.Recorder.Ends);

            await Task.Delay(1200);

            Assert.Equal(stateCount, sink.States.Count);
            Assert.Equal(CopilotState.Idle, h.Orch.State);
            Assert.Equal(1, h.Recorder.Ends);
            Assert.Empty(h.Stt.Calls);
            Assert.Empty(((FakeLlm)h.Llm).Requests);
        }
        finally
        {
            await h.Orch.CloseAsync();
        }
    }

    [Fact]
    public async Task Tap_vision_captures_screenshot_at_press_start_before_finalize()
    {
        var cfg = TapConfig();
        var h = new OrchestratorHarness(cfg: cfg);
        var captureStarted = new TaskCompletionSource<bool>(
            TaskCreationOptions.RunContinuationsAsynchronously);
        h.Screen.Handler = _ =>
        {
            captureStarted.TrySetResult(true);
            return TestItems.Shot([4], 0x4);
        };
        try
        {
            await h.Orch.HandlePttAsync(new PttEvent(PttMode.Vision, PttAction.Press, 0.0));

            await captureStarted.Task.WaitAsync(TimeSpan.FromSeconds(3));
            Assert.Single(h.Screen.Calls);
            Assert.Equal(0, h.Recorder.Ends);
            Assert.Equal(CopilotState.Recording, h.Orch.State);

            await h.Orch.HandlePttAsync(new PttEvent(PttMode.Vision, PttAction.Press, 1.0));
            await WaitUntilAsync(
                () => h.Orch.TurnCount == 1 && h.Orch.State == CopilotState.Idle,
                "tap vision turn did not complete");

            Assert.Single(h.Screen.Calls);
            CopilotRequest request = Assert.Single(((FakeLlm)h.Llm).Requests);
            Assert.Equal(PttMode.Vision, request.Mode);
            Assert.Equal(new byte[] { 4 }, Assert.Single(request.Images).Data);
        }
        finally
        {
            await h.Orch.CloseAsync();
        }
    }

    [Fact]
    public async Task Tap_vision_discards_early_screenshot_on_no_speech_timeout()
    {
        var cfg = TapConfig(audio => audio.NoSpeechTimeoutMs = 1000);
        var sink = new FakeSink();
        var h = new OrchestratorHarness(cfg: cfg, eventSink: sink);
        var captureStarted = new TaskCompletionSource<bool>(
            TaskCreationOptions.RunContinuationsAsynchronously);
        h.Screen.Handler = _ =>
        {
            captureStarted.TrySetResult(true);
            return TestItems.Shot([3], 0x3);
        };
        try
        {
            await h.Orch.HandlePttAsync(new PttEvent(PttMode.Vision, PttAction.Press, 0.0));
            await captureStarted.Task.WaitAsync(TimeSpan.FromSeconds(3));
            float[] silence = Frame(0.0f);
            for (int i = 0; i < 34; i++)
            {
                h.Recorder.RaiseFrame(silence);
            }

            await WaitUntilAsync(
                () => h.Orch.State == CopilotState.Idle && h.Recorder.Ends == 1,
                "no-speech timeout did not stop the recording");

            Assert.Single(h.Screen.Calls);
            Assert.Empty(h.Stt.Calls);
            Assert.Empty(((FakeLlm)h.Llm).Requests);
            Assert.Equal(0, h.Orch.TurnCount);
            Assert.Equal("No speech detected", sink.States[^1].Detail);
        }
        finally
        {
            await h.Orch.CloseAsync();
        }
    }

    [Fact]
    public async Task Tap_vision_discards_early_screenshot_on_short_hold()
    {
        var cfg = TapConfig();
        var h = new OrchestratorHarness(cfg: cfg);
        var captureStarted = new TaskCompletionSource<bool>(
            TaskCreationOptions.RunContinuationsAsynchronously);
        h.Screen.Handler = _ =>
        {
            captureStarted.TrySetResult(true);
            return TestItems.Shot([6], 0x6);
        };
        try
        {
            await h.Orch.HandlePttAsync(new PttEvent(PttMode.Vision, PttAction.Press, 0.0));
            await captureStarted.Task.WaitAsync(TimeSpan.FromSeconds(3));
            await h.Orch.HandlePttAsync(new PttEvent(PttMode.Vision, PttAction.Press, 0.05));

            Assert.Equal(CopilotState.Idle, h.Orch.State);
            Assert.Equal(1, h.Recorder.Begins);
            Assert.Equal(1, h.Recorder.Ends);
            Assert.Single(h.Screen.Calls);
            Assert.Empty(h.Stt.Calls);
            Assert.Empty(((FakeLlm)h.Llm).Requests);
            Assert.Equal(0, h.Orch.TurnCount);
        }
        finally
        {
            await h.Orch.CloseAsync();
        }
    }

    [Fact]
    public async Task Tap_vision_discards_early_screenshot_when_cancelled()
    {
        var cfg = TapConfig();
        var sink = new FakeSink();
        var h = new OrchestratorHarness(cfg: cfg, eventSink: sink);
        var releaseCapture = new TaskCompletionSource<bool>(
            TaskCreationOptions.RunContinuationsAsynchronously);
        var captureStarted = new TaskCompletionSource<bool>(
            TaskCreationOptions.RunContinuationsAsynchronously);
        h.Screen.Handler = _ =>
        {
            captureStarted.TrySetResult(true);
            releaseCapture.Task.GetAwaiter().GetResult();
            return TestItems.Shot([8], 0x8);
        };
        try
        {
            await h.Orch.HandlePttAsync(new PttEvent(PttMode.Vision, PttAction.Press, 0.0));
            await captureStarted.Task.WaitAsync(TimeSpan.FromSeconds(3));

            await h.Orch.HandleActionAsync(new ActionEvent(HotkeyActionKind.StopSpeaking, 1.0));

            Assert.Equal(CopilotState.Idle, h.Orch.State);
            Assert.Equal(1, h.Recorder.Ends);
            Assert.Single(h.Screen.Calls);
            Assert.Empty(h.Stt.Calls);
            Assert.Empty(((FakeLlm)h.Llm).Requests);
            Assert.Equal(0, h.Orch.TurnCount);
            releaseCapture.TrySetResult(true);
        }
        finally
        {
            releaseCapture.TrySetResult(true);
            await h.Orch.CloseAsync();
        }
    }

    [Fact]
    public async Task Tap_voice_only_never_captures_screenshot()
    {
        var cfg = TapConfig();
        var h = new OrchestratorHarness(cfg: cfg);
        try
        {
            await h.Orch.HandlePttAsync(new PttEvent(PttMode.Voice, PttAction.Press, 0.0));
            await h.Orch.HandlePttAsync(new PttEvent(PttMode.Voice, PttAction.Press, 1.0));
            await WaitUntilAsync(
                () => h.Orch.TurnCount == 1 && h.Orch.State == CopilotState.Idle,
                "tap voice turn did not complete");

            Assert.Empty(h.Screen.Calls);
            CopilotRequest request = Assert.Single(((FakeLlm)h.Llm).Requests);
            Assert.Equal(PttMode.Voice, request.Mode);
            Assert.Empty(request.Images);
        }
        finally
        {
            await h.Orch.CloseAsync();
        }
    }
}
