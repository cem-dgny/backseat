using Backseat.Core.Hotkeys;
using Xunit;

namespace Backseat.Core.Tests.Hotkeys;

public sealed class HotkeyBindingParserTests
{
    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    public void Parse_empty_binding_returns_empty_array(string? expr)
    {
        Assert.Empty(HotkeyBindingParser.Parse(expr));
    }

    [Fact]
    public void Parse_keys_and_chords_in_written_order()
    {
        Assert.Equal([0x78], HotkeyBindingParser.Parse("F9"));
        Assert.Equal([0x11, 0x10, 0x58], HotkeyBindingParser.Parse("ctrl + shift + x"));
        Assert.Equal([0x11, 0x78], HotkeyBindingParser.Parse("CTRL+F9"));
        Assert.Equal([0x05], HotkeyBindingParser.Parse("MOUSE4"));
        Assert.Equal([0x06], HotkeyBindingParser.Parse("XBUTTON2"));
        Assert.Equal([0x04], HotkeyBindingParser.Parse("MBUTTON"));
        Assert.Equal([0xA5, 0x70], HotkeyBindingParser.Parse("RMENU+F1"));
    }

    [Fact]
    public void Parse_allows_distinct_aliases_with_different_vks_in_same_chord()
    {
        Assert.Equal([0x11, 0xA2, 0x58], HotkeyBindingParser.Parse("CTRL+LCTRL+X"));
    }

    [Theory]
    [InlineData("NOTAKEY", "NOTAKEY")]
    [InlineData("CTRL+NOPE", "NOPE")]
    [InlineData("CTRL+", "''")]
    public void Parse_rejects_unknown_key_names(string expr, string tokenFragment)
    {
        ArgumentException ex = Assert.Throws<ArgumentException>(() => HotkeyBindingParser.Parse(expr));
        Assert.Contains("Unknown key name in hotkey binding", ex.Message, StringComparison.Ordinal);
        Assert.Contains(tokenFragment, ex.Message, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("CTRL")]
    [InlineData("SHIFT")]
    [InlineData("ALT")]
    [InlineData("CONTROL")]
    [InlineData("MENU")]
    [InlineData("LCTRL")]
    [InlineData("CTRL+SHIFT")]
    public void Parse_rejects_modifier_only_bindings(string expr)
    {
        ArgumentException ex = Assert.Throws<ArgumentException>(() => HotkeyBindingParser.Parse(expr));
        Assert.Contains("Modifier-only", ex.Message, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("F9+F9")]
    [InlineData("CTRL+F9+CTRL")]
    [InlineData("CTRL+CONTROL+F9")]
    [InlineData("ALT+MENU+F1")]
    public void Parse_rejects_duplicate_keys(string expr)
    {
        ArgumentException ex = Assert.Throws<ArgumentException>(() => HotkeyBindingParser.Parse(expr));
        Assert.Contains("Duplicate key", ex.Message, StringComparison.Ordinal);
    }
}
