using System.Runtime.InteropServices;

namespace Backseat.Windows.Input;

/// <summary>
/// 64-bit safe native XInput gamepad state. Layout mirrors the Win32
/// XINPUT_GAMEPAD structure so the marshaled size matches xinput.h exactly.
/// </summary>
[StructLayout(LayoutKind.Sequential)]
public struct XInputGamepad
{
    public ushort Buttons;
    public byte LeftTrigger;
    public byte RightTrigger;
    public short ThumbLX;
    public short ThumbLY;
    public short ThumbRX;
    public short ThumbRY;
}

/// <summary>
/// 64-bit safe native XInput state. Layout mirrors the Win32 XINPUT_STATE
/// structure: a DWORD packet number followed by XINPUT_GAMEPAD.
/// </summary>
[StructLayout(LayoutKind.Sequential)]
public struct XInputState
{
    public uint PacketNumber;
    public XInputGamepad Gamepad;
}

/// <summary>
/// XInput constants shared by the passive polling backend. Button masks match
/// the XINPUT_GAMEPAD_* values in xinput.h.
/// </summary>
public static class XInputNative
{
    public const uint ErrorSuccess = 0;
    public const uint ErrorDeviceNotConnected = 1167;

    public const ushort DpadUp = 0x0001;
    public const ushort DpadDown = 0x0002;
    public const ushort DpadLeft = 0x0004;
    public const ushort DpadRight = 0x0008;
    public const ushort Start = 0x0010;
    public const ushort Back = 0x0020;
    public const ushort LeftThumb = 0x0040;
    public const ushort RightThumb = 0x0080;
    public const ushort LeftShoulder = 0x0100;
    public const ushort RightShoulder = 0x0200;
    public const ushort A = 0x1000;
    public const ushort B = 0x2000;
    public const ushort X = 0x4000;
    public const ushort Y = 0x8000;
}

/// <summary>
/// Injectable seam over XInputGetState so slot backoff, packet caching, and
/// trigger hysteresis can be unit-tested without real controllers.
/// </summary>
public interface IXInputApi
{
    /// <summary>
    /// Reads one controller slot. Returns 0 when connected or 1167 when the
    /// slot is empty.
    /// </summary>
    uint GetState(uint userIndex, out XInputState state);
}

/// <summary>
/// Passive Win32 XInput reader. Prefers xinput1_4.dll and caches a one-time
/// fallback to xinput9_1_0.dll when the primary DLL is missing. If neither DLL
/// is available every slot reads as disconnected instead of crashing.
/// </summary>
public sealed class Win32XInputApi : IXInputApi
{
    private int _useFallback;
    private int _unavailable;

    public uint GetState(uint userIndex, out XInputState state)
    {
        if (Volatile.Read(ref _unavailable) != 0)
        {
            state = default;
            return XInputNative.ErrorDeviceNotConnected;
        }

        if (Volatile.Read(ref _useFallback) == 0)
        {
            try
            {
                return XInputGetState14(userIndex, out state);
            }
            catch (DllNotFoundException)
            {
                Volatile.Write(ref _useFallback, 1);
            }
            catch (EntryPointNotFoundException)
            {
                Volatile.Write(ref _useFallback, 1);
            }
        }

        try
        {
            return XInputGetState910(userIndex, out state);
        }
        catch (DllNotFoundException)
        {
            Volatile.Write(ref _unavailable, 1);
            state = default;
            return XInputNative.ErrorDeviceNotConnected;
        }
        catch (EntryPointNotFoundException)
        {
            Volatile.Write(ref _unavailable, 1);
            state = default;
            return XInputNative.ErrorDeviceNotConnected;
        }
    }

    [DllImport("xinput1_4.dll", EntryPoint = "XInputGetState", CallingConvention = CallingConvention.Winapi, ExactSpelling = true)]
    private static extern uint XInputGetState14(uint dwUserIndex, out XInputState pState);

    [DllImport("xinput9_1_0.dll", EntryPoint = "XInputGetState", CallingConvention = CallingConvention.Winapi, ExactSpelling = true)]
    private static extern uint XInputGetState910(uint dwUserIndex, out XInputState pState);
}
