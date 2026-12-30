using System.Globalization;
using System.Text;

namespace Backseat.Core.Memory;

/// <summary>
/// Converts untrusted user text into safe lowercase FTS5 query tokens. Never
/// feeds raw input or FTS5 operators into a MATCH expression.
/// </summary>
public static class MemoryQuerySanitizer
{
    public const int MaxInputRunes = 512;
    public const int MaxTokens = 12;
    public const int MinInteractiveTokenRunes = 2;

    private static readonly HashSet<string> Stopwords = new(StringComparer.Ordinal)
    {
        "the", "and", "for", "with", "this", "that", "what", "how", "why",
        "when", "where", "should", "could", "would", "can", "does", "item",
        "gear", "ring", "good", "better", "best", "help", "please", "thanks",
        "just", "like", "use", "using", "need", "want", "check", "look",
        "tell", "about", "here", "there", "more", "some", "very", "much",
        "really", "also", "then", "from", "into", "have", "has", "had",
        "are", "was", "were", "been", "will", "not", "but", "you", "your",
        "my", "me", "it", "its", "is", "be", "to", "of", "in", "on", "at",
        "by", "or", "as", "an", "if", "so", "do", "no", "up", "out", "one",
        "get", "got", "make", "now", "still", "any", "all", "new", "old",
        "yes", "okay", "ok", "yeah", "yep", "nope", "sure",
    };

    public static bool IsStopword(string token) => Stopwords.Contains(token);

    /// <summary>
    /// Extracts clean lowercase alphanumeric tokens, deduplicates them in input
    /// order, and caps the result at <see cref="MaxTokens"/>.
    /// </summary>
    public static IReadOnlyList<string> ExtractTokens(
        string? raw,
        bool filterStopwords = false,
        int maxTokens = MaxTokens)
    {
        if (string.IsNullOrWhiteSpace(raw) || maxTokens <= 0)
        {
            return [];
        }

        string capped = Normalization.TakeRunes(raw, MaxInputRunes);
        var tokens = new List<string>();
        var seen = new HashSet<string>(StringComparer.Ordinal);
        var current = new StringBuilder();
        int currentRunes = 0;
        bool allDigits = true;

        void Flush()
        {
            if (current.Length > 0)
            {
                string token = current.ToString();
                bool meaningful = currentRunes >= MinInteractiveTokenRunes || allDigits;
                if (meaningful
                    && (!filterStopwords || !Stopwords.Contains(token))
                    && seen.Add(token))
                {
                    tokens.Add(token);
                }
            }

            current.Clear();
            currentRunes = 0;
            allDigits = true;
        }

        foreach (Rune rune in capped.EnumerateRunes())
        {
            int value = rune.Value;
            UnicodeCategory category = Rune.GetUnicodeCategory(rune);
            if (category is UnicodeCategory.Format or UnicodeCategory.Surrogate)
            {
                // Drop zero-width and surrogate smuggling characters without
                // splitting the surrounding word.
                continue;
            }

            if (category == UnicodeCategory.Control)
            {
                Flush();
                continue;
            }

            if (Rune.IsLetterOrDigit(rune))
            {
                Rune lower = Rune.ToLowerInvariant(rune);
                current.Append(lower.ToString());
                currentRunes++;
                if (!Rune.IsDigit(lower))
                {
                    allDigits = false;
                }

                continue;
            }

            Flush();
            if (tokens.Count >= maxTokens)
            {
                break;
            }
        }

        Flush();
        if (tokens.Count > maxTokens)
        {
            tokens.RemoveRange(maxTokens, tokens.Count - maxTokens);
        }

        return tokens;
    }

    /// <summary>
    /// Extracts tokens for automatic per-turn recall after stopword filtering.
    /// </summary>
    public static IReadOnlyList<string> ExtractRecallTokens(string? raw) =>
        ExtractTokens(raw, filterStopwords: true);

    /// <summary>
    /// Builds a strictly quoted FTS5 MATCH expression from sanitized tokens.
    /// </summary>
    public static string BuildMatchExpression(
        IReadOnlyList<string> tokens,
        bool usePrefix,
        bool useOr)
    {
        if (tokens is null || tokens.Count == 0)
        {
            return "";
        }

        var parts = new List<string>(tokens.Count);
        foreach (string token in tokens)
        {
            if (string.IsNullOrEmpty(token))
            {
                continue;
            }

            string quoted = "\"" + token + "\"";
            if (usePrefix && Normalization.RuneLength(token) >= 3)
            {
                quoted += "*";
            }

            parts.Add(quoted);
        }

        if (parts.Count == 0)
        {
            return "";
        }

        return string.Join(useOr ? " OR " : " AND ", parts);
    }

    internal static string NormalizeForDedup(string? text)
    {
        if (string.IsNullOrEmpty(text))
        {
            return "";
        }

        var builder = new StringBuilder(text.Length);
        bool inToken = false;
        foreach (Rune rune in text.EnumerateRunes())
        {
            UnicodeCategory category = Rune.GetUnicodeCategory(rune);
            if (category is UnicodeCategory.Format or UnicodeCategory.Surrogate)
            {
                continue;
            }

            if (category == UnicodeCategory.Control)
            {
                if (inToken)
                {
                    builder.Append(' ');
                    inToken = false;
                }

                continue;
            }

            if (Rune.IsLetterOrDigit(rune))
            {
                builder.Append(Rune.ToLowerInvariant(rune).ToString());
                inToken = true;
            }
            else if (inToken)
            {
                builder.Append(' ');
                inToken = false;
            }
        }

        return builder.ToString().Trim();
    }
}
