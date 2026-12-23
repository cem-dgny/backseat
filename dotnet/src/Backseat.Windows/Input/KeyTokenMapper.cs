using System.Globalization;

namespace Backseat.Windows.Input;

/// <summary>
/// Maps WPF key names, mouse buttons, and virtual-key codes to canonical
/// binding tokens used by the Settings keybind recorder.
/// </summary>
public static class KeyTokenMapper
{
    private static readonly Dictionary<string, string> NamedKeys = new(StringComparer.Ordinal)
    {
        ["SPACE"] = "SPACE",
        ["SPACEBAR"] = "SPACE",
        ["TAB"] = "TAB",
        ["INSERT"] = "INSERT",
        ["INS"] = "INSERT",
        ["DELETE"] = "DELETE",
        ["DEL"] = "DELETE",
        ["HOME"] = "HOME",
        ["END"] = "END",
        ["PAGEUP"] = "PAGEUP",
        ["PGUP"] = "PAGEUP",
        ["PAGEDOWN"] = "PAGEDOWN",
        ["PGDN"] = "PAGEDOWN",
        ["CAPSLOCK"] = "CAPSLOCK",
        ["CAPS"] = "CAPSLOCK",
        ["SCROLLLOCK"] = "SCROLLLOCK",
        ["SCROLL"] = "SCROLLLOCK",
        ["PAUSE"] = "PAUSE",
        ["MBUTTON"] = "MBUTTON",
        ["MOUSE4"] = "MOUSE4",
        ["XBUTTON1"] = "MOUSE4",
        ["MOUSE5"] = "MOUSE5",
        ["XBUTTON2"] = "MOUSE5",
    };

    public static string? MapKey(string? keyName)
    {
        if (keyName is null)
        {
            return null;
        }

        if (keyName == " ")
        {
            return "SPACE";
        }

        string name = keyName.Trim().ToUpperInvariant();
        if (name.Length == 0)
        {
            return null;
        }

        // Function keys F1..F24 (no leading zeros).
        if (name[0] == 'F' && name.Length is 2 or 3 && IsAsciiDigits(name.AsSpan(1)))
        {
            if (int.TryParse(name.AsSpan(1), NumberStyles.None, CultureInfo.InvariantCulture, out int number)
                && number is >= 1 and <= 24
                && string.Equals(name, "F" + number.ToString(CultureInfo.InvariantCulture), StringComparison.Ordinal))
            {
                return name;
            }

            return null;
        }

        // Letters A..Z, both bare WPF key names and KeyA tag names.
        if (name.Length == 1 && name[0] is >= 'A' and <= 'Z')
        {
            return name;
        }

        if (name.Length == 4
            && name.StartsWith("KEY", StringComparison.Ordinal)
            && name[3] is >= 'A' and <= 'Z')
        {
            return name[3..];
        }

        // Top-row digits: 0..9, WPF Key.D0..D9, and Digit0..Digit9 aliases.
        if (name.Length == 1 && name[0] is >= '0' and <= '9')
        {
            return name;
        }

        if (name.Length == 2 && name[0] == 'D' && name[1] is >= '0' and <= '9')
        {
            return name[1..];
        }

        if (name.Length == 6
            && name.StartsWith("DIGIT", StringComparison.Ordinal)
            && name[5] is >= '0' and <= '9')
        {
            return name[5..];
        }

        // Numpad digits.
        if (name.Length == 7
            && name.StartsWith("NUMPAD", StringComparison.Ordinal)
            && name[6] is >= '0' and <= '9')
        {
            return name;
        }

        return NamedKeys.TryGetValue(name, out string? token) ? token : null;
    }

    public static string? MapModifier(string? keyName)
    {
        if (string.IsNullOrWhiteSpace(keyName))
        {
            return null;
        }

        string name = keyName.Trim().ToUpperInvariant();
        return name switch
        {
            "CTRL" or "CONTROL" or "LEFTCTRL" or "RIGHTCTRL" or "LCTRL" or "RCTRL" or "LCONTROL" or "RCONTROL" => "CTRL",
            "SHIFT" or "LEFTSHIFT" or "RIGHTSHIFT" or "LSHIFT" or "RSHIFT" => "SHIFT",
            "ALT" or "LEFTALT" or "RIGHTALT" or "LALT" or "RALT" or "MENU" or "LMENU" or "RMENU" => "ALT",
            _ => null,
        };
    }

    public static bool IsModifierKey(string? keyName)
    {
        if (string.IsNullOrWhiteSpace(keyName))
        {
            return false;
        }

        if (MapModifier(keyName) is not null)
        {
            return true;
        }

        string name = keyName.Trim().ToUpperInvariant();
        return name is "LWIN" or "RWIN" or "LEFTWIN" or "RIGHTWIN" or "LEFTWINDOWS" or "RIGHTWINDOWS"
            or "WINDOWS" or "WIN" or "META" or "LCOMMAND" or "RCOMMAND" or "COMMAND" or "SYSTEM";
    }

    public static string? MapMouseButton(int button)
    {
        return button switch
        {
            1 => "MBUTTON",
            3 => "MOUSE4",
            4 => "MOUSE5",
            _ => null,
        };
    }

    public static string? MapMouseButton(string? buttonName)
    {
        if (string.IsNullOrWhiteSpace(buttonName))
        {
            return null;
        }

        return buttonName.Trim().ToUpperInvariant() switch
        {
            "MIDDLE" or "MBUTTON" or "MIDDLEBUTTON" => "MBUTTON",
            "XBUTTON1" or "MOUSE4" or "X1" or "X1BUTTON" => "MOUSE4",
            "XBUTTON2" or "MOUSE5" or "X2" or "X2BUTTON" => "MOUSE5",
            _ => null,
        };
    }

    public static string? MapVirtualKey(int virtualKey)
    {
        return virtualKey switch
        {
            >= 0x70 and <= 0x87 => "F" + (virtualKey - 0x6F).ToString(CultureInfo.InvariantCulture),
            >= 0x41 and <= 0x5A => ((char)virtualKey).ToString(),
            >= 0x30 and <= 0x39 => ((char)virtualKey).ToString(),
            >= 0x60 and <= 0x69 => "NUMPAD" + (virtualKey - 0x60).ToString(CultureInfo.InvariantCulture),
            0x04 => "MBUTTON",
            0x05 => "MOUSE4",
            0x06 => "MOUSE5",
            0x20 => "SPACE",
            0x09 => "TAB",
            0x2D => "INSERT",
            0x2E => "DELETE",
            0x24 => "HOME",
            0x23 => "END",
            0x21 => "PAGEUP",
            0x22 => "PAGEDOWN",
            0x14 => "CAPSLOCK",
            0x91 => "SCROLLLOCK",
            0x13 => "PAUSE",
            _ => null,
        };
    }

    public static string? FormatBinding(string? keyToken, bool ctrl = false, bool shift = false, bool alt = false)
    {
        if (string.IsNullOrWhiteSpace(keyToken))
        {
            return null;
        }

        var parts = new List<string>(4);
        if (ctrl)
        {
            parts.Add("CTRL");
        }

        if (shift)
        {
            parts.Add("SHIFT");
        }

        if (alt)
        {
            parts.Add("ALT");
        }

        parts.Add(keyToken.Trim().ToUpperInvariant());
        return string.Join("+", parts);
    }

    private static bool IsAsciiDigits(ReadOnlySpan<char> text)
    {
        foreach (char ch in text)
        {
            if (ch is < '0' or > '9')
            {
                return false;
            }
        }

        return text.Length > 0;
    }
}
