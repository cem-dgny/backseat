using System.Diagnostics;
using System.IO;
using System.Text;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Backseat.App.Controls.Common;
using Backseat.App.Infrastructure;
using Backseat.App.Tests.Infrastructure;
using Backseat.Core.Contracts;
using Xunit;

namespace Backseat.App.Tests.Ui;

public sealed class ImageLightboxStaTests
{
    private const string TinyPngBase64 =
        "iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAYAAAAfFcSJAAAADUlEQVR42mP8z8BQDwAFgwJ/lv5cWQAAAABJRU5ErkJggg==";

    private static ImagePreview ValidPreview() =>
        new(Convert.FromBase64String(TinyPngBase64), "image/png", 1600, 900);

    [Fact]
    public void Lightbox_opens_decodes_shows_caption_and_raises_save_and_close_events()
    {
        RunWithBindingTrace(() =>
        {
            var lightbox = new ImageLightboxControl();
            Layout(lightbox, 1280, 800);
            Assert.False(lightbox.IsOpen);
            Assert.Equal(Visibility.Collapsed, lightbox.Visibility);
            Assert.False(lightbox.IsHitTestVisible);

            ImagePreview preview = ValidPreview();
            int closeRequests = 0;
            var saveRequests = new List<ImageLightboxSaveRequest>();
            lightbox.CloseRequested += () => closeRequests++;
            lightbox.SaveRequested += saveRequests.Add;

            lightbox.Open(preview, "Screenshot 1 \u00b7 1600x900");
            Layout(lightbox, 1280, 800);

            Assert.True(lightbox.IsOpen);
            Assert.Equal(Visibility.Visible, lightbox.Visibility);
            Assert.True(lightbox.IsHitTestVisible);
            Assert.Same(preview, lightbox.Preview);
            Assert.Equal("Screenshot 1 \u00b7 1600x900", lightbox.Caption);

            var overlay = FindNamed<Grid>(lightbox, "OverlayRoot");
            Assert.Equal(Visibility.Visible, overlay.Visibility);
            Assert.True(overlay.IsHitTestVisible);
            var backdrop = FindNamed<Border>(lightbox, "Backdrop");
            Assert.Equal(0.92, backdrop.Opacity, 3);
            Assert.Same(Application.Current!.FindResource("BgInsetBrush"), backdrop.Background);

            var caption = FindNamed<TextBlock>(lightbox, "CaptionText");
            Assert.Equal("Screenshot 1 \u00b7 1600x900", caption.Text);
            Assert.Equal("Screenshot 1 \u00b7 1600x900", caption.ToolTip);
            Assert.Equal(TextTrimming.CharacterEllipsis, caption.TextTrimming);

            var image = FindNamed<Image>(lightbox, "PreviewImage");
            Assert.NotNull(image.Source);
            Assert.Equal(Stretch.Uniform, image.Stretch);
            Assert.Equal(StretchDirection.DownOnly, image.StretchDirection);
            Assert.Equal(BitmapScalingMode.HighQuality, RenderOptions.GetBitmapScalingMode(image));
            Assert.Equal(Visibility.Visible, image.Visibility);
            Assert.Equal(Visibility.Collapsed, FindNamed<TextBlock>(lightbox, "ErrorText").Visibility);
            Assert.True(FindNamed<Button>(lightbox, "SaveButton").IsEnabled);
            Assert.Equal("Save as...", (string)FindNamed<Button>(lightbox, "SaveButton").Content);
            Assert.Equal("Save image as PNG",
                AutomationProperties.GetName(FindNamed<Button>(lightbox, "SaveButton")));
            Assert.Equal("Close", (string)FindNamed<Button>(lightbox, "CloseButton").Content);
            Assert.Equal("Close image",
                AutomationProperties.GetName(FindNamed<Button>(lightbox, "CloseButton")));
            Assert.Equal("100%", FindNamed<TextBlock>(lightbox, "ZoomText").Text);

            Assert.True(lightbox.TryLoadImage(out var loaded));
            Assert.NotNull(loaded);
            Assert.True(loaded!.IsFrozen);

            var card = FindNamed<Border>(lightbox, "Card");
            Assert.True(card.ActualWidth <= 960.5, $"Card width {card.ActualWidth} exceeded 960.");
            Rect cardBounds = card.TransformToAncestor(lightbox)
                .TransformBounds(new Rect(0, 0, card.ActualWidth, card.ActualHeight));
            Assert.True(cardBounds.Left >= 0 && cardBounds.Right <= 1280.5);
            Assert.True(cardBounds.Top >= 0 && cardBounds.Bottom <= 800.5);

            FindNamed<Button>(lightbox, "SaveButton").RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            ImageLightboxSaveRequest save = Assert.Single(saveRequests);
            Assert.Same(preview, save.Preview);
            Assert.Equal("Screenshot 1 \u00b7 1600x900", save.Caption);

            FindNamed<Button>(lightbox, "CloseButton").RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Assert.Equal(1, closeRequests);
            Assert.False(lightbox.IsOpen);
            Assert.Equal(Visibility.Collapsed, lightbox.Visibility);
            Assert.False(lightbox.IsHitTestVisible);
            Assert.Equal(Visibility.Collapsed, overlay.Visibility);
            Assert.Null(lightbox.Preview);
            Assert.Null(image.Source);
            Assert.Equal(string.Empty, lightbox.Caption);
            Assert.False(FindNamed<Button>(lightbox, "SaveButton").IsEnabled);
        });
    }

    [Fact]
    public void Lightbox_zoom_clamps_and_double_click_toggles_between_one_and_two()
    {
        RunWithBindingTrace(() =>
        {
            var lightbox = new ImageLightboxControl();
            lightbox.Open(ValidPreview(), "Zoom test");
            Layout(lightbox, 1280, 800);

            Assert.Equal(1.0, lightbox.Zoom);
            FindNamed<Image>(lightbox, "PreviewImage").LayoutTransform
                .Let(transform => Assert.Equal(1.0, Assert.IsType<ScaleTransform>(transform).ScaleX));

            lightbox.ToggleZoom();
            Assert.Equal(2.0, lightbox.Zoom);
            Assert.Equal("200%", FindNamed<TextBlock>(lightbox, "ZoomText").Text);
            var scale = Assert.IsType<ScaleTransform>(FindNamed<Image>(lightbox, "PreviewImage").LayoutTransform);
            Assert.Equal(2.0, scale.ScaleX);
            Assert.Equal(2.0, scale.ScaleY);

            lightbox.ToggleZoom();
            Assert.Equal(1.0, lightbox.Zoom);
            Assert.Equal("100%", FindNamed<TextBlock>(lightbox, "ZoomText").Text);

            lightbox.ZoomBy(1.15);
            Assert.Equal(1.15, lightbox.Zoom, 3);
            lightbox.ZoomBy(100);
            Assert.Equal(4.0, lightbox.Zoom);
            lightbox.ZoomBy(0.0001);
            Assert.Equal(0.5, lightbox.Zoom);
            Assert.Equal("50%", FindNamed<TextBlock>(lightbox, "ZoomText").Text);
            Assert.Equal(0.5, scale.ScaleX);

            lightbox.Open(ValidPreview(), "Reset zoom");
            Assert.Equal(1.0, lightbox.Zoom);
            Assert.Equal("100%", FindNamed<TextBlock>(lightbox, "ZoomText").Text);
        });
    }

    [Fact]
    public void Lightbox_backdrop_and_keyboard_close_are_idempotent()
    {
        RunWithBindingTrace(() =>
        {
            var lightbox = new ImageLightboxControl();
            lightbox.Open(ValidPreview(), "Close test");
            Layout(lightbox, 1280, 800);

            var backdrop = FindNamed<Border>(lightbox, "Backdrop");
            var caption = FindNamed<TextBlock>(lightbox, "CaptionText");
            Assert.True(lightbox.IsBackdropSource(backdrop));
            Assert.True(lightbox.IsBackdropSource(FindNamed<Grid>(lightbox, "OverlayRoot")));
            Assert.False(lightbox.IsBackdropSource(caption));

            int closeRequests = 0;
            lightbox.CloseRequested += () => closeRequests++;
            lightbox.CloseFromKeyboard();
            Assert.Equal(1, closeRequests);
            Assert.False(lightbox.IsOpen);
            lightbox.CloseFromKeyboard();
            Assert.Equal(1, closeRequests);

            lightbox.Open(ValidPreview(), "Backdrop test");
            lightbox.ActivateBackdrop();
            Assert.Equal(2, closeRequests);
            Assert.False(lightbox.IsOpen);
        });
    }

    [Fact]
    public void Lightbox_invalid_image_shows_inline_error_and_disables_save()
    {
        RunWithBindingTrace(() =>
        {
            var lightbox = new ImageLightboxControl();
            var preview = new ImagePreview([1, 2, 3, 4], "image/png", 10, 10);
            var saveRequests = new List<ImageLightboxSaveRequest>();
            lightbox.SaveRequested += saveRequests.Add;

            lightbox.Open(preview, "Broken image");
            Layout(lightbox, 1280, 800);

            Assert.True(lightbox.IsOpen);
            var error = FindNamed<TextBlock>(lightbox, "ErrorText");
            Assert.Equal(Visibility.Visible, error.Visibility);
            Assert.Equal("Image preview unavailable", error.Text);
            Assert.Same(Application.Current!.FindResource("StateErrorBrush"), error.Foreground);
            Assert.Null(FindNamed<Image>(lightbox, "PreviewImage").Source);
            Button save = FindNamed<Button>(lightbox, "SaveButton");
            Assert.False(save.IsEnabled);
            save.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Assert.Empty(saveRequests);
            Assert.False(lightbox.TryLoadImage(out BitmapSource? source));
            Assert.Null(source);
            Assert.False(lightbox.SaveCurrentToPng(Path.Combine(Path.GetTempPath(), "missing-" + Guid.NewGuid().ToString("N") + ".png")));
        });
    }

    [Fact]
    public void Lightbox_saves_current_image_as_png_and_fails_cleanly_on_bad_path()
    {
        RunWithBindingTrace(() =>
        {
            string directory = Path.Combine(Path.GetTempPath(), "backseat-lightbox-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(directory);
            try
            {
                string path = Path.Combine(directory, "shot.png");
                var lightbox = new ImageLightboxControl();
                lightbox.Open(ValidPreview(), "Save test");
                Layout(lightbox, 1280, 800);

                Assert.True(lightbox.SaveCurrentToPng(path));
                byte[] bytes = File.ReadAllBytes(path);
                Assert.True(bytes.Length > 8);
                Assert.Equal(0x89, bytes[0]);
                Assert.Equal(0x50, bytes[1]);
                Assert.Equal(0x4E, bytes[2]);
                Assert.Equal(0x47, bytes[3]);

                Assert.False(lightbox.SaveCurrentToPng(directory));
                Assert.False(lightbox.SaveCurrentToPng(string.Empty));

                lightbox.Close();
                Assert.False(lightbox.SaveCurrentToPng(Path.Combine(directory, "after-close.png")));
            }
            finally
            {
                Directory.Delete(directory, recursive: true);
            }
        });
    }

    [Fact]
    public void Lightbox_traps_keyboard_focus_inside_buttons_and_restores_on_close()
    {
        RunWithBindingTrace(() =>
        {
            var background = new Button
            {
                Content = "Background",
                Width = 120,
                Height = 32,
                HorizontalAlignment = HorizontalAlignment.Left,
                VerticalAlignment = VerticalAlignment.Top,
            };
            var lightbox = new ImageLightboxControl();
            var root = new Grid();
            root.Children.Add(background);
            root.Children.Add(lightbox);
            var window = new Window
            {
                Content = root,
                Width = 900,
                Height = 700,
                WindowStartupLocation = WindowStartupLocation.Manual,
                Left = -32000,
                Top = -32000,
                ShowInTaskbar = false,
            };
            try
            {
                window.Show();
                window.UpdateLayout();
                background.Focus();
                Keyboard.Focus(background);
                Assert.Same(background, Keyboard.FocusedElement);

                lightbox.Open(ValidPreview(), "Focus trap");
                window.UpdateLayout();

                Button save = FindNamed<Button>(lightbox, "SaveButton");
                Button close = FindNamed<Button>(lightbox, "CloseButton");
                var overlay = FindNamed<Grid>(lightbox, "OverlayRoot");
                var card = FindNamed<Border>(lightbox, "Card");
                Assert.False(lightbox.Focusable);
                Assert.False(lightbox.IsTabStop);
                Assert.Equal(KeyboardNavigationMode.Cycle, KeyboardNavigation.GetTabNavigation(overlay));
                Assert.Equal(KeyboardNavigationMode.Cycle, KeyboardNavigation.GetControlTabNavigation(overlay));
                Assert.Equal(KeyboardNavigationMode.Cycle, KeyboardNavigation.GetDirectionalNavigation(overlay));
                Assert.Equal(KeyboardNavigationMode.Cycle, KeyboardNavigation.GetTabNavigation(card));
                Assert.Equal(KeyboardNavigationMode.Cycle, KeyboardNavigation.GetControlTabNavigation(card));
                Assert.Equal(KeyboardNavigationMode.Cycle, KeyboardNavigation.GetDirectionalNavigation(card));
                Assert.Same(close, Keyboard.FocusedElement);

                close.MoveFocus(new TraversalRequest(FocusNavigationDirection.Next));
                Assert.Same(save, Keyboard.FocusedElement);
                save.MoveFocus(new TraversalRequest(FocusNavigationDirection.Next));
                Assert.Same(close, Keyboard.FocusedElement);
                close.MoveFocus(new TraversalRequest(FocusNavigationDirection.Previous));
                Assert.Same(save, Keyboard.FocusedElement);
                save.MoveFocus(new TraversalRequest(FocusNavigationDirection.Previous));
                Assert.Same(close, Keyboard.FocusedElement);

                lightbox.Close();
                window.UpdateLayout();
                Assert.Same(background, Keyboard.FocusedElement);
            }
            finally
            {
                window.Close();
            }
        });
    }

    [Fact]
    public void Lightbox_has_no_overflow_at_1280_and_560()
    {
        RunWithBindingTrace(() =>
        {
            var lightbox = new ImageLightboxControl();
            lightbox.Open(new ImagePreview(
                Convert.FromBase64String(TinyPngBase64),
                "image/png",
                1920,
                1080), "A very long caption that should truncate with ellipsis instead of overflowing the footer");
            foreach ((double width, double height) in new[] { (1280.0, 800.0), (560.0, 800.0) })
            {
                Layout(lightbox, width, height);
                Assert.True(lightbox.ActualWidth <= width + 0.5);
                Assert.True(lightbox.DesiredSize.Width <= width + 0.5);
                Border card = FindNamed<Border>(lightbox, "Card");
                Rect bounds = card.TransformToAncestor(lightbox)
                    .TransformBounds(new Rect(0, 0, card.ActualWidth, card.ActualHeight));
                Assert.True(bounds.Left >= -0.5, $"Card left {bounds.Left} at {width}.");
                Assert.True(bounds.Right <= width + 0.5, $"Card right {bounds.Right} exceeded {width}.");
                Assert.True(bounds.Bottom <= height + 0.5, $"Card bottom {bounds.Bottom} exceeded {height}.");
                Button close = FindNamed<Button>(lightbox, "CloseButton");
                Rect closeBounds = close.TransformToAncestor(card)
                    .TransformBounds(new Rect(0, 0, close.ActualWidth, close.ActualHeight));
                Assert.True(closeBounds.Right <= card.ActualWidth + 0.5);
            }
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

internal static class TestValueExtensions
{
    public static T Let<T>(this T value, Action<T> assert)
    {
        assert(value);
        return value;
    }
}
