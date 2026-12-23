using Backseat.Core.Audio;
using Xunit;

namespace Backseat.Core.Tests.Audio;

public sealed class SentenceChunkerTests
{
    private const string LongClause =
        "The quick brown fox jumps over the lazy dog and keeps on running fast";

    [Fact]
    public void Streaming_token_by_token()
    {
        const string text = "Hello world. How are you doing today? I am fine!";
        var chunker = new SentenceChunker();
        var chunks = new List<string>();
        for (int i = 0; i < text.Length; i += 2)
        {
            chunks.AddRange(chunker.Feed(text.Substring(i, Math.Min(2, text.Length - i))));
        }

        Assert.Equal(["Hello world.", "How are you doing today?"], chunks);
        Assert.Equal(["I am fine!"], chunker.Flush());
        Assert.Empty(chunker.Flush());
    }

    [Fact]
    public void Preserves_decimals_and_abbreviations()
    {
        const string text = "Talk to Dr. Smith vs. the boss about 420.5 DPS.";
        Assert.True(text.Length < 65);
        var chunker = new SentenceChunker();
        Assert.Empty(chunker.Feed(text));
        Assert.Equal([text], chunker.Flush());

        const string decimals = "Your DPS is 420.5 and multiplier is 1.5x with 3.14 or 0.25.";
        Assert.True(decimals.Length < 65);
        var shortChunker = new SentenceChunker();
        Assert.Empty(shortChunker.Feed(decimals));
        Assert.Equal([decimals], shortChunker.Flush());

        const string dotted = "Bring flasks e.g. life flasks and i.e. mana flasks now.";
        Assert.True(dotted.Length < 65);
        var dottedChunker = new SentenceChunker();
        Assert.Empty(dottedChunker.Feed(dotted));
        Assert.Equal([dotted], dottedChunker.Flush());
    }

    [Fact]
    public void Long_sentence_with_decimals_and_abbreviations_does_not_split()
    {
        const string text =
            "You should talk to Dr. Smith about the boss fight vs. the minions "
            + "and bring flasks e.g. life and mana flasks for 420.5 DPS now.";
        Assert.True(text.Length >= 65);
        Assert.DoesNotContain(", ", text, StringComparison.Ordinal);

        var chunker = new SentenceChunker();
        Assert.Empty(chunker.Feed(text));
        Assert.Equal([text], chunker.Flush());
    }

    [Fact]
    public void First_clause_early_flush_on_comma()
    {
        string text = $"{LongClause}, then it stops.";
        Assert.True((LongClause + ",").Length >= 65);

        var chunker = new SentenceChunker();
        Assert.Equal([$"{LongClause},"], chunker.Feed(text));
        Assert.Equal(["then it stops."], chunker.Flush());
    }

    [Fact]
    public void First_clause_early_flush_on_semicolon()
    {
        string text = $"{LongClause}; then it stops.";
        var chunker = new SentenceChunker();
        Assert.Equal([$"{LongClause};"], chunker.Feed(text));
        Assert.Equal(["then it stops."], chunker.Flush());
    }

    [Fact]
    public void First_clause_early_flush_on_colon()
    {
        string text = $"{LongClause}: then it stops.";
        var chunker = new SentenceChunker();
        Assert.Equal([$"{LongClause}:"], chunker.Feed(text));
        Assert.Equal(["then it stops."], chunker.Flush());
    }

    [Fact]
    public void First_clause_early_flush_on_em_dash_escape()
    {
        string text = $"{LongClause} \u2014 then it stops.";
        var chunker = new SentenceChunker();

        Assert.Equal([$"{LongClause} \u2014"], chunker.Feed(text));
        Assert.Equal(["then it stops."], chunker.Flush());
    }

    [Fact]
    public void Short_clause_not_split()
    {
        const string text = "Short, clause without enough length.";
        Assert.True(text.Length < 65);
        var chunker = new SentenceChunker();
        Assert.Empty(chunker.Feed(text));
        Assert.Equal([text], chunker.Flush());
    }

    [Fact]
    public void Subsequent_sentences_not_split_on_commas()
    {
        var chunker = new SentenceChunker();
        Assert.Equal(["Intro sentence."], chunker.Feed("Intro sentence. "));
        const string longSentence =
            "This follow up sentence is long enough to exceed sixty five "
            + "characters, but it still must not split at the comma.";
        Assert.True(longSentence.Length >= 65);
        Assert.Empty(chunker.Feed(longSentence));
        Assert.Equal([longSentence], chunker.Flush());
    }

    [Fact]
    public void Newline_boundary()
    {
        var chunker = new SentenceChunker();
        Assert.Equal(["Line one"], chunker.Feed("Line one\nLine two"));
        Assert.Equal(["Line two"], chunker.Flush());
    }

    [Fact]
    public void Flush_trailing_text_without_punctuation()
    {
        var chunker = new SentenceChunker();
        Assert.Empty(chunker.Feed("Trailing text with no period"));
        Assert.Equal(["Trailing text with no period"], chunker.Flush());
        Assert.Empty(chunker.Flush());
    }

    [Fact]
    public void Reset_clears_buffer_and_first_chunk_state()
    {
        var chunker = new SentenceChunker();
        Assert.Equal(["First sentence."], chunker.Feed("First sentence. "));
        chunker.Feed("leftover partial text");
        chunker.Reset();
        Assert.Empty(chunker.Flush());

        string text = $"{LongClause}, then it stops.";
        Assert.Equal([$"{LongClause},"], chunker.Feed(text));
        Assert.Equal(["then it stops."], chunker.Flush());
    }

    [Fact]
    public void Empty_feed_returns_empty()
    {
        var chunker = new SentenceChunker();
        Assert.Empty(chunker.Feed(""));
        Assert.Empty(chunker.Feed(null));
    }

    [Fact]
    public void Gaming_numbers_stay_intact_when_streamed()
    {
        const string text = "It rolls +1.5% crit and 12.5% more damage at lvl. 80 now.";
        Assert.Equal([text], Stream(text, step: 1));
    }

    [Fact]
    public void Code_blocks_are_not_spoken()
    {
        const string text =
            "Use this regex.\n"
            + "```\n"
            + "\"!ur|nne|ing.\" \"rarity\"\n"
            + "x = 1. y = 2\n"
            + "```\n"
            + "Then search your stash.";

        Assert.Equal(["Use this regex.", "Then search your stash."], Stream(text));
    }

    [Fact]
    public void Unclosed_code_block_is_dropped_and_state_resets()
    {
        var chunker = new SentenceChunker();
        Assert.Equal(["Sure."], chunker.Feed("Sure.\n```python\nprint('hi')\n"));
        Assert.Empty(chunker.Flush());
        Assert.Equal(["Next answer."], chunker.Feed("Next answer. "));
    }

    [Fact]
    public void Markdown_table_is_spoken_as_cells()
    {
        const string text =
            "| Mod | Tier |\n"
            + "|-----|:----:|\n"
            + "| Life | T1 |\n";

        Assert.Equal(["Mod, Tier", "Life, T1"], Stream(text));
    }

    [Fact]
    public void Punctuation_only_chunks_are_dropped()
    {
        Assert.Equal(["Okay.", "Done."], Stream("Okay.\n---\n... \n***\nDone."));
        Assert.Equal("", SpeechTextCleaner.CleanForSpeech("| --- | --- |"));
    }

    [Fact]
    public void Numbered_list_markers_do_not_split_sentences()
    {
        const string text = "1. Get a Divine Orb.\n2. Use it on the boots.\n";
        Assert.Equal(["1. Get a Divine Orb.", "2. Use it on the boots."], Stream(text));
    }

    [Fact]
    public void Number_at_end_of_sentence_still_splits()
    {
        Assert.Equal(
            ["I would rate it a 7.", "It has good life."],
            Stream("I would rate it a 7. It has good life."));
    }

    [Fact]
    public void No_is_only_an_abbreviation_before_a_number()
    {
        Assert.Equal(
            ["Is it worth it?", "No.", "Vendor it."],
            Stream("Is it worth it? No. Vendor it."));
        Assert.Equal(["Item No. 5 is best."], Stream("Item No. 5 is best."));
    }

    [Fact]
    public void Ellipsis_mid_sentence()
    {
        Assert.Equal(
            ["Hmm...", "let me think.", "Okay."],
            Stream("Hmm... let me think. Okay."));
    }

    [Fact]
    public void First_clause_min_chars_is_configurable()
    {
        var chunker = new SentenceChunker(firstClauseMinChars: 5);
        Assert.Equal(["Hi,"], chunker.Feed("Hi, there."));
        Assert.Equal(["there."], chunker.Flush());
    }

    private static List<string> Stream(string text, int step = 3)
    {
        var chunker = new SentenceChunker();
        var output = new List<string>();
        for (int i = 0; i < text.Length; i += step)
        {
            output.AddRange(chunker.Feed(text.Substring(i, Math.Min(step, text.Length - i))));
        }

        output.AddRange(chunker.Flush());
        return output;
    }
}
