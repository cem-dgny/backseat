using System.Text;
using Backseat.Core.Audio;
using Microsoft.ML.Tokenizers;

namespace Backseat.Speech.PocketTts;

/// <summary>
/// One cleaned, prompt-prepared Pocket TTS text chunk bounded to
/// <see cref="PocketTtsTokenizer.DefaultMaxTokensPerChunk"/> SentencePiece
/// tokens.
/// </summary>
public sealed record PocketTtsTextChunk(
    string Text,
    IReadOnlyList<int> TokenIds,
    int WordCount)
{
    public int TokenCount => TokenIds.Count;
}

/// <summary>
/// Pure .NET Pocket TTS tokenizer built on <see cref="SentencePieceTokenizer"/>.
/// Integrates <see cref="SpeechTextCleaner"/>, prepares prompts the same way as
/// the reference pipeline, and splits long input on sentence boundaries, then
/// clause boundaries, then by hard token limit so the 1,000-position KV cache
/// never overflows.
/// </summary>
public sealed class PocketTtsTokenizer
{
    public const int DefaultMaxTokensPerChunk = 50;
    public const int VoicePromptBudget = 126;
    public const int MaxAudioFrames = 375;

    private static readonly char[] SentenceBoundaries = ['.', '!', '?'];
    private static readonly char[] ClauseBoundaries = [',', ';', ':'];

    private readonly Func<string, IReadOnlyList<int>> _encode;

    public PocketTtsTokenizer(string tokenizerModelPath, int maxTokensPerChunk = DefaultMaxTokensPerChunk)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(tokenizerModelPath);
        ValidateMaxTokens(maxTokensPerChunk);
        if (!File.Exists(tokenizerModelPath))
        {
            throw new FileNotFoundException(
                "Pocket TTS tokenizer model was not found.",
                tokenizerModelPath);
        }

        SentencePieceTokenizer tokenizer;
        using (FileStream stream = File.OpenRead(tokenizerModelPath))
        {
            tokenizer = SentencePieceTokenizer.Create(
                stream,
                addBeginningOfSentence: false,
                addEndOfSentence: false,
                specialTokens: null);
        }

        MaxTokensPerChunk = maxTokensPerChunk;
        _encode = text => tokenizer.EncodeToIds(
            text,
            addBeginningOfSentence: false,
            addEndOfSentence: false,
            considerPreTokenization: true,
            considerNormalization: true);
    }

    internal PocketTtsTokenizer(
        SentencePieceTokenizer tokenizer,
        int maxTokensPerChunk = DefaultMaxTokensPerChunk)
    {
        ArgumentNullException.ThrowIfNull(tokenizer);
        ValidateMaxTokens(maxTokensPerChunk);
        MaxTokensPerChunk = maxTokensPerChunk;
        _encode = text => tokenizer.EncodeToIds(
            text,
            addBeginningOfSentence: false,
            addEndOfSentence: false,
            considerPreTokenization: true,
            considerNormalization: true);
    }

    internal PocketTtsTokenizer(
        Func<string, IReadOnlyList<int>> encoder,
        int maxTokensPerChunk = DefaultMaxTokensPerChunk)
    {
        ArgumentNullException.ThrowIfNull(encoder);
        ValidateMaxTokens(maxTokensPerChunk);
        MaxTokensPerChunk = maxTokensPerChunk;
        _encode = encoder;
    }

    public int MaxTokensPerChunk { get; }

    /// <summary>Encodes prepared text to SentencePiece token IDs without BOS/EOS.</summary>
    public IReadOnlyList<int> Encode(string text)
    {
        if (string.IsNullOrEmpty(text))
        {
            return [];
        }

        return _encode(text);
    }

    /// <summary>
    /// Cleans speech text, normalizes whitespace, upper-cases the first
    /// character, appends a terminal period when missing, and returns an empty
    /// string when the input is not speakable.
    /// </summary>
    public static string PreparePromptText(string? text)
    {
        if (string.IsNullOrWhiteSpace(text))
        {
            return string.Empty;
        }

        string cleaned = SpeechTextCleaner.CleanForSpeech(text);
        if (cleaned.Length == 0)
        {
            return string.Empty;
        }

        var builder = new StringBuilder(cleaned.Length);
        bool lastWasWhitespace = true;
        foreach (char ch in cleaned)
        {
            if (char.IsWhiteSpace(ch))
            {
                if (!lastWasWhitespace)
                {
                    builder.Append(' ');
                    lastWasWhitespace = true;
                }

                continue;
            }

            builder.Append(ch);
            lastWasWhitespace = false;
        }

        string normalized = builder.ToString().Trim();
        if (!SpeechTextCleaner.IsSpeakable(normalized))
        {
            return string.Empty;
        }

        normalized = char.ToUpperInvariant(normalized[0]) + normalized[1..];
        if (char.IsLetterOrDigit(normalized[^1]))
        {
            normalized += ".";
        }

        return normalized;
    }

    /// <summary>
    /// Cleans and splits text into chunks of at most
    /// <see cref="MaxTokensPerChunk"/> tokens. Returns an empty list for empty
    /// or non-speakable input.
    /// </summary>
    public IReadOnlyList<PocketTtsTextChunk> PrepareChunks(string? text)
    {
        string prepared = PreparePromptText(text);
        if (prepared.Length == 0)
        {
            return [];
        }

        var chunks = new List<PocketTtsTextChunk>();
        foreach (string sentenceSegment in SplitSegments(prepared, SentenceBoundaries))
        {
            string sentence = sentenceSegment.Trim();
            if (sentence.Length == 0)
            {
                continue;
            }

            IReadOnlyList<int> sentenceIds = Encode(sentence);
            if (sentenceIds.Count <= MaxTokensPerChunk)
            {
                AddChunk(chunks, sentence, sentenceIds);
                continue;
            }

            AddSentenceOverflowChunks(chunks, sentence);
        }

        return chunks;
    }

    private void AddSentenceOverflowChunks(List<PocketTtsTextChunk> chunks, string sentence)
    {
        List<string> clauses = SplitSegments(sentence, ClauseBoundaries);
        if (clauses.Count <= 1)
        {
            AddWordSplitChunks(chunks, sentence);
            return;
        }

        var pending = new List<(string Text, int Tokens)>();
        int pendingTokens = 0;
        foreach (string rawClause in clauses)
        {
            string clause = rawClause.Trim();
            if (clause.Length == 0)
            {
                continue;
            }

            IReadOnlyList<int> clauseIds = Encode(clause);
            if (clauseIds.Count > MaxTokensPerChunk)
            {
                FlushClauseGroup(chunks, pending);
                pendingTokens = 0;
                AddWordSplitChunks(chunks, clause);
                continue;
            }

            if (pending.Count > 0 && pendingTokens + clauseIds.Count > MaxTokensPerChunk)
            {
                FlushClauseGroup(chunks, pending);
                pendingTokens = 0;
            }

            pending.Add((clause, clauseIds.Count));
            pendingTokens += clauseIds.Count;
        }

        FlushClauseGroup(chunks, pending);
    }

    private void FlushClauseGroup(List<PocketTtsTextChunk> chunks, List<(string Text, int Tokens)> clauses)
    {
        if (clauses.Count == 0)
        {
            return;
        }

        string joined = string.Join(' ', clauses.Select(static item => item.Text));
        clauses.Clear();
        IReadOnlyList<int> ids = Encode(joined);
        if (ids.Count <= MaxTokensPerChunk)
        {
            AddChunk(chunks, joined, ids);
            return;
        }

        AddWordSplitChunks(chunks, joined);
    }

    private void AddWordSplitChunks(List<PocketTtsTextChunk> chunks, string text)
    {
        IReadOnlyList<int> fullIds = Encode(text);
        if (fullIds.Count <= MaxTokensPerChunk)
        {
            AddChunk(chunks, text, fullIds);
            return;
        }

        string[] words = text.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        if (words.Length <= 1)
        {
            AddTokenSplitChunks(chunks, text, fullIds);
            return;
        }

        var group = new List<string>();
        int groupTokens = 0;
        foreach (string word in words)
        {
            IReadOnlyList<int> wordIds = Encode(word);
            if (wordIds.Count > MaxTokensPerChunk)
            {
                FlushWordGroup(chunks, group);
                groupTokens = 0;
                AddTokenSplitChunks(chunks, word, wordIds);
                continue;
            }

            if (group.Count > 0 && groupTokens + wordIds.Count > MaxTokensPerChunk)
            {
                FlushWordGroup(chunks, group);
                groupTokens = 0;
            }

            group.Add(word);
            groupTokens += wordIds.Count;
        }

        FlushWordGroup(chunks, group);
    }

    private void FlushWordGroup(List<PocketTtsTextChunk> chunks, List<string> words)
    {
        if (words.Count == 0)
        {
            return;
        }

        string joined = string.Join(' ', words);
        words.Clear();
        IReadOnlyList<int> ids = Encode(joined);
        if (ids.Count <= MaxTokensPerChunk)
        {
            AddChunk(chunks, joined, ids);
            return;
        }

        AddTokenSplitChunks(chunks, joined, ids);
    }

    private void AddTokenSplitChunks(
        List<PocketTtsTextChunk> chunks,
        string text,
        IReadOnlyList<int> ids)
    {
        if (ids.Count <= MaxTokensPerChunk)
        {
            AddChunk(chunks, text, ids);
            return;
        }

        int total = ids.Count;
        for (int offset = 0; offset < total; offset += MaxTokensPerChunk)
        {
            int count = Math.Min(MaxTokensPerChunk, total - offset);
            int[] slice = new int[count];
            for (int index = 0; index < count; index++)
            {
                slice[index] = ids[offset + index];
            }

            int charStart = (int)((long)text.Length * offset / total);
            int charEnd = (int)((long)text.Length * (offset + count) / total);
            if (charEnd <= charStart)
            {
                charEnd = Math.Min(text.Length, charStart + 1);
            }

            string piece = text[charStart..charEnd].Trim();
            if (piece.Length == 0)
            {
                piece = text;
            }

            AddChunk(chunks, piece, slice);
        }
    }

    private static void AddChunk(
        List<PocketTtsTextChunk> chunks,
        string text,
        IReadOnlyList<int> ids)
    {
        if (ids.Count == 0)
        {
            return;
        }

        int wordCount = CountWords(text);
        if (wordCount == 0)
        {
            wordCount = 1;
        }

        chunks.Add(new PocketTtsTextChunk(text, ids.ToArray(), wordCount));
    }

    private static List<string> SplitSegments(string text, char[] boundaries)
    {
        var segments = new List<string>();
        int start = 0;
        for (int index = 0; index < text.Length; index++)
        {
            if (Array.IndexOf(boundaries, text[index]) < 0)
            {
                continue;
            }

            int end = index + 1;
            while (end < text.Length && Array.IndexOf(boundaries, text[end]) >= 0)
            {
                end++;
            }

            while (end < text.Length && text[end] is '"' or '\'' or ')' or ']')
            {
                end++;
            }

            if (end >= text.Length || char.IsWhiteSpace(text[end]))
            {
                string segment = text[start..end].Trim();
                if (segment.Length > 0)
                {
                    segments.Add(segment);
                }

                start = end;
                index = end - 1;
            }
        }

        if (start < text.Length)
        {
            string tail = text[start..].Trim();
            if (tail.Length > 0)
            {
                segments.Add(tail);
            }
        }

        return segments;
    }

    private static int CountWords(string text)
    {
        int count = 0;
        bool inWord = false;
        foreach (char ch in text)
        {
            if (char.IsWhiteSpace(ch))
            {
                inWord = false;
            }
            else if (!inWord)
            {
                inWord = true;
                count++;
            }
        }

        return count;
    }

    private static void ValidateMaxTokens(int maxTokensPerChunk)
    {
        if (maxTokensPerChunk < 1)
        {
            throw new ArgumentOutOfRangeException(
                nameof(maxTokensPerChunk),
                maxTokensPerChunk,
                "Pocket TTS chunk token limit must be at least 1.");
        }
    }
}
