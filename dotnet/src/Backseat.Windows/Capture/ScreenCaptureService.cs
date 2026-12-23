using System.Drawing;
using System.Drawing.Imaging;
using Backseat.Core.Contracts;
using Backseat.Windows.Imaging;

namespace Backseat.Windows.Capture;

/// <summary>
/// Captures a full monitor in physical pixels with GDI CopyFromScreen, resizes
/// to the configured width, encodes JPEG/PNG, and computes the 64-bit dHash.
/// </summary>
public sealed class ScreenCaptureService : IScreenCapture
{
    public const string BlackScreenWarning =
        "Captured screen is entirely black; switch the game to Borderless Windowed mode so frames can be captured.";

    private readonly MonitorLocator _locator;
    private readonly IClock _clock;
    private readonly Action<string>? _logWarning;
    private readonly Func<MonitorInfo, Bitmap> _grab;

    public ScreenCaptureService()
        : this(new MonitorLocator(), new SystemClock(), null, GrabMonitorWin32)
    {
    }

    public ScreenCaptureService(
        MonitorLocator locator,
        IClock? clock = null,
        Action<string>? logWarning = null,
        Func<MonitorInfo, Bitmap>? grab = null)
    {
        ArgumentNullException.ThrowIfNull(locator);
        _locator = locator;
        _clock = clock ?? new SystemClock();
        _logWarning = logWarning;
        _grab = grab ?? GrabMonitorWin32;
    }

    public CapturedImage? Capture(ScreenConfig cfg)
    {
        ArgumentNullException.ThrowIfNull(cfg);
        try
        {
            MonitorInfo? monitor = _locator.SelectForConfig(cfg);
            if (monitor is null || monitor.Width <= 0 || monitor.Height <= 0)
            {
                return null;
            }

            using Bitmap grabbed = _grab(monitor);
            if (ImageCodec.IsEntirelyBlack(grabbed))
            {
                _logWarning?.Invoke(BlackScreenWarning);
            }

            using Bitmap resized = ImageCodec.Resize(grabbed, cfg.MaxWidth);
            ulong dhash = ImageCodec.ComputeDHash(resized);
            (byte[] data, string mime) = ImageCodec.Encode(resized, cfg.Format, cfg.Quality);
            double capturedAt = _clock.MonotonicSeconds;
            return new CapturedImage(
                data,
                mime,
                dhash,
                capturedAt,
                resized.Width,
                resized.Height);
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            _logWarning?.Invoke($"Screen capture failed: {ex.Message}");
            return null;
        }
    }

    private static Bitmap GrabMonitorWin32(MonitorInfo monitor)
    {
        int width = monitor.Width;
        int height = monitor.Height;
        if (width <= 0 || height <= 0)
        {
            throw new ArgumentException("Monitor has non-positive dimensions.", nameof(monitor));
        }

        // 24bpp avoids the undefined alpha channel produced by BitBlt from the
        // screen DC, which would otherwise make PNG captures transparent.
        var bitmap = new Bitmap(width, height, PixelFormat.Format24bppRgb);
        try
        {
            using Graphics graphics = Graphics.FromImage(bitmap);
            graphics.CopyFromScreen(
                monitor.Left,
                monitor.Top,
                0,
                0,
                new Size(width, height),
                CopyPixelOperation.SourceCopy);
            return bitmap;
        }
        catch
        {
            bitmap.Dispose();
            throw;
        }
    }
}
