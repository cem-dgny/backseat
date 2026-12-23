using System.Globalization;
using System.Runtime.InteropServices;
using Backseat.Core.Contracts;
using Backseat.Windows.Interop;

namespace Backseat.Windows.Capture;

/// <summary>
/// Enumerates physical monitors and resolves which monitor to capture.
/// Primary resolution uses MONITORINFOF_PRIMARY and never hardcodes an index.
/// </summary>
public sealed class MonitorLocator
{
    private readonly Func<IReadOnlyList<MonitorInfo>> _enumerate;
    private readonly Func<MonitorInfo?> _active;
    private readonly Func<MonitorInfo?>? _primaryQuery;
    private readonly Func<IReadOnlyList<MonitorWorkArea>>? _enumerateWorkAreas;

    public MonitorLocator()
        : this(EnumerateWin32, GetActiveWin32, GetPrimaryFromPointWin32)
    {
    }

    public MonitorLocator(
        Func<IReadOnlyList<MonitorInfo>> enumerate,
        Func<MonitorInfo?> active,
        Func<MonitorInfo?>? primaryQuery = null,
        Func<IReadOnlyList<MonitorWorkArea>>? enumerateWorkAreas = null)
    {
        ArgumentNullException.ThrowIfNull(enumerate);
        ArgumentNullException.ThrowIfNull(active);
        _enumerate = enumerate;
        _active = active;
        _primaryQuery = primaryQuery;
        _enumerateWorkAreas = enumerateWorkAreas;
    }

    /// <summary>Physical work areas (screen rectangles excluding taskbars) for every monitor.</summary>
    public IReadOnlyList<MonitorWorkArea> ListWorkAreas()
    {
        try
        {
            Func<IReadOnlyList<MonitorWorkArea>> provider = _enumerateWorkAreas ?? EnumerateWorkAreasWin32;
            return provider() ?? Array.Empty<MonitorWorkArea>();
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            return Array.Empty<MonitorWorkArea>();
        }
    }

    public IReadOnlyList<MonitorInfo> EnumerateMonitors()
    {
        try
        {
            return _enumerate() ?? Array.Empty<MonitorInfo>();
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            return Array.Empty<MonitorInfo>();
        }
    }

    /// <summary>Monitor containing the foreground window, or null when unavailable.</summary>
    public MonitorInfo? GetActiveMonitor()
    {
        try
        {
            return _active();
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            return null;
        }
    }

    /// <summary>
    /// Primary monitor: first monitor flagged MONITORINFOF_PRIMARY, then the Win32
    /// primary query matched by bounds, then the monitor containing (0, 0), then
    /// the first enumerated monitor. Never index 1.
    /// </summary>
    public MonitorInfo? GetPrimaryMonitor()
    {
        return GetPrimaryMonitor(EnumerateMonitors());
    }

    private MonitorInfo? GetPrimaryMonitor(IReadOnlyList<MonitorInfo> monitors)
    {
        MonitorInfo? primaryByFlag = FindPrimaryFlag(monitors);
        if (primaryByFlag is not null)
        {
            return primaryByFlag;
        }

        if (_primaryQuery is not null)
        {
            MonitorInfo? queried = null;
            try
            {
                queried = _primaryQuery();
            }
            catch (Exception ex) when (ex is not OutOfMemoryException)
            {
                queried = null;
            }

            if (queried is not null)
            {
                foreach (MonitorInfo monitor in monitors)
                {
                    if (monitor.Left == queried.Left
                        && monitor.Top == queried.Top
                        && monitor.Right == queried.Right
                        && monitor.Bottom == queried.Bottom)
                    {
                        return monitor;
                    }
                }

                if (monitors.Count == 0)
                {
                    return queried;
                }
            }
        }

        return SelectPrimary(monitors);
    }

    /// <summary>
    /// Resolve a monitor selection mode: "primary", "active", or a 1-based monitor
    /// index. Invalid or out-of-range values fall back to the primary monitor.
    /// </summary>
    public MonitorInfo? SelectMonitor(string? mode)
    {
        IReadOnlyList<MonitorInfo> monitors = EnumerateMonitors();
        string normalized = (mode ?? string.Empty).Trim();

        if (normalized.Length == 0 || normalized.Equals("active", StringComparison.OrdinalIgnoreCase))
        {
            MonitorInfo? active = GetActiveMonitor();
            return active ?? GetPrimaryMonitor(monitors);
        }

        if (normalized.Equals("primary", StringComparison.OrdinalIgnoreCase))
        {
            return GetPrimaryMonitor(monitors);
        }

        if (int.TryParse(normalized, NumberStyles.None, CultureInfo.InvariantCulture, out int index))
        {
            if (index >= 1 && index <= monitors.Count)
            {
                return monitors[index - 1];
            }
        }

        return GetPrimaryMonitor(monitors);
    }

    /// <summary>Selection used by screen capture.</summary>
    public MonitorInfo? SelectForConfig(ScreenConfig cfg)
    {
        ArgumentNullException.ThrowIfNull(cfg);
        IReadOnlyList<MonitorInfo> monitors = EnumerateMonitors();

        if (cfg.CaptureActiveMonitor)
        {
            MonitorInfo? active = GetActiveMonitor();
            if (active is not null)
            {
                return active;
            }
        }

        return GetPrimaryMonitor(monitors);
    }

    /// <summary>Pure primary selection over a monitor list (QA parity: never index 1).</summary>
    public static MonitorInfo? SelectPrimary(IReadOnlyList<MonitorInfo> monitors)
    {
        ArgumentNullException.ThrowIfNull(monitors);
        if (monitors.Count == 0)
        {
            return null;
        }

        MonitorInfo? flagged = FindPrimaryFlag(monitors);
        if (flagged is not null)
        {
            return flagged;
        }

        foreach (MonitorInfo monitor in monitors)
        {
            if (monitor.Contains(0, 0))
            {
                return monitor;
            }
        }

        return monitors[0];
    }

    /// <summary>Pure mode selection over a monitor list and resolved active monitor.</summary>
    public static MonitorInfo? SelectMonitor(
        string? mode,
        IReadOnlyList<MonitorInfo> monitors,
        MonitorInfo? activeMonitor)
    {
        ArgumentNullException.ThrowIfNull(monitors);
        string normalized = (mode ?? string.Empty).Trim();

        if (normalized.Length == 0 || normalized.Equals("active", StringComparison.OrdinalIgnoreCase))
        {
            return activeMonitor ?? SelectPrimary(monitors);
        }

        if (normalized.Equals("primary", StringComparison.OrdinalIgnoreCase))
        {
            return SelectPrimary(monitors);
        }

        if (int.TryParse(normalized, NumberStyles.None, CultureInfo.InvariantCulture, out int index)
            && index >= 1
            && index <= monitors.Count)
        {
            return monitors[index - 1];
        }

        return SelectPrimary(monitors);
    }

    private static MonitorInfo? FindPrimaryFlag(IReadOnlyList<MonitorInfo> monitors)
    {
        foreach (MonitorInfo monitor in monitors)
        {
            if (monitor.IsPrimary)
            {
                return monitor;
            }
        }

        return null;
    }

    private static IReadOnlyList<MonitorInfo> EnumerateWin32()
    {
        var monitors = new List<MonitorInfo>();
        NativeMethods.MonitorEnumProc callback = (IntPtr hMonitor, IntPtr hdc, ref NativeMethods.Rect rect, IntPtr data) =>
        {
            if (TryGetMonitorInfo(hMonitor, out MonitorInfo? info) && info is not null)
            {
                monitors.Add(info);
            }

            return true;
        };

        NativeMethods.EnumDisplayMonitors(IntPtr.Zero, IntPtr.Zero, callback, IntPtr.Zero);
        GC.KeepAlive(callback);
        return monitors;
    }

    private static IReadOnlyList<MonitorWorkArea> EnumerateWorkAreasWin32()
    {
        var areas = new List<MonitorWorkArea>();
        NativeMethods.MonitorEnumProc callback = (IntPtr hMonitor, IntPtr hdc, ref NativeMethods.Rect rect, IntPtr data) =>
        {
            if (TryGetWorkArea(hMonitor, out MonitorWorkArea? area) && area is not null)
            {
                areas.Add(area);
            }

            return true;
        };

        NativeMethods.EnumDisplayMonitors(IntPtr.Zero, IntPtr.Zero, callback, IntPtr.Zero);
        GC.KeepAlive(callback);
        return areas;
    }

    private static bool TryGetWorkArea(IntPtr hmonitor, out MonitorWorkArea? area)
    {
        var native = new NativeMethods.MonitorInfoData
        {
            CbSize = Marshal.SizeOf<NativeMethods.MonitorInfoData>(),
        };

        if (!NativeMethods.GetMonitorInfoW(hmonitor, ref native))
        {
            area = null;
            return false;
        }

        NativeMethods.Rect work = native.RcWork;
        (double scaleX, double scaleY) = TryGetMonitorDpi(hmonitor);
        area = new MonitorWorkArea(
            work.Left,
            work.Top,
            work.Right,
            work.Bottom,
            (native.DwFlags & NativeMethods.MonitorInfoPrimary) != 0,
            scaleX,
            scaleY);
        return true;
    }

    private static (double ScaleX, double ScaleY) TryGetMonitorDpi(IntPtr hmonitor)
    {
        try
        {
            int hr = NativeMethods.GetDpiForMonitor(hmonitor, 0, out uint dpiX, out uint dpiY);
            if (hr == 0 && dpiX > 0 && dpiY > 0)
            {
                return (dpiX / 96.0, dpiY / 96.0);
            }
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
        }

        return (1.0, 1.0);
    }

    private static MonitorInfo? GetActiveWin32()
    {
        IntPtr hwnd = NativeMethods.GetForegroundWindow();
        if (hwnd == IntPtr.Zero)
        {
            return null;
        }

        IntPtr hmonitor = NativeMethods.MonitorFromWindow(hwnd, NativeMethods.MonitorDefaultToNearest);
        if (hmonitor == IntPtr.Zero)
        {
            return null;
        }

        return TryGetMonitorInfo(hmonitor, out MonitorInfo? info) ? info : null;
    }

    private static MonitorInfo? GetPrimaryFromPointWin32()
    {
        var origin = new NativeMethods.Point { X = 0, Y = 0 };
        IntPtr hmonitor = NativeMethods.MonitorFromPoint(origin, NativeMethods.MonitorDefaultToPrimary);
        if (hmonitor == IntPtr.Zero)
        {
            return null;
        }

        return TryGetMonitorInfo(hmonitor, out MonitorInfo? info) ? info : null;
    }

    private static bool TryGetMonitorInfo(IntPtr hmonitor, out MonitorInfo? info)
    {
        var native = new NativeMethods.MonitorInfoData
        {
            CbSize = Marshal.SizeOf<NativeMethods.MonitorInfoData>(),
        };

        if (!NativeMethods.GetMonitorInfoW(hmonitor, ref native))
        {
            info = null;
            return false;
        }

        NativeMethods.Rect rect = native.RcMonitor;
        info = new MonitorInfo(
            rect.Left,
            rect.Top,
            rect.Right,
            rect.Bottom,
            (native.DwFlags & NativeMethods.MonitorInfoPrimary) != 0);
        return true;
    }
}
