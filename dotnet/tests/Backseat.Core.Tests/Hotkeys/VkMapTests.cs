using Backseat.Core.Hotkeys;
using Xunit;

namespace Backseat.Core.Tests.Hotkeys;

public sealed class VkMapTests
{
    [Fact]
    public void Vk_map_covers_function_letters_digits_numpad_mouse_and_named_keys()
    {
        Assert.Equal(0x70, VkMap.Map["F1"]);
        Assert.Equal(0x87, VkMap.Map["F24"]);
        Assert.False(VkMap.Map.ContainsKey("F25"));
        Assert.Equal(0x41, VkMap.Map["A"]);
        Assert.Equal(0x5A, VkMap.Map["Z"]);
        Assert.Equal(0x30, VkMap.Map["0"]);
        Assert.Equal(0x39, VkMap.Map["9"]);
        Assert.Equal(0x60, VkMap.Map["NUMPAD0"]);
        Assert.Equal(0x69, VkMap.Map["NUMPAD9"]);
        Assert.Equal(0x04, VkMap.Map["MBUTTON"]);
        Assert.Equal(VkMap.Map["MOUSE4"], VkMap.Map["XBUTTON1"]);
        Assert.Equal(0x05, VkMap.Map["MOUSE4"]);
        Assert.Equal(VkMap.Map["MOUSE5"], VkMap.Map["XBUTTON2"]);
        Assert.Equal(0x06, VkMap.Map["MOUSE5"]);
        Assert.Equal(0x1B, VkMap.Map["ESC"]);
        Assert.Equal(VkMap.Map["ESCAPE"], VkMap.Map["ESC"]);
        Assert.Equal(0x20, VkMap.Map["SPACE"]);
        Assert.Equal(0x09, VkMap.Map["TAB"]);
        Assert.Equal(0x14, VkMap.Map["CAPSLOCK"]);
        Assert.Equal(0x91, VkMap.Map["SCROLLLOCK"]);
        Assert.Equal(0x13, VkMap.Map["PAUSE"]);
        Assert.Equal(0x2D, VkMap.Map["INSERT"]);
        Assert.Equal(0x2E, VkMap.Map["DELETE"]);
        Assert.Equal(0x24, VkMap.Map["HOME"]);
        Assert.Equal(0x23, VkMap.Map["END"]);
        Assert.Equal(0x21, VkMap.Map["PAGEUP"]);
        Assert.Equal(0x22, VkMap.Map["PAGEDOWN"]);
    }

    [Fact]
    public void Vk_map_covers_modifier_aliases()
    {
        Assert.Equal(0x11, VkMap.Map["CTRL"]);
        Assert.Equal(0x11, VkMap.Map["CONTROL"]);
        Assert.Equal(0xA2, VkMap.Map["LCTRL"]);
        Assert.Equal(0xA2, VkMap.Map["LCONTROL"]);
        Assert.Equal(0xA3, VkMap.Map["RCTRL"]);
        Assert.Equal(0xA3, VkMap.Map["RCONTROL"]);
        Assert.Equal(0x10, VkMap.Map["SHIFT"]);
        Assert.Equal(0xA0, VkMap.Map["LSHIFT"]);
        Assert.Equal(0xA1, VkMap.Map["RSHIFT"]);
        Assert.Equal(0x12, VkMap.Map["ALT"]);
        Assert.Equal(0x12, VkMap.Map["MENU"]);
        Assert.Equal(0xA4, VkMap.Map["LALT"]);
        Assert.Equal(0xA4, VkMap.Map["LMENU"]);
        Assert.Equal(0xA5, VkMap.Map["RALT"]);
        Assert.Equal(0xA5, VkMap.Map["RMENU"]);
    }

    [Fact]
    public void Modifier_vks_and_aliases_match_python_poll_behaviour()
    {
        int[] expected = [0x11, 0xA2, 0xA3, 0x10, 0xA0, 0xA1, 0x12, 0xA4, 0xA5];
        foreach (int vk in expected)
        {
            Assert.True(VkMap.IsModifier(vk));
        }

        Assert.False(VkMap.IsModifier(0x78));

        Assert.Equal([0x11, 0xA2, 0xA3], VkMap.ModifierKeyAliases[0x11]);
        Assert.Equal([0x10, 0xA0, 0xA1], VkMap.ModifierKeyAliases[0x10]);
        Assert.Equal([0x12, 0xA4, 0xA5], VkMap.ModifierKeyAliases[0x12]);
        Assert.False(VkMap.ModifierKeyAliases.ContainsKey(0xA2));
    }
}
