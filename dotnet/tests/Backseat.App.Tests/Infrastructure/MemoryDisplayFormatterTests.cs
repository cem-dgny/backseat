using Backseat.App.Infrastructure;
using Backseat.Core.Memory;
using Xunit;

namespace Backseat.App.Tests.Infrastructure;

public sealed class MemoryDisplayFormatterTests
{
    [Fact]
    public void FormatEntryTitle_formats_index_journal_and_topics_without_extensions()
    {
        var index = new MemoryFileEntry
        {
            RelativePath = "MEMORY.md",
            Kind = "index",
            DisplayName = "MEMORY.md",
            LineCount = 4,
        };
        var journal = new MemoryFileEntry
        {
            RelativePath = "journal/2026-12.md",
            Kind = "journal",
            DisplayName = "2026-12",
            LineCount = 2,
        };
        var topic = new MemoryFileEntry
        {
            RelativePath = "boss-notes.md",
            Kind = "topic",
            DisplayName = "boss-notes",
            LineCount = 3,
        };

        Assert.Equal("Key Facts", MemoryDisplayFormatter.FormatEntryTitle(index));
        Assert.Equal("Session Log (Dec 2026)", MemoryDisplayFormatter.FormatEntryTitle(journal));
        Assert.Equal("Boss Notes", MemoryDisplayFormatter.FormatEntryTitle(topic));
        Assert.Equal("Pinnacle Boss Tips", MemoryDisplayFormatter.FormatEntryTitle(topic, "# Pinnacle Boss Tips"));
        Assert.Equal("Act 2 Prep", MemoryDisplayFormatter.FormatEntryTitle(topic, "  ##   Act 2 Prep  "));
        Assert.DoesNotContain(".md", MemoryDisplayFormatter.FormatEntryTitle(topic), StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void FormatDetailTitle_uses_full_month_name_for_session_logs()
    {
        var journal = new MemoryFileEntry
        {
            RelativePath = "journal/2026-12.md",
            Kind = "journal",
            DisplayName = "2026-12",
        };
        var index = new MemoryFileEntry
        {
            RelativePath = "MEMORY.md",
            Kind = "index",
            DisplayName = "MEMORY.md",
        };
        var topic = new MemoryFileEntry
        {
            RelativePath = "crafting-goals.md",
            Kind = "topic",
            DisplayName = "crafting-goals",
        };

        Assert.Equal("Key Facts", MemoryDisplayFormatter.FormatDetailTitle(index));
        Assert.Equal("Session Log \u00b7 December 2026", MemoryDisplayFormatter.FormatDetailTitle(journal));
        Assert.Equal("Crafting Goals", MemoryDisplayFormatter.FormatDetailTitle(topic));
        Assert.Equal("Gear Upgrades", MemoryDisplayFormatter.FormatDetailTitle(topic, "# Gear Upgrades"));
    }

    [Fact]
    public void FormatPickerLabel_uses_note_counts_for_key_facts()
    {
        var index = new MemoryFileEntry
        {
            RelativePath = "MEMORY.md",
            Kind = "index",
            DisplayName = "MEMORY.md",
        };
        var topic = new MemoryFileEntry
        {
            RelativePath = "boss-notes.md",
            Kind = "topic",
            DisplayName = "boss-notes",
        };

        Assert.Equal("Key Facts (0 notes)", MemoryDisplayFormatter.FormatPickerLabel(index, 0));
        Assert.Equal("Key Facts (1 note)", MemoryDisplayFormatter.FormatPickerLabel(index, 1));
        Assert.Equal("Key Facts (6 notes)", MemoryDisplayFormatter.FormatPickerLabel(index, 6));
        Assert.Equal("Boss Notes", MemoryDisplayFormatter.FormatPickerLabel(topic, 3));
    }

    [Theory]
    [InlineData(0, "No saved notes yet")]
    [InlineData(-1, "No saved notes yet")]
    [InlineData(1, "1 saved note")]
    [InlineData(2, "2 saved notes")]
    [InlineData(12, "12 saved notes")]
    public void FormatNoteCount_returns_plain_english_counts(int count, string expected)
    {
        Assert.Equal(expected, MemoryDisplayFormatter.FormatNoteCount(count));
    }

    [Fact]
    public void FormatFactCounter_hides_bytes_and_warns_only_near_limit()
    {
        Assert.Equal("1 of 40 key facts", MemoryDisplayFormatter.FormatFactCounter(1, 40, 25, 6144));
        Assert.Equal("35 of 40 key facts", MemoryDisplayFormatter.FormatFactCounter(35, 40, 2000, 6144));
        Assert.Equal("36 of 40 key facts \u00b7 Near limit", MemoryDisplayFormatter.FormatFactCounter(36, 40, 2000, 6144));
        Assert.Equal("10 of 40 key facts \u00b7 Near limit", MemoryDisplayFormatter.FormatFactCounter(10, 40, 5223, 6144));
        Assert.DoesNotContain(" B", MemoryDisplayFormatter.FormatFactCounter(10, 40, 5500, 6144), StringComparison.Ordinal);
    }

    [Fact]
    public void FormatSearchHitLocation_hides_extensions_and_line_numbers()
    {
        Assert.Equal(
            "Key Facts",
            MemoryDisplayFormatter.FormatSearchHitLocation(new MemorySearchHit
            {
                RelativePath = "MEMORY.md",
                LineNumber = 4,
                Snippet = "Prefers brief callouts",
            }));
        Assert.Equal(
            "Session Log (Dec 2026)",
            MemoryDisplayFormatter.FormatSearchHitLocation(new MemorySearchHit
            {
                RelativePath = "journal/2026-12.md",
                LineNumber = 2,
                Snippet = "Beat Act 1",
            }));
        Assert.Equal(
            "Boss Notes",
            MemoryDisplayFormatter.FormatSearchHitLocation(new MemorySearchHit
            {
                RelativePath = "boss-notes.md",
                LineNumber = 7,
                Snippet = "Dodge slam",
            }));
    }

    [Theory]
    [InlineData("Act 3 Checklist!", "act-3-checklist")]
    [InlineData("  Boss   Strategies & Tips  ", "boss-strategies-tips")]
    [InlineData("crafting-goals", "crafting-goals")]
    [InlineData("Café Run 2026", "cafe-run-2026")]
    [InlineData("!!!", "")]
    [InlineData("   ", "")]
    [InlineData(null, "")]
    public void SlugifyTitle_converts_friendly_titles_to_safe_slugs(string? rawTitle, string expected)
    {
        Assert.Equal(expected, MemoryDisplayFormatter.SlugifyTitle(rawTitle));
    }

    [Fact]
    public void ExtractFirstHeading_returns_first_markdown_heading_only()
    {
        Assert.Equal("Boss Notes", MemoryDisplayFormatter.ExtractFirstHeading("# Boss Notes\n\nBody text"));
        Assert.Equal("Act 2 Notes", MemoryDisplayFormatter.ExtractFirstHeading("\n\n## Act 2 Notes\n- Item"));
        Assert.Null(MemoryDisplayFormatter.ExtractFirstHeading("No heading here\n#hashtag"));
        Assert.Null(MemoryDisplayFormatter.ExtractFirstHeading("   "));
    }

    [Fact]
    public void StripDuplicateLeadingHeading_removes_matching_first_heading_only()
    {
        Assert.Equal(
            "Keep hints light.",
            MemoryDisplayFormatter.StripDuplicateLeadingHeading("# Boss Notes\n\nKeep hints light.", "Boss Notes"));
        Assert.Equal(
            "## Different Heading\n\nKeep hints light.",
            MemoryDisplayFormatter.StripDuplicateLeadingHeading("## Different Heading\n\nKeep hints light.", "Boss Notes"));
        Assert.Equal(
            string.Empty,
            MemoryDisplayFormatter.StripDuplicateLeadingHeading("# Boss Notes\n\n", "Boss Notes"));
    }
}
