using Backseat.App.Infrastructure;
using Backseat.App.ViewModels;
using Backseat.Core.Contracts;
using Xunit;

namespace Backseat.App.Tests.Ui;

public sealed class LiveViewModelOpenMicTests
{
    [Fact]
    public void Open_mic_snapshot_projects_mode_ready_hint_and_mic_state()
    {
        using var harness = new LiveHarness();
        var vm = harness.ViewModel;
        UiSnapshot openMic = LiveTestData.Ready() with
        {
            Ui = new UiSettingsView { RecordingMode = "open_mic" },
            IsMicMuted = false,
            IsOpenMicActive = true,
        };

        vm.ApplySnapshot(openMic);

        Assert.Equal("open_mic", vm.RecordingMode);
        Assert.Equal("F8 Talk \u00b7 Open Mic \u00b7 F9 + Screenshot", vm.ReadyHint);
        Assert.True(vm.IsOpenMicActive);
        Assert.False(vm.IsMicMuted);

        vm.ApplySnapshot(openMic with { IsMicMuted = true, IsOpenMicActive = false });

        Assert.True(vm.IsMicMuted);
        Assert.False(vm.IsOpenMicActive);
        Assert.Equal("open_mic", vm.RecordingMode);
    }

    [Fact]
    public void Open_mic_snapshot_projects_hands_free_headline_detail_and_pause_state()
    {
        using var harness = new LiveHarness();
        LiveViewModel vm = harness.ViewModel;
        UiSnapshot ready = LiveTestData.Ready() with
        {
            Ui = new UiSettingsView { RecordingMode = "open_mic" },
            Hotkeys = LiveTestData.Hotkeys() with { ToggleMicMute = "CTRL+ALT+M" },
            IsMicMuted = false,
            IsOpenMicActive = true,
        };

        vm.ApplySnapshot(ready);

        Assert.True(vm.IsOpenMicMode);
        Assert.False(vm.IsMicPaused);
        Assert.Equal("CTRL+ALT+M", vm.MicMuteKey);
        Assert.Equal("Hands-free ready", vm.StatusHeadline);
        Assert.Equal("Open mic", vm.DockHeadline);
        Assert.Equal("F8 Talk \u00b7 Open Mic \u00b7 F9 + Screenshot", vm.StatusDetail);
        Assert.Contains("Open Mic listens automatically", vm.TalkHintText, StringComparison.Ordinal);
        Assert.Contains("Hands-free listening resumes", vm.VisionHintText, StringComparison.Ordinal);

        vm.ApplySnapshot(ready with { State = UiState.Listening, RecordingElapsedS = 3 });
        Assert.Equal("Hands-free listening", vm.StatusHeadline);
        Assert.Equal("Listening", vm.DockHeadline);
        Assert.Equal("Pause to send", vm.StatusDetail);

        vm.ApplySnapshot(ready with
        {
            IsMicMuted = true,
            IsOpenMicActive = false,
            Detail = "Microphone paused",
        });
        Assert.True(vm.IsMicPaused);
        Assert.Equal("Open mic paused", vm.StatusHeadline);
        Assert.Equal("Paused", vm.DockHeadline);
        Assert.Equal("Press CTRL+ALT+M to resume", vm.StatusDetail);

        vm.ApplySnapshot(ready with
        {
            IsMicMuted = true,
            IsOpenMicActive = false,
            Hotkeys = LiveTestData.Hotkeys(),
        });
        Assert.Equal(string.Empty, vm.MicMuteKey);
        Assert.Equal("Click the mic button to resume", vm.StatusDetail);

        vm.ApplySnapshot(ready with { State = UiState.Speaking });
        Assert.Equal("Speaking", vm.StatusHeadline);
        Assert.Equal("Speaking", vm.DockHeadline);
        Assert.Equal("Open mic resumes after the answer", vm.StatusDetail);

        vm.ApplySnapshot(ready with { Detail = "Microphone paused" });
        Assert.Equal("Hands-free ready", vm.StatusHeadline);
        Assert.Equal("Open mic", vm.DockHeadline);
        Assert.Equal("F8 Talk \u00b7 Open Mic \u00b7 F9 + Screenshot", vm.StatusDetail);

        vm.ApplySnapshot(ready with
        {
            ConversationActive = true,
            State = UiState.Listening,
            RecordingElapsedS = 4,
        });
        Assert.Equal("Live \u00b7 Listening", vm.StatusHeadline);
        Assert.Equal("Live \u00b7 Listening", vm.DockHeadline);
        Assert.Equal("0:04 \u00b7 Press F8 to end", vm.StatusDetail);
        Assert.Equal("Mic live \u00b7 F8", vm.ConversationPillText);

        vm.ApplySnapshot(ready with { Ui = new UiSettingsView { RecordingMode = "hold" } });
        Assert.False(vm.IsOpenMicMode);
        Assert.Equal("Ready", vm.StatusHeadline);
        Assert.Equal(vm.StatusHeadline, vm.DockHeadline);
    }

    [Fact]
    public async Task Open_mic_toggle_mic_mute_command_calls_orchestrator_and_surfaces_errors()
    {
        using var harness = new LiveHarness();
        LiveViewModel vm = harness.ViewModel;

        await vm.ToggleMicMuteCommand.ExecuteAsync();
        Assert.Equal(1, harness.Orchestrator.ToggleMicMuteCalls);
        Assert.Empty(harness.Toasts.Toasts);

        harness.Orchestrator.OnToggleMicMute = _ =>
            Task.FromException(new InvalidOperationException("boom"));
        await vm.ToggleMicMuteCommand.ExecuteAsync();

        Assert.Equal(2, harness.Orchestrator.ToggleMicMuteCalls);
        ToastItem toast = Assert.Single(harness.Toasts.Toasts);
        Assert.Equal(ToastKind.Error, toast.Kind);
        Assert.Contains("Could not change open mic pause", toast.Message, StringComparison.Ordinal);
        Assert.Contains("boom", toast.Message, StringComparison.Ordinal);
    }
}
