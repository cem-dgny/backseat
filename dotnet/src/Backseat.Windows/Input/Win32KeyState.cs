using System.Runtime.InteropServices;

namespace Backseat.Windows.Input;

/// <summary>
/// Real Win32 GetAsyncKeyState reader. The P/Invoke is kept private to this
/// module so input polling never shares native declarations with capture code.
/// </summary>
public sealed class Win32KeyState : INativeKeyState
{
    public short GetAsyncKeyState(int virtualKey)
    {
        return GetAsyncKeyStateNative(virtualKey);
    }

    [DllImport("user32.dll", EntryPoint = "GetAsyncKeyState", ExactSpelling = true)]
    private static extern short GetAsyncKeyStateNative(int vKey);
}
