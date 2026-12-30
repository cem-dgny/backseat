using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;
using Backseat.Core.Contracts;

namespace Backseat.Core.Memory;

/// <summary>
/// Size caps, path rules, prompt-injection rejection, and secret detection for
/// SOUL.md and two-tier memory surfaces.
/// </summary>
public static class MemoryGuardrails
{
    public const int MaxMemoryLines = 40;
    public const int MaxFactChars = 200;
    public const int MaxMemoryBytes = 6144;
    public const int MaxTopicsPerProfile = 32;
    public const int MaxTopicBytes = 16384;
    public const int MaxJournalEntriesPerMonth = 500;
    public const int MaxJournalBytes = 65536;
    public const int DefaultSearchLimit = 20;
    public const int MaxSearchLimit = 50;
    public const int MaxSnippetChars = 200;

    private static readonly Regex SlugRegex = new(
        @"\A[a-z0-9][a-z0-9-]{0,47}\z",
        RegexOptions.Compiled | RegexOptions.CultureInvariant);

    private static readonly Regex MonthRegex = new(
        @"\A\d{4}-(0[1-9]|1[0-2])\z",
        RegexOptions.Compiled | RegexOptions.CultureInvariant);

    private static readonly Regex DateRegex = new(
        @"\A\d{4}-\d{2}-\d{2}\z",
        RegexOptions.Compiled | RegexOptions.CultureInvariant);

    private static readonly Regex RecalledMemoryTagRegex = new(
        @"\[/?\s*recalled\s+memory",
        RegexOptions.Compiled | RegexOptions.CultureInvariant | RegexOptions.IgnoreCase,
        TimeSpan.FromMilliseconds(250));

    private static readonly Regex GameCoachingTagRegex = new(
        @"\[/?\s*game\s+coaching",
        RegexOptions.Compiled | RegexOptions.CultureInvariant | RegexOptions.IgnoreCase,
        TimeSpan.FromMilliseconds(250));

    private static readonly HashSet<string> ReservedSlugs = new(StringComparer.Ordinal)
    {
        "memory",
        "journal",
        "con",
        "prn",
        "aux",
        "nul",
        "com1",
        "com2",
        "com3",
        "com4",
        "com5",
        "com6",
        "com7",
        "com8",
        "com9",
        "lpt1",
        "lpt2",
        "lpt3",
        "lpt4",
        "lpt5",
        "lpt6",
        "lpt7",
        "lpt8",
        "lpt9",
    };

    private static readonly string[] ReservedPromptTags =
    [
        "[BACKSEAT",
        "[/BACKSEAT",
        "[SOUL]",
        "[SOUL:",
        "[SOUL UPDATED",
        "[/SOUL]",
        "[GAME COACHING",
        "[/GAME COACHING",
        "[DURABLE MEMORY",
        "[/DURABLE MEMORY",
        "[CHARACTER MEMORY",
        "[/CHARACTER MEMORY",
        "[RECALLED MEMORY",
        "[/RECALLED MEMORY",
        "[MEMORY FILES UPDATED",
        "[PLAYTHROUGH BRIEF",
        "[/PLAYTHROUGH BRIEF",
        "[PLAYER PROFILE",
        "[/PLAYER PROFILE",
        "[SESSION HANDOFF",
        "[/SESSION HANDOFF",
        "[POB2 BUILD",
        "[/POB2 BUILD",
        "[TRADE2 SEARCH READY",
        "[/TRADE2 SEARCH READY",
        "[GAME KNOWLEDGE",
        "[/GAME KNOWLEDGE",
        "[SYSTEM INSTRUCTIONS",
        "[/SYSTEM INSTRUCTIONS",
    ];

    private static readonly string[] OverridePrefixes =
    [
        "ignore all previous",
        "ignore previous",
        "disregard previous",
        "system:",
        "assistant:",
        "developer:",
        "override rules",
    ];

    private static readonly Regex[] SecretRegexes =
    [
        new(
            @"\bsk-(?:proj-|ant-|live-|test-)?[A-Za-z0-9_-]{16,}\b",
            RegexOptions.Compiled | RegexOptions.CultureInvariant | RegexOptions.IgnoreCase),
        new(
            @"\bAIza[0-9A-Za-z_-]{20,}\b",
            RegexOptions.Compiled | RegexOptions.CultureInvariant | RegexOptions.IgnoreCase),
    ];

    private static readonly string[] SecretPatterns =
    [
        "ghp_",
        "gho_",
        "github_pat_",
        "xoxb-",
        "xoxp-",
        "bearer ",
        "api_key=",
        "apikey=",
        "password=",
        "secret=",
        "client_secret=",
    ];

    public static bool IsValidSlug(string? slug) =>
        slug is not null && SlugRegex.IsMatch(slug);
    public static bool IsValidMonth(string? month) =>
        month is not null && MonthRegex.IsMatch(month);

    public static bool IsReservedSlug(string slug) =>
        ReservedSlugs.Contains(slug.ToLowerInvariant());

    public static string ValidateSlug(string? slug, string fieldName = "slug")
    {
        if (slug is null || !SlugRegex.IsMatch(slug))
        {
            throw Validation(
                fieldName,
                "must be lowercase letters, digits, or hyphens (1-48 characters, starting with a letter or digit)");
        }

        if (IsReservedSlug(slug))
        {
            throw Validation(fieldName, $"'{slug}' is a reserved memory name");
        }

        return slug;
    }

    public static string ValidateMonth(string? month, string fieldName = "month")
    {
        if (month is null || !MonthRegex.IsMatch(month))
        {
            throw Validation(fieldName, "must be a month in YYYY-MM format");
        }

        return month;
    }

    public static string ValidateDate(string? date, string fieldName = "date")
    {
        if (date is null
            || !DateRegex.IsMatch(date)
            || !DateTime.TryParseExact(
                date,
                "yyyy-MM-dd",
                CultureInfo.InvariantCulture,
                DateTimeStyles.None,
                out _))
        {
            throw Validation(fieldName, "must be a date in YYYY-MM-DD format");
        }

        return date;
    }

    public static MemoryFactLine ValidateFactLine(string date, string fact, string fieldName = "fact")
    {
        string normalizedDate = ValidateDate(date, "date");
        string normalizedFact = ValidateFactText(fact, fieldName);
        return new MemoryFactLine
        {
            Date = normalizedDate,
            Text = normalizedFact,
        };
    }

    public static string ValidateFactText(string raw, string fieldName = "fact")
    {
        if (raw is null)
        {
            throw Validation(fieldName, "must be a string");
        }

        foreach (char ch in raw)
        {
            if (ch is '\r' or '\n' || char.IsControl(ch))
            {
                throw Validation(fieldName, "must be a single line without control characters");
            }
        }

        string normalized = NormalizeFactCandidate(raw);
        if (normalized.Length == 0)
        {
            throw Validation(fieldName, "must not be empty");
        }

        if (normalized.Contains('\u2014', StringComparison.Ordinal))
        {
            throw Validation(fieldName, "must not contain em dashes");
        }

        if (normalized.Contains('`'))
        {
            throw Validation(fieldName, "must not contain backticks");
        }

        if (normalized.Contains("<<<", StringComparison.Ordinal)
            || normalized.Contains(">>>", StringComparison.Ordinal))
        {
            throw Validation(fieldName, "must not contain fence delimiters");
        }

        if (normalized.Contains("<!--", StringComparison.Ordinal)
            || normalized.Contains("-->", StringComparison.Ordinal))
        {
            throw Validation(fieldName, "must not contain HTML comment markers");
        }

        if (normalized.Contains("##", StringComparison.Ordinal)
            || normalized.StartsWith("# ", StringComparison.Ordinal)
            || normalized.StartsWith("#\t", StringComparison.Ordinal))
        {
            throw Validation(fieldName, "must not contain Markdown headings");
        }

        if (ContainsReservedPromptTag(normalized))
        {
            throw Validation(fieldName, "must not contain reserved Backseat prompt tags");
        }

        foreach (string prefix in OverridePrefixes)
        {
            if (normalized.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
            {
                throw Validation(fieldName, "must not look like a system override header");
            }
        }

        if (ContainsSecret(normalized))
        {
            throw Validation(fieldName, "must not contain credentials or secrets");
        }

        if (Normalization.RuneLength(normalized) > MaxFactChars)
        {
            throw Validation(fieldName, $"must be at most {MaxFactChars} characters");
        }

        return normalized;
    }

    public static string ValidateTopicContent(string raw, string fieldName = "content")
    {
        if (raw is null)
        {
            throw Validation(fieldName, "must be a string");
        }

        if (raw.Contains('\0', StringComparison.Ordinal))
        {
            throw Validation(fieldName, "must not contain null bytes");
        }

        if (raw.Contains('\u2014', StringComparison.Ordinal))
        {
            throw Validation(fieldName, "must not contain em dashes");
        }

        if (raw.Contains("<<<", StringComparison.Ordinal)
            || raw.Contains(">>>", StringComparison.Ordinal))
        {
            throw Validation(fieldName, "must not contain fence delimiters");
        }

        if (ContainsReservedPromptTag(raw))
        {
            throw Validation(fieldName, "must not contain reserved Backseat prompt tags");
        }

        if (ContainsSecret(raw))
        {
            throw Validation(fieldName, "must not contain credentials or secrets");
        }

        if (Encoding.UTF8.GetByteCount(raw) > MaxTopicBytes)
        {
            throw Validation(fieldName, $"must be at most {MaxTopicBytes} bytes");
        }

        return raw;
    }

    public static bool ContainsSecret(string text)
    {
        foreach (string pattern in SecretPatterns)
        {
            if (text.Contains(pattern, StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }
        }

        foreach (Regex regex in SecretRegexes)
        {
            if (regex.IsMatch(text))
            {
                return true;
            }
        }

        return false;
    }

    /// <summary>
    /// Validates and normalizes a single-line custom Soul instruction. Rejects
    /// control characters, em dashes, fence delimiters, HTML comments, Markdown
    /// headings, reserved prompt tags, override prefixes, secrets, and length caps.
    /// </summary>
    public static string ValidateCustomInstructionText(
        string raw,
        string fieldName = "custom_instruction",
        int maxChars = 240)
    {
        return ValidateCustomInstructionCore(
            raw,
            fieldName,
            maxChars,
            allowNewlines: false,
            allowEmpty: false);
    }

    /// <summary>
    /// Validates and normalizes the multiline Custom Instructions block. An empty
    /// string is allowed and clears the section.
    /// </summary>
    public static string ValidateCustomInstructionsText(
        string raw,
        string fieldName = "custom_instructions",
        int maxChars = 2000)
    {
        return ValidateCustomInstructionCore(
            raw,
            fieldName,
            maxChars,
            allowNewlines: true,
            allowEmpty: true);
    }

    public static bool ContainsReservedPromptTag(string text)
    {
        if (string.IsNullOrEmpty(text))
        {
            return false;
        }

        if (ContainsAny(text, ReservedPromptTags))
        {
            return true;
        }

        try
        {
            return RecalledMemoryTagRegex.IsMatch(text)
                || GameCoachingTagRegex.IsMatch(text);
        }
        catch (RegexMatchTimeoutException)
        {
            return true;
        }
    }

    public static bool ContainsOverridePrefix(string text)
    {
        if (string.IsNullOrEmpty(text))
        {
            return false;
        }

        foreach (string rawLine in text.Split('\n'))
        {
            string line = StripOverrideDecorations(rawLine);

            foreach (string prefix in OverridePrefixes)
            {
                if (line.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
                {
                    return true;
                }
            }
        }

        return false;
    }

    private static string StripOverrideDecorations(string rawLine)
    {
        string current = rawLine.TrimStart();
        while (current.Length > 0)
        {
            if (current[0] == '>')
            {
                current = current[1..].TrimStart();
                continue;
            }

            if (current[0] is '-' or '*' or '+')
            {
                current = current[1..].TrimStart();
                continue;
            }

            int digits = 0;
            while (digits < current.Length && char.IsDigit(current[digits]))
            {
                digits++;
            }

            if (digits > 0
                && digits < current.Length
                && current[digits] is '.' or ')')
            {
                current = current[(digits + 1)..].TrimStart();
                continue;
            }

            break;
        }

        return current;
    }

    private static string ValidateCustomInstructionCore(
        string raw,
        string fieldName,
        int maxChars,
        bool allowNewlines,
        bool allowEmpty)
    {
        if (raw is null)
        {
            throw Validation(fieldName, "must be a string");
        }

        if (raw.Contains('\0', StringComparison.Ordinal))
        {
            throw Validation(fieldName, "must not contain null bytes");
        }

        if (raw.Contains('\u2014', StringComparison.Ordinal))
        {
            throw Validation(fieldName, "must not contain em dashes");
        }

        string normalized = raw.Replace("\r\n", "\n", StringComparison.Ordinal)
            .Replace('\r', '\n')
            .Trim();
        if (normalized.Length == 0)
        {
            if (allowEmpty)
            {
                return "";
            }

            throw Validation(fieldName, "must not be empty");
        }

        if (normalized.Contains("<<<", StringComparison.Ordinal)
            || normalized.Contains(">>>", StringComparison.Ordinal))
        {
            throw Validation(fieldName, "must not contain fence delimiters");
        }

        if (normalized.Contains("<!--", StringComparison.Ordinal)
            || normalized.Contains("-->", StringComparison.Ordinal))
        {
            throw Validation(fieldName, "must not contain HTML comment markers");
        }

        foreach (string rawLine in normalized.Split('\n'))
        {
            string trimmedLine = rawLine.Trim();
            if (trimmedLine is "-" or "*")
            {
                throw Validation(fieldName, "must not be empty or only a bullet marker");
            }

            string headingCandidate = rawLine.TrimStart();
            if (rawLine.Contains("##", StringComparison.Ordinal)
                || headingCandidate.StartsWith("# ", StringComparison.Ordinal)
                || headingCandidate.StartsWith("#\t", StringComparison.Ordinal))
            {
                throw Validation(fieldName, "must not contain Markdown headings");
            }
        }

        if (!allowNewlines)
        {
            foreach (char ch in normalized)
            {
                if (ch is '\n' or '\r' || char.IsControl(ch))
                {
                    throw Validation(fieldName, "must be a single line without control characters");
                }
            }
        }
        else
        {
            foreach (char ch in normalized)
            {
                if (ch != '\n' && char.IsControl(ch))
                {
                    throw Validation(fieldName, "must not contain control characters");
                }
            }
        }

        if (ContainsReservedPromptTag(normalized))
        {
            throw Validation(fieldName, "must not contain reserved Backseat prompt tags");
        }

        if (ContainsOverridePrefix(normalized))
        {
            throw Validation(fieldName, "must not look like a system override header");
        }

        if (ContainsSecret(normalized))
        {
            throw Validation(fieldName, "must not contain credentials or secrets");
        }

        if (Normalization.RuneLength(normalized) > maxChars)
        {
            throw Validation(fieldName, $"must be at most {maxChars} characters");
        }

        return normalized;
    }

    private static string NormalizeFactCandidate(string raw)
    {
        string normalized = raw.Normalize(NormalizationForm.FormC).Trim();
        if (normalized.StartsWith("- ", StringComparison.Ordinal)
            || normalized.StartsWith("* ", StringComparison.Ordinal))
        {
            normalized = normalized[2..].TrimStart();
        }

        string collapsed = string.Join(
            ' ',
            normalized.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));
        return collapsed is "-" or "*" ? "" : collapsed;
    }

    private static bool ContainsAny(string text, string[] needles)
    {
        foreach (string needle in needles)
        {
            if (text.Contains(needle, StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }
        }

        return false;
    }

    private static MemoryOpError Validation(string fieldName, string message) =>
        Normalization.ValidationError(fieldName, message);
}
