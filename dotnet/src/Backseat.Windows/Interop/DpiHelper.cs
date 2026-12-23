using System.Runtime.InteropServices;

namespace Backseat.Windows.Interop;

/// <summary>
/// Process DPI awareness bootstrap. Must run before any screen capture or WPF
/// window creation so all monitor rectangles are physical pixels.
/// </summary>
public static class DpiHelper
{
    private const int EBusy = unchecked((int)0x800700AA);
    private const int EAccessDenied = unchecked((int)0x80070005);
    private const int ProcessPerMonitorDpiAware = 2;

    /// <summary>
    /// Enable PerMonitorV2 DPI awareness for the current process. Safe to call
    /// when the app manifest already set awareness; returns true when the
    /// process is PerMonitorV2 aware (or the OS accepted the request).
    /// </summary>
    public static bool TryEnablePerMonitorV2()
    {
        try
        {
            if (NativeMethods.SetProcessDpiAwarenessContext(NativeMethods.DpiAwarenessContextPerMonitorAwareV2))
            {
                return true;
            }

            if (IsPerMonitorV2())
            {
                return true;
            }

            // Windows 8.1 fallback when SetProcessDpiAwarenessContext is unavailable
            // or rejected by an embedding host process.
            int hr = NativeMethods.SetProcessDpiAwareness(ProcessPerMonitorDpiAware);
            if (hr == 0 || hr == EAccessDenied || IsPerMonitorV2())
            {
                return true;
            }

            return hr == EBusy && IsPerMonitorV2();
        }
        catch (DllNotFoundException)
        {
            return false;
        }
        catch (EntryPointNotFoundException)
        {
            return false;
        }
    }

    /// <summary>True when the current thread's DPI awareness context is PerMonitorV2.</summary>
    public static bool IsPerMonitorV2()
    {
        try
        {
            IntPtr current = NativeMethods.GetThreadDpiAwarenessContext();
            return NativeMethods.AreDpiAwarenessContextsEqual(
                current,
                NativeMethods.DpiAwarenessContextPerMonitorAwareV2);
        }
        catch (DllNotFoundException)
        {
            return false;
        }
        catch (EntryPointNotFoundException)
        {
            return false;
        }
    }
}
