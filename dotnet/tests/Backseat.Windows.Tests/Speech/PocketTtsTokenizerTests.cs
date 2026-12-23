using Backseat.Speech.PocketTts;
using Microsoft.ML.Tokenizers;
using Xunit;

namespace Backseat.Windows.Tests.Speech;

public sealed class PocketTtsTokenizerTests
{
    [Fact]
    public void PreparePromptText_cleans_markdown_collapses_whitespace_and_adds_period()
    {
        string prepared = PocketTtsTokenizer.PreparePromptText(
            "**Hello** [world](https://example.com)\n\n  next   line\t here");

        Assert.Equal("Hello world next line here.", prepared);
        Assert.Equal("Ready!", PocketTtsTokenizer.PreparePromptText("ready!"));
        Assert.Equal("What?", PocketTtsTokenizer.PreparePromptText("what?"));
        Assert.Equal("15% increased.", PocketTtsTokenizer.PreparePromptText("15% increased"));
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("!!! ... ---")]
    [InlineData("```\n```")]
    [InlineData("***")]
    [InlineData("|---|---|")]
    [InlineData("<backseat-mem>hidden note</backseat-mem>")]
    public void PreparePromptText_returns_empty_for_empty_or_unspeakable_input(string? input)
    {
        Assert.Equal(string.Empty, PocketTtsTokenizer.PreparePromptText(input));
    }

    [Fact]
    public void PrepareChunks_returns_empty_without_encoding_for_unspeakable_input()
    {
        int encodeCalls = 0;
        var tokenizer = new PocketTtsTokenizer(text =>
        {
            encodeCalls++;
            return [.. Enumerable.Range(1, text.Split(' ', StringSplitOptions.RemoveEmptyEntries).Length)];
        });

        foreach (string? input in new[] { null, "", "   ", "!!! ...", "```\n```", "***" })
        {
            Assert.Empty(tokenizer.PrepareChunks(input));
        }

        Assert.Equal(0, encodeCalls);
        Assert.Equal(50, PocketTtsTokenizer.DefaultMaxTokensPerChunk);
        Assert.Equal(50, tokenizer.MaxTokensPerChunk);
    }

    [Fact]
    public void Encode_uses_sentencepiece_tokenizer_without_bos_or_eos()
    {
        SentencePieceTokenizer sentencePiece = CreateToyTokenizer();
        var tokenizer = new PocketTtsTokenizer(sentencePiece);

        Assert.Equal([4, 5], tokenizer.Encode("Hello world"));
        Assert.Equal([8, 9], tokenizer.Encode("Exalted Orb"));
        Assert.Equal([15, 14, 10, 11, 12], tokenizer.Encode("15% increased attack speed"));
        Assert.Equal([4, 7, 5, 6], tokenizer.Encode("Hello, world."));
        IReadOnlyList<int> unknown = tokenizer.Encode("Hello zzz");
        Assert.Equal(4, unknown[0]);
        Assert.Contains(0, unknown);
        Assert.DoesNotContain(1, tokenizer.Encode("Hello world"));
        Assert.DoesNotContain(2, tokenizer.Encode("Hello world"));
        Assert.Empty(tokenizer.Encode(""));

        IReadOnlyList<PocketTtsTextChunk> chunks = tokenizer.PrepareChunks("Hello world");
        PocketTtsTextChunk chunk = Assert.Single(chunks);
        Assert.Equal("Hello world.", chunk.Text);
        Assert.Equal([4, 5, 6], chunk.TokenIds);
        Assert.Equal(2, chunk.WordCount);
        Assert.Equal(3, chunk.TokenCount);
    }

    [Fact]
    public void Constructor_throws_for_missing_tokenizer_model()
    {
        string missing = Path.Combine(
            Path.GetTempPath(),
            $"pocket-tokenizer-{Guid.NewGuid():N}",
            "tokenizer.model");

        Assert.Throws<FileNotFoundException>(() => new PocketTtsTokenizer(missing));
    }

    [Fact]
    public void PrepareChunks_splits_on_sentence_boundaries()
    {
        var tokenizer = new PocketTtsTokenizer(WordEncoder);

        IReadOnlyList<PocketTtsTextChunk> chunks = tokenizer.PrepareChunks(
            "One two. Three four! Five six?");

        Assert.Equal(3, chunks.Count);
        Assert.Equal(["One two.", "Three four!", "Five six?"], chunks.Select(c => c.Text));
        Assert.All(chunks, chunk => Assert.Equal(2, chunk.TokenCount));
        Assert.All(chunks, chunk => Assert.Equal(2, chunk.WordCount));
    }

    [Fact]
    public void PrepareChunks_keeps_short_single_sentence_intact()
    {
        var tokenizer = new PocketTtsTokenizer(WordEncoder);

        PocketTtsTextChunk chunk = Assert.Single(tokenizer.PrepareChunks("hello there"));

        Assert.Equal("Hello there.", chunk.Text);
        Assert.Equal(2, chunk.TokenCount);
        Assert.Equal(2, chunk.WordCount);
    }

    [Fact]
    public void PrepareChunks_splits_overlong_sentence_on_clause_boundaries()
    {
        var tokenizer = new PocketTtsTokenizer(WordEncoder);
        string clauseA = string.Join(' ', Enumerable.Range(0, 20).Select(i => $"a{i}"));
        string clauseB = string.Join(' ', Enumerable.Range(0, 20).Select(i => $"b{i}"));
        string clauseC = string.Join(' ', Enumerable.Range(0, 20).Select(i => $"c{i}"));
        string input = $"{clauseA}, {clauseB}, {clauseC}.";

        IReadOnlyList<PocketTtsTextChunk> chunks = tokenizer.PrepareChunks(input);

        Assert.Equal(2, chunks.Count);
        Assert.Equal(40, chunks[0].TokenCount);
        Assert.Equal(20, chunks[1].TokenCount);
        Assert.All(chunks, chunk => Assert.True(chunk.TokenCount <= tokenizer.MaxTokensPerChunk));
        Assert.StartsWith("A0 a1", chunks[0].Text, StringComparison.Ordinal);
        Assert.StartsWith("c0 c1", chunks[1].Text, StringComparison.Ordinal);
    }

    [Fact]
    public void PrepareChunks_hard_splits_long_text_without_boundaries()
    {
        var tokenizer = new PocketTtsTokenizer(WordEncoder);
        string input = string.Join(' ', Enumerable.Range(0, 120).Select(i => $"w{i}")) + ".";

        IReadOnlyList<PocketTtsTextChunk> chunks = tokenizer.PrepareChunks(input);

        Assert.Equal(3, chunks.Count);
        Assert.Equal([50, 50, 20], chunks.Select(c => c.TokenCount).ToArray());
        Assert.All(chunks, chunk => Assert.True(chunk.TokenCount <= tokenizer.MaxTokensPerChunk));
        Assert.Equal(120, chunks.Sum(c => c.TokenCount));
    }

    [Fact]
    public void PrepareChunks_hard_splits_token_ids_for_single_overlong_word()
    {
        var tokenizer = new PocketTtsTokenizer(
            text => [.. Enumerable.Range(1, text.Length)]);
        string input = new('a', 120);

        IReadOnlyList<PocketTtsTextChunk> chunks = tokenizer.PrepareChunks(input);

        Assert.Equal(3, chunks.Count);
        Assert.Equal([50, 50, 21], chunks.Select(c => c.TokenCount).ToArray());
        Assert.All(chunks, chunk => Assert.True(chunk.TokenCount <= tokenizer.MaxTokensPerChunk));
        Assert.Equal(121, chunks.Sum(c => c.TokenCount));
        Assert.All(chunks, chunk => Assert.True(chunk.WordCount >= 1));
    }

    [Fact]
    public void PrepareChunks_handles_multiple_long_sentences()
    {
        var tokenizer = new PocketTtsTokenizer(WordEncoder);
        string sentence = string.Join(' ', Enumerable.Range(0, 60).Select(i => $"x{i}"));
        string input = $"{sentence}. {sentence}.";

        IReadOnlyList<PocketTtsTextChunk> chunks = tokenizer.PrepareChunks(input);

        Assert.Equal(4, chunks.Count);
        Assert.All(chunks, chunk => Assert.True(chunk.TokenCount <= tokenizer.MaxTokensPerChunk));
        Assert.Equal([50, 10, 50, 10], chunks.Select(c => c.TokenCount).ToArray());
    }

    private static IReadOnlyList<int> WordEncoder(string text)
    {
        int words = text.Split(' ', StringSplitOptions.RemoveEmptyEntries).Length;
        int[] ids = new int[words];
        for (int index = 0; index < words; index++)
        {
            ids[index] = 10 + index;
        }

        return ids;
    }

    private static SentencePieceTokenizer CreateToyTokenizer()
    {
        (string Piece, float Score)[] vocab =
        [
            ("<unk>", 0f),
            ("<s>", 0f),
            ("</s>", 0f),
            ("<pad>", 0f),
            ("\u2581Hello", -1f),
            ("\u2581world", -1f),
            (".", -1f),
            (",", -1f),
            ("\u2581Exalted", -1f),
            ("\u2581Orb", -1f),
            ("\u2581increased", -1f),
            ("\u2581attack", -1f),
            ("\u2581speed", -1f),
            ("15", -1f),
            ("%", -1f),
            ("\u258115", -1f),
        ];

        return SentencePieceTokenizer.Create(
            vocab,
            unkId: 0,
            addBeginningOfSentence: false,
            addEndOfSentence: false,
            precompiledCharsMap: ReadOnlySpan<byte>.Empty,
            addDummyPrefix: true,
            escapeWhiteSpaces: true,
            treatWhitespaceAsSuffix: false,
            byteFallback: false,
            specialTokens: null);
    }
}
