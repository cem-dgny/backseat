using System.Diagnostics;
using System.IO;
using System.Text;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using Backseat.App.Controls.Common;
using Backseat.App.Controls.Live;
using Backseat.App.Infrastructure;
using Backseat.App.Tests.Infrastructure;
using Backseat.App.Themes;
using Backseat.App.ViewModels;
using Backseat.App.Views;
using Backseat.Core.Contracts;
using Backseat.Core.Llm;
using Xunit;

namespace Backseat.App.Tests.Ui;

public sealed class LiveTurnRetryStaTests
{
    private const string TinyPngBase64 =
        "iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAYAAAAfFcSJAAAADUlEQVR42mP8z8BQDwAFgwJ/lv5cWQAAAABJRU5ErkJggg==";

    private static byte[] TinyPng => Convert.FromBase64String(TinyPngBase64);

    [Fact]
    public void TurnBubble_normal_answered_turn_hides_retry_button()
    {
        RunWithBindingTrace(() =>
        {
            var turn = new TurnItemViewModel("t1");
            turn.Apply(
                new TurnRecord
                {
                    TurnId = "t1",
                    Question = "Should I swap this wand?",
                    Answer = "Yes, it adds significant spell damage.",
                    Mode = PttMode.Typed,
                    Status = "done",
                },
                ReadySnapshot(),
                isLast: true,
                isPending: false,
                new HashSet<int>());

            var control = new TurnBubbleControl { DataContext = turn };
            Layout(control, 640, 400);

            Button retry = FindNamed<Button>(control, "RetryQuestionButton");
            Assert.Equal(Visibility.Collapsed, retry.Visibility);
            StackPanel questionActions = FindNamed<StackPanel>(control, "QuestionActionsPanel");
            Assert.Equal(0, questionActions.Opacity);
        });
    }

    [Fact]
    public void TurnBubble_failed_turn_with_attachments_shows_retry_beside_copy_toggles_busy_and_invokes_command()
    {
        RunWithBindingTrace(() =>
        {
            var retried = new List<string>();
            var copied = new List<string>();
            var preview = new ImagePreview(TinyPng, "image/png", 1920, 1080);

            var turn = new TurnItemViewModel(
                "t-fail-1",
                onCopyQuestion: id => copied.Add(id),
                onRetry: id => retried.Add(id));
            turn.Apply(
                new TurnRecord
                {
                    TurnId = "t-fail-1",
                    Question = "Compare these two wands for my spark setup.",
                    Answer = string.Empty,
                    Mode = PttMode.Vision,
                    Status = "error",
                    ErrorMessage = "Quota exceeded for the current model. Switch models or try again shortly.",
                    Attachments =
                    [
                        new AttachmentSummary
                        {
                            Kind = "image",
                            Label = "Screenshot 1",
                            Detail = "1920x1080",
                            Preview = preview,
                        },
                        new AttachmentSummary
                        {
                            Kind = "clipboard",
                            Label = "Brimstone Weaver",
                            Detail = "Rare Wand",
                        },
                    ],
                },
                ReadySnapshot(),
                isLast: true,
                isPending: false,
                new HashSet<int>());

            var control = new TurnBubbleControl { DataContext = turn };
            Layout(control, 640, 400);

            StackPanel questionActions = FindNamed<StackPanel>(control, "QuestionActionsPanel");
            Assert.Equal(Visibility.Visible, questionActions.Visibility);
            Assert.Equal(1, questionActions.Opacity);

            Button copy = FindButton(questionActions, "Copy question");
            Assert.Equal(Visibility.Visible, copy.Visibility);

            Button retry = FindNamed<Button>(control, "RetryQuestionButton");
            Assert.Equal(Visibility.Visible, retry.Visibility);
            Assert.True(retry.IsEnabled);
            Assert.Equal("Retry failed message", AutomationProperties.GetName(retry));
            Assert.Equal(
                "Resend this message and its original attachments using the current AI model",
                retry.ToolTip);
            Assert.Equal(new Thickness(4, 0, 0, 0), retry.Margin);
            Assert.Contains(FindVisualChildren<IconView>(retry), icon => icon.Icon == "IconRefresh");
            Assert.Contains(FindVisualChildren<TextBlock>(retry), block => block.Text == "Retry");
            Assert.Equal(copy.ActualHeight, retry.ActualHeight, 0.5);

            // Retry appears strictly to the right of Copy on the same row.
            Point copyOrigin = copy.TranslatePoint(new Point(0, 0), questionActions);
            Point retryOrigin = retry.TranslatePoint(new Point(0, 0), questionActions);
            Assert.True(retryOrigin.X >= copyOrigin.X + copy.ActualWidth - 0.5);
            Assert.Equal(copyOrigin.Y, retryOrigin.Y, 0.5);

            // Busy state disables Retry without hiding it or shifting layout height.
            double rowHeightIdle = questionActions.ActualHeight;
            turn.SetTurnInProgress(true);
            Layout(control, 640, 400);
            Assert.Equal(Visibility.Visible, retry.Visibility);
            Assert.False(retry.IsEnabled);
            Assert.Equal(rowHeightIdle, questionActions.ActualHeight, 0.01);

            turn.SetTurnInProgress(false);
            Layout(control, 640, 400);
            Assert.Equal(Visibility.Visible, retry.Visibility);
            Assert.True(retry.IsEnabled);

            copy.Command!.Execute(null);
            retry.Command!.Execute(null);
            Assert.Equal(["t-fail-1"], copied);
            Assert.Equal(["t-fail-1"], retried);

            turn.DisableRetry();
            Layout(control, 640, 400);
            Assert.Equal(Visibility.Visible, retry.Visibility);
            Assert.False(retry.IsEnabled);

            foreach (double width in new[] { 780.0, 560.0 })
            {
                Layout(control, width, 400);
                Assert.True(control.DesiredSize.Width <= width + 0.5);
                Assert.True(control.ActualWidth <= width + 0.5);
            }
        });
    }

    [Fact]
    public void TurnBubble_failed_image_only_turn_shows_retry_and_hides_copy()
    {
        RunWithBindingTrace(() =>
        {
            var retried = new List<string>();
            var turn = new TurnItemViewModel("t-img-only", onRetry: id => retried.Add(id));
            turn.Apply(
                new TurnRecord
                {
                    TurnId = "t-img-only",
                    Question = string.Empty,
                    Answer = string.Empty,
                    Mode = PttMode.Vision,
                    Status = "error",
                    ErrorMessage = "Model timed out.",
                    Attachments =
                    [
                        new AttachmentSummary
                        {
                            Kind = "image",
                            Label = "Screenshot 1",
                            Detail = "1280x720",
                            Preview = new ImagePreview(TinyPng, "image/png", 1280, 720),
                        },
                    ],
                },
                ReadySnapshot(),
                isLast: true,
                isPending: false,
                new HashSet<int>());

            var control = new TurnBubbleControl { DataContext = turn };
            Layout(control, 640, 400);

            StackPanel questionActions = FindNamed<StackPanel>(control, "QuestionActionsPanel");
            Assert.Equal(Visibility.Visible, questionActions.Visibility);
            Assert.Equal(1, questionActions.Opacity);

            Button copy = FindButton(questionActions, "Copy question");
            Assert.Equal(Visibility.Collapsed, copy.Visibility);

            Button retry = FindNamed<Button>(control, "RetryQuestionButton");
            Assert.Equal(Visibility.Visible, retry.Visibility);
            Assert.True(retry.IsEnabled);
            Assert.Equal(new Thickness(0), retry.Margin);
            retry.Command!.Execute(null);
            Assert.Equal(["t-img-only"], retried);
        });
    }

    [Fact]
    public void TurnBubble_failed_empty_turn_without_retryable_content_hides_retry()
    {
        RunWithBindingTrace(() =>
        {
            var turn = new TurnItemViewModel("t-empty");
            turn.Apply(
                new TurnRecord
                {
                    TurnId = "t-empty",
                    Question = "   ",
                    Answer = string.Empty,
                    Mode = PttMode.Clipboard,
                    Status = "error",
                    ErrorMessage = "Request failed.",
                    Attachments =
                    [
                        new AttachmentSummary
                        {
                            Kind = "clipboard",
                            Label = "Expired clip",
                            Detail = "Text",
                        },
                    ],
                },
                ReadySnapshot(),
                isLast: true,
                isPending: false,
                new HashSet<int>());

            var control = new TurnBubbleControl { DataContext = turn };
            Layout(control, 640, 400);

            Assert.False(turn.HasRetryableContent);
            Button retry = FindNamed<Button>(control, "RetryQuestionButton");
            Assert.Equal(Visibility.Collapsed, retry.Visibility);
            StackPanel questionActions = FindNamed<StackPanel>(control, "QuestionActionsPanel");
            Assert.Equal(Visibility.Collapsed, questionActions.Visibility);
        });
    }

    [Fact]
    public void LiveView_failed_turn_retry_wires_into_orchestrator_across_themes_without_overflow()
    {
        RunWithBindingTrace(() =>
        {
            string previousTheme = ThemePaletteService.CurrentThemeKey;
            try
            {
                using var harness = new LiveHarness();
                var preview = new ImagePreview(TinyPng, "image/png", 1920, 1080);
                LiveViewModel vm = harness.ViewModel;
                const string limit = "You've reached Google Gemini's free daily limit. Resets in 2h12m54s.";
                vm.ApplySnapshot(LiveTestData.Ready() with
                {
                    State = UiState.Error,
                    Error = new UiErrorInfo { Message = limit, Hint = "Check agy auth or retry your question." },
                    TurnCount = 1,
                    Turns =
                    [
                        new TurnRecord
                        {
                            TurnId = "t-quota",
                            Question = "Is this wand better than my current weapon for Act 2?",
                            Answer = string.Empty,
                            Mode = PttMode.Vision,
                            Status = "error",
                            ErrorMessage = limit,
                            Attachments =
                            [
                                new AttachmentSummary
                                {
                                    Kind = "image",
                                    Label = "Screenshot 1",
                                    Detail = "1920x1080",
                                    Preview = preview,
                                },
                                new AttachmentSummary
                                {
                                    Kind = "clipboard",
                                    Label = "Brimstone Weaver",
                                    Detail = "Rare Wand",
                                },
                            ],
                        },
                    ],
                });

                var view = new LiveView { DataContext = vm };

                foreach (string theme in new[] { ThemeCatalog.CarbonCobalt, ThemeCatalog.ObsidianAzure })
                {
                    ThemePaletteService.ApplyTheme(theme);
                    foreach ((int width, int height) in new[] { (1280, 820), (760, 800), (560, 800) })
                    {
                        vm.IsCompanionOpen = false;
                        Layout(view, width, height);
                        Assert.DoesNotContain(vm.StreamItems, item => item is ErrorCardViewModel);
                        Button change = FindVisualChildren<Button>(view)
                            .Single(button => Equals(button.Content, "Switch provider"));
                        Rect bounds = change.TransformToAncestor(view)
                            .TransformBounds(new Rect(change.RenderSize));
                        Assert.True(bounds.Width > 0 && bounds.Left >= 0 && bounds.Right <= width);
                        change.Command!.Execute(null);
                        Assert.True(vm.IsCompanionOpen);
                        Assert.True(vm.Companion.IsSessionSubView);
                        Assert.True(vm.Companion.ShowProviderSwitcher);
                        Assert.True(view.ActualWidth <= width + 0.5, $"Overflow at {width} ({theme}).");
                        Assert.True(view.DesiredSize.Width <= width + 0.5, $"Desired overflow at {width} ({theme}).");

                        Button retry = FindVisualChildren<Button>(view)
                            .Single(button => AutomationProperties.GetName(button) == "Retry failed message");
                        Assert.Equal(Visibility.Visible, retry.Visibility);
                        Assert.True(retry.IsEnabled);

                        Rect retryBounds = retry.TransformToAncestor(view)
                            .TransformBounds(new Rect(0, 0, retry.ActualWidth, retry.ActualHeight));
                        Assert.True(retryBounds.Right <= width + 0.5, $"Retry clipped at {width} ({theme}).");
                        Assert.True(retryBounds.Width > 0 && retryBounds.Height > 0);
                    }
                }

                Button retryButton = FindVisualChildren<Button>(view)
                    .Single(button => AutomationProperties.GetName(button) == "Retry failed message");
                retryButton.Command!.Execute(null);

                RetryTurnRequest request = Assert.Single(harness.Orchestrator.RetryCalls);
                Assert.Equal("t-quota", request.TurnId);
                Assert.Equal("Is this wand better than my current weapon for Act 2?", request.Prompt);
                Assert.Equal(PttMode.Vision, request.Mode);
                Assert.Equal(2, request.Attachments.Count);
                Assert.Same(preview, request.Attachments[0].Preview);
            }
            finally
            {
                ThemePaletteService.ApplyTheme(previousTheme);
            }
        });
    }

    [Theory]
    [InlineData("Individual quota reached. Resets in 15m.", "Switch provider")]
    [InlineData("Rate-limit exceeded. Resets in 15m.", "Switch provider")]
    [InlineData("Authentication failed.", "Reset session")]
    public void Standalone_error_banner_uses_the_matching_recovery(string message, string action)
    {
        RunWithBindingTrace(() =>
        {
            using var harness = new LiveHarness();
            var vm = harness.ViewModel;
            vm.ApplySnapshot(LiveTestData.Ready() with
            {
                State = UiState.Error,
                Error = new UiErrorInfo { Message = message, Hint = "Check agy auth." },
            });
            var view = new LiveView { DataContext = vm };
            Layout(view, 560, 800);
            var banner = Assert.Single(FindVisualChildren<ErrorBanner>(view));
            Button button = FindVisualChildren<Button>(banner).Single(b => b.Visibility == Visibility.Visible);
            Assert.Equal(action, button.Content);
            if (action == "Switch provider")
            {
                Assert.False(vm.ErrorCard!.HasHint);
                button.Command!.Execute(null);
                Assert.True(vm.Companion.IsSessionSubView);
            }
            else
            {
                Assert.True(vm.ErrorCard!.HasHint);
                Assert.Same(vm.ResetSessionCommand, button.Command);
            }
        });
    }

    [Theory]
    [InlineData(
        "Individual quota reached. Please upgrade your subscription to increase your limits. Resets in 2h12m54s.",
        "Resets in 2h12m54s")]
    [InlineData(
        "You've reached Google Gemini's free daily limit. Resets in 2h12m54s.",
        "Resets in 2h12m54s")]
    [InlineData("Rate limit exceeded", null)]
    [InlineData("Daily limit reached", null)]
    public void LiveView_provider_limit_failed_turn_shows_switch_provider_once_with_reset_time_and_retry(
        string message,
        string? resetText)
    {
        RunWithBindingTrace(() =>
        {
            using var harness = new LiveHarness();
            LiveViewModel vm = harness.ViewModel;
            var preview = new ImagePreview(TinyPng, "image/png", 1280, 720);
            vm.ApplySnapshot(LiveTestData.Ready() with
            {
                State = UiState.Error,
                TurnCount = 1,
                Turns =
                [
                    new TurnRecord
                    {
                        TurnId = "t-limit",
                        Question = "Is this wand better?",
                        Answer = string.Empty,
                        Mode = PttMode.Vision,
                        Status = "error",
                        ErrorMessage = message,
                        Attachments =
                        [
                            new AttachmentSummary
                            {
                                Kind = "image",
                                Label = "Screenshot 1",
                                Detail = "1280x720",
                                Preview = preview,
                            },
                            new AttachmentSummary
                            {
                                Kind = "clipboard",
                                Label = "Brimstone Weaver",
                                Detail = "Rare Wand",
                            },
                        ],
                    },
                ],
                Error = new UiErrorInfo
                {
                    Message = message,
                    Hint = "Check agy auth or retry your question.",
                },
            });

            var view = new LiveView { DataContext = vm };
            Layout(view, 1280, 800);

            Assert.Null(vm.ErrorCard);
            Assert.DoesNotContain(vm.StreamItems, item => item is ErrorCardViewModel);
            string[] visibleTexts = FindVisualChildren<TextBlock>(view)
                .Where(block => IsEffectivelyVisible(block, view))
                .Select(block => block.Text)
                .ToArray();
            Assert.Contains(visibleTexts, text => text == message);
            if (resetText is not null)
            {
                Assert.Equal(
                    1,
                    visibleTexts.Count(text => text.Contains(resetText, StringComparison.Ordinal)));
            }
            else
            {
                Assert.DoesNotContain(
                    visibleTexts,
                    text => text.Contains("Resets in", StringComparison.OrdinalIgnoreCase));
                Assert.DoesNotContain(visibleTexts, text => text.Contains('\u2014'));
            }

            Button switchProvider = FindVisualChildren<Button>(view)
                .Single(button => IsEffectivelyVisible(button, view)
                    && Equals(button.Content, "Switch provider"));
            Assert.True(switchProvider.IsEnabled);
            Assert.NotNull(switchProvider.Command);

            Button retry = FindVisualChildren<Button>(view)
                .Single(button => AutomationProperties.GetName(button) == "Retry failed message");
            Assert.Equal(Visibility.Visible, retry.Visibility);
            Assert.True(retry.IsEnabled);
            Assert.Contains(visibleTexts, text => text == "Screenshot 1");
            Assert.Contains(visibleTexts, text => text == "Brimstone Weaver");

            switchProvider.Command!.Execute(null);
            Assert.True(vm.IsCompanionOpen);
            Assert.True(vm.Companion.IsSessionSubView);
            Assert.True(vm.Companion.ShowProviderSwitcher);

            retry.Command!.Execute(null);
            RetryTurnRequest request = Assert.Single(harness.Orchestrator.RetryCalls);
            Assert.Equal("t-limit", request.TurnId);
            Assert.Equal("Is this wand better?", request.Prompt);
            Assert.Equal(2, request.Attachments.Count);
        });
    }

    [Fact]
    public void LiveView_network_error_mentioning_quota_service_stays_on_reset_session_recovery()
    {
        RunWithBindingTrace(() =>
        {
            using var harness = new LiveHarness();
            LiveViewModel vm = harness.ViewModel;
            const string message = "Network error connecting to quota service.";
            vm.ApplySnapshot(LiveTestData.Ready() with
            {
                State = UiState.Error,
                Error = new UiErrorInfo
                {
                    Message = message,
                    Hint = "Check agy auth or retry your question.",
                },
            });
            var view = new LiveView { DataContext = vm };
            Layout(view, 560, 800);

            ErrorBanner banner = Assert.Single(
                FindVisualChildren<ErrorBanner>(view),
                item => IsEffectivelyVisible(item, view));
            Button button = FindVisualChildren<Button>(banner)
                .Single(item => IsEffectivelyVisible(item, view));
            Assert.Equal("Reset session", button.Content);
            Assert.Same(vm.ResetSessionCommand, button.Command);
            Assert.True(vm.ErrorCard!.HasHint);
            Assert.Equal("Check agy auth or retry your question.", vm.ErrorCard.Hint);
            Assert.DoesNotContain(
                FindVisualChildren<Button>(view)
                    .Where(item => IsEffectivelyVisible(item, view)),
                item => Equals(item.Content, "Switch provider"));

            vm.ApplySnapshot(LiveTestData.Ready() with
            {
                State = UiState.Error,
                Turns =
                [
                    new TurnRecord
                    {
                        TurnId = "t-net",
                        Question = "Retry?",
                        Answer = string.Empty,
                        Mode = PttMode.Typed,
                        Status = "error",
                        ErrorMessage = message,
                    },
                ],
                Error = new UiErrorInfo
                {
                    Message = message,
                    Hint = "Check agy auth or retry your question.",
                },
            });
            Layout(view, 560, 800);

            TurnItemViewModel failed = Assert.Single(vm.Turns);
            Assert.False(failed.ShowSwitchProvider);
            Assert.True(failed.CanRetry);
            Assert.DoesNotContain(
                FindVisualChildren<Button>(view)
                    .Where(item => IsEffectivelyVisible(item, view)),
                item => Equals(item.Content, "Switch provider"));
            Assert.Contains(
                FindVisualChildren<TextBlock>(view)
                    .Where(item => IsEffectivelyVisible(item, view))
                    .Select(item => item.Text),
                text => text == message);
        });
    }

    [Fact]
    public void Switch_provider_from_banner_and_failed_turn_focuses_visible_provider_picker()
    {
        RunWithBindingTrace(() =>
        {
            const string limit =
                "Individual quota reached. Please upgrade your subscription to increase your limits. Resets in 2h12m54s.";
            foreach ((string source, int width) in new[]
                     {
                         ("banner", 1280),
                         ("banner", 560),
                         ("turn", 1280),
                         ("turn", 560),
                     })
            {
                using var harness = new LiveHarness();
                LiveViewModel vm = harness.ViewModel;
                UiSnapshot snapshot = LiveTestData.Ready() with
                {
                    State = UiState.Error,
                    Error = new UiErrorInfo
                    {
                        Message = limit,
                        Hint = "Check agy auth or retry your question.",
                    },
                };
                if (source == "turn")
                {
                    snapshot = snapshot with
                    {
                        TurnCount = 1,
                        Turns =
                        [
                            new TurnRecord
                            {
                                TurnId = "t-quota",
                                Question = "Is this wand worth crafting?",
                                Answer = string.Empty,
                                Mode = PttMode.Typed,
                                Status = "error",
                                ErrorMessage = limit,
                            },
                        ],
                    };
                }

                vm.ApplySnapshot(snapshot);

                // Seed the requested logical width before Show: Windows caps a shown
                // window to the virtual desktop (1024x768 on headless CI), which would
                // otherwise apply the narrow default-open policy before the view exists.
                vm.SetAdaptiveState(AdaptiveStateHelper.FromWidth(width), width);
                var view = new LiveView { DataContext = vm };
                var window = new Window
                {
                    Content = view,
                    Width = width,
                    Height = 800,
                    WindowStyle = WindowStyle.None,
                    ResizeMode = ResizeMode.NoResize,
                    ShowInTaskbar = false,
                };
                TestWindowPlacement.PositionOnSecondaryMonitor(window, allowActivation: true);
                try
                {
                    window.Show();
                    window.UpdateLayout();
                    FlushDispatcher();

                    // Restore the requested logical adaptive state in case the runner
                    // clamped the window to its smaller virtual desktop.
                    vm.SetAdaptiveState(AdaptiveStateHelper.FromWidth(width), width);
                    window.UpdateLayout();
                    FlushDispatcher();
                    if (TestWindowPlacement.EnumerateMonitors().Any(monitor => !monitor.IsPrimary))
                    {
                        Assert.True(TestWindowPlacement.IsWindowOnNonPrimaryMonitor(window));
                    }
                    else
                    {
                        Assert.True(
                            window.Left <= TestWindowPlacement.OffscreenFallbackCoordinate
                                || window.Top <= TestWindowPlacement.OffscreenFallbackCoordinate);
                    }

                    if (width >= 1200)
                    {
                        Assert.False(vm.IsCompanionOverlay);
                        Assert.True(vm.IsCompanionOpen);
                    }
                    else
                    {
                        Assert.True(vm.IsCompanionOverlay);
                        Assert.False(vm.IsCompanionOpen);
                    }

                    Button switchProvider = FindVisualChildren<Button>(view)
                        .Single(button => IsEffectivelyVisible(button, view)
                            && Equals(button.Content, "Switch provider"));
                    switchProvider.Command!.Execute(null);
                    FlushDispatcher();

                    Assert.True(vm.IsCompanionOpen);
                    Assert.True(vm.Companion.IsSessionSubView);
                    Assert.True(vm.Companion.ShowProviderSwitcher);

                    ComboBox picker = Assert.Single(
                        FindVisualChildren<ComboBox>(view),
                        box => AutomationProperties.GetName(box) == "Switch provider"
                            && IsEffectivelyVisible(box, view));
                    Assert.True(picker.IsLoaded);
                    Assert.True(picker.IsVisible);
                    Assert.True(picker.ActualWidth > 0 && picker.ActualHeight > 0);
                    Assert.Same(picker, FocusManager.GetFocusedElement(window));
                    if (window.IsActive)
                    {
                        Assert.True(
                            picker.IsKeyboardFocusWithin,
                            $"Provider picker did not receive keyboard focus from {source} at width {width} "
                            + $"(focused: {Keyboard.FocusedElement?.GetType().Name ?? "null"}).");
                        Assert.Same(picker, Keyboard.FocusedElement);
                    }

                    Border expectedHost = FindNamed<Border>(
                        view,
                        width >= 1200 ? "CompanionHost" : "CompanionDrawerHost");
                    Assert.True(IsDescendantOf(picker, expectedHost));
                }
                finally
                {
                    if (window.IsLoaded)
                    {
                        window.Close();
                    }

                    FlushDispatcher();
                }
            }
        });
    }

    [Fact]
    public void LiveView_failed_turn_shows_error_once_with_handsfree_badge_and_codex_hint_across_themes()
    {
        RunWithBindingTrace(() =>
        {
            string previousTheme = ThemePaletteService.CurrentThemeKey;
            string? captureDir = Environment.GetEnvironmentVariable("BACKSEAT_BACK65_CAPTURE_DIR");
            try
            {
                const string message =
                    "Failed to launch codex ('C:\\Tools\\codex.EXE'): The filename or extension is too long.";
                using var harness = new LiveHarness();
                LiveViewModel vm = harness.ViewModel;
                UiSnapshot initial = LiveTestData.Ready() with
                {
                    State = UiState.Error,
                    TurnCount = 1,
                    Hotkeys = LiveTestData.Hotkeys() with { Conversation = "F6" },
                    Ui = new UiSettingsView { RecordingMode = "open_mic" },
                    Engine = LiveTestData.ReadyEngine("gpt-6.2-sol", "") with { LlmProvider = "codex" },
                    Turns =
                    [
                        new TurnRecord
                        {
                            TurnId = "t-fail",
                            Question = "Yo",
                            Answer = string.Empty,
                            Mode = PttMode.Voice,
                            CaptureMode = TurnCaptureModes.OpenMic,
                            Status = "error",
                            ErrorMessage = message,
                        },
                    ],
                    Error = new UiErrorInfo
                    {
                        Code = "turn_failed",
                        Title = "Backseat could not respond",
                        Message = message,
                        Hint = LlmRecoveryHints.ForTurnFailure("codex"),
                        Recoverable = true,
                    },
                };

                vm.ApplySnapshot(initial);
                var view = new LiveView { DataContext = vm };
                foreach (string theme in new[] { ThemeCatalog.CarbonCobalt, ThemeCatalog.ObsidianAzure })
                {
                    ThemePaletteService.ApplyTheme(theme);
                    Layout(view, 1280, 820);
                    FlushDispatcher();
                    string[] visibleTexts = FindVisualChildren<TextBlock>(view)
                        .Where(block => IsEffectivelyVisible(block, view))
                        .Select(block => block.Text)
                        .ToArray();
                    Assert.Equal(1, visibleTexts.Count(text => text == message));
                    Assert.Contains("Hands-free voice", visibleTexts);
                    Assert.Contains("Backseat could not respond", visibleTexts);
                    Assert.Contains("Check Codex sign-in or retry your question.", visibleTexts);
                    Assert.DoesNotContain(visibleTexts, text => text.Contains("Held F", StringComparison.Ordinal));
                    Button reset = FindVisualChildren<Button>(view)
                        .Single(button => IsEffectivelyVisible(button, view)
                            && Equals(button.Content, "Reset session"));
                    Assert.True(reset.IsEnabled);

                    if (!string.IsNullOrWhiteSpace(captureDir))
                    {
                        Directory.CreateDirectory(captureDir);
                        string fileName = theme == ThemeCatalog.CarbonCobalt
                            ? "live_failed_turn_handsfree_carbon_cobalt.png"
                            : "live_failed_turn_handsfree_obsidian_azure.png";
                        var bitmap = new RenderTargetBitmap(1280, 820, 96, 96, PixelFormats.Pbgra32);
                        bitmap.Render(view);
                        var encoder = new PngBitmapEncoder();
                        encoder.Frames.Add(BitmapFrame.Create(bitmap));
                        using FileStream stream = File.Create(Path.Combine(captureDir, fileName));
                        encoder.Save(stream);
                    }
                }

                // Retried failure state: both the original and retried failed turns
                // must still leave exactly one visible copy of the error message.
                vm.ApplySnapshot(initial with
                {
                    TurnCount = 2,
                    Turns =
                    [
                        initial.Turns[0],
                        new TurnRecord
                        {
                            TurnId = "t-retry-fail",
                            Question = "Yo",
                            Answer = string.Empty,
                            Mode = PttMode.Voice,
                            CaptureMode = TurnCaptureModes.OpenMic,
                            Status = "error",
                            ErrorMessage = message,
                        },
                    ],
                });
                Layout(view, 1280, 820);
                FlushDispatcher();
                string[] retriedTexts = FindVisualChildren<TextBlock>(view)
                    .Where(block => IsEffectivelyVisible(block, view))
                    .Select(block => block.Text)
                    .ToArray();
                Assert.Equal(1, retriedTexts.Count(text => text == message));
                Assert.Contains("Check Codex sign-in or retry your question.", retriedTexts);
            }
            finally
            {
                ThemePaletteService.ApplyTheme(previousTheme);
            }
        });
    }

    private static UiSnapshot ReadySnapshot(UiState state = UiState.Ready) => new()
    {
        State = state,
        Hotkeys = new HotkeysConfigView(),
        Ui = new UiSettingsView { RecordingMode = "hold" },
    };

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

    private static void FlushDispatcher()
    {
        Dispatcher dispatcher = Dispatcher.CurrentDispatcher;
        var frame = new DispatcherFrame();
        dispatcher.BeginInvoke(
            DispatcherPriority.Background,
            new Action(() => frame.Continue = false));
        Dispatcher.PushFrame(frame);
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

    private static bool IsDescendantOf(DependencyObject element, DependencyObject ancestor)
    {
        DependencyObject? current = element;
        while (current is not null)
        {
            if (ReferenceEquals(current, ancestor))
            {
                return true;
            }

            current = VisualTreeHelper.GetParent(current);
        }

        return false;
    }

    private static T FindNamed<T>(FrameworkElement root, string name)
        where T : DependencyObject
    {
        object? found = root.FindName(name);
        if (found is T typed)
        {
            return typed;
        }

        throw new InvalidOperationException($"Named element '{name}' was not found.");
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
