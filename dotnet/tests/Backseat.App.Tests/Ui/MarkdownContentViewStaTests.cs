using System.Diagnostics;
using System.Text;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Media;
using System.Windows.Threading;
using Backseat.App.Controls.Live;
using Backseat.App.Infrastructure;
using Backseat.App.Tests.Infrastructure;
using Xunit;

namespace Backseat.App.Tests.Ui;

public sealed class MarkdownContentViewStaTests
{
    [Fact]
    public void MarkdownContentView_renders_blocks_with_theme_tokens_and_no_forbidden_controls()
    {
        RunWithBindingTrace(() =>
        {
            const string markdown = """
                ## Heading

                Hello **bold** and `code`.

                - item one
                - item two

                ```csharp
                var x = 1;
                ```

                | A | B |
                | --- | --- |
                | 1 | 2 |

                ---
                """;
            var view = new MarkdownContentView { Text = markdown, IsStreaming = false };
            Layout(view, 600, 800);

            Assert.False(view.Focusable);
            Assert.Empty(FindVisualChildren<RichTextBox>(view));
            Assert.Empty(FindVisualChildren<FlowDocumentScrollViewer>(view));
            Assert.Empty(FindVisualChildren<ScrollViewer>(view));
            Assert.Empty(FindVisualChildren<TextBox>(view));

            Application app = Application.Current ?? throw new InvalidOperationException("Application not initialised.");
            var panel = (StackPanel)view.FindName("ContentPanel");
            Assert.Equal(6, panel.Children.Count);

            var heading = (TextBlock)panel.Children[0];
            Assert.Equal(FontWeights.SemiBold, heading.FontWeight);
            Assert.Equal(15, heading.FontSize);
            Assert.Equal(app.FindResource("FontUi"), heading.FontFamily);
            Assert.Equal(app.FindResource("TextPrimaryBrush"), heading.Foreground);
            Assert.Equal(22.5, heading.LineHeight);
            Assert.Equal(TextWrapping.Wrap, heading.TextWrapping);
            Assert.False(heading.Focusable);
            Assert.Equal("Heading", heading.Text);

            var paragraph = (TextBlock)panel.Children[1];
            Assert.Equal(FontWeights.Normal, paragraph.FontWeight);
            Assert.Equal(15, paragraph.FontSize);
            Assert.Contains(FindInlines<Bold>(paragraph), bold => bold.Inlines.OfType<Run>().Any(run => run.Text == "bold"));
            Run codeRun = paragraph.Inlines.OfType<Run>().Single(run => run.FontFamily == (FontFamily)app.FindResource("FontMono"));
            Assert.Equal(13, codeRun.FontSize);
            Assert.Equal(app.FindResource("BgInsetBrush"), codeRun.Background);
            Assert.Contains("code", codeRun.Text, StringComparison.Ordinal);

            var listPanel = Assert.IsType<StackPanel>(panel.Children[2]);
            Assert.Equal(2, listPanel.Children.Count);
            var firstItem = Assert.IsType<Grid>(listPanel.Children[0]);
            Assert.Equal(2, firstItem.ColumnDefinitions.Count);
            Assert.Equal(GridUnitType.Auto, firstItem.ColumnDefinitions[0].Width.GridUnitType);
            Assert.Equal(GridUnitType.Star, firstItem.ColumnDefinitions[1].Width.GridUnitType);
            var marker = Assert.IsType<TextBlock>(firstItem.Children[0]);
            Assert.Equal("\u2022", marker.Text);
            Assert.Equal(18, marker.MinWidth);
            Assert.Equal(app.FindResource("TextSecondaryBrush"), marker.Foreground);
            var itemContent = Assert.IsType<TextBlock>(firstItem.Children[1]);
            Assert.Equal(15, itemContent.FontSize);
            Assert.Equal("item one", itemContent.Text);

            var codeBorder = Assert.IsType<Border>(panel.Children[3]);
            Assert.Equal(app.FindResource("BgInsetBrush"), codeBorder.Background);
            Assert.Equal(app.FindResource("RSm"), codeBorder.CornerRadius);
            Assert.Equal(app.FindResource("PadInset"), codeBorder.Padding);
            var codeText = Assert.IsType<TextBlock>(codeBorder.Child);
            Assert.Equal("var x = 1;", codeText.Text);
            Assert.Equal(13, codeText.FontSize);
            Assert.Equal(app.FindResource("FontMono"), codeText.FontFamily);
            Assert.Equal(19.5, codeText.LineHeight);
            Assert.False(codeText.Focusable);

            var tableBorder = Assert.IsType<Border>(panel.Children[4]);
            Assert.Equal(app.FindResource("BgInsetBrush"), tableBorder.Background);
            var grid = Assert.IsType<Grid>(tableBorder.Child);
            Assert.Equal(2, grid.ColumnDefinitions.Count);
            Assert.All(grid.ColumnDefinitions, column => Assert.Equal(GridUnitType.Star, column.Width.GridUnitType));
            Assert.Equal(2, grid.RowDefinitions.Count);
            var headerCell = grid.Children.OfType<Border>().Single(cell => Grid.GetRow(cell) == 0 && Grid.GetColumn(cell) == 0);
            Assert.Equal(app.FindResource("DividerBrush"), headerCell.BorderBrush);
            Assert.Equal(new Thickness(0, 0, 0, 1), headerCell.BorderThickness);
            var headerText = Assert.IsType<TextBlock>(headerCell.Child);
            Assert.Equal(13, headerText.FontSize);
            Assert.Equal(FontWeights.SemiBold, headerText.FontWeight);
            Assert.Equal(app.FindResource("TextSecondaryBrush"), headerText.Foreground);
            var dataText = grid.Children.OfType<TextBlock>().Single(cell => Grid.GetRow(cell) == 1 && Grid.GetColumn(cell) == 0);
            Assert.Equal(13, dataText.FontSize);
            Assert.Equal(app.FindResource("TextPrimaryBrush"), dataText.Foreground);
            Assert.Equal("1", dataText.Text);

            var rule = Assert.IsType<Border>(panel.Children[5]);
            Assert.Equal(1, rule.Height);
            Assert.Equal(app.FindResource("DividerBrush"), rule.Background);
            Assert.Equal(new Thickness(0, 8, 0, 8), rule.Margin);

            Assert.Equal(new Thickness(0, 0, 0, 8), heading.Margin);
        });
    }

    [Fact]
    public void MarkdownContentView_streaming_updates_in_place_and_flushes_immediately_when_streaming_stops()
    {
        RunWithBindingTrace(() =>
        {
            Assert.Equal(80, MarkdownContentView.StreamingRenderIntervalMs);
            var view = new MarkdownContentView { Text = "First line.\n\nSecond line.", IsStreaming = true };
            Layout(view, 480, 400);
            var panel = (StackPanel)view.FindName("ContentPanel");
            // Initial render happens through the timer when streaming is already true.
            view.RenderNow();
            Assert.Equal(2, panel.Children.Count);
            var first = Assert.IsType<TextBlock>(panel.Children[0]);
            var second = Assert.IsType<TextBlock>(panel.Children[1]);
            Assert.Equal("First line.", first.Text);
            Assert.Equal("Second line.", second.Text);

            view.Text = "First changed.\n\nSecond changed.";
            Assert.Equal("First line.", first.Text);
            view.RenderNow();
            Assert.Equal(2, panel.Children.Count);
            Assert.Same(first, panel.Children[0]);
            Assert.Same(second, panel.Children[1]);
            Assert.Equal("First changed.", first.Text);
            Assert.Equal("Second changed.", second.Text);

            view.Text = "Only one.";
            view.IsStreaming = false;
            Assert.Single(panel.Children);
            var replaced = Assert.IsType<TextBlock>(panel.Children[0]);
            Assert.NotSame(first, replaced);
            Assert.Equal("Only one.", replaced.Text);
        });
    }

    [Fact]
    public void MarkdownContentView_handles_malformed_markdown_and_empty_text()
    {
        RunWithBindingTrace(() =>
        {
            var view = new MarkdownContentView { Text = "```\n**unclosed" };
            Layout(view, 400, 300);
            var panel = (StackPanel)view.FindName("ContentPanel");
            Assert.Single(panel.Children);

            view.Text = "***";
            Layout(view, 400, 300);
            Assert.Single(panel.Children);

            view.Text = "   ";
            Layout(view, 400, 300);
            Assert.Empty(panel.Children);
        });
    }

    [Fact]
    public void MarkdownContentView_streaming_updates_reuse_list_and_table_elements()
    {
        RunWithBindingTrace(() =>
        {
            const string initial = """
                - **one**
                - two

                | **A** | **B** |
                | --- | --- |
                | 1 | **2** |
                """;
            const string updated = """
                - **one**
                - two changed
                - three

                | **A** | **B** |
                | --- | --- |
                | 9 | **2** |
                | 3 | 4 |
                """;
            var view = new MarkdownContentView { Text = initial, IsStreaming = true };
            Layout(view, 600, 600);
            view.RenderNow();
            var panel = (StackPanel)view.FindName("ContentPanel");
            Assert.Equal(2, panel.Children.Count);
            var listPanel = Assert.IsType<StackPanel>(panel.Children[0]);
            Assert.Equal(2, listPanel.Children.Count);
            var firstItem = Assert.IsType<Grid>(listPanel.Children[0]);
            var secondItem = Assert.IsType<Grid>(listPanel.Children[1]);
            TextBlock firstContent = Assert.IsType<TextBlock>(firstItem.Children[1]);
            TextBlock secondContent = Assert.IsType<TextBlock>(secondItem.Children[1]);
            Bold firstBold = Assert.Single(firstContent.Inlines.OfType<Bold>());

            var tableBorder = Assert.IsType<Border>(panel.Children[1]);
            var tableGrid = Assert.IsType<Grid>(tableBorder.Child);
            Border firstHeaderBorder = tableGrid.Children.OfType<Border>()
                .Single(border => Grid.GetRow(border) == 0 && Grid.GetColumn(border) == 0);
            TextBlock firstHeader = Assert.IsType<TextBlock>(firstHeaderBorder.Child);
            Bold headerBold = Assert.Single(firstHeader.Inlines.OfType<Bold>());
            TextBlock firstDataCell = tableGrid.Children.OfType<TextBlock>()
                .Single(cell => Grid.GetRow(cell) == 1 && Grid.GetColumn(cell) == 0);
            TextBlock secondDataCell = tableGrid.Children.OfType<TextBlock>()
                .Single(cell => Grid.GetRow(cell) == 1 && Grid.GetColumn(cell) == 1);
            Bold secondCellBold = Assert.Single(secondDataCell.Inlines.OfType<Bold>());

            view.Text = updated;
            view.RenderNow();

            Assert.Equal(2, panel.Children.Count);
            Assert.Same(listPanel, panel.Children[0]);
            Assert.Same(tableBorder, panel.Children[1]);
            Assert.Equal(3, listPanel.Children.Count);
            Assert.Same(firstItem, listPanel.Children[0]);
            Assert.Same(secondItem, listPanel.Children[1]);
            Assert.Same(firstContent, firstItem.Children[1]);
            Assert.Same(secondContent, secondItem.Children[1]);
            Assert.Same(firstBold, Assert.Single(firstContent.Inlines.OfType<Bold>()));
            Assert.Equal("two changed", secondContent.Text);
            var thirdItem = Assert.IsType<Grid>(listPanel.Children[2]);
            Assert.Equal("three", Assert.IsType<TextBlock>(thirdItem.Children[1]).Text);

            Assert.Same(tableGrid, tableBorder.Child);
            Border updatedHeaderBorder = tableGrid.Children.OfType<Border>()
                .Single(border => Grid.GetRow(border) == 0 && Grid.GetColumn(border) == 0);
            Assert.Same(firstHeaderBorder, updatedHeaderBorder);
            Assert.Same(firstHeader, updatedHeaderBorder.Child);
            Assert.Same(headerBold, Assert.Single(firstHeader.Inlines.OfType<Bold>()));
            TextBlock updatedFirstCell = tableGrid.Children.OfType<TextBlock>()
                .Single(cell => Grid.GetRow(cell) == 1 && Grid.GetColumn(cell) == 0);
            Assert.Same(firstDataCell, updatedFirstCell);
            Assert.Equal("9", updatedFirstCell.Text);
            TextBlock updatedSecondCell = tableGrid.Children.OfType<TextBlock>()
                .Single(cell => Grid.GetRow(cell) == 1 && Grid.GetColumn(cell) == 1);
            Assert.Same(secondDataCell, updatedSecondCell);
            Assert.Same(secondCellBold, Assert.Single(updatedSecondCell.Inlines.OfType<Bold>()));
            Assert.Equal(3, tableGrid.RowDefinitions.Count);
            Assert.Contains(tableGrid.Children.OfType<TextBlock>(), cell => Grid.GetRow(cell) == 2 && cell.Text == "3");
        });
    }

    [Fact]
    public void MarkdownContentView_with_long_table_has_no_horizontal_overflow_at_560()
    {
        RunWithBindingTrace(() =>
        {
            const string markdown = """
                | Column one | Column two | Column three | Column four | Column five | Column six | Column seven | Column eight |
                | --- | --- | --- | --- | --- | --- | --- | --- |
                | a very long cell that must wrap inside the available width | another long value here | third value | fourth value | fifth value | sixth value | seventh value | eighth value |
                """;
            var view = new MarkdownContentView { Text = markdown };
            Layout(view, 560, 800);
            Assert.True(view.DesiredSize.Width <= 560.5, $"Desired width {view.DesiredSize.Width} exceeded 560.");
            Assert.True(view.ActualWidth <= 560.5);
        });
    }

    private static IEnumerable<T> FindInlines<T>(TextBlock block)
        where T : Inline
    {
        foreach (Inline inline in block.Inlines)
        {
            if (inline is T typed)
            {
                yield return typed;
            }

            if (inline is Span span)
            {
                foreach (T nested in FindInlinesInternal<T>(span.Inlines))
                {
                    yield return nested;
                }
            }
        }
    }

    private static IEnumerable<T> FindInlinesInternal<T>(InlineCollection inlines)
        where T : Inline
    {
        foreach (Inline inline in inlines)
        {
            if (inline is T typed)
            {
                yield return typed;
            }

            if (inline is Span span)
            {
                foreach (T nested in FindInlinesInternal<T>(span.Inlines))
                {
                    yield return nested;
                }
            }
        }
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
        PumpDispatcher();
    }

    private static void PumpDispatcher()
    {
        var frame = new DispatcherFrame();
        Dispatcher.CurrentDispatcher.BeginInvoke(
            DispatcherPriority.Background,
            new Action(() => frame.Continue = false));
        Dispatcher.PushFrame(frame);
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
