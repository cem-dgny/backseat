using System.Drawing;
using System.Drawing.Imaging;
using System.Runtime.InteropServices;
using Backseat.Core.Contracts;
using Backseat.Windows.Capture;
using Backseat.Windows.Imaging;
using Xunit;

namespace Backseat.Windows.Tests.Capture;

public sealed class ScreenCaptureServiceTests
{
    private static readonly MonitorInfo Secondary = new(3840, 0, 6400, 1440, false);
    private static readonly MonitorInfo LeftOfPrimary = new(-1920, -180, 0, 900, false);
    private static readonly MonitorInfo PrimaryAtIndex2 = new(0, 0, 1920, 1080, true);

    [Fact]
    public void Capture_uses_active_monitor_and_populates_image_metadata()
    {
        var clock = new FakeClock(12.5);
        var grabbed = new List<MonitorInfo>();
        var locator = new MonitorLocator(
            () => [Secondary, LeftOfPrimary, PrimaryAtIndex2],
            () => LeftOfPrimary);
        var service = new ScreenCaptureService(
            locator,
            clock,
            logWarning: null,
            grab: monitor =>
            {
                grabbed.Add(monitor);
                return CreateGradient(640, 360);
            });

        CapturedImage? image = service.Capture(new ScreenConfig
        {
            MaxWidth = 320,
            Format = "jpeg",
            Quality = 85,
            CaptureActiveMonitor = true,
        });

        Assert.NotNull(image);
        Assert.Single(grabbed);
        Assert.Same(LeftOfPrimary, grabbed[0]);
        Assert.Equal(320, image.Width);
        Assert.Equal(180, image.Height);
        Assert.Equal("image/jpeg", image.Mime);
        Assert.Equal(0xFF, image.Data[0]);
        Assert.Equal(0xD8, image.Data[1]);
        Assert.Equal(12.5, image.CapturedAt);

        using Bitmap source = CreateGradient(640, 360);
        using Bitmap expectedResized = ImageCodec.Resize(source, 320);
        Assert.Equal(ImageCodec.ComputeDHash(expectedResized), image.DHash);
        Assert.NotEqual(0UL, image.DHash);
    }

    [Fact]
    public void Capture_falls_back_to_primary_not_index_1_when_active_unavailable()
    {
        var grabbed = new List<MonitorInfo>();
        var locator = new MonitorLocator(
            () => [Secondary, LeftOfPrimary, PrimaryAtIndex2],
            () => null);
        var service = new ScreenCaptureService(
            locator,
            new FakeClock(1.0),
            logWarning: null,
            grab: monitor =>
            {
                grabbed.Add(monitor);
                return CreateGradient(64, 32);
            });

        CapturedImage? image = service.Capture(new ScreenConfig
        {
            MaxWidth = 64,
            Format = "png",
            CaptureActiveMonitor = true,
        });

        Assert.NotNull(image);
        Assert.Single(grabbed);
        Assert.Same(PrimaryAtIndex2, grabbed[0]);
        Assert.Equal("image/png", image.Mime);
    }

    [Fact]
    public void Capture_inactive_uses_primary_at_index_2()
    {
        var grabbed = new List<MonitorInfo>();
        var locator = new MonitorLocator(
            () => [Secondary, LeftOfPrimary, PrimaryAtIndex2],
            () => Secondary);
        var service = new ScreenCaptureService(
            locator,
            new FakeClock(1.0),
            logWarning: null,
            grab: monitor =>
            {
                grabbed.Add(monitor);
                return CreateGradient(64, 32);
            });

        CapturedImage? image = service.Capture(new ScreenConfig
        {
            MaxWidth = 64,
            Format = "jpeg",
            CaptureActiveMonitor = false,
        });

        Assert.NotNull(image);
        Assert.Same(PrimaryAtIndex2, grabbed[0]);
    }

    [Fact]
    public void Capture_warns_once_for_black_screen_but_returns_image()
    {
        var warnings = new List<string>();
        var locator = new MonitorLocator(() => [PrimaryAtIndex2], () => null);
        var service = new ScreenCaptureService(
            locator,
            new FakeClock(3.0),
            warnings.Add,
            grab: _ => new Bitmap(64, 32, PixelFormat.Format24bppRgb));

        CapturedImage? image = service.Capture(new ScreenConfig
        {
            MaxWidth = 64,
            Format = "png",
            CaptureActiveMonitor = false,
        });

        Assert.NotNull(image);
        Assert.Equal(new[] { ScreenCaptureService.BlackScreenWarning }, warnings);
        Assert.Equal("image/png", image.Mime);
        Assert.Equal(0UL, image.DHash);
        Assert.Equal(0x89, image.Data[0]);
        Assert.Equal(0x50, image.Data[1]);
    }

    [Fact]
    public void Capture_returns_null_and_logs_when_grab_throws()
    {
        var warnings = new List<string>();
        var locator = new MonitorLocator(() => [PrimaryAtIndex2], () => null);
        var service = new ScreenCaptureService(
            locator,
            new FakeClock(3.0),
            warnings.Add,
            grab: _ => throw new InvalidOperationException("desktop locked"));

        CapturedImage? image = service.Capture(new ScreenConfig { MaxWidth = 64, CaptureActiveMonitor = false });

        Assert.Null(image);
        Assert.Single(warnings);
        Assert.Contains("desktop locked", warnings[0], StringComparison.Ordinal);
    }

    [Fact]
    public void Capture_returns_null_when_no_monitor_is_available()
    {
        var locator = new MonitorLocator(() => [], () => null);
        var service = new ScreenCaptureService(
            locator,
            new FakeClock(3.0),
            logWarning: null,
            grab: _ => throw new InvalidOperationException("should not grab"));

        Assert.Null(service.Capture(new ScreenConfig { MaxWidth = 64 }));
    }

    private static Bitmap CreateGradient(int width, int height)
    {
        var bitmap = new Bitmap(width, height, PixelFormat.Format24bppRgb);
        BitmapData data = bitmap.LockBits(
            new Rectangle(0, 0, width, height),
            ImageLockMode.WriteOnly,
            PixelFormat.Format24bppRgb);
        try
        {
            int stride = data.Stride;
            byte[] row = new byte[width * 3];
            for (int y = 0; y < height; y++)
            {
                int rowTint = y / 4;
                for (int x = 0; x < width; x++)
                {
                    byte value = (byte)Math.Max(0, 255 - Math.Min(255, x / 3));
                    int offset = x * 3;
                    row[offset] = (byte)Math.Min(255, value + (rowTint % 40));
                    row[offset + 1] = value;
                    row[offset + 2] = (byte)Math.Min(255, value + 20);
                }

                Marshal.Copy(row, 0, IntPtr.Add(data.Scan0, y * stride), row.Length);
            }
        }
        finally
        {
            bitmap.UnlockBits(data);
        }

        return bitmap;
    }

    private sealed class FakeClock : IClock
    {
        public FakeClock(double monotonicSeconds)
        {
            MonotonicSeconds = monotonicSeconds;
        }

        public double MonotonicSeconds { get; }

        public double UnixSeconds => 0;

        public DateTimeOffset UtcNow => DateTimeOffset.UnixEpoch;
    }
}
