using Backseat.Core.Audio;
using Xunit;

namespace Backseat.Core.Tests.Audio;

public sealed class SpeechTextCleanerTests
{
    [Fact]
    public void CleanForSpeech_markdown_formatting()
    {
        const string text =
            "## Build Guide\n"
            + "- Use **bold** and *italic* and `inline code`\n"
            + "* Check [PoE Wiki](https://example.com/wiki) for details\n"
            + "\u2022 Second item with __underline__";

        string cleaned = SpeechTextCleaner.CleanForSpeech(text);

        Assert.Equal(
            "Build Guide\n"
            + "Use bold and italic and inline code\n"
            + "Check PoE Wiki for details\n"
            + "Second item with underline",
            cleaned);
    }

    [Fact]
    public void CleanForSpeech_code_fences_urls_and_whitespace()
    {
        const string text =
            "```python\nprint(1)\n```\nSee   \t https://example.com/x   now\n\nNext   line";

        string cleaned = SpeechTextCleaner.CleanForSpeech(text);

        Assert.DoesNotContain("```", cleaned, StringComparison.Ordinal);
        Assert.DoesNotContain("`", cleaned, StringComparison.Ordinal);
        Assert.DoesNotContain("https://", cleaned, StringComparison.Ordinal);
        Assert.DoesNotContain("  ", cleaned, StringComparison.Ordinal);
        Assert.DoesNotContain("\t", cleaned, StringComparison.Ordinal);
        Assert.Contains("print(1)", cleaned, StringComparison.Ordinal);
        Assert.EndsWith("Next line", cleaned, StringComparison.Ordinal);
        Assert.Contains('\n', cleaned);
    }

    [Fact]
    public void CleanForSpeech_empty_or_whitespace_returns_empty()
    {
        Assert.Equal("", SpeechTextCleaner.CleanForSpeech(null));
        Assert.Equal("", SpeechTextCleaner.CleanForSpeech(""));
        Assert.Equal("", SpeechTextCleaner.CleanForSpeech("   \n  "));
    }

    [Fact]
    public void CleanForSpeech_tables_drop_separator_rows_and_join_cells()
    {
        const string table =
            "| Mod | Tier |\n"
            + "| --- | :---: |\n"
            + "| Life | T1 |\n";

        Assert.Equal("Mod, Tier\nLife, T1", SpeechTextCleaner.CleanForSpeech(table));
        Assert.Equal("", SpeechTextCleaner.CleanForSpeech("| --- | --- |"));
    }

    [Fact]
    public void CleanForSpeech_strips_backseat_mem_blocks()
    {
        const string text =
            "Flame Wall is level 4.\n"
            + "<backseat-mem>{\"reason\":\"r\",\"ops\":[{\"op\":\"notes.add\",\"text\":\"secret\"}]}</backseat-mem>";

        string cleaned = SpeechTextCleaner.CleanForSpeech(text);

        Assert.Equal("Flame Wall is level 4.", cleaned);
        Assert.DoesNotContain("backseat", cleaned, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("secret", cleaned, StringComparison.Ordinal);
    }

    [Fact]
    public void CleanForSpeech_strips_unclosed_backseat_mem_tail_and_case_variants()
    {
        Assert.Equal(
            "Heads up.",
            SpeechTextCleaner.CleanForSpeech("Heads up.\n<backseat-mem>{\"reason\":\"partial\""));

        Assert.Equal(
            "Noted.",
            SpeechTextCleaner.CleanForSpeech("Noted.\n<BACKSEAT-MEM>{\"ops\":[]}</Backseat-Mem>"));

        Assert.Equal(
            "Got it.",
            SpeechTextCleaner.CleanForSpeech("Got it.\n```xml\n<backseat-mem>{}</backseat-mem>\n```"));
    }

    [Fact]
    public void CleanForSpeech_strips_parenthesized_bare_urls_without_leaving_stray_parens()
    {
        Assert.Equal("label", SpeechTextCleaner.CleanForSpeech("label (https://example.com/page)"));
        Assert.Equal("label", SpeechTextCleaner.CleanForSpeech("[label](https://example.com/page)"));
    }

    [Theory]
    [InlineData("Fire wall lasts longer \u2014 cast it before the pack.", "Fire wall lasts longer, cast it before the pack.")]
    [InlineData("One\u2014two\u2013three", "One, two, three")]
    [InlineData("Wait \u2014 \u2014 what?", "Wait, what?")]
    [InlineData("It works, \u2014 maybe.", "It works, maybe.")]
    [InlineData("Stop. \u2014 Shoot.", "Stop. Shoot.")]
    [InlineData("\u2014 hello", "hello")]
    [InlineData("Hold on\u2014", "Hold on,")]
    public void CleanForSpeech_normalizes_em_and_en_dashes_to_spoken_pauses(
        string input,
        string expected)
    {
        string cleaned = SpeechTextCleaner.CleanForSpeech(input);

        Assert.Equal(expected, cleaned);
        Assert.DoesNotContain('\u2014', cleaned);
        Assert.DoesNotContain('\u2013', cleaned);
        Assert.DoesNotContain(",,", cleaned, StringComparison.Ordinal);
        Assert.DoesNotContain(" ,", cleaned, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("5\u201310% increased damage", "5 to 10% increased damage")]
    [InlineData("1\u20133 points", "1 to 3 points")]
    [InlineData("Acts 2\u20134", "Acts 2 to 4")]
    [InlineData("5 \u2013 10", "5 to 10")]
    public void CleanForSpeech_converts_numeric_en_dash_ranges_to_to(string input, string expected)
    {
        string cleaned = SpeechTextCleaner.CleanForSpeech(input);

        Assert.Equal(expected, cleaned);
        Assert.DoesNotContain('\u2013', cleaned);
        Assert.DoesNotContain('\u2014', cleaned);
    }

    [Fact]
    public void IsSpeakable_requires_letter_or_digit()
    {
        Assert.False(SpeechTextCleaner.IsSpeakable(null));
        Assert.False(SpeechTextCleaner.IsSpeakable(""));
        Assert.False(SpeechTextCleaner.IsSpeakable("--- ..."));
        Assert.False(SpeechTextCleaner.IsSpeakable("!!!"));
        Assert.True(SpeechTextCleaner.IsSpeakable("Okay."));
        Assert.True(SpeechTextCleaner.IsSpeakable("42"));
        Assert.True(SpeechTextCleaner.IsSpeakable("... a"));
    }
}
