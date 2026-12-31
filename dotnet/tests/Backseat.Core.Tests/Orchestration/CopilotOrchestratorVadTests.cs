using Backseat.Core.Contracts;
using Backseat.Core.Orchestration;
using Xunit;
using AudioListLogger = Backseat.Core.Tests.Audio.ListLogger;

namespace Backseat.Core.Tests.Orchestration;

public sealed class CopilotOrchestratorVadTests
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

    private static AppConfig TapConfig(Action<AudioConfig>? configure = null)
    {
        var cfg = new AppConfig();
        cfg.Audio.RecordingMode = "tap_silence";
        cfg.Audio.SilenceDetector = "vad";
        configure?.Invoke(cfg.Audio);
        return cfg;
    }

    [Fact]
    public async Task Tap_ready_vad_resets_once_drives_speech_and_auto_stops()
    {
        var cfg = TapConfig(audio =>
        {
            audio.SilenceStopMs = 90;
            audio.MinSpeechMs = 60;
        });
        var fake = new FakeVoiceActivityDetector { IsReady = true };
        foreach (float? probability in new float?[]
        {
            0.9f, 0.9f, 0.2f, 0.2f, 0.9f, 0.2f, 0.2f, 0.2f,
        })
        {
            fake.Probabilities.Enqueue(probability);
        }

        var sink = new FakeSink();
        var h = new OrchestratorHarness(cfg: cfg, eventSink: sink, vad: fake);
        try
        {
            await h.Orch.HandlePttAsync(new PttEvent(PttMode.Vision, PttAction.Press, 0.0));

            Assert.Equal(1, fake.ResetCalls);
            Assert.Equal(0, fake.EvaluateCalls);

            float[] quiet = Frame(0.0f);
            h.Recorder.RaiseFrame(quiet);
            h.Recorder.RaiseFrame(quiet);
            h.Recorder.RaiseFrame(quiet);
            h.Recorder.RaiseFrame(quiet);
            Assert.Equal(CopilotState.Recording, h.Orch.State);
            Assert.Equal(0, h.Recorder.Ends);

            h.Recorder.RaiseFrame(quiet);
            h.Recorder.RaiseFrame(quiet);
            h.Recorder.RaiseFrame(quiet);
            Assert.Equal(CopilotState.Recording, h.Orch.State);
            Assert.Equal(0, h.Recorder.Ends);

            h.Recorder.RaiseFrame(quiet);
            await WaitUntilAsync(
                () => h.Orch.TurnCount == 1 && h.Orch.State == CopilotState.Idle,
                "VAD auto-stop did not submit the turn");

            Assert.Equal(1, h.Recorder.Ends);
            Assert.Equal(1, fake.ResetCalls);
            Assert.Equal(8, fake.EvaluateCalls);
            Assert.Single(h.Stt.Calls);
            Assert.Single(((FakeLlm)h.Llm).Requests);
            Assert.Single(sink.TurnDone);
            Assert.Contains("ptt_vision_start", h.Chimes.Cues);
            Assert.Contains("ptt_stop", h.Chimes.Cues);
        }
        finally
        {
            await h.Orch.CloseAsync();
        }
    }

    [Fact]
    public async Task Tap_not_ready_vad_uses_rms_fallback_and_logs_once_across_takes()
    {
        var cfg = TapConfig(audio =>
        {
            audio.SilenceStopMs = 90;
            audio.MinSpeechMs = 60;
        });
        var fake = new FakeVoiceActivityDetector { IsReady = false };
        var logger = new AudioListLogger();
        var sink = new FakeSink();
        var h = new OrchestratorHarness(
            cfg: cfg,
            eventSink: sink,
            logger: logger,
            vad: fake);
        try
        {
            float[] speech = Frame(0.05f);
            float[] silence = Frame(0.0f);
            for (int take = 0; take < 2; take++)
            {
                await h.Orch.HandlePttAsync(
                    new PttEvent(PttMode.Vision, PttAction.Press, take * 10.0));

                h.Recorder.RaiseFrame(speech);
                h.Recorder.RaiseFrame(speech);
                h.Recorder.RaiseFrame(silence);
                h.Recorder.RaiseFrame(silence);
                h.Recorder.RaiseFrame(silence);

                await WaitUntilAsync(
                    () => h.Orch.TurnCount == take + 1 && h.Orch.State == CopilotState.Idle,
                    $"RMS fallback take {take} did not auto-stop");
            }

            Assert.Equal(2, h.Stt.Calls.Count);
            Assert.Equal(2, h.Recorder.Ends);
            Assert.Equal(0, fake.EvaluateCalls);
            Assert.Equal(0, fake.ResetCalls);
            Assert.Equal(
                1,
                logger.Entries.Count(entry => entry.Message.Contains(
                    "Silero VAD is selected but not ready",
                    StringComparison.Ordinal)));
            Assert.DoesNotContain("error", h.Chimes.Cues);
            Assert.DoesNotContain(sink.States, state => state.State == UiState.Error);
            Assert.DoesNotContain(sink.Errors, error => error is not null);
        }
        finally
        {
            await h.Orch.CloseAsync();
        }
    }

    [Fact]
    public async Task Tap_rms_detector_ignores_ready_vad()
    {
        var cfg = TapConfig(audio =>
        {
            audio.SilenceDetector = "rms";
            audio.SilenceStopMs = 90;
            audio.MinSpeechMs = 60;
        });
        var fake = new FakeVoiceActivityDetector
        {
            IsReady = true,
            DefaultProbability = 0.9f,
        };
        var logger = new AudioListLogger();
        var h = new OrchestratorHarness(cfg: cfg, logger: logger, vad: fake);
        try
        {
            await h.Orch.HandlePttAsync(new PttEvent(PttMode.Vision, PttAction.Press, 0.0));

            float[] speech = Frame(0.05f);
            float[] silence = Frame(0.0f);
            h.Recorder.RaiseFrame(speech);
            h.Recorder.RaiseFrame(speech);
            h.Recorder.RaiseFrame(silence);
            h.Recorder.RaiseFrame(silence);
            h.Recorder.RaiseFrame(silence);

            await WaitUntilAsync(
                () => h.Orch.TurnCount == 1 && h.Orch.State == CopilotState.Idle,
                "RMS detector auto-stop did not submit the turn");

            Assert.Equal(0, fake.EvaluateCalls);
            Assert.Equal(0, fake.ResetCalls);
            Assert.DoesNotContain(
                logger.Entries,
                entry => entry.Message.Contains(
                    "Silero VAD is selected but not ready",
                    StringComparison.Ordinal));
        }
        finally
        {
            await h.Orch.CloseAsync();
        }
    }

    [Fact]
    public async Task Hold_press_with_ready_vad_never_resets_or_evaluates()
    {
        var cfg = new AppConfig();
        cfg.Audio.RecordingMode = "hold";
        cfg.Audio.SilenceDetector = "vad";
        var fake = new FakeVoiceActivityDetector { IsReady = true };
        var logger = new AudioListLogger();
        var h = new OrchestratorHarness(cfg: cfg, logger: logger, vad: fake);
        try
        {
            await h.Orch.HandlePttAsync(new PttEvent(PttMode.Voice, PttAction.Press, 0.0));
            float[] speech = Frame(0.05f);
            for (int i = 0; i < 100; i++)
            {
                h.Recorder.RaiseFrame(speech);
            }

            Assert.Equal(CopilotState.Recording, h.Orch.State);
            await h.Orch.HandlePttAsync(new PttEvent(PttMode.Voice, PttAction.Release, 1.0));
            await h.Orch.WaitForTurnIdleAsync();

            Assert.Equal(1, h.Orch.TurnCount);
            Assert.Equal(1, h.Recorder.Begins);
            Assert.Equal(1, h.Recorder.Ends);
            Assert.Equal(0, fake.ResetCalls);
            Assert.Equal(0, fake.EvaluateCalls);
            Assert.DoesNotContain(
                logger.Entries,
                entry => entry.Message.Contains(
                    "Silero VAD is selected but not ready",
                    StringComparison.Ordinal));
        }
        finally
        {
            await h.Orch.CloseAsync();
        }
    }

    [Fact]
    public async Task Second_press_finalizes_and_next_tap_press_resets_vad_again()
    {
        var cfg = TapConfig(audio =>
        {
            audio.SilenceStopMs = 90;
            audio.MinSpeechMs = 60;
        });
        var fake = new FakeVoiceActivityDetector
        {
            IsReady = true,
            DefaultProbability = 0.9f,
        };
        var h = new OrchestratorHarness(cfg: cfg, vad: fake);
        try
        {
            await h.Orch.HandlePttAsync(new PttEvent(PttMode.Vision, PttAction.Press, 0.0));
            Assert.Equal(1, fake.ResetCalls);

            float[] quiet = Frame(0.0f);
            h.Recorder.RaiseFrame(quiet);
            h.Recorder.RaiseFrame(quiet);
            Assert.Equal(2, fake.EvaluateCalls);

            await h.Orch.HandlePttAsync(new PttEvent(PttMode.Vision, PttAction.Press, 1.0));
            await WaitUntilAsync(
                () => h.Orch.TurnCount == 1 && h.Orch.State == CopilotState.Idle,
                "second press did not finalize the first take");

            Assert.Equal(1, fake.ResetCalls);
            Assert.Equal(2, fake.EvaluateCalls);
            h.Recorder.RaiseFrame(quiet);
            Assert.Equal(2, fake.EvaluateCalls);

            await h.Orch.HandlePttAsync(new PttEvent(PttMode.Vision, PttAction.Press, 2.0));
            Assert.Equal(2, fake.ResetCalls);

            await h.Orch.HandlePttAsync(new PttEvent(PttMode.Vision, PttAction.Press, 3.0));
            await WaitUntilAsync(
                () => h.Orch.TurnCount == 2 && h.Orch.State == CopilotState.Idle,
                "next tap take did not finalize");

            Assert.Equal(2, fake.ResetCalls);
            Assert.Equal(2, fake.EvaluateCalls);
            Assert.Equal(2, h.Stt.Calls.Count);
            Assert.Equal(2, h.Recorder.Ends);
        }
        finally
        {
            await h.Orch.CloseAsync();
        }
    }

    [Fact]
    public async Task Evaluate_frame_null_mid_take_falls_back_to_rms_without_aborting()
    {
        var cfg = TapConfig(audio =>
        {
            audio.SilenceStopMs = 90;
            audio.MinSpeechMs = 60;
        });
        var fake = new FakeVoiceActivityDetector { IsReady = true };
        foreach (float? probability in new float?[]
        {
            0.9f, 0.9f, null, 0.1f, 0.1f, 0.1f,
        })
        {
            fake.Probabilities.Enqueue(probability);
        }

        var h = new OrchestratorHarness(cfg: cfg, vad: fake);
        try
        {
            await h.Orch.HandlePttAsync(new PttEvent(PttMode.Vision, PttAction.Press, 0.0));

            float[] quiet = Frame(0.0f);
            float[] loud = Frame(0.05f);
            h.Recorder.RaiseFrame(quiet);
            h.Recorder.RaiseFrame(quiet);
            h.Recorder.RaiseFrame(loud);
            h.Recorder.RaiseFrame(quiet);
            h.Recorder.RaiseFrame(quiet);

            Assert.Equal(CopilotState.Recording, h.Orch.State);
            Assert.Equal(0, h.Recorder.Ends);

            h.Recorder.RaiseFrame(quiet);
            await WaitUntilAsync(
                () => h.Orch.TurnCount == 1 && h.Orch.State == CopilotState.Idle,
                "auto-stop after mid-take null probability did not complete");

            Assert.Equal(6, fake.EvaluateCalls);
            Assert.Equal(1, h.Recorder.Ends);
            Assert.Single(h.Stt.Calls);
        }
        finally
        {
            await h.Orch.CloseAsync();
        }
    }

    [Fact]
    public async Task Evaluate_frame_exception_falls_back_to_rms_and_never_strands_recording()
    {
        var cfg = TapConfig(audio => audio.NoSpeechTimeoutMs = 1000);
        var fake = new FakeVoiceActivityDetector
        {
            IsReady = true,
            EvaluateError = new InvalidOperationException("onnx session disposed"),
        };
        var logger = new AudioListLogger();
        var sink = new FakeSink();
        var h = new OrchestratorHarness(
            cfg: cfg,
            eventSink: sink,
            logger: logger,
            vad: fake);
        try
        {
            await h.Orch.HandlePttAsync(new PttEvent(PttMode.Vision, PttAction.Press, 0.0));

            float[] silence = Frame(0.0f);
            for (int i = 0; i < 33; i++)
            {
                h.Recorder.RaiseFrame(silence);
            }

            Assert.Equal(CopilotState.Recording, h.Orch.State);
            h.Recorder.RaiseFrame(silence);
            await WaitUntilAsync(
                () => h.Orch.State == CopilotState.Idle && h.Recorder.Ends == 1,
                "no-speech timeout did not stop after VAD exceptions");

            Assert.Null(h.Orch.ActiveMode);
            Assert.Equal(UiState.Ready, h.Orch.Snapshot.State);
            Assert.Equal("No speech detected", sink.States[^1].Detail);
            Assert.DoesNotContain("error", h.Chimes.Cues);
            Assert.Equal(34, fake.EvaluateCalls);
            Assert.Equal(
                1,
                logger.Entries.Count(entry => entry.Message.Contains(
                    "falling back to RMS",
                    StringComparison.Ordinal)));
        }
        finally
        {
            await h.Orch.CloseAsync();
        }
    }

    [Fact]
    public async Task Tap_vision_with_ready_vad_captures_screenshot_at_press_before_finalize()
    {
        var cfg = TapConfig(audio =>
        {
            audio.SilenceStopMs = 120;
            audio.MinSpeechMs = 60;
        });
        var fake = new FakeVoiceActivityDetector
        {
            IsReady = true,
            DefaultProbability = 0.9f,
        };
        var h = new OrchestratorHarness(cfg: cfg, vad: fake);
        var captureStarted = new TaskCompletionSource<bool>(
            TaskCreationOptions.RunContinuationsAsynchronously);
        h.Screen.Handler = _ =>
        {
            captureStarted.TrySetResult(true);
            return TestItems.Shot([2], 0x2);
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
                "VAD tap vision turn did not complete");

            Assert.Single(h.Screen.Calls);
            CopilotRequest request = Assert.Single(((FakeLlm)h.Llm).Requests);
            Assert.Equal(PttMode.Vision, request.Mode);
            Assert.Equal(new byte[] { 2 }, Assert.Single(request.Images).Data);
        }
        finally
        {
            await h.Orch.CloseAsync();
        }
    }
}
