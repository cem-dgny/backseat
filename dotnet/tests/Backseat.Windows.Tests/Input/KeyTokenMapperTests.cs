using Backseat.Windows.Input;
using Xunit;

namespace Backseat.Windows.Tests.Input;

public sealed class KeyTokenMapperTests
{
    [Theory]
    [InlineData("F1", "F1")]
    [InlineData("f24", "F24")]
    [InlineData("F9", "F9")]
    [InlineData("A", "A")]
    [InlineData("F", "F")]
    [InlineData("z", "Z")]
    [InlineData("KeyB", "B")]
    [InlineData("0", "0")]
    [InlineData("9", "9")]
    [InlineData("D0", "0")]
    [InlineData("D9", "9")]
    [InlineData("NumPad0", "NUMPAD0")]
    [InlineData("NUMPAD9", "NUMPAD9")]
    [InlineData(" ", "SPACE")]
    [InlineData("space", "SPACE")]
    [InlineData("Spacebar", "SPACE")]
    [InlineData("Tab", "TAB")]
    [InlineData("Insert", "INSERT")]
    [InlineData("Delete", "DELETE")]
    [InlineData("Home", "HOME")]
    [InlineData("End", "END")]
    [InlineData("PageUp", "PAGEUP")]
    [InlineData("PageDown", "PAGEDOWN")]
    [InlineData("CapsLock", "CAPSLOCK")]
    [InlineData("ScrollLock", "SCROLLLOCK")]
    [InlineData("Pause", "PAUSE")]
    [InlineData("MBUTTON", "MBUTTON")]
    [InlineData("MOUSE4", "MOUSE4")]
    [InlineData("MOUSE5", "MOUSE5")]
    public void MapKey_returns_canonical_tokens(string input, string expected)
    {
        Assert.Equal(expected, KeyTokenMapper.MapKey(input));
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("F0")]
    [InlineData("F25")]
    [InlineData("F01")]
    [InlineData("Ctrl")]
    [InlineData("Control")]
    [InlineData("Shift")]
    [InlineData("Alt")]
    [InlineData("LWin")]
    [InlineData("Escape")]
    [InlineData("Backspace")]
    [InlineData("Return")]
    [InlineData("OemPlus")]
    [InlineData("NumPad")]
    [InlineData("D10")]
    [InlineData("F1A")]
    public void MapKey_ignores_unsupported_or_modifier_keys(string? input)
    {
        Assert.Null(KeyTokenMapper.MapKey(input));
    }

    [Theory]
    [InlineData("Control", "CTRL")]
    [InlineData("LeftCtrl", "CTRL")]
    [InlineData("RightCtrl", "CTRL")]
    [InlineData("LControl", "CTRL")]
    [InlineData("Shift", "SHIFT")]
    [InlineData("LeftShift", "SHIFT")]
    [InlineData("RightShift", "SHIFT")]
    [InlineData("Alt", "ALT")]
    [InlineData("LeftAlt", "ALT")]
    [InlineData("RightAlt", "ALT")]
    [InlineData("LWin", null)]
    [InlineData("Meta", null)]
    [InlineData("A", null)]
    public void MapModifier_maps_only_supported_modifiers(string input, string? expected)
    {
        Assert.Equal(expected, KeyTokenMapper.MapModifier(input));
    }

    [Theory]
    [InlineData("Control", true)]
    [InlineData("LeftShift", true)]
    [InlineData("RightAlt", true)]
    [InlineData("LWin", true)]
    [InlineData("LeftWindows", true)]
    [InlineData("Meta", true)]
    [InlineData("F9", false)]
    [InlineData("A", false)]
    [InlineData(null, false)]
    public void IsModifierKey_recognizes_modifier_key_names(string? input, bool expected)
    {
        Assert.Equal(expected, KeyTokenMapper.IsModifierKey(input));
    }

    [Theory]
    [InlineData(0, null)]
    [InlineData(1, "MBUTTON")]
    [InlineData(2, null)]
    [InlineData(3, "MOUSE4")]
    [InlineData(4, "MOUSE5")]
    [InlineData(5, null)]
    public void MapMouseButton_maps_wpf_mouse_button_numbers(int button, string? expected)
    {
        Assert.Equal(expected, KeyTokenMapper.MapMouseButton(button));
    }

    [Theory]
    [InlineData("Middle", "MBUTTON")]
    [InlineData("XButton1", "MOUSE4")]
    [InlineData("XButton2", "MOUSE5")]
    [InlineData("Left", null)]
    [InlineData("Right", null)]
    [InlineData("", null)]
    public void MapMouseButton_maps_mouse_button_names(string input, string? expected)
    {
        Assert.Equal(expected, KeyTokenMapper.MapMouseButton(input));
    }

    [Theory]
    [InlineData(0x70, "F1")]
    [InlineData(0x87, "F24")]
    [InlineData(0x41, "A")]
    [InlineData(0x5A, "Z")]
    [InlineData(0x30, "0")]
    [InlineData(0x39, "9")]
    [InlineData(0x60, "NUMPAD0")]
    [InlineData(0x69, "NUMPAD9")]
    [InlineData(0x20, "SPACE")]
    [InlineData(0x09, "TAB")]
    [InlineData(0x2D, "INSERT")]
    [InlineData(0x2E, "DELETE")]
    [InlineData(0x24, "HOME")]
    [InlineData(0x23, "END")]
    [InlineData(0x21, "PAGEUP")]
    [InlineData(0x22, "PAGEDOWN")]
    [InlineData(0x14, "CAPSLOCK")]
    [InlineData(0x91, "SCROLLLOCK")]
    [InlineData(0x13, "PAUSE")]
    [InlineData(0x04, "MBUTTON")]
    [InlineData(0x05, "MOUSE4")]
    [InlineData(0x06, "MOUSE5")]
    [InlineData(0x11, null)]
    [InlineData(0x1B, null)]
    [InlineData(0x08, null)]
    public void MapVirtualKey_maps_supported_virtual_keys(int virtualKey, string? expected)
    {
        Assert.Equal(expected, KeyTokenMapper.MapVirtualKey(virtualKey));
    }

    [Theory]
    [InlineData("F9", false, false, false, "F9")]
    [InlineData("F10", true, false, false, "CTRL+F10")]
    [InlineData("X", true, true, false, "CTRL+SHIFT+X")]
    [InlineData("P", true, true, true, "CTRL+SHIFT+ALT+P")]
    [InlineData("G", false, true, true, "SHIFT+ALT+G")]
    [InlineData(null, true, false, false, null)]
    [InlineData("  ", true, false, false, null)]
    public void FormatBinding_combines_modifiers_in_canonical_order(
        string? keyToken,
        bool ctrl,
        bool shift,
        bool alt,
        string? expected)
    {
        Assert.Equal(expected, KeyTokenMapper.FormatBinding(keyToken, ctrl, shift, alt));
    }

    [Fact]
    public void Mapped_tokens_parse_and_validate_with_core_hotkey_parser()
    {
        foreach (string keyName in new[] { "F24", "KeyA", "D5", "NumPad7", "PageDown", "MBUTTON", "MOUSE4", "MOUSE5" })
        {
            string? token = KeyTokenMapper.MapKey(keyName);
            Assert.NotNull(token);
            Assert.NotEmpty(Backseat.Core.Hotkeys.HotkeyBindingParser.Parse(token));
        }
    }
}
