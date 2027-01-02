using System.Diagnostics;
using System.Text;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Media;
using Backseat.App.Controls.Live;
using Backseat.App.Infrastructure;
using Backseat.App.Tests.Infrastructure;
using Backseat.App.ViewModels;
using Backseat.Core.Contracts;
using Xunit;

namespace Backseat.App.Tests.Ui;

public sealed class StagingTrayStaTests
{
    private const string TinyPngBase64 =
        "iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAYAAAAfFcSJAAAADUlEQVR42mP8z8BQDwAFgwJ/lv5cWQAAAABJRU5ErkJggg==";

    [Fact]
    public void StagingTray_image_tile_opens_command_and_keeps_remove_separate()
    {
        RunWithBindingTrace(() =>
        {
            double now = 10;
            var preview = new ImagePreview(Convert.FromBase64String(TinyPngBase64), "image/png", 1600, 900);
            var staging = new StagingViewModel(() => now);
            staging.ApplyStaging(new StagingState
            {
                TtlSeconds = 90,
                Images =
                [
                    new StagedItemInfo
                    {
                        Id = "img1",
                        Kind = "image",
                        Label = "Screenshot 1",
                        Detail = "1600x900",
                        TtlRemainingS = 30,
                        Preview = preview,
                    },
                ],
                Clips =
                [
                    new StagedItemInfo
                    {
                        Id = "clip1",
                        Kind = "clipboard",
                        Label = "Brimstone Weaver",
                        Detail = "Rare Wand",
                        TtlRemainingS = 60,
                    },
                ],
            });

            var opened = new List<string>();
            var removed = new List<string>();
            var tray = new StagingTrayControl
            {
                Staging = staging,
                OpenImageCommand = new RelayCommand<string>(id => opened.Add(id!)),
                RemoveCommand = new RelayCommand<string>(id => removed.Add(id!)),
                ClearCommand = new RelayCommand(() => { }),
            };
            Layout(tray, 560, 44);

            Assert.Single(staging.Items, item => item.HasImagePreview);
            Assert.Same(preview, staging.Items[0].Preview);
            Assert.NotNull(staging.Items[0].Thumbnail);

            Button openImage = FindVisualChildren<Button>(tray)
                .Single(button => AutomationProperties.GetName(button) == "Open staged image Screenshot 1");
            Assert.Equal(Visibility.Visible, openImage.Visibility);
            Assert.Equal("View image", openImage.ToolTip);
            Assert.True(openImage.Focusable);
            Image thumbnail = Assert.Single(FindVisualChildren<Image>(openImage));
            Assert.NotNull(thumbnail.Source);
            Border? thumbnailBorder = VisualTreeHelper.GetParent(thumbnail) as Border;
            Assert.NotNull(thumbnailBorder);
            Assert.Equal(32, thumbnailBorder!.Width);
            Assert.Equal(24, thumbnailBorder.Height);

            openImage.Command!.Execute(openImage.CommandParameter);
            Assert.Equal(["img1"], opened);

            Assert.DoesNotContain(
                FindVisualChildren<Button>(tray),
                button => AutomationProperties.GetName(button) == "Open staged image Brimstone Weaver"
                    && button.Visibility == Visibility.Visible);
            Assert.Contains(
                FindVisualChildren<TextBlock>(tray),
                block => block.Text == "Brimstone Weaver");

            List<Button> removeButtons = FindVisualChildren<Button>(tray)
                .Where(button => AutomationProperties.GetName(button).StartsWith("Remove ", StringComparison.Ordinal))
                .ToList();
            Assert.Equal(2, removeButtons.Count);
            Button removeImage = removeButtons.Single(button =>
                AutomationProperties.GetName(button) == "Remove Screenshot 1");
            removeImage.Command!.Execute(removeImage.CommandParameter);
            Assert.Equal(["img1"], removed);
            Assert.True(tray.DesiredSize.Width <= 560.5);
        });
    }

    [Fact]
    public void StagingTray_collapses_to_zero_height_when_empty_and_expands_with_items()
    {
        RunWithBindingTrace(() =>
        {
            var staging = new StagingViewModel(() => 10);
            var tray = new StagingTrayControl
            {
                Staging = staging,
                OpenImageCommand = new RelayCommand<string>(_ => { }),
                RemoveCommand = new RelayCommand<string>(_ => { }),
                ClearCommand = new RelayCommand(() => { }),
            };

            LayoutAutoHeight(tray, 480);
            Assert.Equal(0.0, tray.DesiredSize.Height, 0.5);
            Assert.Equal(0.0, tray.ActualHeight, 0.5);
            Assert.DoesNotContain(
                FindVisualChildren<TextBlock>(tray),
                block => block.Text.Contains("Stage screenshots", StringComparison.Ordinal));

            staging.ApplyStaging(new StagingState
            {
                TtlSeconds = 90,
                Clips =
                [
                    new StagedItemInfo
                    {
                        Id = "clip1",
                        Kind = "clipboard",
                        Label = "Brimstone Weaver",
                        Detail = "Rare Wand",
                        TtlRemainingS = 60,
                    },
                ],
            });
            LayoutAutoHeight(tray, 480);
            Assert.True(tray.ActualHeight > 0);
            Assert.Contains(
                FindVisualChildren<TextBlock>(tray),
                block => block.Text == "Brimstone Weaver");
        });
    }

    [Fact]
    public void ApplyStaging_keeps_item_when_distinct_previews_share_bytes()
    {
        RunWithBindingTrace(() =>
        {
            double now = 15;
            byte[] data = Convert.FromBase64String(TinyPngBase64);
            var staging = new StagingViewModel(() => now);
            StagingState Build(ImagePreview preview) => new()
            {
                TtlSeconds = 90,
                Images =
                [
                    new StagedItemInfo
                    {
                        Id = "img1",
                        Kind = "image",
                        Label = "Screenshot 1",
                        Detail = "1600x900",
                        TtlRemainingS = 30,
                        Preview = preview,
                    },
                ],
            };

            staging.ApplyStaging(Build(new ImagePreview(data, "image/png", 1600, 900)));
            StagedItemViewModel first = Assert.Single(staging.Items);

            staging.ApplyStaging(Build(new ImagePreview(data, "image/png", 1600, 900)));
            StagedItemViewModel second = Assert.Single(staging.Items);
            Assert.Same(first, second);
        });
    }

    [Fact]
    public void StagingTray_non_image_item_stays_non_clickable_without_open_command()
    {
        RunWithBindingTrace(() =>
        {
            double now = 20;
            var staging = new StagingViewModel(() => now);
            staging.ApplyStaging(new StagingState
            {
                TtlSeconds = 90,
                Clips =
                [
                    new StagedItemInfo
                    {
                        Id = "clip1",
                        Kind = "clipboard",
                        Label = "Brimstone Weaver",
                        Detail = "Rare Wand",
                        TtlRemainingS = 60,
                    },
                ],
            });
            var opened = new List<string>();
            var tray = new StagingTrayControl
            {
                Staging = staging,
                OpenImageCommand = new RelayCommand<string>(id => opened.Add(id!)),
                RemoveCommand = new RelayCommand<string>(_ => { }),
                ClearCommand = new RelayCommand(() => { }),
            };
            Layout(tray, 480, 44);

            Assert.False(staging.Items[0].HasImagePreview);
            Assert.Null(staging.Items[0].Preview);
            Assert.DoesNotContain(
                FindVisualChildren<Button>(tray),
                button => AutomationProperties.GetName(button).StartsWith("Open staged image", StringComparison.Ordinal)
                    && button.Visibility == Visibility.Visible);
            Assert.Contains(FindVisualChildren<TextBlock>(tray), block => block.Text == "Brimstone Weaver");
            Assert.Contains(FindVisualChildren<TextBlock>(tray), block => block.Text == "Rare Wand");
            Assert.Empty(opened);
            Assert.Contains(
                FindVisualChildren<Button>(tray),
                button => AutomationProperties.GetName(button) == "Remove Brimstone Weaver");
        });
    }

    [Fact]
    public void StagingTray_shows_eviction_notice_and_wraps_ten_items_without_overflow()
    {
        RunWithBindingTrace(() =>
        {
            var staging = new StagingViewModel(() => 10);
            staging.ApplyStaging(new StagingState
            {
                TtlSeconds = 90,
                MaxStagedClips = 10,
                EvictionNotice = "10-item limit reached; dropped oldest item (Item 1).",
                Clips = Enumerable.Range(2, 10)
                    .Select(index => new StagedItemInfo
                    {
                        Id = $"clip{index}",
                        Kind = "clipboard",
                        Label = $"Item {index}",
                        Detail = "Rare Wand",
                        TtlRemainingS = 60,
                    })
                    .ToArray(),
            });
            var tray = new StagingTrayControl
            {
                Staging = staging,
                RemoveCommand = new RelayCommand<string>(_ => { }),
                ClearCommand = new RelayCommand(() => { }),
            };
            LayoutAutoHeight(tray, 560);

            string[] texts = FindVisualChildren<TextBlock>(tray).Select(block => block.Text).ToArray();
            TextBlock notice = Assert.Single(
                FindVisualChildren<TextBlock>(tray),
                block => block.Text == "10-item limit reached; dropped oldest item (Item 1).");
            Assert.Equal(Visibility.Visible, ((UIElement)VisualTreeHelper.GetParent(notice)).Visibility);
            Assert.All(Enumerable.Range(2, 10), index => Assert.Contains($"Item {index}", texts));
            Assert.True(tray.ActualHeight > 44);
            Assert.True(tray.DesiredSize.Width <= 560.5);

            List<Button> removeButtons = FindVisualChildren<Button>(tray)
                .Where(button => AutomationProperties.GetName(button).StartsWith("Remove ", StringComparison.Ordinal))
                .ToList();
            Assert.Equal(10, removeButtons.Count);
            Assert.True(removeButtons.Select(button => Math.Round(button.TranslatePoint(new Point(0, 0), tray).Y))
                .Distinct()
                .Count() > 1);
            Assert.All(
                removeButtons,
                button =>
                {
                    Rect bounds = button.TransformToAncestor(tray)
                        .TransformBounds(new Rect(0, 0, button.ActualWidth, button.ActualHeight));
                    Assert.True(bounds.Left >= -0.5 && bounds.Right <= tray.ActualWidth + 0.5);
                });

            staging.ClearLocal();
            LayoutAutoHeight(tray, 560);
            Assert.Equal(0.0, tray.DesiredSize.Height, 0.5);
        });
    }

    [Fact]
    public void StagingTray_long_eviction_notice_wraps_within_528px_tray()
    {
        const string longLabel = "Glorious Vanquisher Exquisite Lacquered Imperial Bow";
        RunWithBindingTrace(() =>
        {
            var staging = new StagingViewModel(() => 10);
            staging.ApplyStaging(new StagingState
            {
                TtlSeconds = 90,
                MaxStagedClips = 10,
                EvictionNotice = $"10-item limit reached; dropped oldest item ({longLabel}).",
                Clips = Enumerable.Range(2, 10)
                    .Select(index => new StagedItemInfo
                    {
                        Id = $"clip{index}",
                        Kind = "clipboard",
                        Label = $"Item {index}",
                        Detail = "Rare Wand",
                        TtlRemainingS = 60,
                    })
                    .ToArray(),
            });
            var tray = new StagingTrayControl
            {
                Staging = staging,
                RemoveCommand = new RelayCommand<string>(_ => { }),
                ClearCommand = new RelayCommand(() => { }),
            };
            LayoutAutoHeight(tray, 528);

            TextBlock notice = Assert.Single(
                FindVisualChildren<TextBlock>(tray),
                block => block.Text == staging.EvictionNotice);
            Rect bounds = notice.TransformToAncestor(tray)
                .TransformBounds(new Rect(0, 0, notice.ActualWidth, notice.ActualHeight));
            Assert.True(bounds.Left >= -0.5);
            Assert.True(bounds.Right <= tray.ActualWidth + 0.5);
            Assert.True(notice.ActualWidth <= tray.ActualWidth + 0.5);
            Assert.True(notice.ActualHeight > 20, $"Notice did not wrap: height {notice.ActualHeight}.");

            ScrollViewer chipScroll = Assert.Single(FindVisualChildren<ScrollViewer>(tray));
            Assert.Equal(132, chipScroll.MaxHeight);
            Assert.True(chipScroll.ActualHeight <= 132.5);
        });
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

    private static void LayoutAutoHeight(FrameworkElement element, double width)
    {
        element.Width = width;
        element.Height = double.NaN;
        element.ApplyTemplate();
        element.Measure(new Size(width, double.PositiveInfinity));
        element.Arrange(new Rect(0, 0, width, element.DesiredSize.Height));
        element.UpdateLayout();
        element.Measure(new Size(width, double.PositiveInfinity));
        element.Arrange(new Rect(0, 0, width, element.DesiredSize.Height));
        element.UpdateLayout();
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
