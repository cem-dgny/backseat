using System.Text;

namespace Backseat.Core.Knowledge;

/// <summary>
/// Rejects wiki search hits whose title does not plausibly match the extracted
/// query (for example Scroll of Wisdom resolving to the NPC Dannig).
/// </summary>
internal static class Poe2WikiTitleMatch
{
    private static readonly HashSet<string> StopWords = new(StringComparer.Ordinal)
    {
        "the",
        "a",
        "an",
        "of",
        "and",
        "to",
        "in",
        "on",
        "for",
    };

    public static bool IsRelevant(string? query, string? title)
    {
        string normalizedQuery = Normalize(query);
        string normalizedTitle = Normalize(title);
        if (normalizedQuery.Length == 0 || normalizedTitle.Length == 0)
        {
            return false;
        }

        if (string.Equals(normalizedQuery, normalizedTitle, StringComparison.Ordinal))
        {
            return true;
        }

        if (IsWordPrefix(normalizedQuery, normalizedTitle)
            || IsWordPrefix(normalizedTitle, normalizedQuery))
        {
            return true;
        }

        if (ContainsAllTokens(normalizedTitle, normalizedQuery))
        {
            return true;
        }

        int maxLength = Math.Max(normalizedQuery.Length, normalizedTitle.Length);
        int allowedDistance = maxLength >= 12 ? 2 : maxLength >= 5 ? 1 : 0;
        return allowedDistance > 0
            && LevenshteinWithin(normalizedQuery, normalizedTitle, allowedDistance);
    }

    private static string Normalize(string? value)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            return string.Empty;
        }

        var builder = new StringBuilder(value.Length);
        bool pendingSpace = false;
        foreach (char c in value.Trim().ToLowerInvariant())
        {
            if (char.IsLetterOrDigit(c))
            {
                if (pendingSpace && builder.Length > 0)
                {
                    builder.Append(' ');
                }

                pendingSpace = false;
                builder.Append(c);
            }
            else
            {
                pendingSpace = builder.Length > 0;
            }
        }

        return builder.ToString();
    }

    private static bool IsWordPrefix(string prefix, string value)
        => value.Length > prefix.Length
            && value.StartsWith(prefix, StringComparison.Ordinal)
            && value[prefix.Length] == ' ';

    private static bool ContainsAllTokens(string title, string query)
    {
        string[] queryTokens = SignificantTokens(query);
        if (queryTokens.Length == 0)
        {
            return false;
        }

        string[] titleTokens = SignificantTokens(title);
        foreach (string token in queryTokens)
        {
            if (Array.IndexOf(titleTokens, token) < 0)
            {
                return false;
            }
        }

        return true;
    }

    private static string[] SignificantTokens(string value)
        => [.. value.Split(' ', StringSplitOptions.RemoveEmptyEntries)
            .Where(static token => !StopWords.Contains(token))];

    private static bool LevenshteinWithin(string left, string right, int maxDistance)
    {
        if (Math.Abs(left.Length - right.Length) > maxDistance)
        {
            return false;
        }

        int[] previous = new int[right.Length + 1];
        int[] current = new int[right.Length + 1];
        for (int column = 0; column <= right.Length; column++)
        {
            previous[column] = column;
        }

        for (int row = 1; row <= left.Length; row++)
        {
            current[0] = row;
            int rowMin = current[0];
            for (int column = 1; column <= right.Length; column++)
            {
                int cost = left[row - 1] == right[column - 1] ? 0 : 1;
                int value = Math.Min(
                    Math.Min(current[column - 1] + 1, previous[column] + 1),
                    previous[column - 1] + cost);
                current[column] = value;
                if (value < rowMin)
                {
                    rowMin = value;
                }
            }

            if (rowMin > maxDistance)
            {
                return false;
            }

            (previous, current) = (current, previous);
        }

        return previous[right.Length] <= maxDistance;
    }
}
