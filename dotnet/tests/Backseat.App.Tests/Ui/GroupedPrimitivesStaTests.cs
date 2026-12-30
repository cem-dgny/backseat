using System.Diagnostics;
using System.Text;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Media;
using Backseat.App.Controls.Common;
using Backseat.App.Infrastructure;
using Backseat.App.Tests.Infrastructure;
using Xunit;

namespace Backseat.App.Tests.Ui;

public sealed class GroupedPrimitivesStaTests
{
    private static readonly string[] NewIconKeys =
    [
        "IconCpu",
        "IconKeyboard",
        "IconActivity",
        "IconBrain",
        "IconSparkles",
        "IconShield",
        "IconGamepad",
        "IconLayers",
    ];

    [Fact]
    public void Batch_k_icons_resolve_to_valid_geometry_resources()
    {
        RunWithBindingTrace(() =>
        {
            Application app = Application.Current ?? throw new InvalidOperationException("Application not initialised.");
            foreach (string key in NewIconKeys)
            {
                Geometry geometry = Assert.IsAssignableFrom<Geometry>(app.FindResource(key));
                Assert.False(geometry.Bounds.IsEmpty, $"{key} has empty geometry bounds.");
            }
        });
    }

    [Fact]
    public void GroupedSectionControl_renders_external_title_action_and_clips_rounded_card()
    {
        RunWithBindingTrace(() =>
        {
            var action = new Button { Content = "Edit" };
            var section = new GroupedSectionControl
            {
                Title = "Companion & model",
                ActionContent = action,
                BodyContent = new GroupedRowControl
                {
                    IconKey = "IconCpu",
                    Title = "AI & Model",
                    ValueText = "Antigravity",
                    ShowChevron = true,
                    IsClickable = true,
                },
            };

            Layout(section, 640, 200);

            var headerRow = Assert.IsType<Grid>(section.FindName("HeaderRow"));
            var titleText = Assert.IsType<TextBlock>(section.FindName("TitleText"));
            var actionHost = Assert.IsType<ContentPresenter>(section.FindName("ActionHost"));
            var cardBorder = Assert.IsType<Border>(section.FindName("CardBorder"));
            var cardClipHost = Assert.IsType<Border>(section.FindName("CardClipHost"));

            Assert.Equal(Visibility.Visible, headerRow.Visibility);
            Assert.Equal("Companion & model", titleText.Text);
            Assert.Equal(Visibility.Visible, actionHost.Visibility);
            Assert.Equal(new CornerRadius(10), cardBorder.CornerRadius);

            Rect titleBounds = titleText.TransformToAncestor(section).TransformBounds(
                new Rect(0, 0, titleText.ActualWidth, titleText.ActualHeight));
            Rect cardBounds = cardBorder.TransformToAncestor(section).TransformBounds(
                new Rect(0, 0, cardBorder.ActualWidth, cardBorder.ActualHeight));
            Assert.True(titleBounds.Bottom <= cardBounds.Top, "Section title must sit outside above the card.");

            var clip = Assert.IsType<RectangleGeometry>(cardClipHost.Clip);
            Assert.Equal(10, clip.RadiusX);
            Assert.Equal(10, clip.RadiusY);
            Assert.True(clip.Rect.Width > 0 && clip.Rect.Height > 0);

            var bare = new GroupedSectionControl
            {
                BodyContent = new GroupedRowControl { Title = "Single row" },
            };
            Layout(bare, 400, 120);
            Assert.Equal(Visibility.Collapsed, Assert.IsType<Grid>(bare.FindName("HeaderRow")).Visibility);
        });
    }

    [Fact]
    public void GroupedRowControl_clickable_mode_invokes_command_shows_chevron_and_insets_divider()
    {
        RunWithBindingTrace(() =>
        {
            object? receivedParam = null;
            int clickCount = 0;
            var row = new GroupedRowControl
            {
                IconKey = "IconSparkles",
                Title = "Soul",
                Subtitle = "Coach persona and guardrails",
                ValueText = "SOUL.md",
                ShowChevron = true,
                ShowTopDivider = true,
                Command = new RelayCommand(() => receivedParam = "invoked"),
                CommandParameter = "soul",
            };
            row.Click += (_, _) => clickCount++;

            Layout(row, 640, 120);

            var button = Assert.IsType<Button>(row.FindName("RowButton"));
            var staticHost = Assert.IsType<Border>(row.FindName("StaticHost"));
            var topDivider = Assert.IsType<Border>(row.FindName("TopDivider"));
            var chevron = Assert.IsType<IconView>(row.FindName("ChevronGlyph"));

            Assert.Equal(Visibility.Visible, button.Visibility);
            Assert.Equal(Visibility.Collapsed, staticHost.Visibility);
            Assert.Equal(Visibility.Visible, chevron.Visibility);
            Assert.Equal(Visibility.Visible, topDivider.Visibility);
            Assert.Equal(new Thickness(42, 0, 14, 0), topDivider.Margin);
            Assert.True(button.ActualHeight >= 56, $"Expected subtitle row height >= 56, got {button.ActualHeight}.");
            Assert.Equal("Soul", AutomationProperties.GetName(button));

            button.Command.Execute(button.CommandParameter);
            button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Assert.Equal("invoked", receivedParam);
            Assert.Equal(1, clickCount);

            row.IconKey = null;
            Layout(row, 640, 120);
            Assert.Equal(new Thickness(14, 0, 14, 0), topDivider.Margin);
        });
    }

    [Fact]
    public void GroupedRowControl_non_clickable_hosts_control_without_nested_button_and_stacks_when_compact()
    {
        RunWithBindingTrace(() =>
        {
            var toggle = new CheckBox { Content = "On", IsChecked = true };
            var row = new GroupedRowControl
            {
                IconKey = "IconMic",
                Title = "Auto-stage copied items",
                Subtitle = "Watch clipboard for PoE2 items",
                ValueBadgeContent = toggle,
                IsClickable = false,
            };

            Layout(row, 640, 120);

            var button = Assert.IsType<Button>(row.FindName("RowButton"));
            var staticHost = Assert.IsType<Border>(row.FindName("StaticHost"));
            var rightSlot = Assert.IsType<StackPanel>(row.FindName("RightSlot"));

            Assert.Equal(Visibility.Collapsed, button.Visibility);
            Assert.Equal(Visibility.Visible, staticHost.Visibility);
            Assert.Null(FindVisibleButtonAncestor(toggle));
            Assert.Equal(0, Grid.GetRow(rightSlot));
            Assert.Equal(2, Grid.GetColumn(rightSlot));
            Assert.True(staticHost.ActualHeight >= 56);

            row.IsCompactStacked = true;
            Layout(row, 320, 160);

            Assert.Equal(1, Grid.GetRow(rightSlot));
            Assert.Equal(1, Grid.GetColumn(rightSlot));
            Assert.Equal(HorizontalAlignment.Left, rightSlot.HorizontalAlignment);

            Rect titleBounds = Assert.IsType<TextBlock>(row.FindName("TitleText"))
                .TransformToAncestor(row)
                .TransformBounds(new Rect(0, 0, ((FrameworkElement)row.FindName("TitleText")).ActualWidth, ((FrameworkElement)row.FindName("TitleText")).ActualHeight));
            Rect badgeBounds = rightSlot.TransformToAncestor(row)
                .TransformBounds(new Rect(0, 0, rightSlot.ActualWidth, rightSlot.ActualHeight));
            Assert.True(badgeBounds.Top >= titleBounds.Bottom, "Stacked right slot must sit below the title.");
        });
    }

    [Fact]
    public void SubViewHeaderControl_renders_breadcrumb_invokes_back_and_supports_compact_height()
    {
        RunWithBindingTrace(() =>
        {
            bool backInvoked = false;
            var action = new Button { Content = "Personalize" };
            var header = new SubViewHeaderControl
            {
                ParentLabel = "Settings",
                CurrentTitle = "Soul",
                BackCommand = new RelayCommand(() => backInvoked = true),
                RightContent = action,
                IsCompact = false,
            };

            Layout(header, 640, 80);

            var border = Assert.IsType<Border>(header.FindName("HeaderBorder"));
            var backButton = Assert.IsType<Button>(header.FindName("BackButton"));
            var parentText = Assert.IsType<TextBlock>(header.FindName("ParentText"));
            var currentTitle = Assert.IsType<TextBlock>(header.FindName("CurrentTitleText"));
            var rightHost = Assert.IsType<ContentPresenter>(header.FindName("RightContentHost"));

            Assert.Equal(52, border.ActualHeight);
            Assert.Equal("Settings", parentText.Text);
            Assert.Equal("Soul", currentTitle.Text);
            Assert.Equal("Back to Settings", AutomationProperties.GetName(backButton));
            Assert.Equal(Visibility.Visible, rightHost.Visibility);

            backButton.Command.Execute(null);
            Assert.True(backInvoked);

            header.ParentLabel = "Companion";
            header.CurrentTitle = "Memory";
            header.IsCompact = true;
            Layout(header, 320, 80);

            Assert.Equal(44, border.ActualHeight);
            Assert.Equal("Back to Companion", AutomationProperties.GetName(backButton));
            Assert.Equal("Companion", parentText.Text);
            Assert.Equal("Memory", currentTitle.Text);
        });
    }

    [Fact]
    public void GroupedRowControl_single_line_row_stays_compact_without_double_padding()
    {
        RunWithBindingTrace(() =>
        {
            var row = new GroupedRowControl
            {
                IconKey = "IconCpu",
                Title = "AI & Model",
                ValueText = "Antigravity",
                ShowChevron = true,
                IsClickable = true,
            };

            row.ApplyTemplate();
            row.Measure(new Size(640, double.PositiveInfinity));
            row.Arrange(new Rect(0, 0, 640, row.DesiredSize.Height));
            row.UpdateLayout();

            var button = Assert.IsType<Button>(row.FindName("RowButton"));
            var rowBody = Assert.IsType<Grid>(row.FindName("RowBody"));
            Assert.Equal(new Thickness(0), rowBody.Margin);
            Assert.True(button.ActualHeight <= 50, $"Expected single-line row height <= 50, got {button.ActualHeight}.");
            Assert.True(button.ActualHeight >= 46, $"Expected single-line row height >= 46, got {button.ActualHeight}.");
        });
    }

    private static Button? FindVisibleButtonAncestor(DependencyObject element)
    {
        DependencyObject? current = VisualTreeHelper.GetParent(element);
        while (current is not null)
        {
            if (current is Button button && button.Visibility == Visibility.Visible)
            {
                return button;
            }

            current = VisualTreeHelper.GetParent(current);
        }

        return null;
    }

    private static void Layout(FrameworkElement element, double width, double height)
    {
        element.ApplyTemplate();
        element.Measure(new Size(width, height));
        element.Arrange(new Rect(0, 0, width, height));
        element.UpdateLayout();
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
