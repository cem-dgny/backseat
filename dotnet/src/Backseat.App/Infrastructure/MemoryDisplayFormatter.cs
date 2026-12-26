using System.Globalization;
using System.Text;
using Backseat.Core.Memory;

namespace Backseat.App.Infrastructure;

/// <summary>
/// Pure presentation formatter that turns raw memory file metadata
/// (MEMORY.md, slug.md, journal/YYYY-MM.md) into plain-English Saved Notes labels.
/// Keeps on-disk filenames untouched while hiding Markdown plumbing from resting UI.
/// </summary>
public static class MemoryDisplayFormatter
{
    public const string KeyFactsTitle = "Key Facts";
    public const string SessionLogTitle = "Session Log";
    private const int MaxSlugLength = 48;

    /// <summary>
    /// Returns a compact gamer-friendly title for list rows and pickers.
    /// Never includes file extensions such as ".md".
    /// </summary>
    public static string FormatEntryTitle(MemoryFileEntry entry, string? firstHeading = null)
    {
        ArgumentNullException.ThrowIfNull(entry);

        if (IsIndex(entry))
        {
            return KeyFactsTitle;
        }

        if (IsJournal(entry))
        {
            string monthRaw = ResolveJournalMonth(entry);
            if (TryParseYearMonth(monthRaw, out DateTime monthDate))
            {
                return string.Create(CultureInfo.InvariantCulture, $"{SessionLogTitle} ({monthDate:MMM yyyy})");
            }

            return SessionLogTitle;
        }

        string? heading = CleanHeading(firstHeading);
        if (!string.IsNullOrEmpty(heading))
        {
            return heading;
        }

        string stem = StripMarkdownExtension(
            string.IsNullOrWhiteSpace(entry.DisplayName)
                ? GetFileName(entry.RelativePath)
                : entry.DisplayName);
        return HumanizeSlug(stem);
    }

    /// <summary>
    /// Returns the detail-pane header title (using full month names for session logs).
    /// </summary>
    public static string FormatDetailTitle(MemoryFileEntry entry, string? firstHeading = null)
    {
        ArgumentNullException.ThrowIfNull(entry);

        if (IsIndex(entry))
        {
            return KeyFactsTitle;
        }

        if (IsJournal(entry))
        {
            string monthRaw = ResolveJournalMonth(entry);
            if (TryParseYearMonth(monthRaw, out DateTime monthDate))
            {
                return string.Create(CultureInfo.InvariantCulture, $"{SessionLogTitle} \u00b7 {monthDate:MMMM yyyy}");
            }

            return SessionLogTitle;
        }

        return FormatEntryTitle(entry, firstHeading);
    }

    /// <summary>
    /// Returns a compact picker label (e.g. "Key Facts (6 notes)" for the index).
    /// </summary>
    public static string FormatPickerLabel(MemoryFileEntry entry, int lineCount, string? firstHeading = null)
    {
        ArgumentNullException.ThrowIfNull(entry);

        string title = FormatEntryTitle(entry, firstHeading);
        if (IsIndex(entry))
        {
            int safeCount = Math.Max(0, lineCount);
            string noun = safeCount == 1 ? "note" : "notes";
            return string.Create(CultureInfo.InvariantCulture, $"{title} ({safeCount} {noun})");
        }

        return title;
    }

    /// <summary>
    /// Returns the Saved Notes count label for headers and summaries.
    /// </summary>
    public static string FormatNoteCount(int count)
    {
        return count switch
        {
            <= 0 => "No saved notes yet",
            1 => "1 saved note",
            _ => string.Create(CultureInfo.InvariantCulture, $"{count} saved notes"),
        };
    }

    /// <summary>
    /// Returns a gamer-friendly Key Facts usage label without raw byte counters.
    /// Appends a quiet "Near limit" hint only when approaching line or byte caps.
    /// </summary>
    public static string FormatFactCounter(int lineCount, int maxLines, long bytes, long maxBytes)
    {
        string baseText = string.Create(CultureInfo.InvariantCulture, $"{lineCount} of {maxLines} key facts");
        bool nearBytes = maxBytes > 0 && bytes > maxBytes * 0.85;
        bool nearLines = maxLines > 0 && lineCount >= maxLines - 4;
        return nearBytes || nearLines
            ? baseText + " \u00b7 Near limit"
            : baseText;
    }

    /// <summary>
    /// Returns the humanized note title for a search hit without ".md" or line numbers.
    /// </summary>
    public static string FormatSearchHitLocation(MemorySearchHit hit)
    {
        ArgumentNullException.ThrowIfNull(hit);

        string normalized = (hit.RelativePath ?? string.Empty).Replace('\\', '/').Trim();
        if (string.Equals(normalized, "MEMORY.md", StringComparison.OrdinalIgnoreCase))
        {
            return KeyFactsTitle;
        }

        if (normalized.StartsWith("journal/", StringComparison.OrdinalIgnoreCase))
        {
            string monthStem = StripMarkdownExtension(normalized["journal/".Length..]);
            return FormatEntryTitle(new MemoryFileEntry
            {
                RelativePath = normalized,
                Kind = "journal",
                DisplayName = monthStem,
            });
        }

        string topicStem = StripMarkdownExtension(GetFileName(normalized));
        return FormatEntryTitle(new MemoryFileEntry
        {
            RelativePath = normalized,
            Kind = "topic",
            DisplayName = topicStem,
        });
    }

    /// <summary>
    /// Converts a plain-English note title (e.g. "Act 3 Checklist!") into a safe
    /// lowercase ASCII slug ("act-3-checklist"). Returns empty if no alphanumeric chars exist.
    /// </summary>
    public static string SlugifyTitle(string? rawTitle)
    {
        if (string.IsNullOrWhiteSpace(rawTitle))
        {
            return string.Empty;
        }

        string decomposed = rawTitle.Trim().Normalize(NormalizationForm.FormD);
        var builder = new StringBuilder(Math.Min(decomposed.Length, MaxSlugLength));
        bool pendingHyphen = false;

        foreach (char ch in decomposed)
        {
            UnicodeCategory category = CharUnicodeInfo.GetUnicodeCategory(ch);
            if (category == UnicodeCategory.NonSpacingMark)
            {
                continue;
            }

            if (ch is >= 'A' and <= 'Z')
            {
                if (pendingHyphen && builder.Length > 0)
                {
                    if (builder.Length >= MaxSlugLength)
                    {
                        break;
                    }

                    builder.Append('-');
                }

                if (builder.Length >= MaxSlugLength)
                {
                    break;
                }

                builder.Append((char)(ch + ('a' - 'A')));
                pendingHyphen = false;
            }
            else if (ch is >= 'a' and <= 'z' or >= '0' and <= '9')
            {
                if (pendingHyphen && builder.Length > 0)
                {
                    if (builder.Length >= MaxSlugLength)
                    {
                        break;
                    }

                    builder.Append('-');
                }

                if (builder.Length >= MaxSlugLength)
                {
                    break;
                }

                builder.Append(ch);
                pendingHyphen = false;
            }
            else if (builder.Length > 0)
            {
                pendingHyphen = true;
            }
        }

        while (builder.Length > 0 && builder[^1] == '-')
        {
            builder.Length--;
        }

        return builder.ToString();
    }

    /// <summary>
    /// Extracts the first Markdown heading line from note content, stripped of leading "#" and whitespace.
    /// Returns null if no heading line exists.
    /// </summary>
    public static string? ExtractFirstHeading(string? markdown)
    {
        if (string.IsNullOrWhiteSpace(markdown))
        {
            return null;
        }

        foreach (string rawLine in markdown.Split('\n'))
        {
            string line = rawLine.TrimEnd('\r').Trim();
            if (line.Length == 0)
            {
                continue;
            }

            int hashes = 0;
            while (hashes < line.Length && hashes < 6 && line[hashes] == '#')
            {
                hashes++;
            }

            if (hashes > 0 && hashes < line.Length && (line[hashes] == ' ' || line[hashes] == '\t'))
            {
                string heading = CleanHeading(line);
                if (!string.IsNullOrEmpty(heading))
                {
                    return heading;
                }
            }
        }

        return null;
    }

    /// <summary>
    /// Removes a leading Markdown heading line when it duplicates the already-shown note title,
    /// keeping the rendered read view free of repeated headings without modifying disk content.
    /// </summary>
    public static string StripDuplicateLeadingHeading(string? markdown, string? displayedTitle)
    {
        if (string.IsNullOrWhiteSpace(markdown) || string.IsNullOrWhiteSpace(displayedTitle))
        {
            return markdown ?? string.Empty;
        }

        string[] lines = markdown.Replace("\r\n", "\n", StringComparison.Ordinal)
            .Replace('\r', '\n')
            .Split('\n');
        int firstNonEmpty = -1;
        for (int index = 0; index < lines.Length; index++)
        {
            if (!string.IsNullOrWhiteSpace(lines[index]))
            {
                firstNonEmpty = index;
                break;
            }
        }

        if (firstNonEmpty < 0)
        {
            return string.Empty;
        }

        string line = lines[firstNonEmpty].Trim();
        int hashes = 0;
        while (hashes < line.Length && hashes < 6 && line[hashes] == '#')
        {
            hashes++;
        }

        if (hashes == 0 || hashes >= line.Length || (line[hashes] != ' ' && line[hashes] != '\t'))
        {
            return markdown;
        }

        string heading = CleanHeading(line);
        if (!string.Equals(heading, displayedTitle.Trim(), StringComparison.OrdinalIgnoreCase))
        {
            return markdown;
        }

        int bodyStart = firstNonEmpty + 1;
        while (bodyStart < lines.Length && string.IsNullOrWhiteSpace(lines[bodyStart]))
        {
            bodyStart++;
        }

        return bodyStart >= lines.Length
            ? string.Empty
            : string.Join('\n', lines[bodyStart..]);
    }

    private static bool IsIndex(MemoryFileEntry entry)
    {
        return string.Equals(entry.Kind, "index", StringComparison.Ordinal)
            || string.Equals(entry.RelativePath, "MEMORY.md", StringComparison.OrdinalIgnoreCase);
    }

    private static bool IsJournal(MemoryFileEntry entry)
    {
        return string.Equals(entry.Kind, "journal", StringComparison.Ordinal)
            || (entry.RelativePath ?? string.Empty).Replace('\\', '/')
                .StartsWith("journal/", StringComparison.OrdinalIgnoreCase);
    }

    private static string ResolveJournalMonth(MemoryFileEntry entry)
    {
        if (!string.IsNullOrWhiteSpace(entry.DisplayName))
        {
            return StripMarkdownExtension(entry.DisplayName.Trim());
        }

        string normalized = (entry.RelativePath ?? string.Empty).Replace('\\', '/');
        if (normalized.StartsWith("journal/", StringComparison.OrdinalIgnoreCase))
        {
            return StripMarkdownExtension(normalized["journal/".Length..]);
        }

        return StripMarkdownExtension(GetFileName(normalized));
    }

    private static bool TryParseYearMonth(string value, out DateTime monthDate)
    {
        return DateTime.TryParseExact(
            value,
            "yyyy-MM",
            CultureInfo.InvariantCulture,
            DateTimeStyles.None,
            out monthDate);
    }

    private static string CleanHeading(string? rawHeading)
    {
        if (string.IsNullOrWhiteSpace(rawHeading))
        {
            return string.Empty;
        }

        string trimmed = rawHeading.Trim();
        int start = 0;
        while (start < trimmed.Length && trimmed[start] == '#')
        {
            start++;
        }

        return trimmed[start..].Trim();
    }

    private static string StripMarkdownExtension(string raw)
    {
        string trimmed = raw.Trim();
        if (trimmed.EndsWith(".md", StringComparison.OrdinalIgnoreCase))
        {
            trimmed = trimmed[..^3].Trim();
        }

        return trimmed;
    }

    private static string GetFileName(string? path)
    {
        if (string.IsNullOrWhiteSpace(path))
        {
            return string.Empty;
        }

        string normalized = path.Replace('\\', '/').Trim();
        int slash = normalized.LastIndexOf('/');
        return slash >= 0 ? normalized[(slash + 1)..] : normalized;
    }

    private static string HumanizeSlug(string rawStem)
    {
        if (string.IsNullOrWhiteSpace(rawStem))
        {
            return "Saved Note";
        }

        string[] tokens = rawStem.Split(['-', '_', ' ', '\t'], StringSplitOptions.RemoveEmptyEntries);
        if (tokens.Length == 0)
        {
            return "Saved Note";
        }

        var builder = new StringBuilder();
        for (int index = 0; index < tokens.Length; index++)
        {
            if (index > 0)
            {
                builder.Append(' ');
            }

            string token = tokens[index];
            builder.Append(char.ToUpperInvariant(token[0]));
            if (token.Length > 1)
            {
                builder.Append(token[1..]);
            }
        }

        return builder.ToString();
    }
}
