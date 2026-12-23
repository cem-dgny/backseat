using System.IO;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;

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
            if (element is Window window)
            {
                window.WindowStartupLocation = WindowStartupLocation.Manual;
                window.ShowInTaskbar = false;
                window.ShowActivated = false;
                window.Left = -32000;
                window.Top = -32000;
                window.Width = width;
                window.Height = height;
                if (!window.IsVisible)
                {
                    window.Show();
                    openedWindow = true;
                }

                window.UpdateLayout();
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
            bitmap.Render(element);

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
}
