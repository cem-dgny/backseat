using Backseat.Core.Memory;
using Xunit;

namespace Backseat.Core.Tests.Memory;

public sealed class MemorySideChannelFilterTests
{
    private const string Payload =
        """{"reason":"Upgraded Spark","ops":[{"op":"skills.upsert","skills":[{"name":"Spark","level":4}]}]}""";

    private static (string Visible, MemorySideChannelFilter Filter) RunChunks(
        string input,
        int chunkSize)
    {
        var filter = new MemorySideChannelFilter();
        var visible = new System.Text.StringBuilder();
        for (int offset = 0; offset < input.Length; offset += chunkSize)
        {
            int length = Math.Min(chunkSize, input.Length - offset);
            visible.Append(filter.Feed(input.Substring(offset, length)));
        }

        visible.Append(filter.Flush());
        return (visible.ToString(), filter);
    }

    [Fact]
    public void SingleChunk_strips_trailing_tag_and_captures_payload()
    {
        var filter = new MemorySideChannelFilter();

        string visible = filter.Feed($"Flame Wall is level 4.\n<backseat-mem>{Payload}</backseat-mem>");
        visible += filter.Flush();

        Assert.Equal("Flame Wall is level 4.", visible);
        Assert.Equal(new[] { Payload }, filter.CapturedPayloads);
        Assert.False(filter.HadUnclosedTag);
        Assert.False(filter.HadOversizedPayload);
    }

    [Theory]
    [InlineData(1)]
    [InlineData(2)]
    [InlineData(7)]
    [InlineData(64)]
    public void Streaming_split_across_tags_never_leaks_tag_characters(int chunkSize)
    {
        string input =
            "Spark is level 4 now, and Contagion is off your list.\n"
            + $"<backseat-mem>{Payload}</backseat-mem>";

        var (visible, filter) = RunChunks(input, chunkSize);

        Assert.Equal("Spark is level 4 now, and Contagion is off your list.", visible);
        Assert.DoesNotContain("backseat-mem", visible, StringComparison.OrdinalIgnoreCase);
        Assert.Equal(new[] { Payload }, filter.CapturedPayloads);
        Assert.False(filter.HadUnclosedTag);
        Assert.False(filter.HadOversizedPayload);
    }

    [Fact]
    public void Tags_are_matched_case_insensitively()
    {
        var filter = new MemorySideChannelFilter();

        string visible = filter.Feed("Noted.\n<BACKSEAT-MEM>{\"ops\":[]}</BackSeat-Mem>");
        visible += filter.Flush();

        Assert.Equal("Noted.", visible);
        Assert.Equal(new[] { """{"ops":[]}""" }, filter.CapturedPayloads);
    }

    [Fact]
    public void Legitimate_less_than_text_passes_through_intact()
    {
        const string input =
            "if ES < 200 then cap at <5% cold res; a < b && b < c; keep <tag> and < 100 life.";

        var (visible, filter) = RunChunks(input, 1);

        Assert.Equal(input, visible);
        Assert.Empty(filter.CapturedPayloads);
        Assert.False(filter.HadUnclosedTag);
    }

    [Fact]
    public void Flush_emits_short_partial_less_than_text()
    {
        var filter = new MemorySideChannelFilter();

        string visible = filter.Feed("Life <");
        visible += filter.Flush();

        Assert.Equal("Life <", visible);
        Assert.Empty(filter.CapturedPayloads);
    }

    [Fact]
    public void Flush_drops_partial_opening_tag_prefix_of_four_or_more_chars()
    {
        var filter = new MemorySideChannelFilter();

        string visible = filter.Feed("Hello\n<back");
        visible += filter.Flush();

        Assert.Equal("Hello", visible);
        Assert.DoesNotContain("backseat", visible, StringComparison.OrdinalIgnoreCase);
        Assert.Empty(filter.CapturedPayloads);
    }

    [Fact]
    public void Markdown_fenced_tag_is_stripped_without_stray_backticks()
    {
        string input =
            "Got it, Spark is level 4.\n"
            + "```xml\n"
            + $"<backseat-mem>{Payload}</backseat-mem>\n"
            + "```\n";

        var (visible, filter) = RunChunks(input, 1);

        Assert.Equal("Got it, Spark is level 4.", visible);
        Assert.DoesNotContain("`", visible, StringComparison.Ordinal);
        Assert.Equal(new[] { Payload }, filter.CapturedPayloads);
    }

    [Fact]
    public void Markdown_fenced_tag_between_paragraphs_preserves_other_text()
    {
        string input =
            "First paragraph.\n\n"
            + "```json\n"
            + "<backseat-mem>{\"ops\":[]}</backseat-mem>\n"
            + "```\n"
            + "Second paragraph.";

        var (visible, filter) = RunChunks(input, 3);

        Assert.Equal("First paragraph.\nSecond paragraph.", visible);
        Assert.Equal(new[] { """{"ops":[]}""" }, filter.CapturedPayloads);
    }

    [Fact]
    public void Unrelated_markdown_code_fences_pass_through()
    {
        const string input = "Try this:\n```python\nprint(1)\n```\nDone.";

        var (visible, filter) = RunChunks(input, 2);

        Assert.Equal(input, visible);
        Assert.Empty(filter.CapturedPayloads);
    }

    [Fact]
    public void Multiple_blocks_are_captured_in_order()
    {
        string input =
            "First note.\n<backseat-mem>{\"n\":1}</backseat-mem>\n"
            + "Second note.\n<backseat-mem>{\"n\":2}</backseat-mem>";

        var (visible, filter) = RunChunks(input, 1);

        Assert.Equal("First note.\nSecond note.", visible);
        Assert.Equal(new[] { """{"n":1}""", """{"n":2}""" }, filter.CapturedPayloads);
        Assert.False(filter.HadUnclosedTag);
    }

    [Fact]
    public void Multiple_adjacent_blocks_are_captured_in_order()
    {
        var filter = new MemorySideChannelFilter();

        string first = filter.Feed("Done.<backseat-mem>{\"n\":1}</backseat-mem>");
        string second = filter.Feed("<backseat-mem>{\"n\":2}</backseat-mem>");
        string flush = filter.Flush();

        Assert.Equal("Done.", first + second + flush);
        Assert.Equal(new[] { """{"n":1}""", """{"n":2}""" }, filter.CapturedPayloads);
    }

    [Fact]
    public void Empty_block_is_stripped_without_capturing_payload()
    {
        var filter = new MemorySideChannelFilter();

        string visible = filter.Feed("Okay.\n<backseat-mem>   </backseat-mem>");
        visible += filter.Flush();

        Assert.Equal("Okay.", visible);
        Assert.Empty(filter.CapturedPayloads);
        Assert.False(filter.HadUnclosedTag);
    }

    [Fact]
    public void Unclosed_tag_at_eof_never_leaks_and_extracts_balanced_json()
    {
        const string body = """{"reason":"brace } inside string","ops":[{"op":"notes.add","text":"x"}]}""";
        var filter = new MemorySideChannelFilter();

        string visible = filter.Feed($"Saving that.\n<backseat-mem>{body}");
        visible += filter.Flush();

        Assert.Equal("Saving that.", visible);
        Assert.DoesNotContain("backseat", visible, StringComparison.OrdinalIgnoreCase);
        Assert.True(filter.HadUnclosedTag);
        Assert.False(filter.HadOversizedPayload);
        Assert.Equal(new[] { body }, filter.CapturedPayloads);
    }

    [Fact]
    public void Unclosed_tag_with_incomplete_json_at_eof_discards_body()
    {
        var filter = new MemorySideChannelFilter();

        string visible = filter.Feed("Heads up.\n<backseat-mem>{\"reason\":\"truncated");
        visible += filter.Flush();

        Assert.Equal("Heads up.", visible);
        Assert.True(filter.HadUnclosedTag);
        Assert.Empty(filter.CapturedPayloads);
    }

    [Fact]
    public void Unclosed_tag_without_json_at_eof_discards_body_even_one_char_at_a_time()
    {
        var (visible, filter) = RunChunks("Careful.<backseat-mem>not json </backseat", 1);

        Assert.Equal("Careful.", visible);
        Assert.True(filter.HadUnclosedTag);
        Assert.Empty(filter.CapturedPayloads);
    }

    [Fact]
    public void Payload_with_partial_close_sequence_inside_string_is_captured()
    {
        const string body = """{"x":"a < b </backseat-meX"}""";
        var filter = new MemorySideChannelFilter();

        string visible = filter.Feed($"Ok.\n<backseat-mem>{body}</backseat-mem>");
        visible += filter.Flush();

        Assert.Equal("Ok.", visible);
        Assert.Equal(new[] { body }, filter.CapturedPayloads);
    }

    [Fact]
    public void Exact_64_kib_payload_is_captured()
    {
        string payload = "{\"x\":\"" + new string('a', MemorySideChannelFilter.MaxPayloadBytes - 8) + "\"}";
        Assert.Equal(MemorySideChannelFilter.MaxPayloadBytes, System.Text.Encoding.UTF8.GetByteCount(payload));

        var filter = new MemorySideChannelFilter();

        string visible = filter.Feed($"Ok.\n<backseat-mem>{payload}</backseat-mem>");
        visible += filter.Flush();

        Assert.Equal("Ok.", visible);
        Assert.False(filter.HadOversizedPayload);
        Assert.False(filter.HadUnclosedTag);
        Assert.Equal(new[] { payload }, filter.CapturedPayloads);
    }

    [Fact]
    public void Payload_over_64_kib_aborts_capture_and_discards_until_close_tag()
    {
        string huge = "{\"x\":\"" + new string('a', MemorySideChannelFilter.MaxPayloadBytes) + "\"}";
        string input = $"Speak first.\n<backseat-mem>{huge}</backseat-mem>\nTail text.";

        var (visible, filter) = RunChunks(input, 1024);

        Assert.Equal("Speak first.\nTail text.", visible);
        Assert.DoesNotContain("backseat", visible, StringComparison.OrdinalIgnoreCase);
        Assert.True(filter.HadOversizedPayload);
        Assert.False(filter.HadUnclosedTag);
        Assert.Empty(filter.CapturedPayloads);
    }

    [Fact]
    public void Oversized_payload_never_leaks_when_unclosed_at_eof()
    {
        string huge = new string('a', MemorySideChannelFilter.MaxPayloadBytes + 10);

        var (visible, filter) = RunChunks($"Before.\n<backseat-mem>{huge}", 4096);

        Assert.Equal("Before.", visible);
        Assert.True(filter.HadOversizedPayload);
        Assert.True(filter.HadUnclosedTag);
        Assert.Empty(filter.CapturedPayloads);
    }

    [Fact]
    public void Normal_multiline_text_without_tags_passes_through_unchanged()
    {
        const string input = "Paragraph one.\n\nParagraph two.\n- Point A\n- Point B\n";

        var (visible, filter) = RunChunks(input, 5);

        Assert.Equal(input, visible);
        Assert.Empty(filter.CapturedPayloads);
        Assert.False(filter.HadUnclosedTag);
    }
}
