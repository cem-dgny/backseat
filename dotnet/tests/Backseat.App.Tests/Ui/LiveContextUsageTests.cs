using Backseat.App.ViewModels;
using Backseat.Core.Contracts;
using Xunit;

namespace Backseat.App.Tests.Ui;

public sealed class LiveContextUsageTests
{
    private static ContextUsageInfo Usage(long total, long? window) => new()
    {
        InputTokens = total,
        OutputTokens = 0,
        CacheReadTokens = 0,
        CacheCreationTokens = 0,
        ThinkingTokens = 0,
        TotalTokens = total,
        ContextWindowTokens = window,
        IsEstimatedWindow = window is not null,
        Model = "gemini-4-neon-low",
    };

    [Fact]
    public void Live_header_and_companion_track_context_usage_and_clear()
    {
        using var harness = new LiveHarness();
        LiveViewModel vm = harness.ViewModel;
        var changed = new List<string>();
        vm.PropertyChanged += (_, args) =>
        {
            if (args.PropertyName is not null)
            {
                changed.Add(args.PropertyName);
            }
        };

        UiSnapshot ready = LiveTestData.Ready() with { TurnCount = 2 };
        vm.ApplySnapshot(ready);
        Assert.False(vm.ShowHeaderContextUsage);
        Assert.False(vm.ShowHeaderContextWarningPill);
        Assert.Equal(0, vm.ContextUsagePercent);
        Assert.Equal(string.Empty, vm.HeaderContextText);
        Assert.Equal(string.Empty, vm.HeaderContextPercentText);
        Assert.Equal("Context usage", vm.HeaderContextAutomationName);
        Assert.Equal("No token usage yet", vm.ContextUsageTooltip);
        Assert.Equal(96.0, vm.HeaderContextColumnWidth);
        Assert.Null(vm.ContextUsage);
        Assert.False(vm.Companion.HasContextUsage);
        Assert.Equal("2 / 20 turns", vm.Companion.SessionTurnsText);
        Assert.Equal("No usage yet", vm.Companion.ContextUsageText);
        Assert.False(vm.Companion.ShowContextUsageBar);

        changed.Clear();
        ContextUsageInfo known = Usage(14_200, 1_000_000);
        vm.ApplySnapshot(ready with { ContextUsage = known });
        Assert.False(vm.ShowHeaderContextUsage);
        Assert.False(vm.ShowHeaderContextWarningPill);
        Assert.Same(known, vm.ContextUsage);
        Assert.Equal(1, vm.ContextUsagePercent);
        Assert.Equal("14.2k \u00b7 1%", vm.HeaderContextText);
        Assert.Equal("1%", vm.HeaderContextPercentText);
        Assert.Equal("Context usage: 14.2k \u00b7 1%", vm.HeaderContextAutomationName);
        Assert.Equal("Input: 14.2k\nOutput: 0\nCache read: 0\nWindow: 1M".Replace("\n", Environment.NewLine), vm.ContextUsageTooltip);
        Assert.Equal("14.2k / 1M (1%)", vm.Companion.ContextUsageText);
        Assert.Equal(1, vm.Companion.ContextUsagePercent);
        Assert.True(vm.Companion.ShowContextUsageBar);
        Assert.Equal(Backseat.App.Infrastructure.ContextUsageBand.Normal, vm.Companion.ContextUsageBand);
        Assert.Contains(nameof(LiveViewModel.HeaderContextText), changed);
        Assert.Contains(nameof(LiveViewModel.HeaderContextAutomationName), changed);
        Assert.Contains(nameof(LiveViewModel.ShowHeaderContextUsage), changed);
        Assert.Contains(nameof(LiveViewModel.ShowHeaderContextWarningPill), changed);
        Assert.Contains(nameof(LiveViewModel.HeaderContextPercentText), changed);
        Assert.Contains(nameof(LiveViewModel.ContextUsage), changed);

        changed.Clear();
        vm.SetAdaptiveState(Backseat.App.Infrastructure.AdaptiveState.Compact);
        Assert.Equal(76.0, vm.HeaderContextColumnWidth);
        Assert.False(vm.ShowHeaderContextUsage);
        Assert.False(vm.ShowHeaderContextWarningPill);
        Assert.True(vm.ShowCompanionToggle);
        Assert.False(vm.IsCompanionInlineVisible);
        Assert.True(vm.IsCompanionDrawerVisible);
        Assert.Contains(nameof(LiveViewModel.HeaderContextColumnWidth), changed);

        vm.ApplySnapshot(ready with { ContextUsage = Usage(14_200, null) });
        Assert.Equal("14.2k ctx", vm.HeaderContextText);
        Assert.Equal(string.Empty, vm.HeaderContextPercentText);
        Assert.False(vm.ShowHeaderContextWarningPill);
        Assert.Equal("14.2k tokens", vm.Companion.ContextUsageText);
        Assert.False(vm.Companion.ShowContextUsageBar);
        Assert.Equal(0, vm.Companion.ContextUsagePercent);
        Assert.Equal("Input: 14.2k\nOutput: 0\nCache read: 0\nWindow: Unknown".Replace("\n", Environment.NewLine), vm.Companion.ContextUsageTooltip);

        vm.ApplySnapshot(ready with { ContextUsage = null });
        Assert.False(vm.ShowHeaderContextUsage);
        Assert.False(vm.ShowHeaderContextWarningPill);
        Assert.Equal(string.Empty, vm.HeaderContextText);
        Assert.Equal(string.Empty, vm.HeaderContextPercentText);
        Assert.Null(vm.ContextUsage);
        Assert.False(vm.Companion.HasContextUsage);
        Assert.False(vm.Companion.ShowContextUsageBar);
        Assert.Equal("No usage yet", vm.Companion.ContextUsageText);
    }

    [Fact]
    public void Header_context_warning_pill_is_hidden_at_50_percent_and_visible_at_51_percent()
    {
        using var harness = new LiveHarness();
        LiveViewModel vm = harness.ViewModel;
        UiSnapshot ready = LiveTestData.Ready();

        vm.ApplySnapshot(ready with { ContextUsage = Usage(50, 100) });
        Assert.Equal(50, vm.ContextUsagePercent);
        Assert.False(vm.ShowHeaderContextWarningPill);
        Assert.False(vm.ShowHeaderContextUsage);
        Assert.Equal("50%", vm.HeaderContextPercentText);

        vm.ApplySnapshot(ready with { ContextUsage = Usage(51, 100) });
        Assert.Equal(51, vm.ContextUsagePercent);
        Assert.True(vm.ShowHeaderContextWarningPill);
        Assert.True(vm.ShowHeaderContextUsage);
        Assert.Equal("51%", vm.HeaderContextPercentText);
        Assert.Equal(Backseat.App.Infrastructure.ContextUsageBand.Normal, vm.ContextUsageBand);

        vm.ApplySnapshot(ready with { ContextUsage = Usage(80, 100) });
        Assert.True(vm.ShowHeaderContextWarningPill);
        Assert.Equal(Backseat.App.Infrastructure.ContextUsageBand.Warning, vm.ContextUsageBand);

        vm.ApplySnapshot(ready with { ContextUsage = Usage(95, 100) });
        Assert.True(vm.ShowHeaderContextWarningPill);
        Assert.Equal(Backseat.App.Infrastructure.ContextUsageBand.Critical, vm.ContextUsageBand);

        vm.ApplySnapshot(ready with { ContextUsage = Usage(50_000, null) });
        Assert.False(vm.ShowHeaderContextWarningPill);
        Assert.Equal(string.Empty, vm.HeaderContextPercentText);
    }

    [Fact]
    public void Live_ui_settings_map_tap_mode_and_speak_without_persisting()
    {
        var config = new LiveFakeConfigService();
        using var harness = new LiveHarness(configService: config);
        LiveViewModel vm = harness.ViewModel;

        vm.ApplySnapshot(LiveTestData.Ready() with
        {
            Ui = new UiSettingsView { RecordingMode = "tap_silence", SpeakTypedReplies = true },
        });
        Assert.Equal("tap_silence", vm.RecordingMode);
        Assert.True(vm.IsTapMode);
        Assert.True(vm.SpeakTypedReplies);
        Assert.Empty(config.Patches);

        vm.ApplySnapshot(LiveTestData.Ready() with
        {
            Ui = new UiSettingsView { RecordingMode = "hold", SpeakTypedReplies = false },
        });
        Assert.Equal("hold", vm.RecordingMode);
        Assert.False(vm.IsTapMode);
        Assert.False(vm.SpeakTypedReplies);
        Assert.Empty(config.Patches);

        vm.ApplySnapshot(LiveTestData.Ready() with
        {
            Ui = new UiSettingsView { RecordingMode = "TAP_SILENCE", SpeakTypedReplies = false },
        });
        Assert.True(vm.IsTapMode);
    }

    [Fact]
    public void Turn_items_render_typed_and_tap_mode_copy()
    {
        using var harness = new LiveHarness();
        LiveViewModel vm = harness.ViewModel;

        UiSnapshot tapReady = LiveTestData.Ready() with
        {
            Hotkeys = LiveTestData.Hotkeys() with { PttClipboard = "F10" },
            Ui = new UiSettingsView { RecordingMode = "tap_silence" },
            Turns =
            [
                new TurnRecord
                {
                    TurnId = "typed1",
                    Question = "Is this an upgrade?",
                    Answer = "Yes.",
                    Mode = PttMode.Typed,
                    Status = "done",
                },
                new TurnRecord
                {
                    TurnId = "clip1",
                    Question = "Check this",
                    Answer = "Looks good.",
                    Mode = PttMode.Clipboard,
                    Status = "done",
                },
            ],
        };
        vm.ApplySnapshot(tapReady);

        TurnItemViewModel typed = vm.Turns[0];
        Assert.Equal(PttMode.Typed, typed.Mode);
        Assert.Equal("Enter", typed.ModeInfo.Key);
        Assert.Equal("IconEdit", typed.ModeInfo.Icon);
        Assert.Equal("typed", typed.ModeInfo.Word);
        Assert.Equal("Typed", typed.ModeActionText);
        Assert.Equal("Typed question", typed.ModeMetaText);

        TurnItemViewModel clip = vm.Turns[1];
        Assert.Equal("Tapped", clip.ModeActionText);
        Assert.Equal("Tapped F10 with item", clip.ModeMetaText);

        vm.ApplySnapshot(tapReady with
        {
            State = UiState.Listening,
            Mode = PttMode.Clipboard,
            Turns = [],
        });
        TurnItemViewModel pendingTap = Assert.Single(vm.StreamItems.OfType<TurnItemViewModel>());
        Assert.True(pendingTap.IsPending);
        Assert.Equal("Listening", pendingTap.ModeActionText);
        Assert.Equal("Listening F10 with item", pendingTap.ModeMetaText);

        vm.ApplySnapshot(tapReady with { State = UiState.Speaking, Turns = [] });
        TurnItemViewModel pendingTapSpeaking = Assert.Single(vm.StreamItems.OfType<TurnItemViewModel>());
        Assert.Equal("Listening F9 with screen", pendingTapSpeaking.ModeMetaText);

        vm.ApplySnapshot(LiveTestData.Ready() with
        {
            Hotkeys = LiveTestData.Hotkeys() with { PttClipboard = "F10" },
            State = UiState.Listening,
            Mode = PttMode.Clipboard,
            Turns = [],
        });
        TurnItemViewModel pendingHold = Assert.Single(vm.StreamItems.OfType<TurnItemViewModel>());
        Assert.Equal("Holding F10 with item", pendingHold.ModeMetaText);
    }
}
