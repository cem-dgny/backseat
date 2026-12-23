using System.Diagnostics;
using Backseat.App.Infrastructure;
using Xunit;

namespace Backseat.App.Tests.Ui;

public sealed class MarkdownBubbleParserTests
{
    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   \n\t  ")]
    public void Parse_null_or_whitespace_returns_empty(string? markdown)
    {
        Assert.Empty(MarkdownBubbleParser.Parse(markdown));
    }

    [Fact]
    public void Parse_paragraph_with_emphasis_code_and_line_break()
    {
        IReadOnlyList<MarkdownBlock> blocks = MarkdownBubbleParser.Parse(
            "Hello **bold** and *italic* and `code`.\nsecond line");

        MarkdownParagraph paragraph = Assert.IsType<MarkdownParagraph>(Assert.Single(blocks));
        Assert.False(paragraph.IsHeading);
        Assert.Collection(
            paragraph.Inlines,
            inline => Assert.Equal("Hello ", Assert.IsType<MarkdownTextInline>(inline).Text),
            inline =>
            {
                MarkdownBoldInline bold = Assert.IsType<MarkdownBoldInline>(inline);
                Assert.Equal("bold", Assert.IsType<MarkdownTextInline>(Assert.Single(bold.Children)).Text);
            },
            inline => Assert.Equal(" and ", Assert.IsType<MarkdownTextInline>(inline).Text),
            inline =>
            {
                MarkdownItalicInline italic = Assert.IsType<MarkdownItalicInline>(inline);
                Assert.Equal("italic", Assert.IsType<MarkdownTextInline>(Assert.Single(italic.Children)).Text);
            },
            inline => Assert.Equal(" and ", Assert.IsType<MarkdownTextInline>(inline).Text),
            inline => Assert.Equal("code", Assert.IsType<MarkdownCodeInline>(inline).Code),
            inline => Assert.Equal(".", Assert.IsType<MarkdownTextInline>(inline).Text),
            inline => Assert.IsType<MarkdownLineBreakInline>(inline),
            inline => Assert.Equal("second line", Assert.IsType<MarkdownTextInline>(inline).Text));
    }

    [Fact]
    public void Parse_backslash_escapes_and_unmatched_markers_stay_literal()
    {
        IReadOnlyList<MarkdownBlock> blocks = MarkdownBubbleParser.Parse(
            "\\*not italic\\* and \\`not code\\` and **unclosed and 2*3 and snake_case_ids");

        MarkdownParagraph paragraph = Assert.IsType<MarkdownParagraph>(Assert.Single(blocks));
        Assert.Equal(
            "*not italic* and `not code` and **unclosed and 2*3 and snake_case_ids",
            Flatten(paragraph.Inlines));
    }

    [Fact]
    public void Parse_inline_code_trims_one_space_and_keeps_unmatched_backticks_literal()
    {
        MarkdownParagraph trimmed = Assert.IsType<MarkdownParagraph>(
            Assert.Single(MarkdownBubbleParser.Parse("` code `")));
        Assert.Equal("code", Assert.IsType<MarkdownCodeInline>(Assert.Single(trimmed.Inlines)).Code);

        MarkdownParagraph doubleBacktick = Assert.IsType<MarkdownParagraph>(
            Assert.Single(MarkdownBubbleParser.Parse("``a ` b``")));
        Assert.Equal("a ` b", Assert.IsType<MarkdownCodeInline>(Assert.Single(doubleBacktick.Inlines)).Code);

        MarkdownParagraph unmatched = Assert.IsType<MarkdownParagraph>(
            Assert.Single(MarkdownBubbleParser.Parse("`unmatched")));
        Assert.Equal("`unmatched", Flatten(unmatched.Inlines));
    }

    [Fact]
    public void Parse_bold_with_whitespace_only_is_literal()
    {
        MarkdownParagraph paragraph = Assert.IsType<MarkdownParagraph>(
            Assert.Single(MarkdownBubbleParser.Parse("x **   ** y")));
        Assert.Equal("x **   ** y", Flatten(paragraph.Inlines));
        Assert.DoesNotContain(paragraph.Inlines, inline => inline is MarkdownBoldInline);

        Assert.IsType<MarkdownRule>(Assert.Single(MarkdownBubbleParser.Parse("**   **")));
    }

    [Fact]
    public void Parse_links_render_plain_label_and_url()
    {
        MarkdownParagraph withLabel = Assert.IsType<MarkdownParagraph>(
            Assert.Single(MarkdownBubbleParser.Parse("[docs](https://example.com)")));
        Assert.Equal("docs (https://example.com)", Flatten(withLabel.Inlines));

        MarkdownParagraph sameUrl = Assert.IsType<MarkdownParagraph>(
            Assert.Single(MarkdownBubbleParser.Parse("[https://example.com](https://example.com)")));
        Assert.Equal("https://example.com", Flatten(sameUrl.Inlines));
    }

    [Fact]
    public void Parse_unordered_and_ordered_lists_with_continuations_and_nesting()
    {
        const string markdown = """
            - one
              continued
              - nested
            - two
            1. first
            2. second
            """;

        IReadOnlyList<MarkdownBlock> blocks = MarkdownBubbleParser.Parse(markdown);
        Assert.Equal(2, blocks.Count);

        MarkdownList unordered = Assert.IsType<MarkdownList>(blocks[0]);
        Assert.False(unordered.Ordered);
        Assert.Equal(1, unordered.StartNumber);
        Assert.Equal(2, unordered.Items.Count);
        Assert.All(unordered.Items, item => Assert.Equal("\u2022", item.Marker));
        Assert.Equal("one continued nested", Flatten(unordered.Items[0].Inlines));
        Assert.Equal("two", Flatten(unordered.Items[1].Inlines));

        MarkdownList ordered = Assert.IsType<MarkdownList>(blocks[1]);
        Assert.True(ordered.Ordered);
        Assert.Equal(1, ordered.StartNumber);
        Assert.Collection(
            ordered.Items,
            item =>
            {
                Assert.Equal("1.", item.Marker);
                Assert.Equal("first", Flatten(item.Inlines));
            },
            item =>
            {
                Assert.Equal("2.", item.Marker);
                Assert.Equal("second", Flatten(item.Inlines));
            });
    }

    [Fact]
    public void Parse_ordered_list_start_number_is_preserved()
    {
        MarkdownList list = Assert.IsType<MarkdownList>(
            Assert.Single(MarkdownBubbleParser.Parse("3. three\n4. four")));
        Assert.True(list.Ordered);
        Assert.Equal(3, list.StartNumber);
        Assert.Equal(["3.", "4."], list.Items.Select(item => item.Marker).ToArray());
    }

    [Fact]
    public void Parse_fenced_code_blocks_with_language_and_unclosed_fence()
    {
        const string markdown = """
            ```csharp
            var x = 1;
            var y = 2;
            ```
            after
            ~~~
            tilde
            ~~~
            """;

        IReadOnlyList<MarkdownBlock> blocks = MarkdownBubbleParser.Parse(markdown);
        Assert.Equal(3, blocks.Count);

        MarkdownCodeBlock first = Assert.IsType<MarkdownCodeBlock>(blocks[0]);
        Assert.Equal("csharp", first.Language);
        Assert.Equal("var x = 1;\nvar y = 2;", first.Code);
        Assert.Equal("after", Flatten(Assert.IsType<MarkdownParagraph>(blocks[1]).Inlines));

        MarkdownCodeBlock second = Assert.IsType<MarkdownCodeBlock>(blocks[2]);
        Assert.Equal(string.Empty, second.Language);
        Assert.Equal("tilde", second.Code);

        MarkdownCodeBlock unclosed = Assert.IsType<MarkdownCodeBlock>(
            Assert.Single(MarkdownBubbleParser.Parse("```\nline one\nline two")));
        Assert.Equal("line one\nline two", unclosed.Code);

        MarkdownCodeBlock empty = Assert.IsType<MarkdownCodeBlock>(
            Assert.Single(MarkdownBubbleParser.Parse("```\n```")));
        Assert.Equal(string.Empty, empty.Code);
        Assert.Equal(string.Empty, empty.Language);
    }

    [Fact]
    public void Parse_heading_rule_and_table_with_escaped_pipe_and_row_padding()
    {
        const string markdown = """
            ## Title
            ---
            | A | B \| C |
            | --- | :---: |
            | 1 | 2 | 3 |
            """;

        IReadOnlyList<MarkdownBlock> blocks = MarkdownBubbleParser.Parse(markdown);
        Assert.Equal(3, blocks.Count);

        MarkdownParagraph heading = Assert.IsType<MarkdownParagraph>(blocks[0]);
        Assert.True(heading.IsHeading);
        Assert.Equal("Title", Flatten(heading.Inlines));

        Assert.IsType<MarkdownRule>(blocks[1]);

        MarkdownTable table = Assert.IsType<MarkdownTable>(blocks[2]);
        Assert.Equal(2, table.Header.Count);
        Assert.Equal("A", Flatten(table.Header[0]));
        Assert.Equal("B | C", Flatten(table.Header[1]));
        Assert.Single(table.Rows);
        Assert.Single(table.CellRows);
        Assert.Equal(2, table.CellRows[0].Count);
        Assert.Equal("1", Flatten(table.CellRows[0][0]));
        Assert.Equal("2", Flatten(table.CellRows[0][1]));
    }

    [Fact]
    public void Parse_table_without_delimiter_remains_paragraph_text()
    {
        IReadOnlyList<MarkdownBlock> blocks = MarkdownBubbleParser.Parse("| a | b |\n| c | d |");
        MarkdownParagraph paragraph = Assert.IsType<MarkdownParagraph>(Assert.Single(blocks));
        Assert.Equal("| a | b |\n| c | d |", Flatten(paragraph.Inlines));
    }

    [Fact]
    public void Parse_malformed_input_never_throws()
    {
        string[] samples =
        [
            "```",
            "***",
            "# ",
            "- ",
            "|",
            new string('*', 2000),
            new string('`', 500),
            "[label](",
            "\\",
        ];

        foreach (string sample in samples)
        {
            IReadOnlyList<MarkdownBlock> blocks = MarkdownBubbleParser.Parse(sample);
            Assert.NotNull(blocks);
        }
    }

    [Fact]
    public void Parse_pathological_unmatched_delimiters_completes_in_linear_time()
    {
        string[] samples =
        [
            new string('[', 30_000),
            string.Concat(Enumerable.Repeat("[a](", 10_000)),
            new string('`', 10_000),
        ];

        foreach (string sample in samples)
        {
            var stopwatch = Stopwatch.StartNew();
            IReadOnlyList<MarkdownBlock> blocks = MarkdownBubbleParser.Parse(sample);
            stopwatch.Stop();
            Assert.NotNull(blocks);
            Assert.True(
                stopwatch.ElapsedMilliseconds < 250,
                $"Parsing {sample.Length} characters took {stopwatch.ElapsedMilliseconds} ms.");
        }
    }

    private static string Flatten(IReadOnlyList<MarkdownInline> inlines)
    {
        var builder = new System.Text.StringBuilder();
        foreach (MarkdownInline inline in inlines)
        {
            switch (inline)
            {
                case MarkdownTextInline text:
                    builder.Append(text.Text);
                    break;
                case MarkdownCodeInline code:
                    builder.Append(code.Code);
                    break;
                case MarkdownBoldInline bold:
                    builder.Append(Flatten(bold.Children));
                    break;
                case MarkdownItalicInline italic:
                    builder.Append(Flatten(italic.Children));
                    break;
                case MarkdownLineBreakInline:
                    builder.Append('\n');
                    break;
            }
        }

        return builder.ToString();
    }
}
