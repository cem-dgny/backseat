using System.Collections.Generic;
using System.Collections.ObjectModel;

namespace Backseat.Core.Hotkeys;

/// <summary>
/// Exact Win32 virtual-key name map mirrored from Python hotkeys.VK_MAP.
/// Names are looked up after trimming and upper-casing.
/// </summary>
public static class VkMap
{
    public static IReadOnlyDictionary<string, int> Map { get; } = BuildMap();

    public static IReadOnlyDictionary<int, IReadOnlyList<int>> ModifierKeyAliases { get; } = BuildModifierAliases();

    private static readonly HashSet<int> ModifierKeys =
    [
        0x11, 0xA2, 0xA3,
        0x10, 0xA0, 0xA1,
        0x12, 0xA4, 0xA5,
    ];

    private static readonly IReadOnlyDictionary<string, string> ModifierNameCanonical =
        new ReadOnlyDictionary<string, string>(new Dictionary<string, string>(StringComparer.Ordinal)
        {
            ["CONTROL"] = "CTRL",
            ["LCONTROL"] = "LCTRL",
            ["RCONTROL"] = "RCTRL",
            ["MENU"] = "ALT",
            ["LMENU"] = "LALT",
            ["RMENU"] = "RALT",
        });

    public static bool TryGet(string name, out int vk)
    {
        ArgumentNullException.ThrowIfNull(name);
        return Map.TryGetValue(name, out vk);
    }

    public static bool IsModifier(int vk) => ModifierKeys.Contains(vk);

    internal static string? CanonicalModifierName(string name)
    {
        return ModifierNameCanonical.TryGetValue(name, out string? canonical) ? canonical : null;
    }

    private static Dictionary<string, int> BuildMap()
    {
        var map = new Dictionary<string, int>(StringComparer.Ordinal);
        for (int i = 1; i <= 24; i++)
        {
            map[$"F{i}"] = 0x6F + i;
        }

        for (int i = 0; i < 26; i++)
        {
            map[((char)('A' + i)).ToString()] = 0x41 + i;
        }

        for (int i = 0; i < 10; i++)
        {
            map[i.ToString(System.Globalization.CultureInfo.InvariantCulture)] = 0x30 + i;
        }

        for (int i = 0; i < 10; i++)
        {
            map[$"NUMPAD{i}"] = 0x60 + i;
        }

        map["MBUTTON"] = 0x04;
        map["XBUTTON1"] = 0x05;
        map["MOUSE4"] = 0x05;
        map["XBUTTON2"] = 0x06;
        map["MOUSE5"] = 0x06;
        map["CTRL"] = 0x11;
        map["CONTROL"] = 0x11;
        map["LCTRL"] = 0xA2;
        map["LCONTROL"] = 0xA2;
        map["RCTRL"] = 0xA3;
        map["RCONTROL"] = 0xA3;
        map["SHIFT"] = 0x10;
        map["LSHIFT"] = 0xA0;
        map["RSHIFT"] = 0xA1;
        map["ALT"] = 0x12;
        map["MENU"] = 0x12;
        map["LALT"] = 0xA4;
        map["LMENU"] = 0xA4;
        map["RALT"] = 0xA5;
        map["RMENU"] = 0xA5;
        map["CAPSLOCK"] = 0x14;
        map["SCROLLLOCK"] = 0x91;
        map["PAUSE"] = 0x13;
        map["INSERT"] = 0x2D;
        map["DELETE"] = 0x2E;
        map["HOME"] = 0x24;
        map["END"] = 0x23;
        map["PAGEUP"] = 0x21;
        map["PAGEDOWN"] = 0x22;
        map["SPACE"] = 0x20;
        map["TAB"] = 0x09;
        map["ESCAPE"] = 0x1B;
        map["ESC"] = 0x1B;
        return map;
    }

    private static Dictionary<int, IReadOnlyList<int>> BuildModifierAliases()
    {
        return new Dictionary<int, IReadOnlyList<int>>
        {
            [0x11] = [0x11, 0xA2, 0xA3],
            [0x10] = [0x10, 0xA0, 0xA1],
            [0x12] = [0x12, 0xA4, 0xA5],
        };
    }
}
