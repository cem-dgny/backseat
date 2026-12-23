using System.Runtime.InteropServices;

namespace Backseat.Windows.Interop;

/// <summary>
/// Applies the Windows 11 immersive dark title bar to a native window handle.
/// Attribute 20 is the modern flag; attribute 19 is the pre-20H1 fallback.
/// </summary>
public static class DarkTitleBar
{
    public const int UseImmersiveDarkMode = NativeMethods.DwmwaUseImmersiveDarkMode;
    public const int UseImmersiveDarkModeBefore20H1 = NativeMethods.DwmwaUseImmersiveDarkModeBefore20H1;

    /// <summary>
    /// Apply the dark title bar to the given window handle. Returns false when the
    /// handle is null/invalid or DWM rejects both attributes. Never throws.
    /// </summary>
    public static bool Apply(IntPtr hwnd)
    {
        return Apply(hwnd, TrySetAttribute);
    }

    /// <summary>Testable overload taking the DWM attribute setter.</summary>
    public static bool Apply(IntPtr hwnd, Func<IntPtr, int, bool> setAttribute)
    {
        ArgumentNullException.ThrowIfNull(setAttribute);
        if (hwnd == IntPtr.Zero)
        {
            return false;
        }

        try
        {
            if (setAttribute(hwnd, UseImmersiveDarkMode))
            {
                return true;
            }

            return setAttribute(hwnd, UseImmersiveDarkModeBefore20H1);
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

    private static bool TrySetAttribute(IntPtr hwnd, int attribute)
    {
        int enabled = 1;
        int hr = NativeMethods.DwmSetWindowAttribute(hwnd, attribute, ref enabled, sizeof(int));
        return hr == 0;
    }
}
