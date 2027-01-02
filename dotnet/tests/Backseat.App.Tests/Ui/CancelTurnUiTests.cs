using System.Diagnostics;
using System.IO;
using System.Text;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Backseat.App.Controls.Live;
using Backseat.App.Infrastructure;
using Backseat.App.Tests.Infrastructure;
using Backseat.App.ViewModels;
using Backseat.App.Views;
using Backseat.Core.Contracts;
using Xunit;

namespace Backseat.App.Tests.Ui;

public sealed class CancelTurnUiTests
{
    [Fact]
    public void TurnItemViewModel_MarkCancelled_empty_shows_placeholder_and_badge()
    {
        var changed = new HashSet<string>(StringComparer.Ordinal);
        var turn = new TurnItemViewModel("t1");
        turn.PropertyChanged += (_, args) =>
        {
            if (args.PropertyName is not null)
            {
                changed.Add(args.PropertyName);
            }
        };

        turn.Apply(
            LiveTestData.Turn("t1", status: "thinking", answer: string.Empty),
            LiveTestData.Ready() with { State = UiState.Thinking },
            isLast: true,
            isPending: true,
            new HashSet<int>());

        Assert.True(turn.CancelInlineVisible);
        Assert.Equal("Cancel", turn.CancelInlineLabel);
        Assert.Equal("Cancel response (Esc)", turn.CancelInlineTooltip);
        Assert.Equal("Cancel response", turn.CancelInlineAutomationName);
        Assert.False(turn.IsCancelled);
        Assert.False(turn.CancelledBadgeVisible);

        changed.Clear();
        turn.MarkCancelled(
            string.Empty,
            new TurnTimings { SttMs = 120, TotalMs = 640 },
            "gemini-4-neon-low");

        Assert.True(turn.IsCancelled);
        Assert.True(turn.CancelledBadgeVisible);
        Assert.False(turn.IsThinking);
        Assert.False(turn.IsSpeaking);
        Assert.False(turn.IsDone);
        Assert.False(turn.IsStreaming);
        Assert.False(turn.IsPending);
        Assert.False(turn.CancelInlineVisible);
        Assert.False(turn.AnswerVisible);
        Assert.True(turn.ShowPlaceholder);
        Assert.Equal("Response cancelled.", turn.PlaceholderText);
        Assert.False(turn.CanCopy);
        Assert.False(turn.CanReplay);
        Assert.Equal(120, turn.SttMs);
        Assert.Equal(640, turn.TotalMs);
        Assert.Equal("gemini-4-neon-low", turn.Model);

        Assert.Contains(nameof(TurnItemViewModel.IsCancelled), changed);
        Assert.Contains(nameof(TurnItemViewModel.CancelledBadgeVisible), changed);
        Assert.Contains(nameof(TurnItemViewModel.CancelInlineVisible), changed);
        Assert.Contains(nameof(TurnItemViewModel.CancelInlineLabel), changed);
        Assert.Contains(nameof(TurnItemViewModel.CancelInlineTooltip), changed);
        Assert.Contains(nameof(TurnItemViewModel.CancelInlineAutomationName), changed);
        Assert.Contains(nameof(TurnItemViewModel.PlaceholderText), changed);
        Assert.Contains(nameof(TurnItemViewModel.ShowPlaceholder), changed);
    }

    [Fact]
    public void TurnItemViewModel_MarkCancelled_partial_preserves_answer_copy_and_replay()
    {
        var turn = new TurnItemViewModel("t1");
        turn.Apply(
            LiveTestData.Turn("t1", status: "speaking", answer: "First half of "),
            LiveTestData.Ready() with { State = UiState.Speaking },
            isLast: true,
            isPending: false,
            new HashSet<int>());

        Assert.True(turn.CancelInlineVisible);
        Assert.Equal("Stop", turn.CancelInlineLabel);
        Assert.Equal("Stop speaking (Esc)", turn.CancelInlineTooltip);
        Assert.Equal("Stop speaking", turn.CancelInlineAutomationName);
        Assert.True(turn.IsStreaming);

        turn.MarkCancelled(
            "First half of answer",
            new TurnTimings { SttMs = 100, TtftMs = 250, TotalMs = 900 },
            "gemini-4-neon-low");

        Assert.True(turn.IsCancelled);
        Assert.True(turn.CancelledBadgeVisible);
        Assert.False(turn.CancelInlineVisible);
        Assert.False(turn.IsStreaming);
        Assert.True(turn.AnswerVisible);
        Assert.False(turn.ShowPlaceholder);
        Assert.Equal("First half of answer", turn.Answer);
        Assert.True(turn.CanCopy);
        Assert.True(turn.CanReplay);

        // Late tokens must not flip a cancelled turn back to speaking/streaming.
        turn.AppendToken(" late");
        Assert.True(turn.IsCancelled);
        Assert.False(turn.IsSpeaking);
        Assert.False(turn.IsStreaming);
    }

    [Fact]
    public void TurnItemViewModel_Apply_preserves_cancelled_status_when_snapshot_is_ready()
    {
        var turn = new TurnItemViewModel("t1");
        TurnRecord record = LiveTestData.Turn("t1", status: "cancelled", answer: string.Empty);

        turn.Apply(
            record,
            LiveTestData.Ready(),
            isLast: true,
            isPending: false,
            new HashSet<int>());

        Assert.Equal("cancelled", turn.Status);
        Assert.True(turn.IsCancelled);
        Assert.True(turn.CancelledBadgeVisible);
        Assert.False(turn.IsDone);
        Assert.False(turn.IsStreaming);
        Assert.False(turn.CancelInlineVisible);
        Assert.True(turn.ShowPlaceholder);
        Assert.Equal("Response cancelled.", turn.PlaceholderText);

        turn.Apply(
            record,
            LiveTestData.Ready() with { State = UiState.Speaking },
            isLast: true,
            isPending: false,
            new HashSet<int>());

        Assert.True(turn.IsCancelled);
        Assert.False(turn.IsStreaming);
    }

    [Fact]
    public void LiveViewModel_composer_cancel_and_send_toggle_across_states()
    {
        using var harness = new LiveHarness();
        LiveViewModel vm = harness.ViewModel;

        vm.ApplySnapshot(LiveTestData.Ready() with { State = UiState.Starting });
        Assert.False(vm.ShowComposerCancelButton);
        Assert.True(vm.ShowComposerSendButton);
        Assert.False(vm.CanCancelTurn);
        Assert.Equal("Stop speaking (CTRL+SHIFT+X)", vm.StopSpeakingTooltip);

        vm.ApplySnapshot(LiveTestData.Ready());
        Assert.False(vm.ShowComposerCancelButton);
        Assert.True(vm.ShowComposerSendButton);
        Assert.False(vm.CanCancelTurn);
        Assert.Equal("Stop speaking (CTRL+SHIFT+X)", vm.StopSpeakingTooltip);

        vm.ApplySnapshot(LiveTestData.Ready() with { State = UiState.Listening });
        Assert.False(vm.ShowComposerCancelButton);
        Assert.True(vm.ShowComposerSendButton);
        Assert.False(vm.CanCancelTurn);
        Assert.Equal("Stop speaking (CTRL+SHIFT+X)", vm.StopSpeakingTooltip);

        vm.ApplySnapshot(LiveTestData.Ready() with { State = UiState.Thinking });
        Assert.True(vm.ShowComposerCancelButton);
        Assert.False(vm.ShowComposerSendButton);
        Assert.True(vm.CanCancelTurn);
        Assert.Equal("Cancel", vm.ComposerCancelLabel);
        Assert.Equal("Cancel response (Esc or CTRL+SHIFT+X)", vm.ComposerCancelTooltip);
        Assert.Equal("Cancel response (CTRL+SHIFT+X)", vm.StopSpeakingTooltip);
        Assert.True(vm.CancelTurnCommand.CanExecute(null));

        vm.ApplySnapshot(LiveTestData.Ready() with { State = UiState.Speaking });
        Assert.True(vm.ShowComposerCancelButton);
        Assert.False(vm.ShowComposerSendButton);
        Assert.True(vm.CanCancelTurn);
        Assert.Equal("Stop", vm.ComposerCancelLabel);
        Assert.Equal("Stop speaking (Esc or CTRL+SHIFT+X)", vm.ComposerCancelTooltip);
        Assert.Equal("Stop speaking (CTRL+SHIFT+X)", vm.StopSpeakingTooltip);
        Assert.True(vm.CancelTurnCommand.CanExecute(null));

        vm.ApplySnapshot(LiveTestData.Ready() with { State = UiState.Error });
        Assert.False(vm.ShowComposerCancelButton);
        Assert.True(vm.ShowComposerSendButton);
        Assert.False(vm.CanCancelTurn);
        Assert.Equal("Stop speaking (CTRL+SHIFT+X)", vm.StopSpeakingTooltip);
    }

    [Fact]
    public async Task LiveViewModel_CancelTurnCommand_guards_reentry_and_toasts_per_state()
    {
        using var harness = new LiveHarness();
        LiveViewModel vm = harness.ViewModel;
        var gate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        harness.Orchestrator.OnStopSpeaking = () => gate.Task;

        vm.ApplySnapshot(LiveTestData.Ready() with { State = UiState.Thinking });
        Task first = ((AsyncRelayCommand)vm.CancelTurnCommand).ExecuteAsync();

        Assert.True(vm.IsCancelling);
        Assert.False(vm.CanCancelTurn);
        Assert.True(vm.ShowComposerCancelButton);
        Assert.False(vm.ShowComposerSendButton);
        Assert.Equal("Cancelling...", vm.ComposerCancelLabel);
        Assert.False(vm.CancelTurnCommand.CanExecute(null));

        // Second attempt while cancelling must be ignored.
        await ((AsyncRelayCommand)vm.StopSpeakingCommand).ExecuteAsync();
        await ((AsyncRelayCommand)vm.CancelTurnCommand).ExecuteAsync();
        Assert.Equal(1, harness.Orchestrator.StopSpeakingCalls);

        gate.SetResult();
        await first;

        Assert.False(vm.IsCancelling);
        Assert.Equal("Cancelled response", Assert.Single(harness.Toasts.Toasts).Message);
        Assert.Equal(ToastKind.Success, harness.Toasts.Toasts[0].Kind);

        // Error toast when Thinking.
        harness.Toasts.Clear();
        harness.Orchestrator.OnStopSpeaking = () => Task.FromException(new InvalidOperationException("boom"));
        vm.ApplySnapshot(LiveTestData.Ready() with { State = UiState.Thinking });
        await ((AsyncRelayCommand)vm.CancelTurnCommand).ExecuteAsync();
        Assert.False(vm.IsCancelling);
        Assert.Equal("Could not cancel response: boom", Assert.Single(harness.Toasts.Toasts).Message);
        Assert.Equal(ToastKind.Error, harness.Toasts.Toasts[0].Kind);

        // Success and error toasts when Speaking.
        harness.Toasts.Clear();
        harness.Orchestrator.OnStopSpeaking = () => Task.CompletedTask;
        vm.ApplySnapshot(LiveTestData.Ready() with { State = UiState.Speaking });
        await ((AsyncRelayCommand)vm.CancelTurnCommand).ExecuteAsync();
        Assert.Equal("Stopped speaking", Assert.Single(harness.Toasts.Toasts).Message);

        harness.Toasts.Clear();
        harness.Orchestrator.OnStopSpeaking = () => Task.FromException(new InvalidOperationException("nope"));
        await ((AsyncRelayCommand)vm.CancelTurnCommand).ExecuteAsync();
        Assert.Equal("Could not stop speaking: nope", Assert.Single(harness.Toasts.Toasts).Message);
    }

    [Fact]
    public void LiveViewModel_HandleEscape_prioritizes_overlays_before_cancelling_turn()
    {
        using var harness = new LiveHarness();
        LiveViewModel vm = harness.ViewModel;
        vm.ApplySnapshot(LiveTestData.Ready() with { State = UiState.Thinking });

        // Compact overlay drawer with subview open takes priority over cancel.
        vm.SetAdaptiveState(AdaptiveState.Compact, 560);
        vm.IsCompanionOpen = true;
        vm.Companion.NavigateTo(CompanionSubView.EquippedGear);

        Assert.True(vm.HandleEscape());
        Assert.Equal(CompanionSubView.Overview, vm.Companion.ActiveSubView);
        Assert.True(vm.IsCompanionOpen);
        Assert.Equal(0, harness.Orchestrator.StopSpeakingCalls);

        Assert.True(vm.HandleEscape());
        Assert.False(vm.IsCompanionOpen);
        Assert.Equal(0, harness.Orchestrator.StopSpeakingCalls);

        // No overlay left -> cancels active Thinking turn.
        Assert.True(vm.HandleEscape());
        Assert.Equal(1, harness.Orchestrator.StopSpeakingCalls);

        // Ready state -> Escape is not handled.
        vm.ApplySnapshot(LiveTestData.Ready());
        Assert.False(vm.HandleEscape());
        Assert.Equal(1, harness.Orchestrator.StopSpeakingCalls);

        // Inline Companion subview takes priority over cancel too.
        vm.SetAdaptiveState(AdaptiveState.Wide, 1280);
        vm.IsCompanionOpen = true;
        vm.Companion.NavigateTo(CompanionSubView.EquippedGear);
        vm.ApplySnapshot(LiveTestData.Ready() with { State = UiState.Speaking });
        Assert.True(vm.HandleEscape());
        Assert.Equal(CompanionSubView.Overview, vm.Companion.ActiveSubView);
        Assert.Equal(1, harness.Orchestrator.StopSpeakingCalls);

        Assert.True(vm.HandleEscape());
        Assert.Equal(2, harness.Orchestrator.StopSpeakingCalls);
    }

    [Fact]
    public void LiveViewModel_ApplyTurnDone_cancelled_marks_turn_cancelled()
    {
        using var harness = new LiveHarness();
        LiveViewModel vm = harness.ViewModel;
        vm.ApplySnapshot(LiveTestData.Ready() with
        {
            State = UiState.Thinking,
            TurnCount = 0,
            MaxTurns = 20,
            Turns = [LiveTestData.Turn("t1", status: "thinking", answer: "Partial ")],
        });

        bool applied = vm.ApplyTurnDone(new UiTurnDoneEvent(
            "t1",
            "Partial answer",
            new TurnTimings { SttMs = 80, TotalMs = 450 },
            "gemini-4-neon-low",
            TurnCount: 1,
            MaxTurns: 20,
            Cancelled: true));

        Assert.True(applied);
        TurnItemViewModel turn = Assert.Single(vm.Turns);
        Assert.True(turn.IsCancelled);
        Assert.True(turn.CancelledBadgeVisible);
        Assert.False(turn.IsDone);
        Assert.False(turn.IsStreaming);
        Assert.Equal("Partial answer", turn.Answer);
        Assert.Equal(1, vm.TurnCount);
    }

    [Fact]
    public void ChatComposerControl_escape_cancels_active_turn_only_when_allowed()
    {
        RunWithBindingTrace(() =>
        {
            using var harness = new LiveHarness();
            LiveViewModel vm = harness.ViewModel;
            var control = new ChatComposerControl { DataContext = vm };

            vm.ApplySnapshot(LiveTestData.Ready());
            Layout(control, 528, 120);
            Assert.False(control.HandleComposerKey(Key.Escape, ModifierKeys.None));
            Assert.Equal(0, harness.Orchestrator.StopSpeakingCalls);

            vm.ApplySnapshot(LiveTestData.Ready() with { State = UiState.Thinking });
            Layout(control, 528, 120);
            Assert.False(control.HandleComposerKey(Key.Escape, ModifierKeys.Shift));
            Assert.Equal(0, harness.Orchestrator.StopSpeakingCalls);

            Assert.True(control.HandleComposerKey(Key.Escape, ModifierKeys.None));
            Assert.Equal(1, harness.Orchestrator.StopSpeakingCalls);
        });
    }

    [Fact]
    public void LiveView_cancel_states_render_offscreen_at_wide_and_compact_without_overflow_or_binding_errors()
    {
        RunWithBindingTrace(() =>
        {
            using var harness = new LiveHarness();
            LiveViewModel vm = harness.ViewModel;
            var view = new LiveView { DataContext = vm };

            (string Label, UiSnapshot Snapshot, bool ExpectCancel, bool ExpectInlineCancel, bool ExpectCancelledBadge, string? ExpectedText)[] scenarios =
            [
                ("ready", LiveTestData.Ready(), false, false, false, null),
                ("listening", LiveTestData.Ready() with { State = UiState.Listening, MicLevel = 0.4, RecordingElapsedS = 3 }, false, false, false, null),
                (
                    "thinking",
                    LiveTestData.Ready() with
                    {
                        State = UiState.Thinking,
                        Turns = [LiveTestData.Turn("t1", status: "thinking", answer: string.Empty)],
                    },
                    true,
                    true,
                    false,
                    "Thinking..."),
                (
                    "speaking",
                    LiveTestData.Ready() with
                    {
                        State = UiState.Speaking,
                        Turns = [LiveTestData.Turn("t1", status: "speaking", answer: "Streaming reply text")],
                    },
                    true,
                    true,
                    false,
                    "Streaming reply text"),
                (
                    "cancelled-empty",
                    LiveTestData.Ready() with
                    {
                        State = UiState.Ready,
                        Turns = [LiveTestData.Turn("t1", status: "cancelled", answer: string.Empty)],
                    },
                    false,
                    false,
                    true,
                    "Response cancelled."),
                (
                    "cancelled-partial",
                    LiveTestData.Ready() with
                    {
                        State = UiState.Ready,
                        Turns = [LiveTestData.Turn("t1", status: "cancelled", answer: "Partial reply before cancel.")],
                    },
                    false,
                    false,
                    true,
                    "Partial reply before cancel."),
            ];

            string? captureDir = Environment.GetEnvironmentVariable("BACKSEAT_VISUAL_QA_DIR");
            if (!string.IsNullOrWhiteSpace(captureDir))
            {
                Directory.CreateDirectory(captureDir);
            }

            foreach (var scenario in scenarios)
            {
                vm.ApplySnapshot(scenario.Snapshot);

                foreach (int width in new[] { 1280, 560 })
                {
                    // Keep the compact overlay drawer closed while inspecting the 560px stream and composer.
                    vm.IsCompanionOpen = width >= 1200;
                    Layout(view, width, 800);

                    Assert.True(view.ActualWidth <= width + 0.5, $"{scenario.Label} overflowed width at {width}.");
                    Assert.True(view.DesiredSize.Width <= width + 0.5, $"{scenario.Label} desired width overflowed at {width}.");
                    Assert.Equal(
                        Visibility.Collapsed,
                        FindNamed<ScrollViewer>(view, "StreamScroll").ComputedHorizontalScrollBarVisibility);

                    ChatComposerControl composer = Assert.Single(FindVisualChildren<ChatComposerControl>(view));
                    Button send = FindNamed<Button>(composer, "SendButton");
                    Button cancel = FindNamed<Button>(composer, "CancelButton");

                    Assert.Equal(scenario.ExpectCancel ? Visibility.Collapsed : Visibility.Visible, send.Visibility);
                    Assert.Equal(scenario.ExpectCancel ? Visibility.Visible : Visibility.Collapsed, cancel.Visibility);

                    if (scenario.ExpectCancel)
                    {
                        Assert.True(cancel.IsEnabled, $"{scenario.Label} CancelButton should be enabled.");
                        Assert.Equal("CancelMessageButton", AutomationProperties.GetAutomationId(cancel));
                        AssertNoClipping(cancel, view, width, $"{scenario.Label} CancelButton");
                        SolidColorBrush bg = Assert.IsType<SolidColorBrush>(cancel.Background);
                        SolidColorBrush expectedErrorBg = Assert.IsType<SolidColorBrush>(
                            Application.Current!.FindResource("StateErrorBgBrush"));
                        Assert.Equal(expectedErrorBg.Color, bg.Color);
                    }

                    TurnBubbleControl? bubble = FindVisualChildren<TurnBubbleControl>(view).FirstOrDefault();
                    if (bubble is not null)
                    {
                        Button inlineCancel = FindNamed<Button>(bubble, "InlineCancelTurnButton");
                        Assert.Equal(
                            scenario.ExpectInlineCancel ? Visibility.Visible : Visibility.Collapsed,
                            inlineCancel.Visibility);
                        if (scenario.ExpectInlineCancel)
                        {
                            AssertNoClipping(inlineCancel, view, width, $"{scenario.Label} InlineCancelTurnButton");
                        }

                        bool hasCancelledLabel = FindVisualChildren<TextBlock>(bubble)
                            .Any(block => block.Text == "Cancelled" && block.Visibility == Visibility.Visible);
                        Assert.Equal(scenario.ExpectCancelledBadge, hasCancelledLabel);

                        if (scenario.ExpectedText is not null)
                        {
                            Assert.Contains(
                                FindVisualChildren<TextBlock>(bubble),
                                block => block.Text == scenario.ExpectedText && IsEffectivelyVisible(block, view));
                        }

                        if (scenario.Label == "cancelled-partial")
                        {
                            Button copyBtn = FindButton(bubble, "Copy answer");
                            Assert.True(copyBtn.IsEnabled);
                            Assert.Equal(Visibility.Visible, copyBtn.Visibility);
                        }
                    }

                    // Render offscreen via RenderTargetBitmap (zero OS windows opened).
                    var bitmap = new RenderTargetBitmap(width, 800, 96, 96, PixelFormats.Pbgra32);
                    bitmap.Render(view);
                    int stride = width * 4;
                    var pixels = new byte[stride * 800];
                    bitmap.CopyPixels(pixels, stride, 0);
                    Assert.Contains(pixels, value => value != 0);

                    if (!string.IsNullOrWhiteSpace(captureDir))
                    {
                        var encoder = new PngBitmapEncoder();
                        encoder.Frames.Add(BitmapFrame.Create(bitmap));
                        using FileStream stream = File.Create(Path.Combine(captureDir, $"{scenario.Label}-{width}.png"));
                        encoder.Save(stream);
                    }
                }
            }

            // LiveView PreviewKeyDown with Escape cancels an active Thinking turn even when drawer is closed.
            vm.IsCompanionOpen = false;
            vm.ApplySnapshot(LiveTestData.Ready() with { State = UiState.Thinking });
            Layout(view, 1280, 800);
            Assert.False(vm.IsCompanionDrawerVisible);

            using var source = new HwndSource(new HwndSourceParameters("CancelTurnKeyTest")
            {
                ParentWindow = new IntPtr(-3), // HWND_MESSAGE: never visible on any monitor.
            });
            source.RootVisual = view;
            var keyArgs = new KeyEventArgs(Keyboard.PrimaryDevice, source, 0, Key.Escape)
            {
                RoutedEvent = UIElement.PreviewKeyDownEvent,
            };
            view.RaiseEvent(keyArgs);
            Assert.True(keyArgs.Handled);
            Assert.Equal(1, harness.Orchestrator.StopSpeakingCalls);
            source.RootVisual = null;
        });
    }

    private static void AssertNoClipping(FrameworkElement element, FrameworkElement root, double maxWidth, string label)
    {
        Rect bounds = element.TransformToAncestor(root)
            .TransformBounds(new Rect(0, 0, element.ActualWidth, element.ActualHeight));
        Assert.True(bounds.Width > 0 && bounds.Height > 0, $"{label} collapsed to zero bounds at {maxWidth}.");
        Assert.True(bounds.Left >= -0.5, $"{label} clipped on left ({bounds.Left:F1}) at {maxWidth}.");
        Assert.True(bounds.Right <= maxWidth + 0.5, $"{label} clipped on right ({bounds.Right:F1}) at {maxWidth}.");
    }

    private static void RunWithBindingTrace(Action action)
    {
        StaTestApplication.RunOnSta(() =>
        {
            PresentationTraceSources.Refresh();
            TraceSource dataBinding = PresentationTraceSources.DataBindingSource;
            SourceLevels previousLevel = dataBinding.Switch.Level;
            var listener = new BindingTraceListener();
            dataBinding.Listeners.Add(listener);
            dataBinding.Switch.Level = SourceLevels.Warning;
            try
            {
                action();
            }
            finally
            {
                dataBinding.Listeners.Remove(listener);
                dataBinding.Switch.Level = previousLevel;
            }

            Assert.True(
                listener.Messages.Count == 0,
                "WPF binding trace messages:\n" + string.Join("\n", listener.Messages));
        });
    }

    private static void Layout(FrameworkElement element, double width, double height)
    {
        element.Width = width;
        element.Height = height;
        element.ApplyTemplate();
        element.Measure(new Size(width, height));
        element.Arrange(new Rect(0, 0, width, height));
        element.UpdateLayout();
        element.Measure(new Size(width, height));
        element.Arrange(new Rect(0, 0, width, height));
        element.UpdateLayout();
    }

    private static T FindNamed<T>(FrameworkElement root, string name)
        where T : DependencyObject
    {
        object? found = root.FindName(name);
        if (found is T typed)
        {
            return typed;
        }

        throw new InvalidOperationException($"Named element '{name}' was not found on {root.GetType().Name}.");
    }

    private static Button FindButton(FrameworkElement root, string automationName)
    {
        return FindVisualChildren<Button>(root)
            .FirstOrDefault(button => string.Equals(
                AutomationProperties.GetName(button),
                automationName,
                StringComparison.Ordinal))
            ?? throw new InvalidOperationException($"Button '{automationName}' was not found.");
    }

    private static bool IsEffectivelyVisible(DependencyObject element, FrameworkElement root)
    {
        DependencyObject? current = element;
        while (current is not null)
        {
            if (current is UIElement { Visibility: not Visibility.Visible })
            {
                return false;
            }

            if (ReferenceEquals(current, root))
            {
                return true;
            }

            current = VisualTreeHelper.GetParent(current);
        }

        return false;
    }

    private static IEnumerable<T> FindVisualChildren<T>(DependencyObject root)
        where T : DependencyObject
    {
        if (root is T typed)
        {
            yield return typed;
        }

        int count = VisualTreeHelper.GetChildrenCount(root);
        for (int index = 0; index < count; index++)
        {
            DependencyObject child = VisualTreeHelper.GetChild(root, index);
            foreach (T nested in FindVisualChildren<T>(child))
            {
                yield return nested;
            }
        }
    }

    private sealed class BindingTraceListener : TraceListener
    {
        private readonly StringBuilder _buffer = new();

        public List<string> Messages { get; } = [];

        public override void Write(string? message)
        {
            if (!string.IsNullOrEmpty(message))
            {
                _buffer.Append(message);
            }
        }

        public override void WriteLine(string? message)
        {
            Write(message);
            string line = _buffer.ToString();
            _buffer.Clear();
            if (!string.IsNullOrWhiteSpace(line))
            {
                Messages.Add(line);
            }
        }

        public override void Fail(string? message)
        {
            if (!string.IsNullOrWhiteSpace(message))
            {
                Messages.Add(message);
            }
        }
    }
}
