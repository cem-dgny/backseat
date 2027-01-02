using Backseat.Core.Contracts;
using Backseat.Core.Events;
using Xunit;

namespace Backseat.Core.Tests.Orchestration;

public sealed class TurnCaptureModeTests
{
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

    [Fact]
    public async Task Typed_and_hold_turns_record_their_capture_modes()
    {
        AppConfig cfg = new();
        var bus = new UiEventBus(SnapshotBuilder.CreateInitial(cfg));
        var h = new OrchestratorHarness(cfg: cfg, eventSink: bus);
        try
        {
            h.Orch.MarkReady();
            Assert.True(await h.Orch.SubmitTextTurnAsync("typed question", false));
            await h.Orch.WaitForTurnIdleAsync();
            Assert.Equal(
                TurnCaptureModes.Typed,
                Assert.Single(bus.GetSnapshot().Turns).CaptureMode);

            await h.Orch.HandlePttAsync(new PttEvent(PttMode.Voice, PttAction.Press, 1.0));
            await h.Orch.HandlePttAsync(new PttEvent(PttMode.Voice, PttAction.Release, 2.0));
            await h.Orch.WaitForTurnIdleAsync();

            IReadOnlyList<TurnRecord> turns = bus.GetSnapshot().Turns;
            Assert.Equal(2, turns.Count);
            Assert.Equal(TurnCaptureModes.Hold, turns[1].CaptureMode);
        }
        finally
        {
            await h.Orch.CloseAsync();
        }
    }

    [Fact]
    public async Task Tap_turn_records_tap_silence_capture_mode()
    {
        AppConfig cfg = new();
        cfg.Audio.RecordingMode = "tap_silence";
        var bus = new UiEventBus(SnapshotBuilder.CreateInitial(cfg));
        var h = new OrchestratorHarness(cfg: cfg, eventSink: bus);
        try
        {
            h.Orch.MarkReady();
            await h.Orch.HandlePttAsync(new PttEvent(PttMode.Voice, PttAction.Press, 1.0));
            await h.Orch.HandlePttAsync(new PttEvent(PttMode.Voice, PttAction.Press, 2.0));
            await h.Orch.WaitForTurnIdleAsync();

            Assert.Equal(
                TurnCaptureModes.Tap,
                Assert.Single(bus.GetSnapshot().Turns).CaptureMode);
        }
        finally
        {
            await h.Orch.CloseAsync();
        }
    }

    [Fact]
    public async Task Open_mic_turn_records_open_mic_capture_mode()
    {
        AppConfig cfg = new();
        cfg.Audio.RecordingMode = "open_mic";
        cfg.Audio.SilenceDetector = "rms";
        cfg.Audio.SilenceStopMs = 120;
        cfg.Audio.MinSpeechMs = 60;
        cfg.Audio.ChimesEnabled = false;
        var clock = new FixedClock();
        var bus = new UiEventBus(SnapshotBuilder.CreateInitial(cfg));
        var h = new OrchestratorHarness(cfg: cfg, eventSink: bus, clock: clock);
        try
        {
            h.Orch.MarkReady();
            short[] silence = PcmFrame(0);
            for (int i = 0; i < 20; i++)
            {
                h.Recorder.RaiseIdleFrame(silence);
            }

            short[] speech = PcmFrame(3000);
            for (int i = 0; i < 5; i++)
            {
                h.Recorder.RaiseIdleFrame(speech);
            }

            float[] frame = new float[480];
            for (int i = 0; i < 4; i++)
            {
                h.Recorder.RaiseFrame(frame);
            }

            await WaitUntilAsync(
                () => h.Orch.TurnCount == 1 && bus.GetSnapshot().Turns.Count == 1,
                "Open Mic turn did not complete");

            TurnRecord turn = Assert.Single(bus.GetSnapshot().Turns);
            Assert.Equal(PttMode.Voice, turn.Mode);
            Assert.Equal(TurnCaptureModes.OpenMic, turn.CaptureMode);
        }
        finally
        {
            await h.Orch.CloseAsync();
        }
    }

    private sealed class FixedClock : IClock
    {
        public double MonotonicSeconds { get; set; } = 100.0;

        public double UnixSeconds => 1000.0;

        public DateTimeOffset UtcNow { get; set; } = new(2026, 12, 19, 0, 0, 0, TimeSpan.Zero);
    }
}
