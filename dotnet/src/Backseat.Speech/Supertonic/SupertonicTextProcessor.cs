using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using Backseat.Core.Audio;
using Backseat.Core.Contracts;

namespace Backseat.Speech.Supertonic;

/// <summary>
/// One prepared Supertonic 3 synthesis chunk: the cleaned raw text, the
/// normalized <c>&lt;lang&gt;...&lt;/lang&gt;</c> text, its Unicode-indexer IDs
/// with negative entries clamped to 0, and the flat <c>[1, 1, L]</c> text mask.
/// </summary>
public sealed record SupertonicTextChunk(
    string RawText,
    string ProcessedText,
    string Language,
    long[] TextIds,
    float[] TextMask)
{
    public int Length => TextIds.Length;
}

/// <summary>
/// Supertonic 3 text preprocessing and <c>unicode_indexer.json</c> mapping.
/// Follows the official <c>supertone-oss-archive/supertonic</c>
/// <c>csharp/Helper.cs</c> pipeline: <see cref="SpeechTextCleaner"/> cleanup,
/// abbreviation-aware sentence chunking (300 chars, or 120 for ko/ja), NFKD
/// normalization, emoji stripping, symbol/punctuation normalization,
/// <c>&lt;lang&gt;</c> wrapping, and safe clamping of every negative (<c>-1</c>,
/// 57,215 entries in the real indexer) or out-of-range code-unit index to 0 so
/// ONNX Gather never receives a negative ID.
/// </summary>
public sealed class SupertonicTextProcessor
{
    public const int DefaultIndexerLength = 65_536;
    public const int DefaultMaxChunkLength = 300;
    public const int CjkMaxChunkLength = 120;
    public const string DefaultLanguage = TtsEngineCatalog.DefaultSupertonicLanguage;

    private static readonly Regex ParagraphRegex = new(
        @"\n\s*\n+",
        RegexOptions.Compiled | RegexOptions.CultureInvariant);

    private static readonly Regex SentenceSplitRegex = new(
        @"(?<!Mr\.|Mrs\.|Ms\.|Dr\.|Prof\.|Sr\.|Jr\.|Ph\.D\.|etc\.|e\.g\.|i\.e\.|vs\.|Inc\.|Ltd\.|Co\.|Corp\.|St\.|Ave\.|Blvd\.)(?<!\b[A-Z]\.)(?<=[.!?])\s+",
        RegexOptions.Compiled | RegexOptions.CultureInvariant);

    private static readonly Regex WhitespaceRegex = new(
        @"\s+",
        RegexOptions.Compiled | RegexOptions.CultureInvariant);

    private static readonly Regex SpecialSymbolRegex = new(
        @"[\u2665\u2606\u2661\u00A9\\]",
        RegexOptions.Compiled | RegexOptions.CultureInvariant);

    private static readonly Regex SpaceBeforePunctuationRegex = new(
        @" ([,.!?;:])",
        RegexOptions.Compiled | RegexOptions.CultureInvariant);

    private static readonly Regex SpaceBeforeApostropheRegex = new(
        @" '",
        RegexOptions.Compiled | RegexOptions.CultureInvariant);

    private static readonly Regex TerminalPunctuationRegex = new(
        "[.!?;:,'\"\u201C\u201D\u2018\u2019)\\]}\u2026\u3002\u300D\u300F\u3011\u3009\u300B\u203A\u00BB]$",
        RegexOptions.Compiled | RegexOptions.CultureInvariant);

    private static readonly (string From, string To)[] SymbolReplacements =
    [
        ("\u2010", "-"),
        ("\u2013", "-"),
        ("\u2011", "-"),
        ("\u2014", "-"),
        ("_", " "),
        ("\u201C", "\""),
        ("\u201D", "\""),
        ("\u2018", "'"),
        ("\u2019", "'"),
        ("\u00B4", "'"),
        ("`", "'"),
        ("[", " "),
        ("]", " "),
        ("|", " "),
        ("/", " "),
        ("#", " "),
        ("\u2192", " "),
        ("\u2190", " "),
    ];

    private static readonly (string From, string To)[] ExpressionReplacements =
    [
        ("@", " at "),
        ("e.g.,", "for example, "),
        ("i.e.,", "that is, "),
    ];

    private readonly long[] _indexer;

    public SupertonicTextProcessor(long[] indexer)
    {
        ArgumentNullException.ThrowIfNull(indexer);
        if (indexer.Length == 0)
        {
            throw new ArgumentException("Unicode indexer must not be empty.", nameof(indexer));
        }

        _indexer = (long[])indexer.Clone();
    }

    public int IndexerLength => _indexer.Length;

    /// <summary>Loads the 65,536-entry <c>unicode_indexer.json</c> table from disk.</summary>
    public static SupertonicTextProcessor LoadFromFile(string path)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);
        if (!File.Exists(path))
        {
            throw new FileNotFoundException(
                $"Supertonic unicode_indexer.json was not found at {path}.",
                path);
        }

        return ParseJson(File.ReadAllText(path));
    }

    /// <summary>Parses a JSON array of integers into a unicode indexer.</summary>
    public static SupertonicTextProcessor ParseJson(string json)
    {
        ArgumentNullException.ThrowIfNull(json);
        try
        {
            long[]? indexer = JsonSerializer.Deserialize<long[]>(json);
            if (indexer is null || indexer.Length == 0)
            {
                throw new InvalidDataException(
                    "Supertonic unicode_indexer.json must contain a non-empty integer array.");
            }

            return new SupertonicTextProcessor(indexer);
        }
        catch (JsonException ex)
        {
            throw new InvalidDataException(
                $"Supertonic unicode_indexer.json is malformed: {ex.Message}",
                ex);
        }
    }

    /// <summary>
    /// Maps one UTF-16 code unit through the indexer, clamping negatives and
    /// out-of-range code units to 0 so ONNX Gather never receives <c>-1</c>.
    /// </summary>
    public long MapCodeUnit(int codeUnit)
    {
        if ((uint)codeUnit >= (uint)_indexer.Length)
        {
            return 0L;
        }

        long id = _indexer[codeUnit];
        return id >= 0 ? id : 0L;
    }

    /// <summary>Maps every UTF-16 code unit in <paramref name="text"/> to a safe non-negative ID.</summary>
    public long[] TextToIds(string text)
    {
        ArgumentNullException.ThrowIfNull(text);
        if (text.Length == 0)
        {
            return [];
        }

        long[] ids = new long[text.Length];
        for (int index = 0; index < text.Length; index++)
        {
            ids[index] = MapCodeUnit(text[index]);
        }

        return ids;
    }

    /// <summary>Builds a flat <c>[1, 1, totalLength]</c> mask with ones for valid positions.</summary>
    public static float[] BuildTextMask(int validLength, int totalLength)
    {
        if (totalLength < 0)
        {
            throw new ArgumentOutOfRangeException(nameof(totalLength));
        }

        if (validLength < 0 || validLength > totalLength)
        {
            throw new ArgumentOutOfRangeException(nameof(validLength));
        }

        float[] mask = new float[totalLength];
        for (int index = 0; index < validLength; index++)
        {
            mask[index] = 1.0f;
        }

        return mask;
    }

    /// <summary>The chunk character limit: 120 for ko/ja, otherwise 300.</summary>
    public static int MaxChunkLengthForLanguage(string? language)
    {
        string normalized = TtsEngineCatalog.NormalizeSupertonicLanguage(language);
        return normalized is "ko" or "ja" ? CjkMaxChunkLength : DefaultMaxChunkLength;
    }

    /// <summary>
    /// Normalizes one text chunk (NFKD, emoji strip, symbol and punctuation
    /// normalization, trailing period) and wraps it with <c>&lt;lang&gt;</c> tags.
    /// </summary>
    public string Preprocess(string text, string? language = null)
    {
        string lang = TtsEngineCatalog.NormalizeSupertonicLanguage(language);
        string body = NormalizeForSpeech(text);
        return $"<{lang}>{body}</{lang}>";
    }

    /// <summary>
    /// Normalizes one text chunk without language tags. Mirrors the official
    /// Supertonic <c>Helper.cs</c> <c>PreprocessText</c> body exactly, minus the
    /// tag wrapper.
    /// </summary>
    public static string NormalizeForSpeech(string? text)
    {
        if (string.IsNullOrEmpty(text))
        {
            return ".";
        }

        string working = text.Normalize(NormalizationForm.FormKD);
        working = StripEmojis(working);
        foreach ((string from, string to) in SymbolReplacements)
        {
            working = working.Replace(from, to, StringComparison.Ordinal);
        }

        working = SpecialSymbolRegex.Replace(working, string.Empty);
        foreach ((string from, string to) in ExpressionReplacements)
        {
            working = working.Replace(from, to, StringComparison.Ordinal);
        }

        working = SpaceBeforePunctuationRegex.Replace(working, "$1");
        working = SpaceBeforeApostropheRegex.Replace(working, "'");
        while (working.Contains("\"\"", StringComparison.Ordinal))
        {
            working = working.Replace("\"\"", "\"", StringComparison.Ordinal);
        }

        while (working.Contains("''", StringComparison.Ordinal))
        {
            working = working.Replace("''", "'", StringComparison.Ordinal);
        }

        while (working.Contains("``", StringComparison.Ordinal))
        {
            working = working.Replace("``", "`", StringComparison.Ordinal);
        }

        working = WhitespaceRegex.Replace(working, " ").Trim();
        if (!TerminalPunctuationRegex.IsMatch(working))
        {
            working += ".";
        }

        return working;
    }

    /// <summary>
    /// Strips emoji code points, including UTF-16 surrogate pairs, flag
    /// sequences, variation selectors, and zero-width joiners.
    /// </summary>
    public static string StripEmojis(string? text)
    {
        if (string.IsNullOrEmpty(text))
        {
            return string.Empty;
        }

        var builder = new StringBuilder(text.Length);
        for (int index = 0; index < text.Length; index++)
        {
            int codePoint;
            if (char.IsHighSurrogate(text[index])
                && index + 1 < text.Length
                && char.IsLowSurrogate(text[index + 1]))
            {
                codePoint = char.ConvertToUtf32(text[index], text[index + 1]);
                index++;
            }
            else
            {
                codePoint = text[index];
            }

            if (!IsEmojiCodePoint(codePoint))
            {
                if (codePoint > 0xFFFF)
                {
                    builder.Append(char.ConvertFromUtf32(codePoint));
                }
                else
                {
                    builder.Append((char)codePoint);
                }
            }
        }

        return builder.ToString();
    }

    /// <summary>
    /// Splits cleaned text into paragraphs and sentences, skipping abbreviations
    /// and initials, then greedily packs sentences into chunks of at most
    /// <paramref name="maxLen"/> characters. Any sentence longer than
    /// <paramref name="maxLen"/> is hard-split on whitespace (and finally at
    /// character boundaries) so chunk latency stays tightly bounded.
    /// </summary>
    public static IReadOnlyList<string> ChunkText(string? text, int maxLen = DefaultMaxChunkLength)
    {
        if (string.IsNullOrWhiteSpace(text))
        {
            return [];
        }

        if (maxLen <= 0)
        {
            throw new ArgumentOutOfRangeException(nameof(maxLen));
        }

        var chunks = new List<string>();
        string[] paragraphs = ParagraphRegex.Split(text.Trim());
        foreach (string paragraph in paragraphs)
        {
            string trimmedParagraph = paragraph.Trim();
            if (trimmedParagraph.Length == 0)
            {
                continue;
            }

            string[] sentences = SentenceSplitRegex.Split(trimmedParagraph);
            string current = string.Empty;
            foreach (string rawSentence in sentences)
            {
                string sentence = rawSentence.Trim();
                if (sentence.Length == 0)
                {
                    continue;
                }

                foreach (string piece in SplitOversized(sentence, maxLen))
                {
                    if (current.Length == 0)
                    {
                        current = piece;
                    }
                    else if (current.Length + 1 + piece.Length <= maxLen)
                    {
                        current = current + " " + piece;
                    }
                    else
                    {
                        chunks.Add(current);
                        current = piece;
                    }
                }
            }

            if (current.Length > 0)
            {
                chunks.Add(current);
            }
        }

        return chunks;
    }

    /// <summary>
    /// Cleans speech text, chunks it with the language-aware limit, and returns
    /// prepared chunks ready for the 4-graph ONNX pipeline. Returns an empty
    /// list when the cleaned text is not speakable.
    /// </summary>
    public IReadOnlyList<SupertonicTextChunk> PrepareChunks(string? text, string? language = null)
    {
        string cleaned = SpeechTextCleaner.CleanForSpeech(text);
        return PrepareChunksFromCleaned(cleaned, language);
    }

    /// <summary>
    /// Chunks and encodes text that has already passed through
    /// <see cref="SpeechTextCleaner.CleanForSpeech"/>.
    /// </summary>
    public IReadOnlyList<SupertonicTextChunk> PrepareChunksFromCleaned(
        string? cleanedText,
        string? language = null)
    {
        string cleaned = cleanedText ?? string.Empty;
        if (!SpeechTextCleaner.IsSpeakable(cleaned))
        {
            return [];
        }

        string lang = TtsEngineCatalog.NormalizeSupertonicLanguage(language);
        int maxLen = MaxChunkLengthForLanguage(lang);
        IReadOnlyList<string> rawChunks = ChunkText(cleaned, maxLen);
        var result = new List<SupertonicTextChunk>(rawChunks.Count);
        foreach (string rawChunk in rawChunks)
        {
            SupertonicTextChunk? prepared = PrepareNormalizedChunk(rawChunk, lang);
            if (prepared is not null)
            {
                result.Add(prepared);
            }
        }

        return result;
    }

    /// <summary>
    /// Prepares one already-extracted chunk without re-chunking it. Returns
    /// null when the chunk is not speakable.
    /// </summary>
    public SupertonicTextChunk? PrepareChunk(string? text, string? language = null)
    {
        string cleaned = SpeechTextCleaner.CleanForSpeech(text);
        if (!SpeechTextCleaner.IsSpeakable(cleaned))
        {
            return null;
        }

        string lang = TtsEngineCatalog.NormalizeSupertonicLanguage(language);
        return PrepareNormalizedChunk(cleaned, lang);
    }

    private SupertonicTextChunk? PrepareNormalizedChunk(string rawText, string language)
    {
        string processed = Preprocess(rawText, language);
        long[] ids = TextToIds(processed);
        if (ids.Length == 0)
        {
            return null;
        }

        float[] mask = new float[ids.Length];
        Array.Fill(mask, 1.0f);
        return new SupertonicTextChunk(rawText, processed, language, ids, mask);
    }

    private static IEnumerable<string> SplitOversized(string sentence, int maxLen)
    {
        if (sentence.Length <= maxLen)
        {
            yield return sentence;
            yield break;
        }

        string[] words = WhitespaceRegex.Split(sentence);
        var builder = new StringBuilder();
        foreach (string word in words)
        {
            if (word.Length == 0)
            {
                continue;
            }

            if (word.Length > maxLen)
            {
                if (builder.Length > 0)
                {
                    yield return builder.ToString();
                    builder.Clear();
                }

                for (int offset = 0; offset < word.Length; offset += maxLen)
                {
                    int length = Math.Min(maxLen, word.Length - offset);
                    yield return word.Substring(offset, length);
                }

                continue;
            }

            if (builder.Length == 0)
            {
                builder.Append(word);
            }
            else if (builder.Length + 1 + word.Length <= maxLen)
            {
                builder.Append(' ').Append(word);
            }
            else
            {
                yield return builder.ToString();
                builder.Clear().Append(word);
            }
        }

        if (builder.Length > 0)
        {
            yield return builder.ToString();
        }
    }

    private static bool IsEmojiCodePoint(int codePoint) =>
        (codePoint >= 0x1F600 && codePoint <= 0x1F64F)
        || (codePoint >= 0x1F300 && codePoint <= 0x1F5FF)
        || (codePoint >= 0x1F680 && codePoint <= 0x1F6FF)
        || (codePoint >= 0x1F700 && codePoint <= 0x1F77F)
        || (codePoint >= 0x1F780 && codePoint <= 0x1F7FF)
        || (codePoint >= 0x1F800 && codePoint <= 0x1F8FF)
        || (codePoint >= 0x1F900 && codePoint <= 0x1F9FF)
        || (codePoint >= 0x1FA00 && codePoint <= 0x1FA6F)
        || (codePoint >= 0x1FA70 && codePoint <= 0x1FAFF)
        || (codePoint >= 0x2600 && codePoint <= 0x26FF)
        || (codePoint >= 0x2700 && codePoint <= 0x27BF)
        || (codePoint >= 0x1F1E6 && codePoint <= 0x1F1FF)
        || codePoint is 0xFE0E or 0xFE0F or 0x200D;
}
