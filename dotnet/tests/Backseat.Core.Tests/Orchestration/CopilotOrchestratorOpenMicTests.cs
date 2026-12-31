using Backseat.Core.Contracts;
using Backseat.Core.Events;
using Backseat.Core.Orchestration;
using Xunit;

namespace Backseat.Core.Tests.Orchestration;

public sealed class CopilotOrchestratorOpenMicTests
{
    private static float[] FloatFrame(float amplitude)
    {
        var frame = new float[480];
        if (amplitude != 0.0f)
        {
            Array.Fill(frame, amplitude);
        }

        return frame;
    }

    private static short[] PcmFrame(short amplitude)
    {
        var frame = new short[480];
        if (amplitude != 0)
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

    private static AppConfig OpenMicConfig(
        bool chimesEnabled = false,
        Action<AudioConfig>? configure = null)
    {
        var cfg = new AppConfig();
        cfg.Audio.RecordingMode = "open_mic";
        cfg.Audio.SilenceDetector = "rms";
        cfg.Audio.SilenceStopMs = 120;
        cfg.Audio.MinSpeechMs = 60;
        cfg.Audio.ChimesEnabled = chimesEnabled;
        configure?.Invoke(cfg.Audio);
        return cfg;
    }

    private static void RaiseIdleSilence(FakeRecorder recorder, int frames = 20)
    {
        short[] silence = PcmFrame(0);
        for (int i = 0; i < frames; i++)
        {
            recorder.RaiseIdleFrame(silence);
        }
    }

    private static void RaiseIdleSpeechOnset(FakeRecorder recorder)
    {
        short[] speech = PcmFrame(3000);
        for (int i = 0; i < 5; i++)
        {
            recorder.RaiseIdleFrame(speech);
        }
    }

    private static void RaiseRecorderFrames(FakeRecorder recorder, float amplitude, int frames)
    {
        float[] frame = FloatFrame(amplitude);
        for (int i = 0; i < frames; i++)
        {
            recorder.RaiseFrame(frame);
        }
    }

    [Fact]
    public async Task Open_mic_does_not_arm_or_trigger_before_mark_ready_then_arms_on_mark_ready()
    {
        var cfg = OpenMicConfig();
        var clock = new MutableClock();
        var bus = new UiEventBus(SnapshotBuilder.CreateInitial(cfg));
        var h = new OrchestratorHarness(cfg: cfg, eventSink: bus, clock: clock);
        try
        {
            Assert.False(h.Orch.IsOpenMicActive);
            Assert.False(h.Recorder.IdleMonitoringEnabled);
            Assert.False(bus.GetSnapshot().IsOpenMicActive);

            RaiseIdleSilence(h.Recorder);
            RaiseIdleSpeechOnset(h.Recorder);

            Assert.Equal(0, h.Recorder.Begins);
            Assert.Equal(CopilotState.Idle, h.Orch.State);
            Assert.Empty(h.Stt.Calls);
            Assert.Empty(((FakeLlm)h.Llm).Requests);
            Assert.False(bus.GetSnapshot().IsOpenMicActive);

            h.Orch.MarkReady();

            Assert.True(h.Orch.IsOpenMicActive);
            Assert.True(h.Recorder.IdleMonitoringEnabled);
            Assert.True(bus.GetSnapshot().IsOpenMicActive);

            RaiseIdleSilence(h.Recorder);
            RaiseIdleSpeechOnset(h.Recorder);

            Assert.Equal(1, h.Recorder.Begins);
            Assert.Equal(CopilotState.Recording, h.Orch.State);
        }
        finally
        {
            await h.Orch.CloseAsync();
        }
    }

    [Fact]
    public async Task Open_mic_does_not_arm_at_mark_ready_while_mic_is_muted_then_arms_on_unmute()
    {
        var cfg = OpenMicConfig();
        var clock = new MutableClock();
        var bus = new UiEventBus(SnapshotBuilder.CreateInitial(cfg));
        var h = new OrchestratorHarness(cfg: cfg, eventSink: bus, clock: clock);
        try
        {
            await h.Orch.SetMicMutedAsync(true);
            h.Orch.MarkReady();

            Assert.True(h.Orch.IsMicMuted);
            Assert.False(h.Orch.IsOpenMicActive);
            Assert.False(h.Recorder.IdleMonitoringEnabled);
            Assert.True(bus.GetSnapshot().IsMicMuted);
            Assert.False(bus.GetSnapshot().IsOpenMicActive);

            RaiseIdleSilence(h.Recorder);
            RaiseIdleSpeechOnset(h.Recorder);
            Assert.Equal(0, h.Recorder.Begins);
            Assert.Equal(CopilotState.Idle, h.Orch.State);

            await h.Orch.SetMicMutedAsync(false);

            Assert.False(h.Orch.IsMicMuted);
            Assert.True(h.Orch.IsOpenMicActive);
            Assert.True(h.Recorder.IdleMonitoringEnabled);
            Assert.True(bus.GetSnapshot().IsOpenMicActive);

            RaiseIdleSilence(h.Recorder);
            RaiseIdleSpeechOnset(h.Recorder);
            Assert.Equal(1, h.Recorder.Begins);
            Assert.Equal(CopilotState.Recording, h.Orch.State);
        }
        finally
        {
            await h.Orch.CloseAsync();
        }
    }

    [Fact]
    public async Task Onset_auto_starts_voice_take_with_preroll_and_silence_auto_stops()
    {
        var cfg = OpenMicConfig();
        var clock = new MutableClock();
        var sink = new FakeSink();
        var h = new OrchestratorHarness(cfg: cfg, eventSink: sink, clock: clock);
        try
        {
            h.Orch.MarkReady();
            Assert.True(h.Orch.IsOpenMicActive);
            Assert.True(h.Recorder.IdleMonitoringEnabled);
            Assert.Contains((false, true), sink.MicStates);

            RaiseIdleSilence(h.Recorder, 20);
            RaiseIdleSpeechOnset(h.Recorder);

            Assert.Equal(CopilotState.Recording, h.Orch.State);
            Assert.Equal(PttMode.Voice, h.Orch.ActiveMode);
            Assert.Equal(1, h.Recorder.Begins);
            Assert.Equal(1, h.Recorder.BeginWithoutPrerollCalls);
            Assert.False(h.Recorder.IdleMonitoringEnabled);
            Assert.Equal(UiState.Listening, h.Orch.Snapshot.State);

            RaiseRecorderFrames(h.Recorder, 0.0f, 4);

            await WaitUntilAsync(
                () => h.Orch.TurnCount == 1 && h.Orch.State == CopilotState.Idle,
                "Open Mic silence auto-stop did not submit the turn");

            Assert.Equal(1, h.Recorder.Ends);
            Assert.Single(h.Stt.Calls);
            float[] audio = h.Stt.Calls[0].Audio;
            Assert.Equal(15 * 480 + h.Recorder.Audio.Length, audio.Length);
            Assert.All(audio[..(10 * 480)], sample => Assert.Equal(0.0f, sample));
            Assert.All(
                audio[(10 * 480)..(15 * 480)],
                sample => Assert.InRange(sample, 0.09f, 0.092f));
            Assert.Equal(h.Recorder.Audio, audio[(15 * 480)..]);
            CopilotRequest request = Assert.Single(((FakeLlm)h.Llm).Requests);
            Assert.Equal(PttMode.Voice, request.Mode);
            Assert.Empty(request.Images);
            Assert.True(h.Recorder.IdleMonitoringEnabled);
        }
        finally
        {
            await h.Orch.CloseAsync();
        }
    }

    [Fact]
    public async Task Open_mic_works_when_tts_is_muted_and_rearms_after_turn()
    {
        var cfg = OpenMicConfig();
        cfg.Audio.TtsMuted = true;
        var clock = new MutableClock();
        var sink = new FakeSink();
        var h = new OrchestratorHarness(
            cfg: cfg,
            eventSink: sink,
            clock: clock,
            transcript: "what is this?");
        try
        {
            h.Orch.MarkReady();
            RaiseIdleSilence(h.Recorder);
            RaiseIdleSpeechOnset(h.Recorder);
            Assert.Equal(CopilotState.Recording, h.Orch.State);

            RaiseRecorderFrames(h.Recorder, 0.0f, 4);
            await WaitUntilAsync(
                () => h.Orch.TurnCount == 1 && h.Orch.State == CopilotState.Idle,
                "Open Mic turn with TTS muted did not complete");

            Assert.True(h.Orch.IsOpenMicActive);
            Assert.True(h.Recorder.IdleMonitoringEnabled);
            Assert.Single(((FakeLlm)h.Llm).Requests);
            Assert.Empty(h.Tts.Synthesized);
            Assert.DoesNotContain("error", h.Chimes.Cues);

            RaiseIdleSilence(h.Recorder);
            RaiseIdleSpeechOnset(h.Recorder);
            Assert.Equal(CopilotState.Recording, h.Orch.State);
            Assert.Equal(2, h.Recorder.Begins);
            Assert.Equal(2, h.Recorder.BeginWithoutPrerollCalls);
        }
        finally
        {
            await h.Orch.CloseAsync();
        }
    }

    [Fact]
    public async Task Half_duplex_tts_echo_gate_pauses_during_playback_and_300ms_cooldown()
    {
        var cfg = OpenMicConfig();
        var clock = new MutableClock { MonotonicSeconds = 100.0 };
        var sink = new FakeSink();
        var h = new OrchestratorHarness(
            cfg: cfg,
            eventSink: sink,
            clock: clock,
            blockPlayer: true);
        try
        {
            h.Orch.MarkReady();
            RaiseIdleSilence(h.Recorder);
            RaiseIdleSpeechOnset(h.Recorder);
            RaiseRecorderFrames(h.Recorder, 0.0f, 4);

            await h.Player.WaitStarted.Task.WaitAsync(TimeSpan.FromSeconds(3));
            Assert.Equal(CopilotState.Speaking, h.Orch.State);
            Assert.False(h.Recorder.IdleMonitoringEnabled);

            RaiseIdleSilence(h.Recorder);
            RaiseIdleSpeechOnset(h.Recorder);
            Assert.Equal(1, h.Recorder.Begins);

            h.Player.Cancel();
            await h.Orch.WaitForTurnIdleAsync();
            Assert.Equal(CopilotState.Idle, h.Orch.State);
            Assert.True(h.Recorder.IdleMonitoringEnabled);

            RaiseIdleSilence(h.Recorder);
            RaiseIdleSpeechOnset(h.Recorder);
            Assert.Equal(1, h.Recorder.Begins);

            clock.MonotonicSeconds = 100.299;
            RaiseIdleSilence(h.Recorder);
            RaiseIdleSpeechOnset(h.Recorder);
            Assert.Equal(1, h.Recorder.Begins);

            clock.MonotonicSeconds = 100.301;
            RaiseIdleSilence(h.Recorder);
            RaiseIdleSpeechOnset(h.Recorder);
            Assert.Equal(2, h.Recorder.Begins);
            Assert.Equal(CopilotState.Recording, h.Orch.State);
        }
        finally
        {
            await h.Orch.CloseAsync();
        }
    }

    [Fact]
    public async Task Open_mic_stays_armed_indefinitely_without_idle_timeout()
    {
        var cfg = OpenMicConfig();
        var clock = new MutableClock();
        var h = new OrchestratorHarness(cfg: cfg, clock: clock);
        try
        {
            h.Orch.MarkReady();
            Assert.True(h.Recorder.IdleMonitoringEnabled);
            clock.MonotonicSeconds += 600.0;
            RaiseIdleSilence(h.Recorder);
            Assert.True(h.Recorder.IdleMonitoringEnabled);
            Assert.True(h.Orch.IsOpenMicActive);
            Assert.Equal(CopilotState.Idle, h.Orch.State);
            Assert.Equal(0, h.Recorder.Begins);
            Assert.Empty(h.Chimes.Cues);

            RaiseIdleSpeechOnset(h.Recorder);
            Assert.Equal(1, h.Recorder.Begins);
            Assert.Equal(CopilotState.Recording, h.Orch.State);
        }
        finally
        {
            await h.Orch.CloseAsync();
        }
    }

    [Fact]
    public async Task F9_vision_during_open_mic_idle_captures_at_press_runs_turn_and_rearms()
    {
        var cfg = OpenMicConfig();
        var clock = new MutableClock { MonotonicSeconds = 100.0 };
        var h = new OrchestratorHarness(cfg: cfg, clock: clock);
        var captureStarted = new TaskCompletionSource<bool>(
            TaskCreationOptions.RunContinuationsAsynchronously);
        h.Screen.Handler = _ =>
        {
            captureStarted.TrySetResult(true);
            return TestItems.Shot([7], 0x7);
        };
        try
        {
            h.Orch.MarkReady();
            await h.Orch.HandlePttAsync(new PttEvent(PttMode.Vision, PttAction.Press, 1.0));

            Assert.Equal(CopilotState.Recording, h.Orch.State);
            Assert.Equal(PttMode.Vision, h.Orch.ActiveMode);
            Assert.Equal(1, h.Recorder.Begins);
            await captureStarted.Task.WaitAsync(TimeSpan.FromSeconds(3));
            Assert.Single(h.Screen.Calls);
            Assert.Equal(0, h.Recorder.Ends);
            Assert.False(h.Recorder.IdleMonitoringEnabled);

            await h.Orch.HandlePttAsync(new PttEvent(PttMode.Vision, PttAction.Release, 2.0));
            await h.Orch.WaitForTurnIdleAsync();

            CopilotRequest request = Assert.Single(((FakeLlm)h.Llm).Requests);
            Assert.Equal(PttMode.Vision, request.Mode);
            CapturedImage image = Assert.Single(request.Images);
            Assert.Equal(new byte[] { 7 }, image.Data);
            Assert.True(h.Recorder.IdleMonitoringEnabled);

            clock.MonotonicSeconds = 101.0;
            RaiseIdleSilence(h.Recorder);
            RaiseIdleSpeechOnset(h.Recorder);
            Assert.Equal(2, h.Recorder.Begins);
            Assert.Equal(CopilotState.Recording, h.Orch.State);
        }
        finally
        {
            await h.Orch.CloseAsync();
        }
    }

    [Fact]
    public async Task F9_vision_during_active_open_mic_utterance_discards_it_and_runs_vision_turn()
    {
        var cfg = OpenMicConfig();
        var clock = new MutableClock();
        var h = new OrchestratorHarness(cfg: cfg, clock: clock);
        var captureStarted = new TaskCompletionSource<bool>(
            TaskCreationOptions.RunContinuationsAsynchronously);
        h.Screen.Handler = _ =>
        {
            captureStarted.TrySetResult(true);
            return TestItems.Shot([9], 0x9);
        };
        try
        {
            h.Orch.MarkReady();
            RaiseIdleSilence(h.Recorder);
            RaiseIdleSpeechOnset(h.Recorder);
            Assert.Equal(CopilotState.Recording, h.Orch.State);
            Assert.Equal(1, h.Recorder.Begins);
            RaiseRecorderFrames(h.Recorder, 0.05f, 2);

            await h.Orch.HandlePttAsync(new PttEvent(PttMode.Vision, PttAction.Press, 5.0));

            Assert.Equal(CopilotState.Recording, h.Orch.State);
            Assert.Equal(PttMode.Vision, h.Orch.ActiveMode);
            Assert.Equal(1, h.Recorder.Ends);
            Assert.Equal(2, h.Recorder.Begins);
            await captureStarted.Task.WaitAsync(TimeSpan.FromSeconds(3));
            Assert.Single(h.Screen.Calls);
            Assert.Empty(h.Stt.Calls);

            await h.Orch.HandlePttAsync(new PttEvent(PttMode.Vision, PttAction.Release, 6.0));
            await h.Orch.WaitForTurnIdleAsync();

            Assert.Single(h.Stt.Calls);
            CopilotRequest request = Assert.Single(((FakeLlm)h.Llm).Requests);
            Assert.Equal(PttMode.Vision, request.Mode);
            Assert.Equal(new byte[] { 9 }, Assert.Single(request.Images).Data);
            Assert.Equal(2, h.Recorder.Ends);
            Assert.True(h.Recorder.IdleMonitoringEnabled);
        }
        finally
        {
            await h.Orch.CloseAsync();
        }
    }

    [Fact]
    public async Task Toggle_mic_mute_mid_utterance_discards_take_pauses_idle_and_explicit_F9_still_works()
    {
        var cfg = OpenMicConfig();
        var bus = new UiEventBus(SnapshotBuilder.CreateInitial(cfg));
        var clock = new MutableClock();
        var h = new OrchestratorHarness(cfg: cfg, eventSink: bus, clock: clock);
        h.Screen.Image = TestItems.Shot([5], 0x5);
        try
        {
            h.Orch.MarkReady();
            Assert.False(bus.GetSnapshot().IsMicMuted);
            Assert.True(bus.GetSnapshot().IsOpenMicActive);

            RaiseIdleSilence(h.Recorder);
            RaiseIdleSpeechOnset(h.Recorder);
            Assert.Equal(CopilotState.Recording, h.Orch.State);
            Assert.Equal(1, h.Recorder.Begins);
            RaiseRecorderFrames(h.Recorder, 0.05f, 2);

            await h.Orch.ToggleMicMuteAsync();

            Assert.True(h.Orch.IsMicMuted);
            Assert.Equal(CopilotState.Idle, h.Orch.State);
            Assert.Null(h.Orch.ActiveMode);
            Assert.Equal(1, h.Recorder.Ends);
            Assert.False(h.Recorder.IdleMonitoringEnabled);
            Assert.False(h.Orch.IsOpenMicActive);
            Assert.True(bus.GetSnapshot().IsMicMuted);
            Assert.False(bus.GetSnapshot().IsOpenMicActive);
            Assert.Empty(h.Stt.Calls);
            Assert.Empty(((FakeLlm)h.Llm).Requests);
            Assert.False(cfg.Audio.TtsMuted);

            RaiseIdleSilence(h.Recorder);
            RaiseIdleSpeechOnset(h.Recorder);
            Assert.Equal(1, h.Recorder.Begins);
            Assert.Equal(CopilotState.Idle, h.Orch.State);

            await h.Orch.HandlePttAsync(new PttEvent(PttMode.Vision, PttAction.Press, 1.0));
            await h.Orch.HandlePttAsync(new PttEvent(PttMode.Vision, PttAction.Release, 2.0));
            await h.Orch.WaitForTurnIdleAsync();

            Assert.Equal(2, h.Recorder.Begins);
            Assert.Single(h.Stt.Calls);
            CopilotRequest request = Assert.Single(((FakeLlm)h.Llm).Requests);
            Assert.Equal(PttMode.Vision, request.Mode);
            Assert.Equal(new byte[] { 5 }, Assert.Single(request.Images).Data);
            Assert.True(h.Orch.IsMicMuted);
            Assert.False(h.Recorder.IdleMonitoringEnabled);
            Assert.False(cfg.Audio.TtsMuted);

            clock.MonotonicSeconds = 101.0;
            await h.Orch.SetMicMutedAsync(false);

            Assert.False(h.Orch.IsMicMuted);
            Assert.True(h.Recorder.IdleMonitoringEnabled);
            Assert.True(h.Orch.IsOpenMicActive);
            Assert.False(bus.GetSnapshot().IsMicMuted);
            Assert.True(bus.GetSnapshot().IsOpenMicActive);

            RaiseIdleSilence(h.Recorder);
            RaiseIdleSpeechOnset(h.Recorder);
            Assert.Equal(3, h.Recorder.Begins);
            Assert.Equal(CopilotState.Recording, h.Orch.State);
        }
        finally
        {
            await h.Orch.CloseAsync();
        }
    }

    [Fact]
    public async Task Hot_reload_into_and_out_of_open_mic_arms_disarms_and_discards_active_take()
    {
        var cfg = new AppConfig();
        cfg.Audio.RecordingMode = "hold";
        cfg.Audio.SilenceDetector = "rms";
        cfg.Audio.SilenceStopMs = 120;
        cfg.Audio.MinSpeechMs = 60;
        cfg.Audio.ChimesEnabled = false;
        var sink = new FakeSink();
        var h = new OrchestratorHarness(cfg: cfg, eventSink: sink);
        try
        {
            h.Orch.MarkReady();
            Assert.False(h.Recorder.IdleMonitoringEnabled);
            Assert.False(h.Orch.IsOpenMicActive);

            cfg.Audio.RecordingMode = "open_mic";
            h.Orch.ReloadAudioConfiguration();

            Assert.True(h.Recorder.IdleMonitoringEnabled);
            Assert.True(h.Orch.IsOpenMicActive);
            Assert.Contains((false, true), sink.MicStates);

            RaiseIdleSilence(h.Recorder);
            RaiseIdleSpeechOnset(h.Recorder);
            Assert.Equal(CopilotState.Recording, h.Orch.State);
            Assert.Equal(1, h.Recorder.Begins);
            RaiseRecorderFrames(h.Recorder, 0.05f, 2);

            cfg.Audio.RecordingMode = "hold";
            h.Orch.ReloadAudioConfiguration();

            Assert.Equal(CopilotState.Idle, h.Orch.State);
            Assert.Null(h.Orch.ActiveMode);
            Assert.Equal(1, h.Recorder.Ends);
            Assert.False(h.Recorder.IdleMonitoringEnabled);
            Assert.False(h.Orch.IsOpenMicActive);
            Assert.Empty(h.Stt.Calls);
            Assert.Empty(((FakeLlm)h.Llm).Requests);
            Assert.Equal((false, false), sink.MicStates[^1]);

            cfg.Audio.RecordingMode = "open_mic";
            h.Orch.ReloadAudioConfiguration();

            Assert.True(h.Recorder.IdleMonitoringEnabled);
            Assert.True(h.Orch.IsOpenMicActive);
            RaiseIdleSilence(h.Recorder);
            RaiseIdleSpeechOnset(h.Recorder);
            Assert.Equal(2, h.Recorder.Begins);
            Assert.Equal(CopilotState.Recording, h.Orch.State);
        }
        finally
        {
            await h.Orch.CloseAsync();
        }
    }

    [Fact]
    public async Task F8_conversation_refuses_when_tts_muted_while_open_mic_stays_active()
    {
        var cfg = OpenMicConfig();
        cfg.Audio.TtsMuted = true;
        var sink = new FakeSink();
        var h = new OrchestratorHarness(cfg: cfg, eventSink: sink);
        try
        {
            h.Orch.MarkReady();
            await h.Orch.ToggleConversationAsync();

            Assert.False(h.Orch.ConversationActive);
            Assert.Equal(CopilotState.Idle, h.Orch.State);
            Assert.Equal(0, h.Recorder.Begins);
            Assert.True(h.Orch.IsOpenMicActive);
            Assert.True(h.Recorder.IdleMonitoringEnabled);
            Assert.Contains((false, "muted"), sink.Conversations);

            RaiseIdleSilence(h.Recorder);
            RaiseIdleSpeechOnset(h.Recorder);
            Assert.Equal(1, h.Recorder.Begins);
            Assert.Equal(CopilotState.Recording, h.Orch.State);
        }
        finally
        {
            await h.Orch.CloseAsync();
        }
    }

    [Fact]
    public async Task F8_conversation_exit_rearms_open_mic_and_remains_separate()
    {
        var cfg = OpenMicConfig();
        var sink = new FakeSink();
        var h = new OrchestratorHarness(cfg: cfg, eventSink: sink);
        try
        {
            h.Orch.MarkReady();
            await h.Orch.ToggleConversationAsync();

            Assert.True(h.Orch.ConversationActive);
            Assert.Equal(CopilotState.Recording, h.Orch.State);
            Assert.Equal(1, h.Recorder.Begins);
            Assert.False(h.Recorder.IdleMonitoringEnabled);
            Assert.False(h.Orch.IsOpenMicActive);

            await h.Orch.ExitConversationAsync("manual");

            Assert.False(h.Orch.ConversationActive);
            Assert.Equal(CopilotState.Idle, h.Orch.State);
            Assert.True(h.Recorder.IdleMonitoringEnabled);
            Assert.True(h.Orch.IsOpenMicActive);
            Assert.Contains((true, "started"), sink.Conversations);
            Assert.Contains((false, "manual"), sink.Conversations);
        }
        finally
        {
            await h.Orch.CloseAsync();
        }
    }

    [Fact]
    public async Task Vad_warmup_failure_status_sets_last_error_and_explicit_retry_clears_it()
    {
        var cfg = OpenMicConfig(configure: audio =>
        {
            audio.SilenceDetector = "vad";
            audio.TtsMuted = true;
        });
        var clock = new MutableClock();
        var vad = new ConversationVadDouble
        {
            IsReady = false,
            Result = false,
        };
        var h = new OrchestratorHarness(cfg: cfg, clock: clock, vad: vad);
        try
        {
            h.Orch.MarkReady();
            h.Orch.ReportVadWarmupStatus(
                false,
                "Silero VAD unavailable at startup; using RMS volume fallback.");

            Assert.False(vad.IsReady);
            Assert.NotNull(h.Orch.LastError);
            Assert.Contains("VAD", h.Orch.LastError, StringComparison.OrdinalIgnoreCase);
            Assert.Equal(0, vad.EnsureReadyCalls);

            vad.Result = true;
            await h.Orch.RetryVadWarmupAsync();

            Assert.Equal(1, vad.EnsureReadyCalls);
            Assert.True(vad.IsReady);
            Assert.Null(h.Orch.LastError);
        }
        finally
        {
            await h.Orch.CloseAsync();
        }
    }

    [Fact]
    public async Task Mode_chime_pauses_open_mic_onset_during_playback_and_300ms_cooldown()
    {
        var cfg = OpenMicConfig(chimesEnabled: true);
        var clock = new MutableClock { MonotonicSeconds = 100.0 };
        var h = new OrchestratorHarness(cfg: cfg, clock: clock);
        try
        {
            h.Orch.MarkReady();
            await h.Orch.HandleActionAsync(
                new ActionEvent(HotkeyActionKind.SnapVision, 1.0));
            Assert.Contains("snap:1", h.Chimes.Cues);

            RaiseIdleSilence(h.Recorder);
            RaiseIdleSpeechOnset(h.Recorder);
            Assert.Equal(0, h.Recorder.Begins);

            clock.MonotonicSeconds = 100.354;
            RaiseIdleSilence(h.Recorder);
            RaiseIdleSpeechOnset(h.Recorder);
            Assert.Equal(0, h.Recorder.Begins);

            clock.MonotonicSeconds = 100.356;
            RaiseIdleSilence(h.Recorder);
            RaiseIdleSpeechOnset(h.Recorder);
            Assert.Equal(1, h.Recorder.Begins);
            Assert.Equal(CopilotState.Recording, h.Orch.State);
        }
        finally
        {
            await h.Orch.CloseAsync();
        }
    }

    private sealed class MutableClock : IClock
    {
        public double MonotonicSeconds { get; set; } = 100.0;

        public double UnixSeconds { get; set; } = 1000.0;

        public DateTimeOffset UtcNow { get; set; } = new(2026, 12, 19, 0, 0, 0, TimeSpan.Zero);
    }
}
