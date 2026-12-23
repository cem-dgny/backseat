using Backseat.Core.Config;
using Backseat.Core.Tests.Infrastructure;
using Xunit;

namespace Backseat.Core.Tests.Config;

public sealed class TomlConfigCodecTests
{
    [Fact]
    public void Parse_roundtrips_config_example_exactly_and_exposes_raw_values()
    {
        string text = File.ReadAllText(ConfigTestSupport.ExampleConfigPath);
        TomlConfigDocument doc = TomlConfigCodec.Parse(text);

        Assert.Equal(text, doc.ToToml());
        Assert.Equal(60, text.Count(static c => c == '#'));

        Assert.True(doc.HasTable("hotkeys"));
        Assert.True(doc.HasTable("profiles.poe2"));
        Assert.Contains("ptt_vision", doc.Keys("hotkeys"));
        Assert.Contains("conversation", doc.Keys("hotkeys"));
        Assert.Contains("poll_hz", doc.Keys("hotkeys"));
        Assert.DoesNotContain("active", doc.Keys("profiles.poe2"));
        Assert.Contains("silence_detector", doc.Keys("audio"));
        Assert.Contains("vad_threshold", doc.Keys("audio"));

        Assert.True(doc.Root.TryGetValue("hotkeys", out object? hotkeysValue));
        var hotkeys = Assert.IsType<TomlTableData>(hotkeysValue);
        Assert.Equal("F9", hotkeys.TryGetValue("ptt_vision", out object? ptt) ? ptt : null);
        Assert.Equal("", hotkeys.TryGetValue("ptt_voice_only", out object? voiceOnly) ? voiceOnly : null);
        Assert.Equal("F8", hotkeys.TryGetValue("conversation", out object? conversation) ? conversation : null);
        Assert.Equal(50L, hotkeys.TryGetValue("poll_hz", out object? poll) ? poll : null);

        Assert.True(doc.Root.TryGetValue("tts", out object? ttsValue));
        var tts = Assert.IsType<TomlTableData>(ttsValue);
        Assert.Equal(1.08, Assert.IsType<double>(tts.TryGetValue("speed", out object? speed) ? speed : null));

        Assert.True(doc.Root.TryGetValue("profiles", out object? profilesValue));
        var profiles = Assert.IsType<TomlTableData>(profilesValue);
        Assert.Equal("poe2", profiles.TryGetValue("active", out object? active) ? active : null);
        Assert.IsType<TomlTableData>(profiles.TryGetValue("poe2", out object? poe2) ? poe2 : null);
    }

    [Fact]
    public void SetValue_preserves_trailing_comment_spacing_and_all_other_lines()
    {
        string original = File.ReadAllText(ConfigTestSupport.ExampleConfigPath);
        TomlConfigDocument doc = TomlConfigCodec.Parse(original);

        doc.SetValue("hotkeys", "ptt_vision", "F8");

        string updated = doc.ToToml();
        Assert.Equal(original.Count(static c => c == '#'), updated.Count(static c => c == '#'));
        Assert.Equal(original.Count(static c => c == '\n'), updated.Count(static c => c == '\n'));

        string[] oldLines = original.Split('\n');
        string[] newLines = updated.Split('\n');
        Assert.Equal(oldLines.Length, newLines.Length);

        int oldIndex = Array.FindIndex(oldLines, static line => line.StartsWith("ptt_vision = ", StringComparison.Ordinal));
        Assert.True(oldIndex >= 0);
        string oldLine = oldLines[oldIndex];
        string newLine = newLines[oldIndex];
        Assert.Equal(oldLine.Replace("\"F9\"", "\"F8\"", StringComparison.Ordinal), newLine);
        Assert.Contains("# Hold: Voice + Screenshot", newLine, StringComparison.Ordinal);

        for (int i = 0; i < oldLines.Length; i++)
        {
            if (i != oldIndex)
            {
                Assert.Equal(oldLines[i], newLines[i]);
            }
        }

        Assert.All(
            updated.Split('\n').Where(static line => line.Length > 0),
            static line => Assert.EndsWith("\r", line, StringComparison.Ordinal));
    }

    [Fact]
    public void SetValue_escapes_special_string_characters_and_roundtrips()
    {
        var doc = TomlConfigCodec.CreateEmpty();
        const string value = "Mic \"Pro\" \\ Path\nLine\tTab";
        doc.SetValue("audio", "input_device", value);

        string rendered = doc.ToToml();
        Assert.Contains("\\\"", rendered, StringComparison.Ordinal);
        Assert.Contains("\\\\", rendered, StringComparison.Ordinal);
        Assert.Contains("\\n", rendered, StringComparison.Ordinal);
        Assert.Contains("\\t", rendered, StringComparison.Ordinal);

        TomlConfigDocument reparsed = TomlConfigCodec.Parse(rendered);
        Assert.True(reparsed.Root.TryGetValue("audio", out object? audioValue));
        var audio = Assert.IsType<TomlTableData>(audioValue);
        Assert.Equal(value, audio.TryGetValue("input_device", out object? actual) ? actual : null);
    }

    [Theory]
    [InlineData("\n")]
    [InlineData("\r\n")]
    public void Insert_missing_key_keeps_section_footer_comments_and_blank_lines(string eol)
    {
        string original = File.ReadAllText(ConfigTestSupport.FixturePath("Config", "commented_audio.toml"))
            .ReplaceLineEndings(eol);
        TomlConfigDocument doc = TomlConfigCodec.Parse(original);

        doc.SetValue("audio", "chimes_volume", 0.2);
        string updated = doc.ToToml();

        Assert.Equal(original.Count(static c => c == '#'), updated.Count(static c => c == '#'));
        Assert.Contains("min_hold_ms = 250   # keep spacing", updated, StringComparison.Ordinal);
        Assert.Contains("# between sections", updated, StringComparison.Ordinal);
        Assert.Contains("chimes_volume = 0.2", updated, StringComparison.Ordinal);
        Assert.DoesNotContain('\n', updated.Replace(eol, string.Empty));
        if (eol == "\n")
        {
            Assert.DoesNotContain('\r', updated);
        }

        string[] lines = updated.Split(eol);
        int audioIndex = Array.IndexOf(lines, "[audio]");
        int minHoldIndex = Array.FindIndex(lines, static line => line.StartsWith("min_hold_ms = ", StringComparison.Ordinal));
        int chimesIndex = Array.FindIndex(lines, static line => line.StartsWith("chimes_volume = ", StringComparison.Ordinal));
        int betweenIndex = Array.IndexOf(lines, "# between sections");
        int blankIndex = Array.FindIndex(lines, static line => line.Length == 0);
        Assert.True(audioIndex >= 0);
        Assert.True(minHoldIndex > audioIndex);
        Assert.True(chimesIndex > minHoldIndex);
        Assert.True(betweenIndex > chimesIndex);
        Assert.True(blankIndex > chimesIndex);
        Assert.True(betweenIndex > blankIndex);

        TomlConfigDocument reparsed = TomlConfigCodec.Parse(updated);
        Assert.True(reparsed.Root.TryGetValue("audio", out object? audioValue));
        var audio = Assert.IsType<TomlTableData>(audioValue);
        Assert.Equal(0.2, Assert.IsType<double>(audio.TryGetValue("chimes_volume", out object? volume) ? volume : null));
    }

    [Fact]
    public void Insert_missing_key_into_crlf_document_uses_crlf_for_the_new_line()
    {
        const string original = "[audio]\r\nmin_hold_ms = 250\r\n\r\n[poe2]\r\nenabled = true\r\n";
        TomlConfigDocument doc = TomlConfigCodec.Parse(original);

        doc.SetValue("audio", "chimes_volume", 0.2);

        Assert.Equal(
            "[audio]\r\nmin_hold_ms = 250\r\nchimes_volume = 0.2\r\n\r\n[poe2]\r\nenabled = true\r\n",
            doc.ToToml());
        Assert.DoesNotContain('\n', doc.ToToml().Replace("\r\n", string.Empty, StringComparison.Ordinal));
    }

    [Theory]
    [InlineData("\n")]
    [InlineData("\r\n")]
    public void Missing_table_is_appended_at_eof_with_blank_separator(string eol)
    {
        string original = "[poe2]" + eol + "enabled = true" + eol;
        var doc = TomlConfigCodec.Parse(original);
        doc.SetValue("tts", "speed", 1.2);

        string updated = doc.ToToml();
        Assert.Equal(
            "[poe2]" + eol + "enabled = true" + eol + eol + "[tts]" + eol + "speed = 1.2" + eol,
            updated);
        Assert.DoesNotContain('\n', updated.Replace(eol, string.Empty));
        if (eol == "\n")
        {
            Assert.DoesNotContain('\r', updated);
        }

        TomlConfigDocument reparsed = TomlConfigCodec.Parse(updated);
        Assert.True(reparsed.Root.TryGetValue("tts", out object? ttsValue));
        var tts = Assert.IsType<TomlTableData>(ttsValue);
        Assert.Equal(1.2, Assert.IsType<double>(tts.TryGetValue("speed", out object? speed) ? speed : null));
    }

    [Fact]
    public void Missing_table_after_file_without_trailing_newline_adds_separator()
    {
        var doc = TomlConfigCodec.Parse("[poe2]\nenabled = true");
        doc.SetValue("tts", "speed", 1.2);

        Assert.Equal("[poe2]\nenabled = true\n\n[tts]\nspeed = 1.2\n", doc.ToToml());
    }

    [Fact]
    public void Empty_document_creates_first_table_without_leading_blank_line()
    {
        TomlConfigDocument doc = TomlConfigCodec.CreateEmpty();
        doc.SetValue("tts", "speed", 1.2);

        Assert.Equal("[tts]\nspeed = 1.2\n", doc.ToToml());
    }

    [Theory]
    [InlineData("NOTATOML = [1,", "Invalid TOML")]
    [InlineData("[a]\nk = 1\nk = 2\n", "Invalid TOML")]
    [InlineData("[a]\n[a]\n", "Invalid TOML")]
    public void Parse_malformed_toml_throws_config_parse_exception(string text, string fragment)
    {
        ConfigParseException ex = Assert.Throws<ConfigParseException>(() => TomlConfigCodec.Parse(text));
        Assert.Contains(fragment, ex.Message, StringComparison.Ordinal);
        Assert.IsAssignableFrom<ConfigValidationException>(ex);
    }

    [Fact]
    public void Format_value_handles_strings_bools_ints_and_floats()
    {
        Assert.Equal("\"a\\\"b\\\\c\\nd\\te\"", TomlConfigCodec.FormatBasicString("a\"b\\c\nd\te"));
        Assert.Equal("1.08", TomlConfigCodec.FormatFloat(1.08));
        Assert.Equal("0.15", TomlConfigCodec.FormatFloat(0.15));
        Assert.Equal("1.0", TomlConfigCodec.FormatFloat(1.0));
        Assert.Equal("true", TomlConfigCodec.FormatValue(true));
        Assert.Equal("false", TomlConfigCodec.FormatValue(false));
        Assert.Equal("42", TomlConfigCodec.FormatValue(42));
        Assert.Equal("1.25", TomlConfigCodec.FormatValue(1.25));

        Assert.Throws<ConfigValidationException>(() => TomlConfigCodec.FormatValue(double.NaN));
        Assert.Throws<ConfigValidationException>(() => TomlConfigCodec.FormatValue(double.PositiveInfinity));
    }

    [Fact]
    public void Patch_applies_multiple_sections_and_preserves_unrelated_text()
    {
        string original = "# lead\n[tts]\nspeed = 1.08  # pace\n";
        var values = new Dictionary<string, IReadOnlyDictionary<string, object>>
        {
            ["tts"] = new Dictionary<string, object> { ["speed"] = 1.25 },
            ["poe2"] = new Dictionary<string, object> { ["enabled"] = false },
        };

        string updated = TomlConfigCodec.Patch(original, values);

        Assert.StartsWith("# lead\n[tts]\nspeed = 1.25  # pace\n", updated, StringComparison.Ordinal);
        Assert.Contains("\n[poe2]\nenabled = false\n", updated, StringComparison.Ordinal);
        Assert.Equal(2, updated.Count(static c => c == '#'));
    }

    [Fact]
    public void Patch_updates_inline_table_in_place_and_roundtrips()
    {
        string original =
            "# lead comment\n"
            + "llm = { max_turns = 20, auto_compact = true }  # inline comment\n"
            + "\n"
            + "[audio]\n"
            + "min_hold_ms = 250  # audio comment\n";
        var values = new Dictionary<string, IReadOnlyDictionary<string, object>>
        {
            ["llm"] = new Dictionary<string, object>
            {
                ["max_turns"] = 10,
                ["compact_idle_seconds"] = 60,
            },
        };

        string updated = TomlConfigCodec.Patch(original, values);

        Assert.Contains("# lead comment", updated, StringComparison.Ordinal);
        Assert.Contains("# inline comment", updated, StringComparison.Ordinal);
        Assert.Contains("# audio comment", updated, StringComparison.Ordinal);
        Assert.Contains("[audio]", updated, StringComparison.Ordinal);
        Assert.DoesNotContain("[llm]", updated, StringComparison.Ordinal);

        TomlConfigDocument reparsed = TomlConfigCodec.Parse(updated);
        Assert.True(reparsed.Root.TryGetValue("llm", out object? llmValue));
        var llm = Assert.IsType<TomlTableData>(llmValue);
        Assert.Equal(10L, llm.TryGetValue("max_turns", out object? maxTurns) ? maxTurns : null);
        Assert.Equal(true, llm.TryGetValue("auto_compact", out object? autoCompact) ? autoCompact : null);
        Assert.Equal(60L, llm.TryGetValue("compact_idle_seconds", out object? compactIdle) ? compactIdle : null);
    }

    [Fact]
    public void Patch_updates_dotted_key_group_in_place_and_roundtrips()
    {
        string original =
            "# lead comment\n"
            + "llm.max_turns = 20  # turns comment\n"
            + "llm.auto_compact = true\n"
            + "\n"
            + "[audio]\n"
            + "min_hold_ms = 250  # audio comment\n";
        var values = new Dictionary<string, IReadOnlyDictionary<string, object>>
        {
            ["llm"] = new Dictionary<string, object>
            {
                ["max_turns"] = 10,
                ["compact_idle_seconds"] = 60,
            },
        };

        string updated = TomlConfigCodec.Patch(original, values);

        Assert.Contains("# lead comment", updated, StringComparison.Ordinal);
        Assert.Contains("# turns comment", updated, StringComparison.Ordinal);
        Assert.Contains("# audio comment", updated, StringComparison.Ordinal);
        Assert.Contains("[audio]", updated, StringComparison.Ordinal);
        Assert.DoesNotContain("[llm]", updated, StringComparison.Ordinal);
        Assert.Equal(3, updated.Count(static c => c == '#'));

        TomlConfigDocument reparsed = TomlConfigCodec.Parse(updated);
        Assert.True(reparsed.Root.TryGetValue("llm", out object? llmValue));
        var llm = Assert.IsType<TomlTableData>(llmValue);
        Assert.Equal(10L, llm.TryGetValue("max_turns", out object? maxTurns) ? maxTurns : null);
        Assert.Equal(true, llm.TryGetValue("auto_compact", out object? autoCompact) ? autoCompact : null);
        Assert.Equal(60L, llm.TryGetValue("compact_idle_seconds", out object? compactIdle) ? compactIdle : null);
    }
}
