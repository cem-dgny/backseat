using Backseat.Core.Contracts;
using Backseat.Core.Orchestration;
using Backseat.Core.Tests.Config;
using Xunit;

namespace Backseat.Core.Tests.Orchestration;

public sealed class AudioDeviceReloadTests
{
    [Fact]
    public async Task ReloadAudioDevices_reloads_only_non_null_devices_and_logs_info()
    {
        var logger = new RecordingLogger();
        var h = new OrchestratorHarness(logger: logger);
        try
        {
            h.Orch.ReloadAudioDevices("USB Mic", null);

            Assert.Equal(["USB Mic"], h.Recorder.ReloadedInputDevices);
            Assert.Empty(h.Player.ReloadedOutputDevices);
            Assert.Equal("USB Mic", h.Cfg.Audio.InputDevice);
            Assert.Contains(
                logger.Messages,
                message => message.Contains("Reloading input audio device to 'USB Mic'", StringComparison.Ordinal));

            h.Orch.ReloadAudioDevices(null, "Desk Speakers");

            Assert.Single(h.Recorder.ReloadedInputDevices);
            Assert.Equal(["Desk Speakers"], h.Player.ReloadedOutputDevices);
            Assert.Equal("Desk Speakers", h.Cfg.Audio.OutputDevice);
            Assert.Contains(
                logger.Messages,
                message => message.Contains("Reloading output audio device to 'Desk Speakers'", StringComparison.Ordinal));

            h.Orch.ReloadAudioDevices("", "");

            Assert.Equal(["USB Mic", ""], h.Recorder.ReloadedInputDevices);
            Assert.Equal(["Desk Speakers", ""], h.Player.ReloadedOutputDevices);
            Assert.Contains(
                logger.Messages,
                message => message.Contains("Reloading input audio device to 'Default'", StringComparison.Ordinal));
            Assert.Contains(
                logger.Messages,
                message => message.Contains("Reloading output audio device to 'Default'", StringComparison.Ordinal));

            h.Orch.ReloadAudioDevices(null, null);

            Assert.Equal(2, h.Recorder.ReloadedInputDevices.Count);
            Assert.Equal(2, h.Player.ReloadedOutputDevices.Count);
        }
        finally
        {
            await h.Orch.CloseAsync();
        }
    }

    [Fact]
    public async Task ReloadAudioDevices_discards_active_recording_and_returns_to_ready()
    {
        var sink = new FakeSink();
        var logger = new RecordingLogger();
        var h = new OrchestratorHarness(eventSink: sink, logger: logger);
        try
        {
            h.Orch.MarkReady();
            await h.Orch.HandlePttAsync(new PttEvent(PttMode.Vision, PttAction.Press, 1.0));
            Assert.Equal(CopilotState.Recording, h.Orch.State);
            Assert.Equal(PttMode.Vision, h.Orch.ActiveMode);
            Assert.Equal(1, h.Recorder.Begins);

            h.Orch.ReloadAudioDevices("New Mic", null);

            Assert.Equal(CopilotState.Idle, h.Orch.State);
            Assert.Null(h.Orch.ActiveMode);
            Assert.Equal(1, h.Recorder.Ends);
            Assert.Equal(["New Mic"], h.Recorder.ReloadedInputDevices);
            Assert.Equal(UiState.Ready, sink.States[^1].State);
            Assert.Contains(
                logger.Messages,
                message => message.Contains("Input audio device changed while recording", StringComparison.Ordinal));

            await h.RunPttAsync(PttMode.Voice, 2.0, 3.0);

            Assert.Equal(2, h.Recorder.Begins);
            Assert.Equal(2, h.Recorder.Ends);
            Assert.Equal(CopilotState.Idle, h.Orch.State);
        }
        finally
        {
            await h.Orch.CloseAsync();
        }
    }

    [Fact]
    public async Task ReloadAudioDevices_output_only_keeps_active_recording()
    {
        var h = new OrchestratorHarness();
        try
        {
            h.Orch.MarkReady();
            await h.Orch.HandlePttAsync(new PttEvent(PttMode.Vision, PttAction.Press, 1.0));

            h.Orch.ReloadAudioDevices(null, "Desk Speakers");

            Assert.Equal(CopilotState.Recording, h.Orch.State);
            Assert.Equal(PttMode.Vision, h.Orch.ActiveMode);
            Assert.Equal(0, h.Recorder.Ends);
            Assert.Empty(h.Recorder.ReloadedInputDevices);
            Assert.Equal(["Desk Speakers"], h.Player.ReloadedOutputDevices);

            await h.Orch.HandlePttAsync(new PttEvent(PttMode.Vision, PttAction.Release, 2.0));
            await h.Orch.WaitForTurnIdleAsync();
        }
        finally
        {
            await h.Orch.CloseAsync();
        }
    }

    [Fact]
    public async Task ReloadAudioDevices_catches_reload_errors_and_attempts_both_devices()
    {
        var logger = new RecordingLogger();
        var h = new OrchestratorHarness(logger: logger);
        h.Recorder.ReloadInputError = new InvalidOperationException("input boom");
        h.Player.ReloadOutputError = new InvalidOperationException("output boom");
        try
        {
            h.Orch.ReloadAudioDevices("Bad Mic", "Bad Speaker");

            Assert.Equal(["Bad Mic"], h.Recorder.ReloadedInputDevices);
            Assert.Equal(["Bad Speaker"], h.Player.ReloadedOutputDevices);
            Assert.Contains(
                logger.Messages,
                message => message.Contains("Failed to reload input audio device to 'Bad Mic'", StringComparison.Ordinal));
            Assert.Contains(
                logger.Messages,
                message => message.Contains("Failed to reload output audio device to 'Bad Speaker'", StringComparison.Ordinal));
            Assert.Equal(CopilotState.Idle, h.Orch.State);
        }
        finally
        {
            await h.Orch.CloseAsync();
        }
    }
}
