using Backseat.Core.Contracts;
using Backseat.Core.Hotkeys;
using Xunit;

namespace Backseat.Core.Tests.Hotkeys;

public sealed class HotkeyValidationTests
{
    [Fact]
    public void ValidateHotkeyConfig_accepts_default_bindings()
    {
        HotkeyValidation.ValidateHotkeyConfig(new HotkeysConfig());
    }

    [Fact]
    public void ValidateHotkeyConfig_rejects_duplicate_binding_across_fields()
    {
        var cfg = new HotkeysConfig
        {
            PttClipboard = "F9",
        };

        ArgumentException ex = Assert.Throws<ArgumentException>(() => HotkeyValidation.ValidateHotkeyConfig(cfg));
        Assert.Equal("hotkeys.ptt_clipboard: binding 'F9' duplicates hotkeys.ptt_vision", ex.Message);
    }

    [Fact]
    public void ValidateHotkeyConfig_rejects_alias_conflict_using_raw_vk_signature()
    {
        var cfg = new HotkeysConfig
        {
            StopSpeaking = "CTRL+SHIFT+X",
            SnapVision = "CONTROL+SHIFT+X",
        };

        ArgumentException ex = Assert.Throws<ArgumentException>(() => HotkeyValidation.ValidateHotkeyConfig(cfg));
        Assert.Contains("duplicates", ex.Message, StringComparison.Ordinal);
        Assert.Contains("hotkeys.snap_vision", ex.Message, StringComparison.Ordinal);
        Assert.Contains("hotkeys.stop_speaking", ex.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void ValidateHotkeyConfig_ignores_empty_and_whitespace_bindings()
    {
        var cfg = new HotkeysConfig
        {
            PttVoiceOnly = "",
            CompactSession = "   ",
            SnapVision = "",
        };

        HotkeyValidation.ValidateHotkeyConfig(cfg);
    }

    [Fact]
    public void ValidateHotkeyConfig_prefixes_invalid_binding_with_field_name()
    {
        var cfg = new HotkeysConfig
        {
            PttVision = "F99",
        };

        ArgumentException ex = Assert.Throws<ArgumentException>(() => HotkeyValidation.ValidateHotkeyConfig(cfg));
        Assert.StartsWith("hotkeys.ptt_vision: Unknown key name in hotkey binding: 'F99'", ex.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void FormatHotkeys_omits_compact_session_by_default_and_includes_it_when_configured()
    {
        string defaultText = HotkeyValidation.FormatHotkeys(new HotkeysConfig());
        Assert.StartsWith("Hotkeys:\n", defaultText, StringComparison.Ordinal);
        Assert.DoesNotContain("compact_session", defaultText, StringComparison.Ordinal);
        Assert.Contains("vision", defaultText, StringComparison.Ordinal);
        Assert.Contains("F9", defaultText, StringComparison.Ordinal);

        string configured = HotkeyValidation.FormatHotkeys(new HotkeysConfig { CompactSession = "CTRL+ALT+C" });
        string line = Assert.Single(
            configured.Split('\n'),
            candidate => candidate.Split(' ', StringSplitOptions.RemoveEmptyEntries) is ["compact_session", ..]);
        string[] tokens = line.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        Assert.Equal("compact_session", tokens[0]);
        Assert.Equal("CTRL+ALT+C", tokens[1]);
        Assert.Contains("compact", line, StringComparison.Ordinal);
    }

    [Fact]
    public void FormatHotkeys_marks_empty_bindings_as_disabled()
    {
        string text = HotkeyValidation.FormatHotkeys(new HotkeysConfig { PttVoiceOnly = "" });
        string[] lines = text.Split('\n');
        string voiceLine = Assert.Single(lines, candidate => candidate.TrimStart().StartsWith("voice ", StringComparison.Ordinal));
        Assert.Contains("disabled", voiceLine, StringComparison.Ordinal);
    }
}
