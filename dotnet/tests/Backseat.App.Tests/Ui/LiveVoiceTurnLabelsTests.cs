using Backseat.App.ViewModels;
using Backseat.Core.Contracts;
using Xunit;

namespace Backseat.App.Tests.Ui;

public sealed class LiveVoiceTurnLabelsTests
{
    private static TurnRecord VoiceTurn(
        string captureMode,
        PttMode mode = PttMode.Voice,
        AttachmentSummary[]? attachments = null,
        string turnId = "turn-voice") => new()
    {
        TurnId = turnId,
        Question = "Yo",
        Answer = "Hello.",
        Mode = mode,
        CaptureMode = captureMode,
        Status = "done",
        Attachments = attachments ?? [],
    };

    [Fact]
    public void Hold_to_talk_label_uses_configured_non_default_hotkey()
    {
        using var harness = new LiveHarness();
        harness.ViewModel.ApplySnapshot(LiveTestData.Ready() with
        {
            Hotkeys = LiveTestData.Hotkeys() with { Conversation = "F6" },
            Ui = new UiSettingsView { RecordingMode = "hold" },
            Turns = [VoiceTurn(TurnCaptureModes.Hold)],
        });

        TurnItemViewModel turn = Assert.Single(harness.ViewModel.Turns);
        Assert.Equal("Held", turn.ModeActionText);
        Assert.Equal("Held F6 with voice", turn.ModeMetaText);
        Assert.DoesNotContain("F8", turn.ModeMetaText, StringComparison.Ordinal);
    }

    [Fact]
    public void Tap_to_talk_label_uses_custom_hotkey()
    {
        using var harness = new LiveHarness();
        harness.ViewModel.ApplySnapshot(LiveTestData.Ready() with
        {
            Hotkeys = LiveTestData.Hotkeys() with
            {
                Conversation = "F6",
                PttVoiceOnly = "F7",
            },
            Ui = new UiSettingsView { RecordingMode = "tap_silence" },
            Turns = [VoiceTurn(TurnCaptureModes.Tap)],
        });

        TurnItemViewModel turn = Assert.Single(harness.ViewModel.Turns);
        Assert.Equal("Tapped", turn.ModeActionText);
        Assert.Equal("Tapped F7 with voice", turn.ModeMetaText);
        Assert.DoesNotContain("F8", turn.ModeMetaText, StringComparison.Ordinal);
    }

    [Fact]
    public void Unbound_voice_hotkeys_use_clean_hold_and_tap_labels_without_placeholder_key()
    {
        using var harness = new LiveHarness();
        harness.ViewModel.ApplySnapshot(LiveTestData.Ready() with
        {
            Hotkeys = LiveTestData.Hotkeys() with
            {
                Conversation = "",
                PttVoiceOnly = "",
            },
            Ui = new UiSettingsView { RecordingMode = "hold" },
            Turns =
            [
                VoiceTurn(TurnCaptureModes.Hold, turnId: "turn-hold"),
                VoiceTurn(TurnCaptureModes.Tap, turnId: "turn-tap"),
            ],
        });

        TurnItemViewModel hold = harness.ViewModel.Turns[0];
        Assert.Equal("Held with voice", hold.ModeMetaText);
        Assert.DoesNotContain("Held Voice", hold.ModeMetaText, StringComparison.Ordinal);

        TurnItemViewModel tap = harness.ViewModel.Turns[1];
        Assert.Equal("Tapped with voice", tap.ModeMetaText);
        Assert.DoesNotContain("Tapped Voice", tap.ModeMetaText, StringComparison.Ordinal);
    }

    [Fact]
    public void Hands_free_open_mic_turn_shows_hands_free_with_and_without_screenshot()
    {
        using var harness = new LiveHarness();
        harness.ViewModel.ApplySnapshot(LiveTestData.Ready() with
        {
            Hotkeys = LiveTestData.Hotkeys() with { Conversation = "F6" },
            Ui = new UiSettingsView { RecordingMode = "open_mic" },
            Turns = [VoiceTurn(TurnCaptureModes.OpenMic)],
        });

        TurnItemViewModel voiceOnly = Assert.Single(harness.ViewModel.Turns);
        Assert.Equal("Hands-free", voiceOnly.ModeActionText);
        Assert.Equal("Hands-free voice", voiceOnly.ModeMetaText);
        Assert.DoesNotContain("Held", voiceOnly.ModeMetaText, StringComparison.Ordinal);
        Assert.DoesNotContain("F8", voiceOnly.ModeMetaText, StringComparison.Ordinal);
        Assert.DoesNotContain("F6", voiceOnly.ModeMetaText, StringComparison.Ordinal);

        harness.ViewModel.ApplySnapshot(LiveTestData.Ready() with
        {
            Hotkeys = LiveTestData.Hotkeys() with { Conversation = "F6" },
            Ui = new UiSettingsView { RecordingMode = "open_mic" },
            Turns =
            [
                VoiceTurn(
                    TurnCaptureModes.OpenMic,
                    PttMode.Voice,
                    [
                        new AttachmentSummary
                        {
                            Kind = "image",
                            Label = "Screen 1",
                            Detail = "1920x1080",
                        },
                    ]),
            ],
        });

        TurnItemViewModel withScreenshot = Assert.Single(harness.ViewModel.Turns);
        Assert.Equal("Hands-free voice + screenshot", withScreenshot.ModeMetaText);
        Assert.DoesNotContain("Held", withScreenshot.ModeMetaText, StringComparison.Ordinal);
    }

    [Fact]
    public void Stored_capture_mode_wins_over_later_recording_mode_changes_and_legacy_turns_fall_back()
    {
        using var harness = new LiveHarness();
        harness.ViewModel.ApplySnapshot(LiveTestData.Ready() with
        {
            Hotkeys = LiveTestData.Hotkeys() with { Conversation = "F6" },
            Ui = new UiSettingsView { RecordingMode = "open_mic" },
            Turns =
            [
                VoiceTurn(TurnCaptureModes.Hold, turnId: "turn-hold"),
                VoiceTurn(string.Empty, turnId: "turn-legacy"),
            ],
        });

        Assert.Equal("Held F6 with voice", harness.ViewModel.Turns[0].ModeMetaText);
        Assert.Equal("Hands-free voice", harness.ViewModel.Turns[1].ModeMetaText);
    }

    [Fact]
    public void Pending_open_mic_turn_shows_listening_hands_free_not_holding()
    {
        using var harness = new LiveHarness();
        harness.ViewModel.ApplySnapshot(LiveTestData.Ready() with
        {
            State = UiState.Listening,
            Mode = PttMode.Voice,
            Ui = new UiSettingsView { RecordingMode = "open_mic" },
            Turns = [],
        });

        TurnItemViewModel pending = Assert.Single(
            harness.ViewModel.StreamItems.OfType<TurnItemViewModel>());
        Assert.Equal("Listening", pending.ModeActionText);
        Assert.Equal("Listening hands-free", pending.ModeMetaText);
        Assert.DoesNotContain("Holding", pending.ModeMetaText, StringComparison.Ordinal);
    }

    [Fact]
    public void Conversation_capture_labels_as_hands_free_conversation()
    {
        using var harness = new LiveHarness();
        harness.ViewModel.ApplySnapshot(LiveTestData.Ready() with
        {
            Ui = new UiSettingsView { RecordingMode = "hold" },
            Turns = [VoiceTurn(TurnCaptureModes.Conversation)],
        });

        TurnItemViewModel turn = Assert.Single(harness.ViewModel.Turns);
        Assert.Equal("Hands-free", turn.ModeActionText);
        Assert.Equal("Hands-free conversation", turn.ModeMetaText);
    }
}
