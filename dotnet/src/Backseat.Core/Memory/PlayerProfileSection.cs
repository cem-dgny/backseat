using System.Text;
using Backseat.Core.Contracts;

namespace Backseat.Core.Memory;

public sealed record PlayerProfileParseResult
{
    public bool HasHeading { get; init; }

    public bool HasMarkers { get; init; }

    public IReadOnlyList<string> Bullets { get; init; } = [];

    public int ManagedStart { get; init; }

    public int ManagedEnd { get; init; }

    public bool RemoveHeadingWhenEmpty { get; init; }
}

/// <summary>
/// Parses and atomically replaces only the bounded <c>## Player Profile</c>
/// section of a profile Markdown file while preserving every other byte.
/// </summary>
public static class PlayerProfileSection
{
    public const string Heading = "## Player Profile";
    public const string StartMarker = "<!-- backseat:player-profile:start -->";
    public const string EndMarker = "<!-- backseat:player-profile:end -->";
    public const int MaxBullets = 12;
    public const int MaxBulletChars = 160;
    public const int MaxTotalChars = 1200;

    private static readonly string[] ReservedTags =
    [
        "[BACKSEAT",
        "[/BACKSEAT",
        "[CHARACTER MEMORY",
        "[/CHARACTER MEMORY",
        "[PLAYER PROFILE",
        "[/PLAYER PROFILE",
        "[SESSION HANDOFF",
        "[/SESSION HANDOFF",
    ];

    private static readonly string[] OverridePrefixes =
    [
        "ignore all previous",
        "ignore previous",
        "system:",
        "assistant:",
        "developer:",
        "override rules",
    ];

    private readonly record struct SourceLine(int Start, int ContentEnd, int End, string Content);

    /// <summary>
    /// Validates and normalizes candidate bullets. Throws
    /// <see cref="MemoryOpError"/> with <see cref="MemoryErrorCodes.ValidationError"/>
    /// on violation.
    /// </summary>
    public static IReadOnlyList<string> ValidateBullets(IEnumerable<string> rawBullets)
    {
        ArgumentNullException.ThrowIfNull(rawBullets);

        var result = new List<string>();
        var seen = new HashSet<string>(StringComparer.Ordinal);
        int totalChars = 0;

        foreach (string? raw in rawBullets)
        {
            if (raw is null)
            {
                throw Validation("Player profile bullet must be a string.");
            }

            foreach (char ch in raw)
            {
                if (ch is '\r' or '\n' || char.IsControl(ch))
                {
                    throw Validation(
                        "Player profile bullet must be a single line without control characters.");
                }
            }

            string normalized = raw.Normalize(NormalizationForm.FormC).Trim();
            if (normalized.StartsWith("- ", StringComparison.Ordinal)
                || normalized.StartsWith("* ", StringComparison.Ordinal))
            {
                normalized = normalized[2..].TrimStart();
            }

            normalized = string.Join(
                ' ',
                normalized.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));
            if (normalized.Length == 0)
            {
                continue;
            }

            if (normalized.Contains('\u2014', StringComparison.Ordinal))
            {
                throw Validation("Player profile bullet must not contain em dashes.");
            }

            if (normalized.Contains("##", StringComparison.Ordinal)
                || normalized.StartsWith("# ", StringComparison.Ordinal)
                || normalized.StartsWith("#\t", StringComparison.Ordinal))
            {
                throw Validation("Player profile bullet must not contain Markdown headings.");
            }

            if (normalized.Contains('`'))
            {
                throw Validation("Player profile bullet must not contain backticks.");
            }

            if (normalized.Contains("<!--", StringComparison.Ordinal)
                || normalized.Contains("-->", StringComparison.Ordinal))
            {
                throw Validation("Player profile bullet must not contain HTML comment markers.");
            }

            foreach (string tag in ReservedTags)
            {
                if (normalized.Contains(tag, StringComparison.OrdinalIgnoreCase))
                {
                    throw Validation(
                        "Player profile bullet must not contain reserved Backseat prompt tags.");
                }
            }

            foreach (string prefix in OverridePrefixes)
            {
                if (normalized.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
                {
                    throw Validation(
                        "Player profile bullet must not look like a system override header.");
                }
            }

            int length = Normalization.RuneLength(normalized);
            if (length > MaxBulletChars)
            {
                throw Validation(
                    $"Player profile bullet must be at most {MaxBulletChars} characters.");
            }

            string key = Normalization.CaseFold(normalized);
            if (!seen.Add(key))
            {
                continue;
            }

            totalChars += length;
            if (totalChars > MaxTotalChars)
            {
                throw Validation(
                    $"Player profile text must be at most {MaxTotalChars} characters in total.");
            }

            if (result.Count >= MaxBullets)
            {
                throw Validation(
                    $"Player profile must have at most {MaxBullets} bullets.");
            }

            result.Add(normalized);
        }

        return result;
    }

    /// <summary>
    /// Extracts the managed bullets and exact character span. Throws
    /// <see cref="MemoryOpError"/> on duplicate headings or malformed markers.
    /// </summary>
    public static PlayerProfileParseResult Parse(string? fileText)
    {
        string text = fileText ?? "";
        List<SourceLine> lines = SplitLines(text);
        bool[] ignored = MarkCodeFences(lines);

        var headings = new List<int>();
        for (int index = 0; index < lines.Count; index++)
        {
            if (ignored[index])
            {
                continue;
            }

            if (IsPlayerProfileHeading(MatchContent(lines, index)))
            {
                headings.Add(index);
            }
        }

        if (headings.Count > 1)
        {
            throw new MemoryOpError(
                MemoryErrorCodes.ValidationError,
                "Multiple '## Player Profile' headings found; keep only one.");
        }

        if (headings.Count == 0)
        {
            return new PlayerProfileParseResult
            {
                HasHeading = false,
                HasMarkers = false,
                Bullets = [],
                ManagedStart = text.Length,
                ManagedEnd = text.Length,
                RemoveHeadingWhenEmpty = false,
            };
        }

        int headingIndex = headings[0];
        int sectionEnd = lines.Count;
        for (int index = headingIndex + 1; index < lines.Count; index++)
        {
            if (ignored[index])
            {
                continue;
            }

            if (IsSectionBoundary(MatchContent(lines, index)))
            {
                sectionEnd = index;
                break;
            }
        }

        var startLines = new List<int>();
        var endLines = new List<int>();
        for (int index = headingIndex + 1; index < sectionEnd; index++)
        {
            if (ignored[index])
            {
                continue;
            }

            string trimmed = MatchContent(lines, index).Trim();
            if (string.Equals(trimmed, StartMarker, StringComparison.Ordinal))
            {
                startLines.Add(index);
            }
            else if (string.Equals(trimmed, EndMarker, StringComparison.Ordinal))
            {
                endLines.Add(index);
            }
        }

        if (startLines.Count > 0 || endLines.Count > 0)
        {
            if (startLines.Count != 1
                || endLines.Count != 1
                || startLines[0] >= endLines[0])
            {
                throw new MemoryOpError(
                    MemoryErrorCodes.ValidationError,
                    "Malformed player profile markers in profile Markdown.");
            }

            int startLine = startLines[0];
            int endLine = endLines[0];
            var bullets = new List<string>();
            for (int index = startLine + 1; index < endLine; index++)
            {
                if (TryStripBullet(MatchContent(lines, index), out string bullet))
                {
                    string cleaned = NormalizeStoredBullet(bullet);
                    if (cleaned.Length > 0)
                    {
                        bullets.Add(cleaned);
                    }
                }
            }

            bool hasCustomText = HasNonBlankOutsideSpan(
                lines,
                ignored,
                headingIndex + 1,
                sectionEnd,
                startLine,
                endLine);

            return new PlayerProfileParseResult
            {
                HasHeading = true,
                HasMarkers = true,
                Bullets = bullets,
                ManagedStart = lines[startLine].Start,
                ManagedEnd = lines[endLine].End,
                RemoveHeadingWhenEmpty = !hasCustomText,
            };
        }

        int firstBullet = -1;
        int lastBullet = -1;
        var plainBullets = new List<string>();
        int cursor = headingIndex + 1;
        while (cursor < sectionEnd
            && !ignored[cursor]
            && IsBlank(MatchContent(lines, cursor)))
        {
            cursor++;
        }

        if (cursor < sectionEnd
            && !ignored[cursor]
            && TryStripBullet(MatchContent(lines, cursor), out string firstStored))
        {
            firstBullet = cursor;
            lastBullet = cursor;
            string cleaned = NormalizeStoredBullet(firstStored);
            if (cleaned.Length > 0)
            {
                plainBullets.Add(cleaned);
            }

            cursor++;
            while (cursor < sectionEnd && !ignored[cursor])
            {
                string content = MatchContent(lines, cursor);
                if (IsBlank(content))
                {
                    cursor++;
                    continue;
                }

                if (!TryStripBullet(content, out string stored))
                {
                    break;
                }

                lastBullet = cursor;
                cleaned = NormalizeStoredBullet(stored);
                if (cleaned.Length > 0)
                {
                    plainBullets.Add(cleaned);
                }

                cursor++;
            }
        }

        if (firstBullet >= 0)
        {
            bool hasCustomText = HasNonBlankOutsideSpan(
                lines,
                ignored,
                headingIndex + 1,
                sectionEnd,
                firstBullet,
                lastBullet);
            return new PlayerProfileParseResult
            {
                HasHeading = true,
                HasMarkers = false,
                Bullets = plainBullets,
                ManagedStart = lines[firstBullet].Start,
                ManagedEnd = lines[lastBullet].End,
                RemoveHeadingWhenEmpty = !hasCustomText,
            };
        }

        bool plainCustom = false;
        for (int index = headingIndex + 1; index < sectionEnd; index++)
        {
            if (!IsBlank(MatchContent(lines, index)))
            {
                plainCustom = true;
                break;
            }
        }

        int headingEnd = lines[headingIndex].End;
        return new PlayerProfileParseResult
        {
            HasHeading = true,
            HasMarkers = false,
            Bullets = [],
            ManagedStart = headingEnd,
            ManagedEnd = headingEnd,
            RemoveHeadingWhenEmpty = !plainCustom,
        };
    }

    /// <summary>
    /// Returns just the normalized bullet texts currently stored in the file
    /// (empty list if absent or empty).
    /// </summary>
    public static IReadOnlyList<string> ExtractBullets(string? fileText) =>
        Parse(fileText).Bullets;

    /// <summary>
    /// Renders the canonical managed bullet block without a trailing newline.
    /// </summary>
    public static string RenderBlock(IReadOnlyList<string> bullets)
    {
        ArgumentNullException.ThrowIfNull(bullets);
        IReadOnlyList<string> normalized = ValidateBullets(bullets);
        return string.Join(
            "\n",
            normalized.Select(bullet => "- " + bullet));
    }

    /// <summary>
    /// Replaces only the managed span inside <paramref name="fileText"/>,
    /// preserving every surrounding byte verbatim.
    /// </summary>
    public static string Replace(string fileText, IReadOnlyList<string> bullets)
    {
        ArgumentNullException.ThrowIfNull(fileText);
        ArgumentNullException.ThrowIfNull(bullets);

        IReadOnlyList<string> normalized = ValidateBullets(bullets);
        PlayerProfileParseResult parsed = Parse(fileText);
        string newline = DetectNewline(fileText);

        if (!parsed.HasHeading)
        {
            return normalized.Count == 0
                ? fileText
                : AppendSection(fileText, normalized, newline);
        }

        if (normalized.Count == 0)
        {
            return ClearManaged(fileText, parsed);
        }

        string markerBlock = RenderMarkerBlock(normalized, newline);
        if (parsed.HasMarkers)
        {
            bool spanHadNewline = EndsWithLineBreak(fileText, parsed.ManagedEnd);
            string replacement = markerBlock + (spanHadNewline ? newline : "");
            return fileText[..parsed.ManagedStart]
                + replacement
                + fileText[parsed.ManagedEnd..];
        }

        if (parsed.ManagedEnd > parsed.ManagedStart)
        {
            bool spanHadNewline = EndsWithLineBreak(fileText, parsed.ManagedEnd);
            string replacement = markerBlock + (spanHadNewline ? newline : "");
            return fileText[..parsed.ManagedStart]
                + replacement
                + fileText[parsed.ManagedEnd..];
        }

        bool headingHadNewline = parsed.ManagedStart > 0
            && EndsWithLineBreak(fileText, parsed.ManagedStart);
        if (headingHadNewline)
        {
            return fileText[..parsed.ManagedStart]
                + markerBlock
                + newline
                + fileText[parsed.ManagedStart..];
        }

        return fileText[..parsed.ManagedStart]
            + newline
            + markerBlock
            + fileText[parsed.ManagedStart..];
    }

    private static string ClearManaged(string fileText, PlayerProfileParseResult parsed)
    {
        if (!parsed.RemoveHeadingWhenEmpty)
        {
            if (parsed.ManagedEnd <= parsed.ManagedStart)
            {
                return fileText;
            }

            return fileText[..parsed.ManagedStart] + fileText[parsed.ManagedEnd..];
        }

        List<SourceLine> lines = SplitLines(fileText);
        bool[] ignored = MarkCodeFences(lines);
        int headingIndex = -1;
        for (int index = 0; index < lines.Count; index++)
        {
            if (!ignored[index] && IsPlayerProfileHeading(MatchContent(lines, index)))
            {
                headingIndex = index;
                break;
            }
        }

        if (headingIndex < 0)
        {
            return fileText;
        }

        int endLineIndex = headingIndex;
        if (parsed.ManagedEnd > parsed.ManagedStart)
        {
            for (int index = headingIndex; index < lines.Count; index++)
            {
                if (lines[index].Start >= parsed.ManagedStart
                    && lines[index].End == parsed.ManagedEnd)
                {
                    endLineIndex = index;
                    break;
                }
            }
        }

        int removeStart = lines[headingIndex].Start;
        int removeEnd = lines[endLineIndex].End;
        if (headingIndex > 0 && IsBlank(MatchContent(lines, headingIndex - 1)))
        {
            removeStart = lines[headingIndex - 1].Start;
        }
        else if (endLineIndex + 1 < lines.Count
            && IsBlank(MatchContent(lines, endLineIndex + 1)))
        {
            removeEnd = lines[endLineIndex + 1].End;
        }

        return fileText[..removeStart] + fileText[removeEnd..];
    }

    private static string AppendSection(
        string fileText,
        IReadOnlyList<string> bullets,
        string newline)
    {
        bool hadTrailingNewline = fileText.Length > 0
            && fileText[^1] is '\n' or '\r';
        bool bomOnly = fileText.Length == 1 && fileText[0] == '\uFEFF';
        string body = fileText.TrimEnd('\r', '\n');
        string block = RenderFullBlock(bullets, newline);
        string prefix;
        if (body.Length == 0 || bomOnly)
        {
            prefix = bomOnly ? "\uFEFF" : "";
        }
        else
        {
            prefix = body + newline + newline;
        }

        return prefix + block + (hadTrailingNewline ? newline : "");
    }

    private static string RenderFullBlock(IReadOnlyList<string> bullets, string newline)
    {
        return Heading
            + newline
            + RenderMarkerBlock(bullets, newline);
    }

    private static string RenderMarkerBlock(IReadOnlyList<string> bullets, string newline)
    {
        var builder = new StringBuilder();
        builder.Append(StartMarker).Append(newline);
        foreach (string bullet in bullets)
        {
            builder.Append("- ").Append(bullet).Append(newline);
        }

        builder.Append(EndMarker);
        return builder.ToString();
    }

    private static string DetectNewline(string text)
    {
        if (text.Contains("\r\n", StringComparison.Ordinal))
        {
            return "\r\n";
        }

        if (text.Contains('\n'))
        {
            return "\n";
        }

        return text.Contains('\r') ? "\r" : "\n";
    }

    private static bool EndsWithLineBreak(string text, int endExclusive)
    {
        if (endExclusive <= 0 || endExclusive > text.Length)
        {
            return false;
        }

        char last = text[endExclusive - 1];
        return last is '\n' or '\r';
    }

    private static List<SourceLine> SplitLines(string text)
    {
        var lines = new List<SourceLine>();
        int start = 0;
        int index = 0;
        while (index < text.Length)
        {
            char ch = text[index];
            if (ch is '\r' or '\n')
            {
                int contentEnd = index;
                if (ch == '\r' && index + 1 < text.Length && text[index + 1] == '\n')
                {
                    index += 2;
                }
                else
                {
                    index++;
                }

                lines.Add(new SourceLine(
                    start,
                    contentEnd,
                    index,
                    text[start..contentEnd]));
                start = index;
            }
            else
            {
                index++;
            }
        }

        if (start < text.Length)
        {
            lines.Add(new SourceLine(start, text.Length, text.Length, text[start..]));
        }

        return lines;
    }

    private static bool[] MarkCodeFences(List<SourceLine> lines)
    {
        var ignored = new bool[lines.Count];
        bool inFence = false;
        for (int index = 0; index < lines.Count; index++)
        {
            string content = MatchContent(lines, index);
            bool fenceLine = content.TrimStart().StartsWith("```", StringComparison.Ordinal);
            if (fenceLine)
            {
                inFence = !inFence;
                ignored[index] = true;
                continue;
            }

            ignored[index] = inFence;
        }

        return ignored;
    }

    private static string MatchContent(List<SourceLine> lines, int index)
    {
        string content = lines[index].Content;
        if (index == 0 && content.Length > 0 && content[0] == '\uFEFF')
        {
            return content[1..];
        }

        return content;
    }

    private static bool IsPlayerProfileHeading(string content)
    {
        string trimmed = content.TrimEnd(' ', '\t');
        return string.Equals(trimmed, Heading, StringComparison.Ordinal);
    }

    private static bool IsSectionBoundary(string content)
    {
        string trimmed = content.TrimEnd(' ', '\t');
        return trimmed is "#" or "##"
            || trimmed.StartsWith("# ", StringComparison.Ordinal)
            || trimmed.StartsWith("## ", StringComparison.Ordinal)
            || trimmed.StartsWith("#\t", StringComparison.Ordinal)
            || trimmed.StartsWith("##\t", StringComparison.Ordinal);
    }

    private static bool HasNonBlankOutsideSpan(
        List<SourceLine> lines,
        bool[] ignored,
        int start,
        int end,
        int spanStart,
        int spanEnd)
    {
        for (int index = start; index < end; index++)
        {
            if (ignored[index])
            {
                if (!IsBlank(MatchContent(lines, index)))
                {
                    return true;
                }

                continue;
            }

            if (index >= spanStart && index <= spanEnd)
            {
                continue;
            }

            if (!IsBlank(MatchContent(lines, index)))
            {
                return true;
            }
        }

        return false;
    }

    private static bool IsBlank(string content) => content.Trim().Length == 0;

    private static bool TryStripBullet(string content, out string bullet)
    {
        string trimmed = content.TrimStart();
        if (trimmed.StartsWith("- ", StringComparison.Ordinal)
            || trimmed.StartsWith("* ", StringComparison.Ordinal))
        {
            bullet = trimmed[2..];
            return true;
        }

        bullet = "";
        return false;
    }

    private static string NormalizeStoredBullet(string text)
    {
        string trimmed = text.Trim();
        if (trimmed.StartsWith("- ", StringComparison.Ordinal)
            || trimmed.StartsWith("* ", StringComparison.Ordinal))
        {
            trimmed = trimmed[2..].TrimStart();
        }

        return string.Join(
            ' ',
            trimmed.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));
    }

    private static MemoryOpError Validation(string message) =>
        new(MemoryErrorCodes.ValidationError, message);
}
