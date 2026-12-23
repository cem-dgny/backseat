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
        "[SOUL",
        "[/SOUL",
        "[DURABLE MEMORY",
        "[/DURABLE MEMORY",
        "[CHARACTER MEMORY",
        "[/CHARACTER MEMORY",
        "[PLAYER PROFILE",
        "[/PLAYER PROFILE",
        "[SESSION HANDOFF",
        "[/SESSION HANDOFF",
        "[POB2 BUILD",
        "[/POB2 BUILD",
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

        if (ContainsAny(normalized, ReservedPromptTags))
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

        if (ContainsAny(raw, ReservedPromptTags))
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
