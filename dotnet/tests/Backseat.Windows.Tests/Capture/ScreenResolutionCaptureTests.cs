using System.Drawing;
using System.Drawing.Imaging;
using Backseat.Core.Contracts;
using Backseat.Windows.Capture;
using Xunit;

namespace Backseat.Windows.Tests.Capture;

public sealed class ScreenResolutionCaptureTests
{
    private static readonly MonitorInfo Monitor4K = new(0, 0, 3840, 2160, true);
    private static readonly MonitorInfo Monitor720p = new(0, 0, 1280, 720, true);

    [Theory]
    [InlineData(1280, 1280, 720)]
    [InlineData(1920, 1920, 1080)]
    [InlineData(2560, 2560, 1440)]
    [InlineData(1600, 1600, 900)]
    [InlineData(0, 3840, 2160)]
    public void Capture_resizes_4k_frame_to_configured_max_width(
        int maxWidth,
        int expectedWidth,
        int expectedHeight)
    {
        var grabbed = new List<MonitorInfo>();
        var service = CreateService(Monitor4K, 3840, 2160, grabbed);

        CapturedImage? image = service.Capture(new ScreenConfig
        {
            MaxWidth = maxWidth,
            Format = "jpeg",
            Quality = 85,
            CaptureActiveMonitor = true,
        });

        Assert.NotNull(image);
        Assert.Single(grabbed);
        Assert.Same(Monitor4K, grabbed[0]);
        Assert.Equal(expectedWidth, image.Width);
        Assert.Equal(expectedHeight, image.Height);
        Assert.Equal("image/jpeg", image.Mime);
        Assert.Equal(0xFF, image.Data[0]);
        Assert.Equal(0xD8, image.Data[1]);
    }

    [Fact]
    public void Capture_with_native_max_width_keeps_4k_dimensions_intact()
    {
        var service = CreateService(Monitor4K, 3840, 2160, new List<MonitorInfo>());

        CapturedImage? image = service.Capture(new ScreenConfig
        {
            MaxWidth = ScreenResolutionCatalog.NativeMaxWidth,
            Format = "png",
            Quality = 85,
            CaptureActiveMonitor = true,
        });

        Assert.NotNull(image);
        Assert.Equal(3840, image.Width);
        Assert.Equal(2160, image.Height);
        Assert.Equal("image/png", image.Mime);
        Assert.Equal(0x89, image.Data[0]);
        Assert.Equal(0x50, image.Data[1]);
    }

    [Fact]
    public void Capture_never_upscales_a_smaller_monitor()
    {
        var service = CreateService(Monitor720p, 1280, 720, new List<MonitorInfo>());

        CapturedImage? image = service.Capture(new ScreenConfig
        {
            MaxWidth = ScreenResolutionCatalog.Preset1440pMaxWidth,
            Format = "jpeg",
            Quality = 85,
            CaptureActiveMonitor = true,
        });

        Assert.NotNull(image);
        Assert.Equal(1280, image.Width);
        Assert.Equal(720, image.Height);
        Assert.Equal("image/jpeg", image.Mime);
    }

    private static ScreenCaptureService CreateService(
        MonitorInfo monitor,
        int width,
        int height,
        List<MonitorInfo> grabbed)
    {
        var locator = new MonitorLocator(() => [monitor], () => monitor);
        return new ScreenCaptureService(
            locator,
            logWarning: null,
            grab: source =>
            {
                grabbed.Add(source);
                return CreateSolidBitmap(width, height);
            });
    }

    private static Bitmap CreateSolidBitmap(int width, int height)
    {
        var bitmap = new Bitmap(width, height, PixelFormat.Format24bppRgb);
        try
        {
            using Graphics graphics = Graphics.FromImage(bitmap);
            graphics.Clear(Color.FromArgb(48, 96, 144));
            return bitmap;
        }
        catch
        {
            bitmap.Dispose();
            throw;
        }
    }
}
