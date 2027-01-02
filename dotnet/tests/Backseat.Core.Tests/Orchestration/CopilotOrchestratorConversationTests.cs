using System.Diagnostics;
using Backseat.Core.Audio;
using Backseat.Core.Contracts;
using Backseat.Core.Orchestration;
using Microsoft.Extensions.Logging;
using Xunit;
using AudioListLogger = Backseat.Core.Tests.Audio.ListLogger;

namespace Backseat.Core.Tests.Orchestration;

public sealed class CopilotOrchestratorConversationTests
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

    private static AppConfig ConversationConfig(
        string detector = "rms",
        Action<AudioConfig>? configure = null)
    {
        var cfg = new AppConfig();
        cfg.Audio.RecordingMode = "hold";
        cfg.Audio.SilenceDetector = detector;
        cfg.Audio.SilenceStopMs = 100;
        cfg.Audio.MinSpeechMs = 60;
        configure?.Invoke(cfg.Audio);
        return cfg;
    }

    private static OrchestratorHarness CreateHarness(
        AppConfig cfg,
        ConversationTestSink sink,
        ConversationTestClock clock,
        IVoiceActivityDetector? vad = null,
        ILlmBackend? llm = null,
        IMemoryService? memory = null,
        bool blockPlayer = false,
        string transcript = "what is this?",
        ILogger? logger = null,
        bool markReady = true)
    {
        var h = new OrchestratorHarness(
            cfg: cfg,
            llm: llm,
            memory: memory,
            eventSink: sink,
            clock: clock,
            transcript: transcript,
            blockPlayer: blockPlayer,
            logger: logger,
            vad: vad);
        if (markReady)
        {
            h.Orch.MarkReady();
        }

        return h;
    }

    private static void RaiseUtterance(
        FakeRecorder recorder,
        int speechFrames = 2,
        int silenceFrames = 47)
    {
        float[] speech = Frame(0.05f);
        float[] silence = Frame(0.0f);
        for (int i = 0; i < speechFrames; i++)
        {
            recorder.RaiseFrame(speech);
        }

        for (int i = 0; i < silenceFrames; i++)
        {
            recorder.RaiseFrame(silence);
        }
    }

    private static void RaiseSilenceFrames(FakeRecorder recorder, int count)
    {
        float[] silence = Frame(0.0f);
        for (int i = 0; i < count; i++)
        {
            recorder.RaiseFrame(silence);
        }
    }

    private static async Task WaitForListeningAsync(
        OrchestratorHarness h,
        int expectedBegins,
        string message)
    {
        await WaitUntilAsync(
            () => h.Recorder.Begins == expectedBegins
                && h.Orch.State == CopilotState.Recording
                && h.Orch.ActiveMode == PttMode.Voice
                && h.Orch.Snapshot.State == UiState.Listening,
            message);
    }

    [Fact]
    public async Task Toggle_on_starts_listening_emits_started_and_stage_chime()
    {
        var cfg = ConversationConfig();
        var sink = new ConversationTestSink();
        var clock = new ConversationTestClock();
        var h = CreateHarness(cfg, sink, clock);
        try
        {
            await h.Orch.HandleActionAsync(new ActionEvent(HotkeyActionKind.ToggleConversation, 0.0));

            Assert.True(h.Orch.ConversationActive);
            Assert.Equal(CopilotState.Recording, h.Orch.State);
            Assert.Equal(PttMode.Voice, h.Orch.ActiveMode);
            Assert.Equal(UiState.Listening, h.Orch.Snapshot.State);
            Assert.Equal(1, h.Recorder.Begins);
            Assert.Equal("hold", cfg.Audio.RecordingMode);
            Assert.Contains((true, "started"), sink.Conversations);
            Assert.Contains("ptt_voice_start", h.Chimes.Cues);
            Assert.Equal(
                (UiState.Listening, PttMode.Voice, "Listening"),
                (sink.States[^1].State, sink.States[^1].Mode, sink.States[^1].Detail));
        }
        finally
        {
            await h.Orch.CloseAsync();
        }
    }

    [Fact]
    public async Task Toggle_is_ignored_while_starting()
    {
        var cfg = ConversationConfig();
        var sink = new ConversationTestSink();
        var clock = new ConversationTestClock();
        var h = CreateHarness(cfg, sink, clock, markReady: false);
        try
        {
            Assert.Equal(UiState.Starting, h.Orch.Snapshot.State);

            await h.Orch.ToggleConversationAsync();

            Assert.False(h.Orch.ConversationActive);
            Assert.Equal(0, h.Recorder.Begins);
            Assert.Empty(sink.Conversations);
            Assert.Empty(h.Chimes.Cues);
            Assert.Equal(UiState.Starting, h.Orch.Snapshot.State);
        }
        finally
        {
            await h.Orch.CloseAsync();
        }
    }

    [Fact]
    public async Task Toggle_during_regular_ptt_cancels_take_and_enters_conversation()
    {
        var cfg = ConversationConfig();
        var sink = new ConversationTestSink();
        var clock = new ConversationTestClock();
        var h = CreateHarness(cfg, sink, clock);
        try
        {
            await h.Orch.HandlePttAsync(new PttEvent(PttMode.Vision, PttAction.Press, 0.0));
            Assert.Equal(1, h.Recorder.Begins);
            Assert.Equal(PttMode.Vision, h.Orch.ActiveMode);
            Assert.Equal(CopilotState.Recording, h.Orch.State);

            await h.Orch.ToggleConversationAsync();

            Assert.True(h.Orch.ConversationActive);
            Assert.Equal(CopilotState.Recording, h.Orch.State);
            Assert.Equal(PttMode.Voice, h.Orch.ActiveMode);
            Assert.Equal(1, h.Recorder.Ends);
            Assert.Equal(2, h.Recorder.Begins);
            Assert.Equal((true, "started"), sink.Conversations[^1]);
            Assert.Equal(UiState.Listening, h.Orch.Snapshot.State);
        }
        finally
        {
            await h.Orch.CloseAsync();
        }
    }

    [Fact]
    public async Task Max_duration_with_speech_finalizes_and_sends_utterance()
    {
        var cfg = ConversationConfig("rms", audio => audio.MaxRecordS = 1);
        var sink = new ConversationTestSink();
        var clock = new ConversationTestClock();
        var h = CreateHarness(cfg, sink, clock);
        try
        {
            await h.Orch.ToggleConversationAsync();

            float[] speech = Frame(0.05f);
            for (int i = 0; i < 34; i++)
            {
                h.Recorder.RaiseFrame(speech);
            }

            await WaitUntilAsync(() => h.Stt.Calls.Count == 1, "MaxDuration speech did not finalize");
            await h.Orch.WaitForTurnIdleAsync();

            Assert.Single(h.Stt.Calls);
            Assert.Single(((FakeLlm)h.Llm).Requests);
            Assert.Equal(1, h.Orch.TurnCount);
            Assert.True(h.Orch.ConversationActive);
        }
        finally
        {
            await h.Orch.CloseAsync();
        }
    }

    [Fact]
    public async Task Conversation_vad_exception_falls_back_to_rms_mid_take()
    {
        var cfg = ConversationConfig("vad");
        var vad = new ConversationVadDouble
        {
            IsReady = true,
            EvaluateError = new InvalidOperationException("onnx session disposed"),
        };
        var logger = new AudioListLogger();
        var sink = new ConversationTestSink();
        var clock = new ConversationTestClock();
        var h = CreateHarness(cfg, sink, clock, vad: vad, logger: logger);
        try
        {
            await h.Orch.ToggleConversationAsync();
            RaiseUtterance(h.Recorder);
            await WaitUntilAsync(() => h.Stt.Calls.Count == 1, "RMS fallback take did not finalize");
            await h.Orch.WaitForTurnIdleAsync();

            Assert.True(vad.EvaluateCalls > 0);
            Assert.Single(((FakeLlm)h.Llm).Requests);
            Assert.Contains(
                logger.Entries,
                entry => entry.Message.Contains("falling back to RMS", StringComparison.Ordinal));
            Assert.True(h.Orch.ConversationActive);
        }
        finally
        {
            await h.Orch.CloseAsync();
        }
    }

    [Fact]
    public async Task Ready_vad_resets_once_per_turn_and_uses_min_silence_floor()
    {
        var cfg = ConversationConfig("vad");
        var vad = new ConversationVadDouble
        {
            IsReady = true,
            Handler = ConvVadHandler,
        };
        var sink = new ConversationTestSink();
        var clock = new ConversationTestClock();
        var h = CreateHarness(cfg, sink, clock, vad: vad);
        try
        {
            await h.Orch.ToggleConversationAsync();

            Assert.Equal(1, vad.ResetCalls);
            Assert.Equal(0, vad.EvaluateCalls);

            float[] speech = Frame(0.05f);
            float[] silence = Frame(0.0f);
            for (int i = 0; i < 2; i++)
            {
                h.Recorder.RaiseFrame(speech);
            }

            RaiseSilenceFrames(h.Recorder, 30);
            Assert.Equal(CopilotState.Recording, h.Orch.State);
            Assert.Empty(h.Stt.Calls);
            Assert.Equal(0, h.Recorder.Ends);

            RaiseSilenceFrames(h.Recorder, 17);
            await WaitUntilAsync(() => h.Stt.Calls.Count == 1, "VAD utterance did not finalize");
            await h.Orch.WaitForTurnIdleAsync();

            Assert.Equal(1, vad.ResetCalls);
            Assert.Equal(1, h.Orch.TurnCount);

            await WaitForListeningAsync(h, 2, "conversation did not re-arm for the next turn");
            Assert.Equal(2, vad.ResetCalls);
            Assert.True(vad.EvaluateCalls >= 2);
        }
        finally
        {
            await h.Orch.CloseAsync();
        }
    }

    [Fact]
    public async Task Conversation_honors_higher_configured_silence_stop()
    {
        var cfg = ConversationConfig("rms", audio => audio.SilenceStopMs = 2000);
        var sink = new ConversationTestSink();
        var clock = new ConversationTestClock();
        var h = CreateHarness(cfg, sink, clock);
        try
        {
            await h.Orch.ToggleConversationAsync();

            float[] speech = Frame(0.05f);
            for (int i = 0; i < 2; i++)
            {
                h.Recorder.RaiseFrame(speech);
            }

            RaiseSilenceFrames(h.Recorder, 50);
            Assert.Equal(CopilotState.Recording, h.Orch.State);
            Assert.Empty(h.Stt.Calls);

            RaiseSilenceFrames(h.Recorder, 17);
            await WaitUntilAsync(() => h.Stt.Calls.Count == 1, "higher silence stop did not finalize");
        }
        finally
        {
            await h.Orch.CloseAsync();
        }
    }

    [Fact]
    public async Task Vad_not_ready_uses_rms_fallback_single_flight_and_upgrades_next_turn()
    {
        var cfg = ConversationConfig("vad");
        var gate = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        var vad = new ConversationVadDouble
        {
            IsReady = false,
            Gate = gate,
            Result = true,
            Handler = ConvVadHandler,
        };
        var logger = new AudioListLogger();
        var sink = new ConversationTestSink();
        var clock = new ConversationTestClock();
        var h = CreateHarness(cfg, sink, clock, vad: vad, logger: logger);
        try
        {
            await h.Orch.ToggleConversationAsync();

            Assert.True(h.Orch.ConversationActive);
            Assert.Equal(CopilotState.Recording, h.Orch.State);
            Assert.Equal(1, h.Recorder.Begins);
            await WaitUntilAsync(() => vad.EnsureReadyCalls == 1, "VAD warmup did not start");
            Assert.Equal(0, vad.ResetCalls);
            Assert.Equal(0, vad.EvaluateCalls);
            Assert.Contains(
                sink.States,
                state => state.Detail == "Using volume detection while Silero VAD loads");
            Assert.Contains(
                logger.Entries,
                entry => entry.Message.Contains(
                    "Silero VAD is not ready",
                    StringComparison.Ordinal));

            RaiseUtterance(h.Recorder);
            await WaitUntilAsync(() => h.Stt.Calls.Count == 1, "fallback turn did not transcribe");
            await h.Orch.WaitForTurnIdleAsync();
            await WaitForListeningAsync(h, 2, "fallback turn did not re-arm");

            Assert.Equal(1, vad.EnsureReadyCalls);
            Assert.Equal(0, vad.ResetCalls);
            Assert.Equal(0, vad.EvaluateCalls);
            Assert.True(h.Orch.ConversationActive);

            gate.TrySetResult(true);
            await WaitUntilAsync(() => vad.IsReady, "VAD did not become ready");

            RaiseUtterance(h.Recorder);
            await WaitUntilAsync(() => h.Stt.Calls.Count == 2, "second fallback turn did not transcribe");
            await h.Orch.WaitForTurnIdleAsync();
            await WaitForListeningAsync(h, 3, "conversation did not upgrade to VAD listening");

            Assert.Equal(1, vad.ResetCalls);
            int evaluateBefore = vad.EvaluateCalls;
            RaiseUtterance(h.Recorder);
            await WaitUntilAsync(() => h.Stt.Calls.Count == 3, "VAD turn did not transcribe");
            Assert.True(vad.EvaluateCalls > evaluateBefore);
            Assert.Equal(1, vad.EnsureReadyCalls);
        }
        finally
        {
            gate.TrySetResult(true);
            await h.Orch.CloseAsync();
        }
    }

    [Fact]
    public async Task Vad_failure_stays_on_rms_fallback_without_retrying()
    {
        var cfg = ConversationConfig("vad");
        var vad = new ConversationVadDouble
        {
            IsReady = false,
            Result = false,
        };
        var logger = new AudioListLogger();
        var sink = new ConversationTestSink();
        var clock = new ConversationTestClock();
        var h = CreateHarness(cfg, sink, clock, vad: vad, logger: logger);
        try
        {
            await h.Orch.ToggleConversationAsync();

            Assert.Equal(1, h.Recorder.Begins);
            await WaitUntilAsync(
                () => vad.EnsureReadyCalls == 1
                    && logger.Entries.Any(entry => entry.Message.Contains(
                        "Silero VAD could not be loaded",
                        StringComparison.Ordinal)),
                "VAD failure was not reported");
            Assert.Contains(
                sink.States,
                state => state.Detail == "Silero VAD unavailable; using volume detection");
            Assert.Equal(0, vad.ResetCalls);
            Assert.Equal(0, vad.EvaluateCalls);
            Assert.True(h.Orch.ConversationActive);

            RaiseUtterance(h.Recorder);
            await WaitUntilAsync(() => h.Stt.Calls.Count == 1, "fallback turn did not transcribe");
            await h.Orch.WaitForTurnIdleAsync();
            await WaitForListeningAsync(h, 2, "fallback conversation did not re-arm");

            Assert.Equal(1, vad.EnsureReadyCalls);
            Assert.Equal(0, vad.ResetCalls);
            Assert.Equal(0, vad.EvaluateCalls);
            Assert.Equal(
                1,
                logger.Entries.Count(entry => entry.Message.Contains(
                    "Silero VAD could not be loaded",
                    StringComparison.Ordinal)));
            Assert.DoesNotContain("error", h.Chimes.Cues);
        }
        finally
        {
            await h.Orch.CloseAsync();
        }
    }

    [Fact]
    public async Task Rms_detector_never_calls_ensure_ready_or_evaluate()
    {
        var cfg = ConversationConfig("rms");
        var vad = new ConversationVadDouble { IsReady = true };
        var sink = new ConversationTestSink();
        var clock = new ConversationTestClock();
        var h = CreateHarness(cfg, sink, clock, vad: vad);
        try
        {
            await h.Orch.ToggleConversationAsync();
            RaiseUtterance(h.Recorder);
            await WaitUntilAsync(() => h.Stt.Calls.Count == 1, "RMS turn did not transcribe");
            await h.Orch.WaitForTurnIdleAsync();
            await WaitForListeningAsync(h, 2, "RMS conversation did not re-arm");

            Assert.Equal(0, vad.EnsureReadyCalls);
            Assert.Equal(0, vad.EvaluateCalls);
            Assert.Equal(0, vad.ResetCalls);
        }
        finally
        {
            await h.Orch.CloseAsync();
        }
    }

    [Fact]
    public async Task Echo_guard_pauses_listening_during_tts_and_waits_cooldown()
    {
        var cfg = ConversationConfig();
        var sink = new ConversationTestSink();
        var clock = new ConversationTestClock();
        var h = CreateHarness(cfg, sink, clock, blockPlayer: true);
        try
        {
            await h.Orch.ToggleConversationAsync();
            RaiseUtterance(h.Recorder);
            await WaitUntilAsync(() => h.Stt.Calls.Count == 1, "utterance did not transcribe");
            await h.Player.WaitStarted.Task.WaitAsync(TimeSpan.FromSeconds(3));

            Assert.Equal(CopilotState.Speaking, h.Orch.State);
            Assert.Equal(1, h.Recorder.Begins);
            await RaiseFrameAndWaitAsync(h.Recorder, Frame(0.0f));
            Assert.Equal(CopilotState.Speaking, h.Orch.State);
            Assert.Equal(1, h.Recorder.Begins);

            var rearmed = new TaskCompletionSource<bool>(
                TaskCreationOptions.RunContinuationsAsynchronously);
            var eventGate = new object();
            long readyAt = -1;
            long listeningAt = -1;
            int beginsAtReady = -1;
            Action<(UiState State, PttMode? Mode, string Detail, double? StartedAt)> onState = emitted =>
            {
                if (emitted.State == UiState.Ready)
                {
                    lock (eventGate)
                    {
                        if (readyAt < 0)
                        {
                            readyAt = Stopwatch.GetTimestamp();
                            beginsAtReady = h.Recorder.Begins;
                        }
                    }
                }
                else if (emitted.State == UiState.Listening
                    && emitted.Mode == PttMode.Voice
                    && h.Recorder.Begins == 2)
                {
                    lock (eventGate)
                    {
                        if (listeningAt < 0)
                        {
                            listeningAt = Stopwatch.GetTimestamp();
                        }
                    }

                    rearmed.TrySetResult(true);
                }
            };
            int statesBeforeCancel = sink.States.Count;
            sink.StateEmitted += onState;
            try
            {
                h.Player.Cancel();
                await h.Orch.WaitForTurnIdleAsync();
                await rearmed.Task.WaitAsync(TimeSpan.FromSeconds(5));
            }
            finally
            {
                sink.StateEmitted -= onState;
            }

            long readyTimestamp;
            long listeningTimestamp;
            int beginsAtReadyObserved;
            lock (eventGate)
            {
                readyTimestamp = readyAt;
                listeningTimestamp = listeningAt;
                beginsAtReadyObserved = beginsAtReady;
            }

            var afterCancel = sink.States.Skip(statesBeforeCancel).ToList();
            int readyIndex = afterCancel.FindIndex(state => state.State == UiState.Ready);
            int listeningIndex = afterCancel.FindLastIndex(state => state.State == UiState.Listening);
            Assert.True(readyTimestamp >= 0, "turn completion did not emit Ready before cooldown");
            Assert.True(listeningTimestamp >= 0, "cooldown did not emit the Listening rearm");
            Assert.Equal(1, beginsAtReadyObserved);
            Assert.True(readyIndex >= 0, "turn completion did not emit Ready before cooldown");
            Assert.True(listeningIndex > readyIndex, "cooldown did not re-arm after turn completion");
            double cooldownMs = (listeningTimestamp - readyTimestamp) * 1000.0 / Stopwatch.Frequency;
            Assert.True(
                cooldownMs >= 180.0,
                $"Echo cooldown was too short: {cooldownMs:0.0} ms");
            Assert.Equal(2, h.Recorder.Begins);
            Assert.True(h.Orch.ConversationActive);
            Assert.Equal(1, h.Chimes.Cues.Count(cue => cue == "ptt_voice_start"));
            Assert.Equal(1, h.Chimes.Cues.Count(cue => cue == "ptt_stop"));
        }
        finally
        {
            await h.Orch.CloseAsync();
        }
    }

    [Fact]
    public async Task Toggle_off_during_listening_exits_cleanly()
    {
        var cfg = ConversationConfig();
        var sink = new ConversationTestSink();
        var clock = new ConversationTestClock();
        var h = CreateHarness(cfg, sink, clock);
        try
        {
            await h.Orch.ToggleConversationAsync();
            h.Chimes.Clear();

            await h.Orch.ToggleConversationAsync();

            Assert.False(h.Orch.ConversationActive);
            Assert.Equal(CopilotState.Idle, h.Orch.State);
            Assert.Null(h.Orch.ActiveMode);
            Assert.Equal(UiState.Ready, h.Orch.Snapshot.State);
            Assert.Equal(1, h.Recorder.Begins);
            Assert.Equal(1, h.Recorder.Ends);
            Assert.Equal((false, "manual"), sink.Conversations[^1]);
            Assert.Contains("ptt_stop", h.Chimes.Cues);
            await Task.Delay(350);
            Assert.Equal(1, h.Recorder.Begins);
        }
        finally
        {
            await h.Orch.CloseAsync();
        }
    }

    [Fact]
    public async Task Toggle_off_during_thinking_cancels_turn()
    {
        var cfg = ConversationConfig();
        var llm = new StallingLlm();
        var sink = new ConversationTestSink();
        var clock = new ConversationTestClock();
        var h = CreateHarness(cfg, sink, clock, llm: llm);
        try
        {
            await h.Orch.ToggleConversationAsync();
            RaiseUtterance(h.Recorder);
            await llm.Stalled.Task.WaitAsync(TimeSpan.FromSeconds(3));
            Assert.Equal(CopilotState.Processing, h.Orch.State);

            await h.Orch.ToggleConversationAsync();
            await h.Orch.WaitForTurnIdleAsync().WaitAsync(TimeSpan.FromSeconds(3));

            Assert.False(h.Orch.ConversationActive);
            Assert.Equal(CopilotState.Idle, h.Orch.State);
            Assert.Equal(UiState.Ready, h.Orch.Snapshot.State);
            Assert.Equal((false, "manual"), sink.Conversations[^1]);
            Assert.Equal(1, h.Recorder.Begins);
            await Task.Delay(350);
            Assert.Equal(1, h.Recorder.Begins);
        }
        finally
        {
            await h.Orch.CloseAsync();
        }
    }

    [Fact]
    public async Task Toggle_off_during_speaking_stops_tts_and_exits()
    {
        var cfg = ConversationConfig();
        var sink = new ConversationTestSink();
        var clock = new ConversationTestClock();
        var h = CreateHarness(cfg, sink, clock, blockPlayer: true);
        try
        {
            await h.Orch.ToggleConversationAsync();
            RaiseUtterance(h.Recorder);
            await h.Player.WaitStarted.Task.WaitAsync(TimeSpan.FromSeconds(3));
            Assert.Equal(CopilotState.Speaking, h.Orch.State);
            int cancelBefore = h.Player.CancelCalls;

            await h.Orch.ToggleConversationAsync();
            await h.Orch.WaitForTurnIdleAsync().WaitAsync(TimeSpan.FromSeconds(3));

            Assert.False(h.Orch.ConversationActive);
            Assert.Equal(CopilotState.Idle, h.Orch.State);
            Assert.Equal(UiState.Ready, h.Orch.Snapshot.State);
            Assert.True(h.Player.CancelCalls > cancelBefore);
            Assert.Equal((false, "manual"), sink.Conversations[^1]);
            await Task.Delay(350);
            Assert.Equal(1, h.Recorder.Begins);
        }
        finally
        {
            await h.Orch.CloseAsync();
        }
    }

    [Fact]
    public async Task Toggle_off_during_cooldown_cancels_rearm()
    {
        var cfg = ConversationConfig();
        var sink = new ConversationTestSink();
        var clock = new ConversationTestClock();
        var h = CreateHarness(cfg, sink, clock);
        try
        {
            await h.Orch.ToggleConversationAsync();
            RaiseUtterance(h.Recorder);
            await WaitUntilAsync(() => h.Stt.Calls.Count == 1, "turn did not transcribe");
            await h.Orch.WaitForTurnIdleAsync();

            await h.Orch.ToggleConversationAsync();
            await Task.Delay(350);

            Assert.False(h.Orch.ConversationActive);
            Assert.Equal(CopilotState.Idle, h.Orch.State);
            Assert.Equal(UiState.Ready, h.Orch.Snapshot.State);
            Assert.Equal((false, "manual"), sink.Conversations[^1]);
            Assert.Equal(1, h.Recorder.Begins);
        }
        finally
        {
            await h.Orch.CloseAsync();
        }
    }

    [Fact]
    public async Task Muted_start_refuses_entry_without_opening_mic()
    {
        var cfg = ConversationConfig(configure: audio => audio.TtsMuted = true);
        var sink = new ConversationTestSink();
        var clock = new ConversationTestClock();
        var h = CreateHarness(cfg, sink, clock);
        try
        {
            await h.Orch.ToggleConversationAsync();

            Assert.False(h.Orch.ConversationActive);
            Assert.Equal(CopilotState.Idle, h.Orch.State);
            Assert.Equal(UiState.Ready, h.Orch.Snapshot.State);
            Assert.Equal(0, h.Recorder.Begins);
            Assert.Contains((false, "muted"), sink.Conversations);
            Assert.DoesNotContain("ptt_voice_start", h.Chimes.Cues);
            Assert.Contains("ptt_stop", h.Chimes.Cues);
            Assert.Equal("Unmute voice replies to start conversation mode", sink.States[^1].Detail);
        }
        finally
        {
            await h.Orch.CloseAsync();
        }
    }

    [Fact]
    public async Task Exit_muted_mid_conversation_stops_immediately()
    {
        var cfg = ConversationConfig();
        var sink = new ConversationTestSink();
        var clock = new ConversationTestClock();
        var h = CreateHarness(cfg, sink, clock);
        try
        {
            await h.Orch.ToggleConversationAsync();
            h.Chimes.Clear();

            await h.Orch.ExitConversationAsync("muted");

            Assert.False(h.Orch.ConversationActive);
            Assert.Equal(CopilotState.Idle, h.Orch.State);
            Assert.Equal(UiState.Ready, h.Orch.Snapshot.State);
            Assert.Equal(1, h.Recorder.Ends);
            Assert.Equal((false, "muted"), sink.Conversations[^1]);
            Assert.Contains("ptt_stop", h.Chimes.Cues);
            await Task.Delay(350);
            Assert.Equal(1, h.Recorder.Begins);
        }
        finally
        {
            await h.Orch.CloseAsync();
        }
    }

    [Fact]
    public async Task Snap_vision_and_clipboard_stay_active_and_feed_next_spoken_turn()
    {
        var cfg = ConversationConfig();
        var sink = new ConversationTestSink();
        var clock = new ConversationTestClock();
        var h = CreateHarness(cfg, sink, clock);
        try
        {
            h.Clipboard.Value = "RARE BOOTS\n+30% movement speed";
            await h.Orch.ToggleConversationAsync();

            await h.Orch.HandleActionAsync(new ActionEvent(HotkeyActionKind.SnapVision, 0.5));
            await h.Orch.HandleActionAsync(new ActionEvent(HotkeyActionKind.SnapClipboard, 0.6));

            Assert.True(h.Orch.ConversationActive);
            StagingState staged = h.Orch.GetStagingState();
            Assert.Single(staged.Images);
            Assert.Single(staged.Clips);

            RaiseUtterance(h.Recorder);
            await WaitUntilAsync(() => h.Stt.Calls.Count == 1, "spoken turn did not transcribe");
            await h.Orch.WaitForTurnIdleAsync();

            CopilotRequest request = Assert.Single(((FakeLlm)h.Llm).Requests);
            Assert.Equal(PttMode.Voice, request.Mode);
            Assert.Single(request.Images);
            Assert.Single(request.ClipboardItems);
            Assert.Contains("RARE BOOTS", request.ClipboardItems[0]);
            StagingState drained = h.Orch.GetStagingState();
            Assert.Empty(drained.Images);
            Assert.Empty(drained.Clips);
            Assert.True(h.Orch.ConversationActive);
        }
        finally
        {
            await h.Orch.CloseAsync();
        }
    }

    [Theory]
    [InlineData(PttMode.Vision)]
    [InlineData(PttMode.Clipboard)]
    [InlineData(PttMode.Voice)]
    public async Task Regular_ptt_during_conversation_runs_turn_and_rearms(PttMode pttMode)
    {
        var cfg = ConversationConfig();
        var sink = new ConversationTestSink();
        var clock = new ConversationTestClock();
        var h = CreateHarness(cfg, sink, clock);
        try
        {
            h.Clipboard.Value = TestItems.Item("Item A");
            await h.Orch.ToggleConversationAsync();
            Assert.Equal(1, h.Recorder.Begins);

            await h.Orch.HandlePttAsync(new PttEvent(pttMode, PttAction.Press, 0.0));
            Assert.Equal(2, h.Recorder.Begins);
            Assert.Equal(1, h.Recorder.Ends);
            Assert.Equal(CopilotState.Recording, h.Orch.State);
            Assert.Equal(pttMode, h.Orch.ActiveMode);

            await h.Orch.HandlePttAsync(new PttEvent(pttMode, PttAction.Release, 1.0));
            await WaitUntilAsync(() => h.Stt.Calls.Count == 1, "PTT turn did not transcribe");
            await h.Orch.WaitForTurnIdleAsync();

            CopilotRequest request = Assert.Single(((FakeLlm)h.Llm).Requests);
            Assert.Equal(pttMode, request.Mode);
            Assert.True(h.Orch.ConversationActive);

            await WaitForListeningAsync(h, 3, "conversation did not re-arm after PTT");
        }
        finally
        {
            await h.Orch.CloseAsync();
        }
    }

    [Fact]
    public async Task Typed_submit_during_conversation_runs_turn_and_rearms()
    {
        var cfg = ConversationConfig();
        var sink = new ConversationTestSink();
        var clock = new ConversationTestClock();
        var h = CreateHarness(cfg, sink, clock);
        try
        {
            await h.Orch.ToggleConversationAsync();

            Assert.True(await h.Orch.SubmitTextTurnAsync("hello typed", false));
            await h.Orch.WaitForTurnIdleAsync();

            Assert.Empty(h.Stt.Calls);
            CopilotRequest request = Assert.Single(((FakeLlm)h.Llm).Requests);
            Assert.Equal("hello typed", request.Transcript);
            Assert.Equal(PttMode.Typed, request.Mode);
            Assert.Equal(1, h.Recorder.Ends);
            Assert.True(h.Orch.ConversationActive);
            await WaitForListeningAsync(h, 2, "conversation did not re-arm after typed turn");
        }
        finally
        {
            await h.Orch.CloseAsync();
        }
    }

    [Fact]
    public async Task Stop_speaking_during_conversation_keeps_active_and_rearms()
    {
        var cfg = ConversationConfig();
        var sink = new ConversationTestSink();
        var clock = new ConversationTestClock();
        var h = CreateHarness(cfg, sink, clock, blockPlayer: true);
        try
        {
            await h.Orch.ToggleConversationAsync();
            RaiseUtterance(h.Recorder);
            await h.Player.WaitStarted.Task.WaitAsync(TimeSpan.FromSeconds(3));
            Assert.Equal(CopilotState.Speaking, h.Orch.State);
            int cancelBefore = h.Player.CancelCalls;

            await h.Orch.HandleActionAsync(new ActionEvent(HotkeyActionKind.StopSpeaking, 1.0));

            Assert.True(h.Orch.ConversationActive);
            Assert.True(h.Player.CancelCalls > cancelBefore);
            Assert.Equal(UiState.Ready, h.Orch.Snapshot.State);
            Assert.DoesNotContain(sink.Conversations, conv => !conv.Active);

            await WaitForListeningAsync(h, 2, "conversation did not re-arm after stop speaking");
            Assert.True(h.Orch.ConversationActive);
        }
        finally
        {
            await h.Orch.CloseAsync();
        }
    }

    [Fact]
    public async Task Empty_stt_keeps_active_rearms_and_does_not_reset_idle_deadline()
    {
        var cfg = ConversationConfig();
        var sink = new ConversationTestSink();
        var clock = new ConversationTestClock();
        var h = CreateHarness(cfg, sink, clock, transcript: "   ");
        try
        {
            await h.Orch.ToggleConversationAsync();
            clock.MonotonicSeconds = 120.0;
            RaiseUtterance(h.Recorder);
            await WaitUntilAsync(() => h.Stt.Calls.Count == 1, "empty turn did not transcribe");
            await h.Orch.WaitForTurnIdleAsync();

            Assert.Empty(((FakeLlm)h.Llm).Requests);
            Assert.True(h.Orch.ConversationActive);
            await WaitForListeningAsync(h, 2, "conversation did not re-arm after empty STT");

            RaiseSilenceFrames(h.Recorder, 1000);
            await WaitUntilAsync(
                () => h.Recorder.Begins == 3 || !h.Orch.ConversationActive,
                "conversation did not rotate after MaxDuration");
            Assert.True(h.Orch.ConversationActive);

            RaiseSilenceFrames(h.Recorder, 335);
            await WaitUntilAsync(
                () => !h.Orch.ConversationActive,
                "idle timeout did not fire after the original 60s window elapsed");

            Assert.False(h.Orch.ConversationActive);
            Assert.Equal((false, "idle_timeout"), sink.Conversations[^1]);
            Assert.Equal(UiState.Ready, h.Orch.Snapshot.State);
            Assert.Equal("Conversation ended (idle timeout)", sink.States[^1].Detail);
            Assert.Empty(((FakeLlm)h.Llm).Requests);
        }
        finally
        {
            await h.Orch.CloseAsync();
        }
    }

    [Fact]
    public async Task Three_consecutive_empty_transcripts_log_single_hint()
    {
        var cfg = ConversationConfig();
        var logger = new AudioListLogger();
        var sink = new ConversationTestSink();
        var clock = new ConversationTestClock();
        var h = CreateHarness(cfg, sink, clock, transcript: "", logger: logger);
        try
        {
            await h.Orch.ToggleConversationAsync();
            for (int turn = 1; turn <= 3; turn++)
            {
                RaiseUtterance(h.Recorder);
                await WaitUntilAsync(
                    () => h.Stt.Calls.Count == turn,
                    $"empty turn {turn} did not transcribe");
                await h.Orch.WaitForTurnIdleAsync();
                if (turn < 3)
                {
                    await WaitForListeningAsync(
                        h,
                        turn + 1,
                        $"empty turn {turn} did not re-arm");
                }
            }

            Assert.True(h.Orch.ConversationActive);
            Assert.Empty(((FakeLlm)h.Llm).Requests);
            Assert.Equal(
                1,
                logger.Entries.Count(entry => entry.Message.Contains(
                    "consecutive empty transcripts",
                    StringComparison.Ordinal)));
        }
        finally
        {
            await h.Orch.CloseAsync();
        }
    }

    [Fact]
    public async Task Entering_conversation_cancels_armed_idle_compaction_timer()
    {
        var cfg = ConversationConfig();
        cfg.Llm.CompactIdleSeconds = 30;
        cfg.Llm.CompactAtTurns = 100;
        cfg.Profiles["poe2"].HandoffFile = "profiles/poe2_handoff.md";
        var memory = new FakeMemory();
        var llm = new ConversationCompactionLlm();
        var sink = new ConversationTestSink();
        var clock = new ConversationTestClock();
        var h = CreateHarness(cfg, sink, clock, llm: llm, memory: memory);
        try
        {
            await h.RunPttAsync(PttMode.Voice, 0.0, 1.0);
            await h.RunPttAsync(PttMode.Voice, 2.0, 3.0);
            Assert.True(h.Orch.IdleCompactionArmed);

            await h.Orch.ToggleConversationAsync();

            Assert.True(h.Orch.ConversationActive);
            Assert.False(h.Orch.IdleCompactionArmed);
        }
        finally
        {
            await h.Orch.CloseAsync();
        }
    }

    [Fact]
    public async Task Max_duration_silence_rotates_silently_then_exits_on_idle_timeout()
    {
        var cfg = ConversationConfig();
        var sink = new ConversationTestSink();
        var clock = new ConversationTestClock();
        var h = CreateHarness(cfg, sink, clock);
        try
        {
            await h.Orch.ToggleConversationAsync();

            RaiseSilenceFrames(h.Recorder, 1000);
            await WaitUntilAsync(
                () => h.Recorder.Begins == 2 || !h.Orch.ConversationActive,
                "MaxDuration silence did not rotate");
            Assert.True(h.Orch.ConversationActive);
            Assert.Equal(CopilotState.Recording, h.Orch.State);
            Assert.Empty(h.Stt.Calls);
            Assert.Empty(((FakeLlm)h.Llm).Requests);
            Assert.Equal(1, h.Chimes.Cues.Count(cue => cue == "ptt_voice_start"));

            RaiseSilenceFrames(h.Recorder, 1000);
            await WaitUntilAsync(
                () => !h.Orch.ConversationActive,
                "conversation did not exit after 60s idle budget expired");

            Assert.Empty(h.Stt.Calls);
            Assert.Empty(((FakeLlm)h.Llm).Requests);
            Assert.Equal(2, h.Recorder.Ends);
            Assert.Equal(CopilotState.Idle, h.Orch.State);
            Assert.Equal(UiState.Ready, h.Orch.Snapshot.State);
            Assert.Equal((false, "idle_timeout"), sink.Conversations[^1]);
            Assert.Equal("Conversation ended (idle timeout)", sink.States[^1].Detail);
            Assert.Equal(1, h.Chimes.Cues.Count(cue => cue == "ptt_voice_start"));
            Assert.Equal(1, h.Chimes.Cues.Count(cue => cue == "ptt_stop"));
            await Task.Delay(350);
            Assert.Equal(2, h.Recorder.Begins);
        }
        finally
        {
            await h.Orch.CloseAsync();
        }
    }

    [Fact]
    public async Task Reset_memory_exits_conversation_before_resetting()
    {
        var cfg = ConversationConfig();
        var sink = new ConversationTestSink();
        var clock = new ConversationTestClock();
        var h = CreateHarness(cfg, sink, clock);
        try
        {
            await h.Orch.ToggleConversationAsync();
            h.Chimes.Clear();

            await h.Orch.HandleActionAsync(new ActionEvent(HotkeyActionKind.ResetMemory, 1.0));

            Assert.False(h.Orch.ConversationActive);
            Assert.Equal(CopilotState.Idle, h.Orch.State);
            Assert.Equal(1, h.Recorder.Ends);
            Assert.Equal((false, "reset"), sink.Conversations[^1]);
            Assert.Single(sink.SessionResets);
            Assert.Contains("ptt_stop", h.Chimes.Cues);
            Assert.Contains("memory_reset", h.Chimes.Cues);
            await Task.Delay(350);
            Assert.Equal(1, h.Recorder.Begins);
        }
        finally
        {
            await h.Orch.CloseAsync();
        }
    }

    [Fact]
    public async Task Switch_profile_exits_conversation_before_switching()
    {
        var cfg = ConversationConfig();
        var sink = new ConversationTestSink();
        var clock = new ConversationTestClock();
        var h = CreateHarness(cfg, sink, clock);
        try
        {
            await h.Orch.ToggleConversationAsync();
            h.Chimes.Clear();

            await h.Orch.HandleActionAsync(new ActionEvent(HotkeyActionKind.SwitchProfile, 1.0));

            Assert.False(h.Orch.ConversationActive);
            Assert.Equal(CopilotState.Idle, h.Orch.State);
            Assert.Equal(1, h.Recorder.Ends);
            Assert.NotEqual("poe2", cfg.ActiveProfileKey);
            Assert.Equal((false, "profile_switch"), sink.Conversations[^1]);
            Assert.Contains("ptt_stop", h.Chimes.Cues);
            Assert.Contains("profile_switch", h.Chimes.Cues);
            await Task.Delay(350);
            Assert.Equal(1, h.Recorder.Begins);
        }
        finally
        {
            await h.Orch.CloseAsync();
        }
    }

    [Fact]
    public async Task Compact_session_exits_conversation_before_compacting()
    {
        var cfg = ConversationConfig();
        cfg.Llm.CompactIdleSeconds = 0;
        cfg.Profiles["poe2"].HandoffFile = "profiles/poe2_handoff.md";
        var memory = new FakeMemory();
        var llm = new ConversationCompactionLlm();
        var sink = new ConversationTestSink();
        var clock = new ConversationTestClock();
        var h = CreateHarness(cfg, sink, clock, llm: llm, memory: memory);
        try
        {
            await h.Orch.ToggleConversationAsync();
            RaiseUtterance(h.Recorder);
            await WaitUntilAsync(() => h.Stt.Calls.Count == 1, "first turn did not transcribe");
            await h.Orch.WaitForTurnIdleAsync();
            await WaitForListeningAsync(h, 2, "first turn did not re-arm");

            RaiseUtterance(h.Recorder);
            await WaitUntilAsync(() => h.Stt.Calls.Count == 2, "second turn did not transcribe");
            await h.Orch.WaitForTurnIdleAsync();
            Assert.Equal(2, h.Orch.TurnCount);
            Assert.True(h.Orch.ConversationActive);
            h.Chimes.Clear();

            await h.Orch.HandleActionAsync(new ActionEvent(HotkeyActionKind.CompactSession, 1.0));
            await h.Orch.WaitForCompactionIdleAsync();

            Assert.False(h.Orch.ConversationActive);
            Assert.Equal(CopilotState.Idle, h.Orch.State);
            Assert.Equal((false, "compaction"), sink.Conversations[^1]);
            Assert.Equal(1, llm.CompactCalls);
            Assert.Contains("ptt_stop", h.Chimes.Cues);
            await Task.Delay(350);
            Assert.Equal(2, h.Recorder.Begins);
        }
        finally
        {
            await h.Orch.CloseAsync();
        }
    }

    [Fact]
    public async Task Begin_recording_exception_exits_with_audio_error()
    {
        var cfg = ConversationConfig();
        var sink = new ConversationTestSink();
        var clock = new ConversationTestClock();
        var h = CreateHarness(cfg, sink, clock);
        h.Recorder.BeginError = new InvalidOperationException("mic unavailable");
        try
        {
            await h.Orch.ToggleConversationAsync();

            Assert.False(h.Orch.ConversationActive);
            Assert.Equal(CopilotState.Idle, h.Orch.State);
            Assert.Equal(UiState.Ready, h.Orch.Snapshot.State);
            Assert.Contains("audio error", sink.States[^1].Detail, StringComparison.OrdinalIgnoreCase);
            Assert.Equal((false, "audio_error"), sink.Conversations[^1]);
            Assert.Contains("error", h.Chimes.Cues);
            Assert.Equal(1, h.Recorder.Begins);
            Assert.Equal(0, h.Recorder.Ends);
            await Task.Delay(350);
            Assert.Equal(1, h.Recorder.Begins);
        }
        finally
        {
            await h.Orch.CloseAsync();
        }
    }

    [Fact]
    public async Task End_recording_exception_exits_with_audio_error()
    {
        var cfg = ConversationConfig();
        var sink = new ConversationTestSink();
        var clock = new ConversationTestClock();
        var h = CreateHarness(cfg, sink, clock);
        try
        {
            await h.Orch.ToggleConversationAsync();
            h.Recorder.EndError = new InvalidOperationException("mic disconnected");

            RaiseUtterance(h.Recorder);
            await WaitUntilAsync(
                () => !h.Orch.ConversationActive,
                "conversation did not exit on EndRecording failure");

            Assert.Equal(CopilotState.Idle, h.Orch.State);
            Assert.Equal(UiState.Ready, h.Orch.Snapshot.State);
            Assert.Contains("audio error", sink.States[^1].Detail, StringComparison.OrdinalIgnoreCase);
            Assert.Equal((false, "audio_error"), sink.Conversations[^1]);
            Assert.Contains("error", h.Chimes.Cues);
            Assert.Empty(h.Stt.Calls);
            Assert.Empty(((FakeLlm)h.Llm).Requests);
            Assert.Equal(1, h.Recorder.Ends);
            await Task.Delay(350);
            Assert.Equal(1, h.Recorder.Begins);
        }
        finally
        {
            await h.Orch.CloseAsync();
        }
    }

    [Fact]
    public async Task Llm_error_exits_conversation_with_error_event()
    {
        var cfg = ConversationConfig();
        var llm = new FailingLlm();
        var sink = new ConversationTestSink();
        var clock = new ConversationTestClock();
        var h = CreateHarness(cfg, sink, clock, llm: llm);
        try
        {
            await h.Orch.ToggleConversationAsync();
            RaiseUtterance(h.Recorder);
            await WaitUntilAsync(
                () => !h.Orch.ConversationActive,
                "conversation did not exit after LLM failure");

            Assert.Equal(CopilotState.Idle, h.Orch.State);
            Assert.Equal((false, "error"), sink.Conversations[^1]);
            Assert.Contains("error", h.Chimes.Cues);
            Assert.Single(sink.Errors);
            Assert.Single(h.Stt.Calls);
            await Task.Delay(350);
            Assert.Equal(1, h.Recorder.Begins);
        }
        finally
        {
            await h.Orch.CloseAsync();
        }
    }

    [Fact]
    public async Task Close_exits_conversation_and_reaps_listening()
    {
        var cfg = ConversationConfig();
        var sink = new ConversationTestSink();
        var clock = new ConversationTestClock();
        var h = CreateHarness(cfg, sink, clock);
        await h.Orch.ToggleConversationAsync();

        await h.Orch.CloseAsync();

        Assert.True(h.Orch.Closed);
        Assert.False(h.Orch.ConversationActive);
        Assert.Equal(CopilotState.Idle, h.Orch.State);
        Assert.Null(h.Orch.ActiveTurnTask);
        Assert.Equal(1, h.Recorder.Ends);
        await Task.Delay(350);
        Assert.Equal(1, h.Recorder.Begins);
    }

    [Fact]
    public async Task Close_exits_conversation_and_cancels_active_speech()
    {
        var cfg = ConversationConfig();
        var sink = new ConversationTestSink();
        var clock = new ConversationTestClock();
        var h = CreateHarness(cfg, sink, clock, blockPlayer: true);
        await h.Orch.ToggleConversationAsync();
        RaiseUtterance(h.Recorder);
        await h.Player.WaitStarted.Task.WaitAsync(TimeSpan.FromSeconds(3));
        int cancelBefore = h.Player.CancelCalls;

        await h.Orch.CloseAsync();

        Assert.True(h.Orch.Closed);
        Assert.False(h.Orch.ConversationActive);
        Assert.True(h.Player.CancelCalls > cancelBefore);
        Assert.Null(h.Orch.ActiveTurnTask);
        await Task.Delay(350);
        Assert.Equal(1, h.Recorder.Begins);
    }

    [Fact]
    public async Task Auto_idle_compaction_never_fires_while_conversation_active()
    {
        var cfg = ConversationConfig();
        cfg.Llm.CompactIdleSeconds = 1;
        cfg.Llm.CompactAtTurns = 100;
        cfg.Profiles["poe2"].HandoffFile = "profiles/poe2_handoff.md";
        var memory = new FakeMemory();
        var llm = new ConversationCompactionLlm();
        var sink = new ConversationTestSink();
        var clock = new ConversationTestClock();
        var h = CreateHarness(cfg, sink, clock, llm: llm, memory: memory);
        try
        {
            await h.Orch.ToggleConversationAsync();
            RaiseUtterance(h.Recorder);
            await WaitUntilAsync(() => h.Stt.Calls.Count == 1, "first turn did not transcribe");
            await h.Orch.WaitForTurnIdleAsync();
            await WaitForListeningAsync(h, 2, "first turn did not re-arm");

            RaiseUtterance(h.Recorder);
            await WaitUntilAsync(() => h.Stt.Calls.Count == 2, "second turn did not transcribe");
            await h.Orch.WaitForTurnIdleAsync();

            Assert.Equal(2, h.Orch.TurnCount);
            Assert.True(h.Orch.ConversationActive);
            Assert.False(h.Orch.IdleCompactionArmed);

            await Task.Delay(1300);
            Assert.True(h.Orch.ConversationActive);
            Assert.Equal(0, llm.CompactCalls);

            await h.Orch.ToggleConversationAsync();

            Assert.False(h.Orch.ConversationActive);
            Assert.True(h.Orch.IdleCompactionArmed);
            await WaitUntilAsync(
                () => llm.CompactCalls == 1,
                "idle compaction did not fire after conversation exited");
        }
        finally
        {
            await h.Orch.CloseAsync();
        }
    }

    private static float? ConvVadHandler(short[] pcm)
    {
        foreach (short sample in pcm)
        {
            if (Math.Abs((int)sample) > 100)
            {
                return 0.9f;
            }
        }

        return 0.1f;
    }
}

internal sealed class ConversationTestClock : IClock
{
    public double MonotonicSeconds { get; set; } = 100.0;

    public double UnixSeconds { get; set; } = 1000.0;

    public DateTimeOffset UtcNow { get; set; } = new(2026, 12, 19, 0, 0, 0, TimeSpan.Zero);
}

internal sealed class ConversationVadDouble : IVoiceActivityDetector
{
    private int _resetCalls;
    private int _evaluateCalls;
    private int _ensureReadyCalls;

    public bool IsReady { get; set; }

    public string ActiveEngine => IsReady ? "silero_vad" : "rms";

    public Func<short[], float?>? Handler { get; set; }

    public Exception? EvaluateError { get; set; }

    public TaskCompletionSource<bool>? Gate { get; set; }

    public bool Result { get; set; } = true;

    public int ResetCalls => Volatile.Read(ref _resetCalls);

    public int EvaluateCalls => Volatile.Read(ref _evaluateCalls);

    public int EnsureReadyCalls => Volatile.Read(ref _ensureReadyCalls);

    public float? EvaluateFrame(ReadOnlySpan<short> pcm16k)
    {
        Interlocked.Increment(ref _evaluateCalls);
        if (EvaluateError is not null)
        {
            throw EvaluateError;
        }

        return Handler is not null ? Handler(pcm16k.ToArray()) : 0.9f;
    }

    public void Reset()
    {
        Interlocked.Increment(ref _resetCalls);
    }

    public async Task<bool> EnsureReadyAsync(
        IProgress<double>? progress = null,
        CancellationToken ct = default)
    {
        Interlocked.Increment(ref _ensureReadyCalls);
        if (Gate is not null)
        {
            await Gate.Task.WaitAsync(ct).ConfigureAwait(false);
        }

        if (Result)
        {
            IsReady = true;
        }

        return Result;
    }
}

internal sealed class ConversationCompactionLlm : FakeLlm
{
    private int _compactCalls;

    public int CompactCalls => Volatile.Read(ref _compactCalls);

    public override Task<CompactResult> CompactAsync(
        string requestText,
        Func<string, ApplyResult> accept,
        CancellationToken ct,
        double timeoutSeconds)
    {
        Interlocked.Increment(ref _compactCalls);
        return Task.FromResult(new CompactResult(CompactOutcomes.Skipped));
    }
}

internal sealed class ConversationTestSink : IUiEventSink
{
    private readonly object _gate = new();
    private readonly List<(UiState State, PttMode? Mode, string Detail, double? StartedAt)> _states = [];
    private readonly List<(bool Active, string Reason)> _conversations = [];
    private readonly List<UiErrorInfo?> _errors = [];
    private readonly List<(string TurnId, string Text, PttMode Mode, IReadOnlyList<AttachmentSummary> Attachments)> _transcripts = [];
    private readonly List<(string TurnId, string Answer)> _turnDone = [];
    private readonly List<StagingState> _stagings = [];
    private readonly List<(CompactionState State, HandoffInfo? Handoff, int? TurnCount, int? MaxTurns, CompactionMarker? Marker)> _compactions = [];
    private readonly List<(int TurnCount, int MaxTurns)> _sessionResets = [];
    private readonly List<(string ActiveKey, IReadOnlyList<ProfileSummary> Profiles, int TurnCount, int MaxTurns)> _profileChanges = [];

    public event Action<(UiState State, PttMode? Mode, string Detail, double? StartedAt)>? StateEmitted;

    public IReadOnlyList<(UiState State, PttMode? Mode, string Detail, double? StartedAt)> States
    {
        get
        {
            lock (_gate)
            {
                return [.. _states];
            }
        }
    }

    public IReadOnlyList<(bool Active, string Reason)> Conversations
    {
        get
        {
            lock (_gate)
            {
                return [.. _conversations];
            }
        }
    }

    public IReadOnlyList<UiErrorInfo?> Errors
    {
        get
        {
            lock (_gate)
            {
                return [.. _errors];
            }
        }
    }

    public IReadOnlyList<(string TurnId, string Text, PttMode Mode, IReadOnlyList<AttachmentSummary> Attachments)> Transcripts
    {
        get
        {
            lock (_gate)
            {
                return [.. _transcripts];
            }
        }
    }

    public IReadOnlyList<(string TurnId, string Answer)> TurnDone
    {
        get
        {
            lock (_gate)
            {
                return [.. _turnDone];
            }
        }
    }

    public IReadOnlyList<(int TurnCount, int MaxTurns)> SessionResets
    {
        get
        {
            lock (_gate)
            {
                return [.. _sessionResets];
            }
        }
    }

    public void EmitState(UiState state, PttMode? mode = null, string detail = "", double? startedAt = null)
    {
        lock (_gate)
        {
            _states.Add((state, mode, detail, startedAt));
        }

        StateEmitted?.Invoke((state, mode, detail, startedAt));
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
        lock (_gate)
        {
            _transcripts.Add((turnId, text, mode, [.. attachments]));
        }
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
        lock (_gate)
        {
            _turnDone.Add((turnId, answer));
        }
    }

    public void EmitStaging(StagingState staging)
    {
        lock (_gate)
        {
            _stagings.Add(staging);
        }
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
        lock (_gate)
        {
            _profileChanges.Add((activeKey, [.. profiles], turnCount, maxTurns));
        }
    }

    public void EmitEngine(EngineStatus engine)
    {
    }

    public void EmitError(UiErrorInfo? error)
    {
        lock (_gate)
        {
            _errors.Add(error);
        }
    }

    public void EmitSessionReset(int turnCount, int maxTurns)
    {
        lock (_gate)
        {
            _sessionResets.Add((turnCount, maxTurns));
        }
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
        lock (_gate)
        {
            _compactions.Add((state, handoff, turnCount, maxTurns, marker));
        }
    }

    public void EmitWarmup(WarmupProgress progress)
    {
    }

    public void EmitConversation(bool active, string reason = "")
    {
        lock (_gate)
        {
            _conversations.Add((active, reason));
        }
    }
}
