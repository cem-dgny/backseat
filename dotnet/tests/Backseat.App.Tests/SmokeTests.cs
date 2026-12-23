using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using Backseat.App.Tests.Infrastructure;
using Backseat.App.Views;
using Xunit;

namespace Backseat.App.Tests;

public sealed class SmokeTests
{
    private static readonly byte[] PngSignature = [0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A];

    [Fact]
    public void MainWindow_instantiates_on_sta_with_dark_canvas()
    {
        StaTestApplication.RunOnSta(() =>
        {
            var window = new MainWindow();

            Assert.Equal("Backseat", window.Title);
            Assert.Equal(1280, window.Width);
            Assert.Equal(800, window.Height);
            Assert.Equal(560, window.MinWidth);
            Assert.Equal(560, window.MinHeight);
            var background = Assert.IsType<SolidColorBrush>(window.Background);
            Assert.Equal(Color.FromRgb(0x17, 0x18, 0x1C), background.Color);
        });
    }

    [Fact]
    public void VisualFixture_renders_main_window_to_png_on_sta()
    {
        string outputPath = Path.Combine(
            Path.GetTempPath(),
            $"backseat-wpf-smoke-{Guid.NewGuid():N}.png");
        try
        {
            StaTestApplication.RunOnSta(() =>
            {
                var window = new MainWindow();
                VisualFixture.RenderPngToFile(
                    window,
                    VisualFixture.WideWidth,
                    VisualFixture.WideHeight,
                    outputPath);
            });

            byte[] png = File.ReadAllBytes(outputPath);
            Assert.True(png.Length > PngSignature.Length);
            Assert.Equal(PngSignature, png[..PngSignature.Length]);
        }
        finally
        {
            File.Delete(outputPath);
        }
    }

    [Fact]
    public void VisualFixture_measures_and_renders_compact_framework_element()
    {
        StaTestApplication.RunOnSta(() =>
        {
            var element = new Border
            {
                Background = new SolidColorBrush(Color.FromRgb(0x17, 0x18, 0x1C)),
                Child = new TextBlock { Text = "Backseat" },
            };

            byte[] png = VisualFixture.RenderPng(
                element,
                VisualFixture.CompactWidth,
                VisualFixture.CompactHeight);

            Assert.True(png.Length > PngSignature.Length);
            Assert.Equal(PngSignature, png[..PngSignature.Length]);
            Assert.Equal(
                new Rect(0, 0, VisualFixture.CompactWidth, VisualFixture.CompactHeight),
                VisualFixture.GetLayoutBounds(element));
        });
    }
}
