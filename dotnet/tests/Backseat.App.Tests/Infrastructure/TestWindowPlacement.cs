using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;

namespace Backseat.App.Tests.Infrastructure;

/// <summary>
/// Physical pixel rectangle returned by Win32 display APIs.
/// </summary>
public readonly record struct RectInt32(int Left, int Top, int Right, int Bottom)
{
    public int Width => Math.Max(0, Right - Left);

    public int Height => Math.Max(0, Bottom - Top);

    public bool Contains(int x, int y) => x >= Left && x < Right && y >= Top && y < Bottom;
}

/// <summary>
/// Physical pixel point in virtual screen coordinates.
/// </summary>
public readonly record struct PointInt32(int X, int Y);

/// <summary>
/// Snapshot of a display monitor's work area and DPI scale.
/// </summary>
public readonly record struct DisplayMonitorInfo(
    RectInt32 WorkAreaPixels,
    bool IsPrimary,
    double DpiScaleX = 1.0,
    double DpiScaleY = 1.0);

/// <summary>
/// Routes WPF test windows onto a dynamically discovered non-primary monitor
/// without stealing focus or appearing in the taskbar, while preserving safe
/// offscreen fallback on single-monitor CI runners.
/// </summary>
public static class TestWindowPlacement
{
    public const int DefaultInsetPixels = 40;
    public const double OffscreenFallbackCoordinate = -32000.0;

    private const double DefaultWindowWidthDips = 1280.0;
    private const double DefaultWindowHeightDips = 800.0;
    private const uint MonitorInfoPrimary = 1;
    private const uint MonitorDefaultToNearest = 2;
    private const uint SwpNoSize = 0x0001;
    private const uint SwpNoZOrder = 0x0004;
    private const uint SwpNoActivate = 0x0010;
    private const uint SwpNoOwnerZOrder = 0x0200;
    private static readonly IntPtr DpiAwarenessContextPerMonitorAwareV2 = new(-4);

    private static readonly ConditionalWeakTable<Window, EventHandler> PendingHandlers = new();

    /// <summary>
    /// Enumerates all attached display monitors using Win32 APIs.
    /// Never hardcodes display names or indices.
    /// </summary>
    public static IReadOnlyList<DisplayMonitorInfo> EnumerateMonitors()
    {
        TryEnablePerMonitorV2();
        var monitors = new List<DisplayMonitorInfo>();
        MonitorEnumProc callback = (IntPtr hMonitor, IntPtr hdc, ref NativeRect rect, IntPtr data) =>
        {
            if (TryReadMonitorInfo(hMonitor, out DisplayMonitorInfo info))
            {
                monitors.Add(info);
            }

            return true;
        };

        EnumDisplayMonitors(IntPtr.Zero, IntPtr.Zero, callback, IntPtr.Zero);
        GC.KeepAlive(callback);
        return monitors;
    }

    /// <summary>
    /// Pure selection logic: picks the first valid non-primary monitor.
    /// Returns false when only a primary monitor (or none) is available.
    /// </summary>
    public static bool TrySelectSecondaryMonitor(
        IReadOnlyList<DisplayMonitorInfo> monitors,
        out DisplayMonitorInfo secondary)
    {
        ArgumentNullException.ThrowIfNull(monitors);
        foreach (DisplayMonitorInfo monitor in monitors)
        {
            if (!monitor.IsPrimary
                && monitor.WorkAreaPixels.Width > 0
                && monitor.WorkAreaPixels.Height > 0)
            {
                secondary = monitor;
                return true;
            }
        }

        secondary = default;
        return false;
    }

    /// <summary>
    /// Finds the work area in physical pixels of the first non-primary monitor.
    /// Returns false on single-monitor machines.
    /// </summary>
    public static bool TryGetSecondaryWorkAreaPixels(out RectInt32 workArea)
    {
        if (TryGetSecondaryMonitor(out DisplayMonitorInfo secondary))
        {
            workArea = secondary.WorkAreaPixels;
            return true;
        }

        workArea = default;
        return false;
    }

    /// <summary>
    /// Finds the first non-primary monitor and its DPI scale.
    /// Returns false on single-monitor machines.
    /// </summary>
    public static bool TryGetSecondaryMonitor(out DisplayMonitorInfo secondary)
    {
        return TrySelectSecondaryMonitor(EnumerateMonitors(), out secondary);
    }

    /// <summary>
    /// Computes an inset target origin in physical pixels inside the given monitor
    /// work area, clamping cleanly when the window is as large as or larger than
    /// the work area.
    /// </summary>
    public static PointInt32 ComputeTargetOriginPixels(
        RectInt32 workArea,
        int windowWidthPixels,
        int windowHeightPixels,
        int insetPixels = DefaultInsetPixels)
    {
        int safeWidth = Math.Max(0, windowWidthPixels);
        int safeHeight = Math.Max(0, windowHeightPixels);
        int safeInset = Math.Max(0, insetPixels);

        int slackX = Math.Max(0, workArea.Width - safeWidth);
        int slackY = Math.Max(0, workArea.Height - safeHeight);
        int offsetX = Math.Min(safeInset, slackX / 2);
        int offsetY = Math.Min(safeInset, slackY / 2);

        return new PointInt32(workArea.Left + offsetX, workArea.Top + offsetY);
    }

    /// <summary>
    /// Converts a physical pixel target origin into initial WPF DIP coordinates
    /// using the primary monitor's DPI scale so CreateWindowEx starts on the
    /// target monitor before SourceInitialized runs.
    /// </summary>
    public static (double LeftDips, double TopDips) ComputeInitialDipOrigin(
        PointInt32 targetOriginPixels,
        double primaryDpiScaleX,
        double primaryDpiScaleY)
    {
        double scaleX = SafeScale(primaryDpiScaleX);
        double scaleY = SafeScale(primaryDpiScaleY);
        return (targetOriginPixels.X / scaleX, targetOriginPixels.Y / scaleY);
    }

    /// <summary>
    /// Configures a WPF Window to open on the non-primary monitor without stealing
    /// focus or appearing in the taskbar. Hooks SourceInitialized once to enforce
    /// pixel-accurate placement via SetWindowPos across mixed-DPI displays.
    /// Falls back cleanly to offscreen coordinates on single-monitor CI runners.
    /// </summary>
    public static void PositionOnSecondaryMonitor(Window window, bool allowActivation = false)
    {
        ArgumentNullException.ThrowIfNull(window);

        window.WindowStartupLocation = WindowStartupLocation.Manual;
        window.ShowInTaskbar = false;
        if (!allowActivation)
        {
            window.ShowActivated = false;
        }

        IReadOnlyList<DisplayMonitorInfo> monitors = EnumerateMonitors();
        if (!TrySelectSecondaryMonitor(monitors, out DisplayMonitorInfo secondary))
        {
            IntPtr handle = new WindowInteropHelper(window).Handle;
            if (handle == IntPtr.Zero)
            {
                window.Left = OffscreenFallbackCoordinate;
                window.Top = OffscreenFallbackCoordinate;
            }

            return;
        }

        (double primaryScaleX, double primaryScaleY) = ResolvePrimaryDpiScale(monitors);
        PointInt32 target = ComputeTargetForWindow(window, secondary);

        IntPtr existingHwnd = new WindowInteropHelper(window).Handle;
        if (existingHwnd != IntPtr.Zero)
        {
            ApplyPositionPixels(existingHwnd, target);
            return;
        }

        (double leftDips, double topDips) = ComputeInitialDipOrigin(
            target,
            primaryScaleX,
            primaryScaleY);
        window.Left = leftDips;
        window.Top = topDips;

        if (PendingHandlers.TryGetValue(window, out EventHandler? previous))
        {
            window.SourceInitialized -= previous;
            PendingHandlers.Remove(window);
        }

        EventHandler? handler = null;
        handler = (sender, _) =>
        {
            if (sender is not Window targetWindow)
            {
                return;
            }

            if (handler is not null)
            {
                targetWindow.SourceInitialized -= handler;
            }

            PendingHandlers.Remove(targetWindow);

            IntPtr hwnd = new WindowInteropHelper(targetWindow).Handle;
            if (hwnd == IntPtr.Zero)
            {
                return;
            }

            if (TryGetSecondaryMonitor(out DisplayMonitorInfo freshSecondary))
            {
                PointInt32 freshTarget = ComputeTargetForWindow(targetWindow, freshSecondary);
                ApplyPositionPixels(hwnd, freshTarget);
            }
        };

        PendingHandlers.Add(window, handler);
        window.SourceInitialized += handler;
    }

    /// <summary>
    /// Queries Win32 MonitorFromWindow for the monitor currently hosting a shown WPF Window.
    /// </summary>
    public static bool TryGetWindowMonitorInfo(Window window, out DisplayMonitorInfo monitorInfo)
    {
        ArgumentNullException.ThrowIfNull(window);
        IntPtr hwnd = new WindowInteropHelper(window).Handle;
        if (hwnd == IntPtr.Zero)
        {
            monitorInfo = default;
            return false;
        }

        IntPtr hMonitor = MonitorFromWindow(hwnd, MonitorDefaultToNearest);
        if (hMonitor == IntPtr.Zero)
        {
            monitorInfo = default;
            return false;
        }

        return TryReadMonitorInfo(hMonitor, out monitorInfo);
    }

    /// <summary>
    /// Returns true when the shown WPF Window resolves via MonitorFromWindow to a
    /// non-primary monitor.
    /// </summary>
    public static bool IsWindowOnNonPrimaryMonitor(Window window)
    {
        return TryGetWindowMonitorInfo(window, out DisplayMonitorInfo info) && !info.IsPrimary;
    }

    private static PointInt32 ComputeTargetForWindow(Window window, DisplayMonitorInfo secondary)
    {
        double widthDips = double.IsFinite(window.Width) && window.Width > 0
            ? window.Width
            : DefaultWindowWidthDips;
        double heightDips = double.IsFinite(window.Height) && window.Height > 0
            ? window.Height
            : DefaultWindowHeightDips;
        int widthPixels = (int)Math.Round(widthDips * SafeScale(secondary.DpiScaleX));
        int heightPixels = (int)Math.Round(heightDips * SafeScale(secondary.DpiScaleY));
        return ComputeTargetOriginPixels(secondary.WorkAreaPixels, widthPixels, heightPixels);
    }

    private static (double ScaleX, double ScaleY) ResolvePrimaryDpiScale(
        IReadOnlyList<DisplayMonitorInfo> monitors)
    {
        foreach (DisplayMonitorInfo monitor in monitors)
        {
            if (monitor.IsPrimary)
            {
                return (SafeScale(monitor.DpiScaleX), SafeScale(monitor.DpiScaleY));
            }
        }

        return (1.0, 1.0);
    }

    private static void ApplyPositionPixels(IntPtr hwnd, PointInt32 target)
    {
        _ = SetWindowPos(
            hwnd,
            IntPtr.Zero,
            target.X,
            target.Y,
            0,
            0,
            SwpNoSize | SwpNoZOrder | SwpNoActivate | SwpNoOwnerZOrder);
    }

    private static bool TryReadMonitorInfo(IntPtr hMonitor, out DisplayMonitorInfo info)
    {
        var native = new NativeMonitorInfo
        {
            CbSize = Marshal.SizeOf<NativeMonitorInfo>(),
        };

        if (!GetMonitorInfoW(hMonitor, ref native))
        {
            info = default;
            return false;
        }

        (double scaleX, double scaleY) = TryReadMonitorDpi(hMonitor);
        info = new DisplayMonitorInfo(
            new RectInt32(
                native.RcWork.Left,
                native.RcWork.Top,
                native.RcWork.Right,
                native.RcWork.Bottom),
            (native.DwFlags & MonitorInfoPrimary) != 0,
            scaleX,
            scaleY);
        return true;
    }

    private static (double ScaleX, double ScaleY) TryReadMonitorDpi(IntPtr hMonitor)
    {
        try
        {
            int hr = GetDpiForMonitor(hMonitor, 0, out uint dpiX, out uint dpiY);
            if (hr == 0 && dpiX > 0 && dpiY > 0)
            {
                return (dpiX / 96.0, dpiY / 96.0);
            }
        }
        catch (DllNotFoundException)
        {
        }
        catch (EntryPointNotFoundException)
        {
        }

        return (1.0, 1.0);
    }

    private static void TryEnablePerMonitorV2()
    {
        try
        {
            _ = SetProcessDpiAwarenessContext(DpiAwarenessContextPerMonitorAwareV2);
        }
        catch (DllNotFoundException)
        {
        }
        catch (EntryPointNotFoundException)
        {
        }
    }

    private static double SafeScale(double scale)
    {
        return double.IsFinite(scale) && scale > 0 ? scale : 1.0;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct NativeRect
    {
        public int Left;
        public int Top;
        public int Right;
        public int Bottom;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct NativeMonitorInfo
    {
        public int CbSize;
        public NativeRect RcMonitor;
        public NativeRect RcWork;
        public uint DwFlags;
    }

    private delegate bool MonitorEnumProc(
        IntPtr hMonitor,
        IntPtr hdcMonitor,
        ref NativeRect lprcMonitor,
        IntPtr dwData);

    [DllImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool EnumDisplayMonitors(
        IntPtr hdc,
        IntPtr lprcClip,
        MonitorEnumProc lpfnEnum,
        IntPtr dwData);

    [DllImport("user32.dll", EntryPoint = "GetMonitorInfoW", ExactSpelling = true, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetMonitorInfoW(IntPtr hMonitor, ref NativeMonitorInfo lpmi);

    [DllImport("user32.dll", SetLastError = true)]
    private static extern IntPtr MonitorFromWindow(IntPtr hwnd, uint dwFlags);

    [DllImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool SetWindowPos(
        IntPtr hWnd,
        IntPtr hWndInsertAfter,
        int x,
        int y,
        int cx,
        int cy,
        uint uFlags);

    [DllImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool SetProcessDpiAwarenessContext(IntPtr value);

    [DllImport("shcore.dll", SetLastError = true)]
    private static extern int GetDpiForMonitor(
        IntPtr hMonitor,
        int dpiType,
        out uint dpiX,
        out uint dpiY);
}
