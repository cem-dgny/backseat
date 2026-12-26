using System.Diagnostics;
using System.Text;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Media;
using Backseat.App.Controls.Common;
using Backseat.App.Controls.Live;
using Backseat.App.Infrastructure;
using Backseat.App.Tests.Infrastructure;
using Backseat.App.ViewModels;
using Backseat.Core.Contracts;
using Xunit;

namespace Backseat.App.Tests.Ui;

public sealed class TurnBubbleStaTests
{
    private const string TinyPngBase64 =
        "iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAYAAAAfFcSJAAAADUlEQVR42mP8z8BQDwAFgwJ/lv5cWQAAAABJRU5ErkJggg==";

    private static byte[] TinyPng => Convert.FromBase64String(TinyPngBase64);

    [Fact]
    public void TurnBubble_renders_markdown_and_revealed_action_bars_wire_callbacks()
    {
        RunWithBindingTrace(() =>
        {
            var copiedAnswers = new List<string>();
            var copiedQuestions = new List<string>();
            var replayed = new List<string>();
            int stopCalls = 0;
            var turn = new TurnItemViewModel(
                "t1",
                onUndo: null,
                onCopy: id => copiedAnswers.Add(id),
                onStopSpeaking: () => stopCalls++,
                onReplay: id => replayed.Add(id),
                onCopyQuestion: id => copiedQuestions.Add(id));
            turn.Apply(
                new TurnRecord
                {
                    TurnId = "t1",
                    Question = "Explain **this**",
                    Answer = "## Answer\n\nUse **bold**.",
                    Mode = PttMode.Typed,
                    Status = "done",
                },
                ReadySnapshot(),
                isLast: true,
                isPending: false,
                new HashSet<int>());
            var control = new TurnBubbleControl { DataContext = turn };
            Layout(control, 480, 400);

            MarkdownContentView markdown = Assert.Single(FindVisualChildren<MarkdownContentView>(control));
            Assert.Equal(turn.Answer, markdown.Text);
            Assert.False(markdown.IsStreaming);
            Assert.Equal(Visibility.Visible, markdown.Visibility);
            Assert.Equal("Explain **this**", turn.Question);
            Assert.Equal("## Answer\n\nUse **bold**.", turn.Answer);
            Assert.Equal(Visibility.Visible, markdown.Visibility);
            StackPanel markdownPanel = Assert.IsType<StackPanel>(
                FindNamed<StackPanel>(markdown, "ContentPanel"));
            Assert.Equal(2, markdownPanel.Children.Count);

            var assistantActions = FindNamed<StackPanel>(control, "AssistantActionsPanel");
            Assert.Equal(24, assistantActions.Height);
            Assert.Equal(new Thickness(0, 4, 0, 0), assistantActions.Margin);
            Assert.Equal(0, assistantActions.Opacity);
            Assert.Equal(2, assistantActions.Style.Triggers.Count);
            var questionActions = FindNamed<StackPanel>(control, "QuestionActionsPanel");
            Assert.Equal(24, questionActions.Height);
            Assert.Equal(new Thickness(0, 4, 0, 0), questionActions.Margin);
            Assert.Equal(0, questionActions.Opacity);
            Assert.Equal(2, questionActions.Style.Triggers.Count);

            Button copyAnswer = FindButton(control, "Copy answer");
            Assert.Equal("Copy answer", copyAnswer.ToolTip);
            Assert.True(copyAnswer.Focusable);
            Assert.Equal(Visibility.Visible, copyAnswer.Visibility);
            copyAnswer.Command!.Execute(null);
            Assert.Equal(["t1"], copiedAnswers);

            Button replay = FindButton(control, "Replay answer");
            Assert.Equal("Speak this reply aloud", replay.ToolTip);
            Assert.True(replay.Focusable);
            Assert.Equal(Visibility.Visible, replay.Visibility);
            Assert.Contains(FindVisualChildren<IconView>(replay), icon => icon.Icon == "IconSpeaker");
            replay.Command!.Execute(null);
            Assert.Equal(["t1"], replayed);

            Button copyQuestion = FindButton(control, "Copy question");
            Assert.Equal("Copy question", copyQuestion.ToolTip);
            Assert.True(copyQuestion.Focusable);
            Assert.Equal(Visibility.Visible, copyQuestion.Visibility);
            copyQuestion.Command!.Execute(null);
            Assert.Equal(["t1"], copiedQuestions);

            Button stop = FindVisualChildren<Button>(assistantActions)
                .Single(button => AutomationProperties.GetName(button) == "Stop speaking");
            Assert.Equal(Visibility.Collapsed, stop.Visibility);
            _ = stopCalls;
        });
    }

    [Fact]
    public void TurnBubble_hover_reveal_keeps_height_and_sibling_offset_constant_without_oscillation()
    {
        RunWithBindingTrace(() =>
        {
            var firstTurn = new TurnItemViewModel("t1");
            firstTurn.Apply(
                new TurnRecord
                {
                    TurnId = "t1",
                    Question = "Explain this",
                    Answer = "Use **bold**.",
                    Mode = PttMode.Typed,
                    Status = "done",
                },
                ReadySnapshot(),
                isLast: false,
                isPending: false,
                new HashSet<int>());
            var secondTurn = new TurnItemViewModel("t2");
            secondTurn.Apply(
                new TurnRecord
                {
                    TurnId = "t2",
                    Question = "Next",
                    Answer = "Done.",
                    Mode = PttMode.Typed,
                    Status = "done",
                },
                ReadySnapshot(),
                isLast: true,
                isPending: false,
                new HashSet<int>());

            var first = new TurnBubbleControl { DataContext = firstTurn };
            var second = new TurnBubbleControl { DataContext = secondTurn };
            var host = new StackPanel();
            host.Children.Add(first);
            host.Children.Add(second);
            LayoutUnconstrained(host, 480);

            StackPanel questionActions = FindNamed<StackPanel>(first, "QuestionActionsPanel");
            StackPanel assistantActions = FindNamed<StackPanel>(first, "AssistantActionsPanel");
            Assert.Equal(0, questionActions.Opacity);
            Assert.Equal(0, assistantActions.Opacity);
            Assert.True(questionActions.ActualHeight > 0);
            Assert.True(assistantActions.ActualHeight > 0);

            double hostHeightBefore = host.ActualHeight;
            double firstHeightBefore = first.ActualHeight;
            double questionActionsHeightBefore = questionActions.ActualHeight;
            double assistantActionsHeightBefore = assistantActions.ActualHeight;
            double secondOffsetBefore = second.TranslatePoint(new Point(0, 0), host).Y;

            for (int iteration = 0; iteration < 5; iteration++)
            {
                SetIsMouseOver(first, true);
                LayoutUnconstrained(host, 480);

                Assert.Equal(1, questionActions.Opacity);
                Assert.Equal(1, assistantActions.Opacity);
                Assert.Equal(firstHeightBefore, first.ActualHeight, 0.01);
                Assert.Equal(questionActionsHeightBefore, questionActions.ActualHeight, 0.01);
                Assert.Equal(assistantActionsHeightBefore, assistantActions.ActualHeight, 0.01);
                Assert.Equal(hostHeightBefore, host.ActualHeight, 0.01);
                Assert.Equal(secondOffsetBefore, second.TranslatePoint(new Point(0, 0), host).Y, 0.01);

                SetIsMouseOver(first, false);
                LayoutUnconstrained(host, 480);

                Assert.Equal(0, questionActions.Opacity);
                Assert.Equal(0, assistantActions.Opacity);
                Assert.Equal(firstHeightBefore, first.ActualHeight, 0.01);
                Assert.Equal(hostHeightBefore, host.ActualHeight, 0.01);
                Assert.Equal(secondOffsetBefore, second.TranslatePoint(new Point(0, 0), host).Y, 0.01);
            }
        });
    }

    [Fact]
    public void TurnBubble_collapses_timings_into_single_muted_meta_line_with_tooltip()
    {
        RunWithBindingTrace(() =>
        {
            var turn = new TurnItemViewModel("t1");
            turn.Apply(
                new TurnRecord
                {
                    TurnId = "t1",
                    Question = "Explain",
                    Answer = "Use the rare wand.",
                    Mode = PttMode.Typed,
                    Status = "done",
                    Model = "gemini-4-neon-low",
                    SttMs = 320,
                    TtftMs = 4410,
                    TtsMs = 180,
                    TotalMs = 4880,
                },
                ReadySnapshot(),
                isLast: true,
                isPending: false,
                new HashSet<int>());

            Assert.Equal("4.9s \u00b7 Gemini Neon (Low)", turn.MetaText);
            Assert.Equal(
                "stt 320 ms \u00b7 ttft 4410 ms \u00b7 tts 180 ms \u00b7 total 4.9s",
                turn.MetaTooltip);

            var control = new TurnBubbleControl { DataContext = turn };
            Layout(control, 480, 400);

            TextBlock meta = FindNamed<TextBlock>(control, "MetaLine");
            Assert.Equal("4.9s \u00b7 Gemini Neon (Low)", meta.Text);
            Assert.Equal(turn.MetaTooltip, meta.ToolTip);
            Assert.Same(
                Application.Current!.FindResource("TextMutedBrush"),
                meta.Foreground);
            Assert.Equal(
                1,
                FindVisualChildren<TextBlock>(control)
                    .Count(block => block.Text == "4.9s \u00b7 Gemini Neon (Low)"
                        && block.Visibility == Visibility.Visible));
            Assert.DoesNotContain(
                FindVisualChildren<TextBlock>(control),
                block => block.Visibility == Visibility.Visible
                    && block.Text.Contains("ttft", StringComparison.Ordinal));

            var withoutTimings = new TurnItemViewModel("t2");
            withoutTimings.Apply(
                new TurnRecord
                {
                    TurnId = "t2",
                    Question = "Explain",
                    Answer = "Use the rare wand.",
                    Mode = PttMode.Typed,
                    Status = "done",
                    Model = "custom-future-model",
                },
                ReadySnapshot(),
                isLast: true,
                isPending: false,
                new HashSet<int>());

            Assert.Equal("custom-future-model", withoutTimings.MetaText);
            Assert.Equal("custom-future-model", withoutTimings.MetaTooltip);
        });
    }

    [Fact]
    public void TurnBubble_streaming_shows_stop_hides_replay_and_notifies_state()
    {
        RunWithBindingTrace(() =>
        {
            int stopCalls = 0;
            var turn = new TurnItemViewModel("t1", onStopSpeaking: () => stopCalls++);
            turn.Apply(
                new TurnRecord
                {
                    TurnId = "t1",
                    Question = "Question",
                    Answer = "partial answer",
                    Mode = PttMode.Typed,
                    Status = "speaking",
                },
                ReadySnapshot(UiState.Speaking),
                isLast: true,
                isPending: false,
                new HashSet<int>());
            Assert.True(turn.IsStreaming);
            Assert.False(turn.CanReplay);
            Assert.True(turn.HasAssistantActions);
            Assert.True(turn.CanCopyQuestion);

            var control = new TurnBubbleControl { DataContext = turn };
            Layout(control, 480, 400);

            MarkdownContentView markdown = Assert.Single(FindVisualChildren<MarkdownContentView>(control));
            Assert.True(markdown.IsStreaming);

            var assistantActions = FindNamed<StackPanel>(control, "AssistantActionsPanel");
            Button replay = FindVisualChildren<Button>(assistantActions)
                .Single(button => AutomationProperties.GetName(button) == "Replay answer");
            Assert.Equal(Visibility.Collapsed, replay.Visibility);
            Button stop = FindButton(assistantActions, "Stop speaking");
            Assert.Equal(Visibility.Visible, stop.Visibility);
            stop.Command!.Execute(null);
            Assert.Equal(1, stopCalls);

            turn.Apply(
                new TurnRecord
                {
                    TurnId = "t1",
                    Question = "",
                    Answer = "final answer",
                    Mode = PttMode.Typed,
                    Status = "done",
                },
                ReadySnapshot(UiState.Ready),
                isLast: true,
                isPending: false,
                new HashSet<int>());
            Layout(control, 480, 400);
            replay = FindVisualChildren<Button>(assistantActions)
                .Single(button => AutomationProperties.GetName(button) == "Replay answer");
            Assert.Equal(Visibility.Visible, replay.Visibility);
            stop = FindVisualChildren<Button>(assistantActions)
                .Single(button => AutomationProperties.GetName(button) == "Stop speaking");
            Assert.Equal(Visibility.Collapsed, stop.Visibility);
            var questionActions = FindNamed<StackPanel>(control, "QuestionActionsPanel");
            Assert.Equal(Visibility.Collapsed, questionActions.Visibility);
        });
    }

    [Fact]
    public void TurnBubble_replaying_turn_shows_stop_instead_of_replay_until_cleared()
    {
        RunWithBindingTrace(() =>
        {
            int stopCalls = 0;
            var turn = new TurnItemViewModel("t1", onStopSpeaking: () => stopCalls++);
            turn.Apply(
                new TurnRecord
                {
                    TurnId = "t1",
                    Question = "Question",
                    Answer = "Use the rare wand.",
                    Mode = PttMode.Typed,
                    Status = "done",
                },
                ReadySnapshot(),
                isLast: true,
                isPending: false,
                new HashSet<int>());
            var control = new TurnBubbleControl { DataContext = turn };
            Layout(control, 480, 400);

            turn.SetReplaying(true);
            Layout(control, 480, 400);

            Assert.True(turn.IsReplaying);
            Assert.False(turn.IsStreaming);
            Assert.True(turn.StopSpeakingVisible);
            Assert.False(turn.CanReplay);
            Assert.True(turn.HasAssistantActions);
            var assistantActions = FindNamed<StackPanel>(control, "AssistantActionsPanel");
            Assert.Equal(
                Visibility.Collapsed,
                FindButton(assistantActions, "Replay answer").Visibility);
            Button stop = FindButton(assistantActions, "Stop speaking");
            Assert.Equal(Visibility.Visible, stop.Visibility);
            stop.Command!.Execute(null);
            Assert.Equal(1, stopCalls);

            turn.SetReplaying(false);
            Layout(control, 480, 400);

            Assert.False(turn.IsReplaying);
            Assert.False(turn.StopSpeakingVisible);
            Assert.True(turn.CanReplay);
            Assert.Equal(
                Visibility.Visible,
                FindButton(assistantActions, "Replay answer").Visibility);
            Assert.Equal(
                Visibility.Collapsed,
                FindButton(assistantActions, "Stop speaking").Visibility);
        });
    }

    [Fact]
    public void TurnBubble_image_attachment_chip_opens_lightbox_and_non_image_chip_stays_flat()
    {
        RunWithBindingTrace(() =>
        {
            var preview = new ImagePreview(TinyPng, "image/png", 1600, 900);
            var opened = new List<ImageLightboxRequest>();
            var turn = new TurnItemViewModel(
                "t1",
                onOpenImage: request => opened.Add(request));
            turn.Apply(
                new TurnRecord
                {
                    TurnId = "t1",
                    Question = "What is this?",
                    Answer = "A wand.",
                    Mode = PttMode.Vision,
                    Status = "done",
                    Attachments =
                    [
                        new AttachmentSummary
                        {
                            Kind = "image",
                            Label = "Screenshot 1",
                            Detail = "1600x900",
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
            Layout(control, 560, 500);

            AttachmentViewModel imageAttachment = turn.Attachments[0];
            Assert.True(imageAttachment.HasImagePreview);
            Assert.Same(preview, imageAttachment.Preview);
            Assert.Equal("Screenshot 1", imageAttachment.Label);
            Assert.NotNull(imageAttachment.Thumbnail);

            Button chip = FindVisualChildren<Button>(control)
                .Single(button => AutomationProperties.GetName(button) == "Open image Screenshot 1");
            Assert.Equal(Visibility.Visible, chip.Visibility);
            Assert.Equal("View image", chip.ToolTip);
            Assert.True(chip.Focusable);
            Assert.Contains(FindVisualChildren<Image>(chip), image => image.Source is not null);
            chip.Command!.Execute(chip.CommandParameter);
            ImageLightboxRequest request = Assert.Single(opened);
            Assert.Same(preview, request.Preview);
            Assert.Equal("Screenshot 1 \u00b7 1600x900", request.Caption);

            Assert.False(turn.Attachments[1].HasImagePreview);
            Assert.Null(turn.Attachments[1].OpenImageCommand);
            Assert.DoesNotContain(
                FindVisualChildren<Button>(control),
                button => AutomationProperties.GetName(button) == "Open image Brimstone Weaver"
                    && button.Visibility == Visibility.Visible);
            Assert.Contains(
                FindVisualChildren<TextBlock>(control),
                block => block.Text == "Brimstone Weaver");
        });
    }

    [Fact]
    public void TurnBubble_rich_markdown_has_no_horizontal_overflow_at_1280_and_560()
    {
        RunWithBindingTrace(() =>
        {
            const string markdown = """
                ## Heading

                A long paragraph with **bold**, *italic*, `inline code`, and enough words to wrap across multiple lines inside the chat column without horizontal overflow.

                - first item with a long explanation that wraps
                - second item

                ```csharp
                var result = ComputeSomethingVeryLongInsideACodeBlockThatMightOverflow();
                ```

                | First column | Second column | Third column | Fourth column |
                | --- | --- | --- | --- |
                | a very long value that wraps | another long value | third value | fourth value |
                """;
            var turn = new TurnItemViewModel("t1");
            turn.Apply(
                new TurnRecord
                {
                    TurnId = "t1",
                    Question = "Explain",
                    Answer = markdown,
                    Mode = PttMode.Typed,
                    Status = "done",
                },
                ReadySnapshot(),
                isLast: true,
                isPending: false,
                new HashSet<int>());
            var control = new TurnBubbleControl { DataContext = turn };

            foreach (double width in new[] { 1280.0, 560.0 })
            {
                Layout(control, width, 800);
                Assert.True(
                    control.DesiredSize.Width <= width + 0.5,
                    $"TurnBubble desired width {control.DesiredSize.Width} exceeded {width}.");
                Assert.True(control.ActualWidth <= width + 0.5);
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

    private static void LayoutUnconstrained(FrameworkElement element, double width)
    {
        element.ApplyTemplate();
        element.Measure(new Size(width, double.PositiveInfinity));
        element.Arrange(new Rect(0, 0, width, element.DesiredSize.Height));
        element.UpdateLayout();
    }

    private static void SetIsMouseOver(UIElement element, bool isMouseOver)
    {
        DependencyPropertyKey key = (DependencyPropertyKey)typeof(UIElement)
            .GetField("IsMouseOverPropertyKey", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Static)!
            .GetValue(null)!;
        element.SetValue(key, isMouseOver);
    }

    private static T FindNamed<T>(FrameworkElement root, string name)
        where T : DependencyObject
    {
        object? found = root.FindName(name);
        if (found is T typed)
        {
            return typed;
        }

        T? visual = FindVisualChildren<T>(root).FirstOrDefault();
        return visual ?? throw new InvalidOperationException($"Named element '{name}' was not found.");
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
