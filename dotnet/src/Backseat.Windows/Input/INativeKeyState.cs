namespace Backseat.Windows.Input;

/// <summary>
/// Testable seam over Win32 GetAsyncKeyState so listeners and diagnostics can
/// be driven deterministically without real keyboard or mouse input.
/// </summary>
public interface INativeKeyState
{
    /// <summary>
    /// Returns the raw Win32 GetAsyncKeyState value for a virtual-key code.
    /// The high bit (0x8000) indicates the key is currently down.
    /// </summary>
    short GetAsyncKeyState(int virtualKey);
}
