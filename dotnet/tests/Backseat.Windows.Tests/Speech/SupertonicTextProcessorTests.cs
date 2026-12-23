using System.Text.Json;
using Backseat.Speech.Supertonic;
using Xunit;

namespace Backseat.Windows.Tests.Speech;

public sealed class SupertonicTextProcessorTests
{
    [Fact]
    public void Loads_unicode_indexer_and_clamps_negative_and_out_of_range_entries_to_zero()
    {
        using var temp = new TempDirectory("backseat-supertonic-indexer");
        long[] raw = new long[SupertonicTextProcessor.DefaultIndexerLength];
        Array.Fill(raw, -1L);
        raw[' '] = 2;
        raw['.'] = 15;
        raw['<'] = 29;
        raw['>'] = 31;
        raw['A'] = 33;
        raw['a'] = 60;
        string path = temp.Combine("unicode_indexer.json");
        File.WriteAllText(path, JsonSerializer.Serialize(raw));

        SupertonicTextProcessor processor = SupertonicTextProcessor.LoadFromFile(path);

        Assert.Equal(65_536, SupertonicTextProcessor.DefaultIndexerLength);
        Assert.Equal(65_536, processor.IndexerLength);
        Assert.Equal(2, processor.MapCodeUnit(' '));
        Assert.Equal(15, processor.MapCodeUnit('.'));
        Assert.Equal(29, processor.MapCodeUnit('<'));
        Assert.Equal(31, processor.MapCodeUnit('>'));
        Assert.Equal(33, processor.MapCodeUnit('A'));
        Assert.Equal(60, processor.MapCodeUnit('a'));
        Assert.Equal(0, processor.MapCodeUnit('b'));
        Assert.Equal(0, processor.MapCodeUnit(0));
        Assert.Equal(0, processor.MapCodeUnit(70_000));
        Assert.Equal([60, 0, 60, 2, 15], processor.TextToIds("aba ."));

        var shortProcessor = new SupertonicTextProcessor([60, -1, 0, 5, -99]);
        Assert.Equal(60, shortProcessor.MapCodeUnit(0));
        Assert.Equal(0, shortProcessor.MapCodeUnit(1));
        Assert.Equal(0, shortProcessor.MapCodeUnit(2));
        Assert.Equal(5, shortProcessor.MapCodeUnit(3));
        Assert.Equal(0, shortProcessor.MapCodeUnit(4));
        Assert.Equal(0, shortProcessor.MapCodeUnit(5));
        Assert.Equal(0, shortProcessor.MapCodeUnit(char.MaxValue));
        Assert.All(shortProcessor.TextToIds("abcde"), id => Assert.True(id >= 0));
    }

    [Fact]
    public void Indexer_parser_rejects_malformed_or_empty_input()
    {
        Assert.Throws<InvalidDataException>(() => SupertonicTextProcessor.ParseJson("not json"));
        Assert.Throws<InvalidDataException>(() => SupertonicTextProcessor.ParseJson("[]"));
        Assert.Throws<InvalidDataException>(() => SupertonicTextProcessor.ParseJson("null"));
        Assert.Throws<InvalidDataException>(() => SupertonicTextProcessor.ParseJson("{\"value\":1}"));
        Assert.Throws<ArgumentException>(() => new SupertonicTextProcessor([]));
        Assert.Throws<ArgumentNullException>(() => new SupertonicTextProcessor(null!));
        Assert.Throws<FileNotFoundException>(() => SupertonicTextProcessor.LoadFromFile("missing-indexer.json"));
    }

    [Fact]
    public void NormalizeForSpeech_applies_nfkd_emoji_strip_symbol_map_and_terminal_period()
    {
        Assert.Equal("Hello world.", SupertonicTextProcessor.NormalizeForSpeech("Hello 😀 world 🎉"));
        Assert.Equal("file.", SupertonicTextProcessor.NormalizeForSpeech("ﬁle"));
        Assert.Equal("Cafe\u0301.", SupertonicTextProcessor.NormalizeForSpeech("Café"));
        Assert.Equal(".", SupertonicTextProcessor.NormalizeForSpeech(null));
        Assert.Equal(".", SupertonicTextProcessor.NormalizeForSpeech(""));

        string dashes = SupertonicTextProcessor.NormalizeForSpeech("a \u2013 b \u2014 c \u2011 d");
        Assert.Equal("a - b - c - d.", dashes);
        Assert.DoesNotContain("\u2014", dashes);

        Assert.Equal(
            "A B x y z w v.",
            SupertonicTextProcessor.NormalizeForSpeech("A_B [x] | y / z # w \u2192 v"));
        Assert.Equal(
            "Meet at noon, for example, breakfast, that is, brunch.",
            SupertonicTextProcessor.NormalizeForSpeech(
                "Meet @ noon, e.g., breakfast, i.e., brunch"));
        Assert.Equal(
            "ABCDEF.",
            SupertonicTextProcessor.NormalizeForSpeech("A♥B☆C♡D©E\\F"));
        Assert.Equal(
            "\"Hi\"",
            SupertonicTextProcessor.NormalizeForSpeech("\u201CHi\u201D"));
        Assert.Equal(
            "It's fine.",
            SupertonicTextProcessor.NormalizeForSpeech("It\u2019s fine"));
        Assert.Equal(
            "\"Hi\"",
            SupertonicTextProcessor.NormalizeForSpeech("\"\"Hi\"\""));
        Assert.Equal(
            "'Hi'",
            SupertonicTextProcessor.NormalizeForSpeech("''Hi''"));
        Assert.Equal(
            "Hello, world!",
            SupertonicTextProcessor.NormalizeForSpeech("Hello , world !"));
        Assert.Equal("Wait...", SupertonicTextProcessor.NormalizeForSpeech("Wait..."));
        Assert.Equal("Wow...", SupertonicTextProcessor.NormalizeForSpeech("Wow\u2026"));
    }

    [Fact]
    public void StripEmojis_removes_surrogates_flags_variation_selectors_and_symbols()
    {
        Assert.Equal("Hi !", SupertonicTextProcessor.StripEmojis("Hi \U0001F600!"));
        Assert.Equal(
            "Flags !",
            SupertonicTextProcessor.StripEmojis("Flags \U0001F1FA\U0001F1F8!"));
        Assert.Equal(
            "I  you",
            SupertonicTextProcessor.StripEmojis("I \u2764\uFE0F you"));
        Assert.Equal(
            "Plain text 123.",
            SupertonicTextProcessor.StripEmojis("Plain text 123."));
        Assert.Equal(string.Empty, SupertonicTextProcessor.StripEmojis(null));
    }

    [Fact]
    public void Preprocess_wraps_with_language_tags_and_preserves_expressive_tags()
    {
        var processor = new SupertonicTextProcessor(SupertonicTestData.BuildIndexer());

        Assert.Equal("<en>Hello world.</en>", processor.Preprocess("Hello world"));
        string korean = processor.Preprocess("안녕하세요", "ko");
        Assert.StartsWith("<ko>", korean, StringComparison.Ordinal);
        Assert.EndsWith("</ko>", korean, StringComparison.Ordinal);
        Assert.Equal("<ja>こんにちは。</ja>", processor.Preprocess("こんにちは。", "ja"));
        Assert.Equal("<na>Hi.</na>", processor.Preprocess("Hi.", "na"));
        Assert.Equal("<en>Hi.</en>", processor.Preprocess("Hi.", "zz"));
        Assert.Equal("<en>Hi.</en>", processor.Preprocess("Hi.", " EN "));

        string tagged = processor.Preprocess("Hello <laugh> there <breath> and <sigh>");
        Assert.StartsWith("<en>", tagged, StringComparison.Ordinal);
        Assert.EndsWith("</en>", tagged, StringComparison.Ordinal);
        Assert.Contains("<laugh>", tagged, StringComparison.Ordinal);
        Assert.Contains("<breath>", tagged, StringComparison.Ordinal);
        Assert.Contains("<sigh>", tagged, StringComparison.Ordinal);

        SupertonicTextChunk? chunk = Assert.Single(
            processor.PrepareChunks("Hello <laugh> there."));
        Assert.Contains("<laugh>", chunk.ProcessedText, StringComparison.Ordinal);
        Assert.Equal("Hello <laugh> there.", chunk.RawText);
    }

    [Fact]
    public void ChunkText_is_abbreviation_aware_and_preserves_paragraphs()
    {
        Assert.Empty(SupertonicTextProcessor.ChunkText(null));
        Assert.Empty(SupertonicTextProcessor.ChunkText("   "));
        Assert.Throws<ArgumentOutOfRangeException>(
            () => SupertonicTextProcessor.ChunkText("Hello.", 0));

        Assert.Equal(
            ["One. Two. Three."],
            SupertonicTextProcessor.ChunkText("One. Two. Three."));
        Assert.Equal(
            ["First.", "Second."],
            SupertonicTextProcessor.ChunkText("First.\n\nSecond."));
        Assert.Equal(
            ["Dr. Smith met Mr. Jones today.", "They discussed the game."],
            SupertonicTextProcessor.ChunkText(
                "Dr. Smith met Mr. Jones today. They discussed the game.",
                30));
    }

    [Fact]
    public void ChunkText_hard_splits_overlong_runs_on_whitespace_and_character_boundaries()
    {
        string longWord = new('a', 25);
        IReadOnlyList<string> wordChunks = SupertonicTextProcessor.ChunkText(longWord, 10);
        Assert.Equal(3, wordChunks.Count);
        Assert.All(wordChunks, chunk => Assert.InRange(chunk.Length, 1, 10));
        Assert.Equal(longWord, string.Concat(wordChunks));

        string sentence = "alpha beta gamma delta epsilon zeta eta theta";
        IReadOnlyList<string> chunks = SupertonicTextProcessor.ChunkText(sentence, 12);
        Assert.All(chunks, chunk => Assert.True(chunk.Length <= 12, chunk));
        Assert.Equal(
            sentence.Split(' '),
            chunks.SelectMany(static chunk => chunk.Split(' ')).ToArray());
    }

    [Fact]
    public void PrepareChunks_cleans_markdown_and_emoji_and_emits_safe_ids_and_masks()
    {
        var processor = new SupertonicTextProcessor(SupertonicTestData.BuildIndexer());
        IReadOnlyList<SupertonicTextChunk> chunks = processor.PrepareChunks(
            "# Heading\n\nHello **world** and [link](https://example.com) 😀");

        Assert.Equal(2, chunks.Count);
        Assert.Equal("Heading", chunks[0].RawText);
        Assert.Equal("<en>Heading.</en>", chunks[0].ProcessedText);
        Assert.Equal("Hello world and link 😀", chunks[1].RawText);
        Assert.Equal("<en>Hello world and link.</en>", chunks[1].ProcessedText);
        foreach (SupertonicTextChunk chunk in chunks)
        {
            Assert.Equal("en", chunk.Language);
            Assert.Equal(chunk.ProcessedText.Length, chunk.Length);
            Assert.Equal(chunk.Length, chunk.TextMask.Length);
            Assert.All(chunk.TextIds, id => Assert.True(id >= 0));
            Assert.All(chunk.TextMask, value => Assert.Equal(1.0f, value));
            Assert.DoesNotContain("**", chunk.ProcessedText, StringComparison.Ordinal);
            Assert.DoesNotContain("http", chunk.ProcessedText, StringComparison.Ordinal);
            Assert.DoesNotContain("😀", chunk.ProcessedText, StringComparison.Ordinal);
        }

        SupertonicTextChunk memoryChunk = Assert.Single(
            processor.PrepareChunks("Hello <backseat-mem>secret</backseat-mem> world."));
        Assert.Equal("<en>Hello world.</en>", memoryChunk.ProcessedText);
        Assert.DoesNotContain("secret", memoryChunk.ProcessedText, StringComparison.Ordinal);

        Assert.Empty(processor.PrepareChunks("```\n```"));
        Assert.Empty(processor.PrepareChunks("   "));
        Assert.Empty(processor.PrepareChunks("!!! ... ---"));
    }

    [Fact]
    public void PrepareChunks_uses_120_character_limit_for_ko_and_ja_and_300_otherwise()
    {
        var processor = new SupertonicTextProcessor(SupertonicTestData.BuildIndexer());
        string japanese = string.Concat(Enumerable.Repeat("あいうえお。", 40));
        Assert.Equal(240, japanese.Length);

        Assert.Equal(120, SupertonicTextProcessor.MaxChunkLengthForLanguage("ja"));
        Assert.Equal(120, SupertonicTextProcessor.MaxChunkLengthForLanguage("ko"));
        Assert.Equal(300, SupertonicTextProcessor.MaxChunkLengthForLanguage("en"));
        Assert.Equal(300, SupertonicTextProcessor.MaxChunkLengthForLanguage(null));

        IReadOnlyList<SupertonicTextChunk> cjkChunks = processor.PrepareChunks(japanese, "ja");
        Assert.Equal(2, cjkChunks.Count);
        Assert.All(cjkChunks, chunk => Assert.InRange(chunk.RawText.Length, 1, 120));
        Assert.All(cjkChunks, chunk => Assert.StartsWith("<ja>", chunk.ProcessedText, StringComparison.Ordinal));
        Assert.All(cjkChunks, chunk => Assert.EndsWith("</ja>", chunk.ProcessedText, StringComparison.Ordinal));
        Assert.Equal(240, cjkChunks.Sum(static chunk => chunk.RawText.Length));

        IReadOnlyList<SupertonicTextChunk> englishChunks = processor.PrepareChunks(japanese, "en");
        SupertonicTextChunk single = Assert.Single(englishChunks);
        Assert.Equal(240, single.RawText.Length);
        Assert.StartsWith("<en>", single.ProcessedText, StringComparison.Ordinal);
    }

    [Fact]
    public void PrepareChunk_returns_null_for_unspeakable_text_and_builds_flat_mask()
    {
        var processor = new SupertonicTextProcessor(SupertonicTestData.BuildIndexer());

        SupertonicTextChunk? chunk = processor.PrepareChunk("Hello.");
        Assert.NotNull(chunk);
        Assert.Equal("Hello.", chunk.RawText);
        Assert.Equal("<en>Hello.</en>", chunk.ProcessedText);
        Assert.Equal("en", chunk.Language);
        Assert.Equal(chunk.ProcessedText.Length, chunk.Length);
        Assert.Equal(chunk.Length, chunk.TextMask.Length);
        Assert.All(chunk.TextIds, id => Assert.True(id >= 0));
        Assert.All(chunk.TextMask, value => Assert.Equal(1.0f, value));

        Assert.Null(processor.PrepareChunk("   "));
        Assert.Null(processor.PrepareChunk("!!! ... ---"));
        Assert.Null(processor.PrepareChunk("```\n```"));
        Assert.Equal([1.0f, 1.0f, 0.0f, 0.0f], SupertonicTextProcessor.BuildTextMask(2, 4));
        Assert.Throws<ArgumentOutOfRangeException>(() => SupertonicTextProcessor.BuildTextMask(-1, 4));
        Assert.Throws<ArgumentOutOfRangeException>(() => SupertonicTextProcessor.BuildTextMask(5, 4));
        Assert.Throws<ArgumentOutOfRangeException>(() => SupertonicTextProcessor.BuildTextMask(0, -1));
    }
}
