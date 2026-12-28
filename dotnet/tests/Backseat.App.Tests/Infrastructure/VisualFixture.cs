using System.IO;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Backseat.App.ViewModels;
using Backseat.App.Views;

namespace Backseat.App.Tests.Infrastructure;

/// <summary>
/// Deterministic WPF layout and PNG rendering helper shared by visual tests.
/// Renders a FrameworkElement at 1280x800 (Wide) or 560x800 (Compact) using
/// RenderTargetBitmap and a 96 DPI Pbgra32 surface.
/// </summary>
public static class VisualFixture
{
    public const int WideWidth = 1280;
    public const int WideHeight = 800;
    public const int CompactWidth = 560;
    public const int CompactHeight = 800;

    public static byte[] RenderPng(FrameworkElement element, int width, int height)
    {
        ArgumentNullException.ThrowIfNull(element);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(width);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(height);

        bool openedWindow = false;
        try
        {
            Visual renderTarget = element;
            if (element is Window window)
            {
                if (!window.IsVisible)
                {
                    TestWindowPlacement.PositionOnSecondaryMonitor(window);
                    window.Width = width;
                    window.Height = height;
                    window.Show();
                    openedWindow = true;
                }
                else
                {
                    if (TestWindowPlacement.TryGetSecondaryWorkAreaPixels(out _)
                        && !TestWindowPlacement.IsWindowOnNonPrimaryMonitor(window))
                    {
                        TestWindowPlacement.PositionOnSecondaryMonitor(window);
                    }

                    window.Width = width;
                    window.Height = height;
                }

                window.UpdateLayout();

                // On headless/CI displays narrower or shorter than the target size
                // (for example 1024x768 on GitHub Actions windows-latest), WPF clamps
                // top-level Window layout to GetSystemMetrics(SM_CXMAXTRACK/SM_CYMAXTRACK).
                // When clamped, synchronize ShellViewModel width and lay out the window's
                // root content at the exact requested dimensions so responsive Wide layout
                // and binding checks run identically to wide desktop monitors.
                if ((window.ActualWidth < width - 1.0 || window.ActualHeight < height - 1.0)
                    && window.Content is FrameworkElement content)
                {
                    var shell = window.DataContext as ShellViewModel;
                    shell?.UpdateWidth(width);

                    window.UpdateLayout();

                    // Subtract non-client border chrome so arranged content matches unclamped
                    // desktop window.Content dimensions (for example Narrow 760x800 clamped by
                    // height on 1024x768 CI runners).
                    double nonClientWidth = content.ActualWidth > 0
                        ? Math.Max(0.0, window.ActualWidth - content.ActualWidth)
                        : 0.0;
                    double nonClientHeight = content.ActualHeight > 0
                        ? Math.Max(0.0, window.ActualHeight - content.ActualHeight)
                        : 0.0;
                    double contentWidth = Math.Max(1.0, width - nonClientWidth);
                    double contentHeight = Math.Max(1.0, height - nonClientHeight);

                    // Widening the sidebar during window.UpdateLayout() shrinks ViewHost/LiveView
                    // inside the clamped window, firing LiveView.OnSizeChanged -> UpdateAdaptive(),
                    // which reads the clamped window.ActualWidth and overwrites shell.Live.Adaptive
                    // and WorkspaceWidth. Re-sync shell width before measuring at target dimensions.
                    // We intentionally leave shell at the rendered width even when openedWindow is
                    // false (matching the unclamped path), because callers assert post-render state.
                    // Direct content.Measure/Arrange also leaves a deferred WPF layout pass queued
                    // on the dispatcher, so callers should inspect layout/adaptive state immediately
                    // after render rather than after a post-render DispatcherPriority.Loaded/Render flush.
                    shell?.UpdateWidth(width);
                    content.Measure(new Size(contentWidth, contentHeight));
                    content.Arrange(new Rect(0, 0, contentWidth, contentHeight));

                    // Align LiveViewModel workspace width with the arranged target size so
                    // CompanionMaxWidth, CompanionWidth, and CompanionDrawerWidth match unclamped
                    // rendering. Calling window.UpdateLayout() here would re-clamp content.
                    if (shell is not null)
                    {
                        LiveView? liveView = FindVisualDescendant<LiveView>(content);
                        if (liveView is not null && liveView.ActualWidth > 0)
                        {
                            shell.Live.SetWorkspaceWidth(liveView.ActualWidth);
                            content.Measure(new Size(contentWidth, contentHeight));
                            content.Arrange(new Rect(0, 0, contentWidth, contentHeight));
                        }
                    }

                    renderTarget = content;
                }
            }
            else
            {
                element.Width = width;
                element.Height = height;
                element.Measure(new Size(width, height));
                element.Arrange(new Rect(0, 0, width, height));
                element.UpdateLayout();
            }

            var bitmap = new RenderTargetBitmap(width, height, 96, 96, PixelFormats.Pbgra32);
            bitmap.Render(renderTarget);

            var encoder = new PngBitmapEncoder();
            encoder.Frames.Add(BitmapFrame.Create(bitmap));
            using var buffer = new MemoryStream();
            encoder.Save(buffer);
            return buffer.ToArray();
        }
        finally
        {
            if (openedWindow && element is Window window && window.IsLoaded)
            {
                window.Close();
            }
        }
    }

    public static string RenderPngToFile(
        FrameworkElement element,
        int width,
        int height,
        string outputPath)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(outputPath);
        byte[] png = RenderPng(element, width, height);
        string? directory = Path.GetDirectoryName(outputPath);
        if (!string.IsNullOrEmpty(directory))
        {
            Directory.CreateDirectory(directory);
        }

        File.WriteAllBytes(outputPath, png);
        return outputPath;
    }

    public static Rect GetLayoutBounds(FrameworkElement element)
    {
        ArgumentNullException.ThrowIfNull(element);
        return new Rect(0, 0, element.ActualWidth, element.ActualHeight);
    }

    private static T? FindVisualDescendant<T>(DependencyObject root)
        where T : DependencyObject
    {
        int count = VisualTreeHelper.GetChildrenCount(root);
        for (int index = 0; index < count; index++)
        {
            DependencyObject child = VisualTreeHelper.GetChild(root, index);
            if (child is T match)
            {
                return match;
            }

            T? nested = FindVisualDescendant<T>(child);
            if (nested is not null)
            {
                return nested;
            }
        }

        return null;
    }
}
