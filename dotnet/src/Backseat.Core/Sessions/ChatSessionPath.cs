using System.Globalization;
using System.Security.Cryptography;
using System.Text.RegularExpressions;
using Backseat.Core.Contracts;

namespace Backseat.Core.Sessions;

public static class ChatSessionPath
{
    public const string SessionsDirectoryName = ".backseat-sessions";

    private const int MaxProfileKeyLength = 64;

    private static readonly Regex SessionIdPattern = new(
        @"\A[0-9]{8}-[0-9]{6}-[0-9a-f]{8}\z",
        RegexOptions.Compiled | RegexOptions.CultureInvariant);

    private static readonly Regex DisallowedProfileRun = new(
        @"[^a-z0-9_-]+",
        RegexOptions.Compiled | RegexOptions.CultureInvariant);

    private static readonly Regex WhitespaceRun = new(
        @"\s+",
        RegexOptions.Compiled | RegexOptions.CultureInvariant);

    private static readonly Regex ReservedWindowsDeviceName = new(
        @"\A(?:con|prn|aux|nul|com[1-9]|lpt[1-9])\z",
        RegexOptions.Compiled | RegexOptions.CultureInvariant | RegexOptions.IgnoreCase);

    public static string SafeProfileKey(string? profileKey)
    {
        if (string.IsNullOrWhiteSpace(profileKey))
        {
            return "default";
        }

        string lower = profileKey.ToLowerInvariant();
        string sanitized = DisallowedProfileRun.Replace(lower, "-").Trim('-');
        if (sanitized.Length > MaxProfileKeyLength)
        {
            sanitized = sanitized[..MaxProfileKeyLength].TrimEnd('-');
        }

        if (sanitized.Length == 0)
        {
            return "default";
        }

        if (ReservedWindowsDeviceName.IsMatch(sanitized))
        {
            const string suffix = "-profile";
            int maxStemLength = MaxProfileKeyLength - suffix.Length;
            string stem = sanitized.Length > maxStemLength
                ? sanitized[..maxStemLength].TrimEnd('-')
                : sanitized;
            sanitized = stem + suffix;
        }

        return sanitized;
    }

    public static string ProfileDirectory(string sessionsRoot, string profileKey)
    {
        if (string.IsNullOrWhiteSpace(sessionsRoot))
        {
            throw new ArgumentException("Sessions root is required.", nameof(sessionsRoot));
        }

        string root = Path.GetFullPath(sessionsRoot);
        return Path.GetFullPath(Path.Combine(root, SafeProfileKey(profileKey)));
    }

    public static string SessionFilePath(string sessionsRoot, string profileKey, string sessionId)
    {
        string profileDir = ProfileDirectory(sessionsRoot, profileKey);
        if (!IsValidSessionId(sessionId))
        {
            throw new ArgumentException("Invalid chat session id.", nameof(sessionId));
        }

        string candidate = Path.GetFullPath(Path.Combine(profileDir, sessionId + ".jsonl"));
        string prefix = profileDir + Path.DirectorySeparatorChar;
        StringComparison comparison = OperatingSystem.IsWindows()
            ? StringComparison.OrdinalIgnoreCase
            : StringComparison.Ordinal;
        if (!candidate.StartsWith(prefix, comparison))
        {
            throw new UnauthorizedAccessException("Chat session path escapes the profile directory.");
        }

        return candidate;
    }

    public static bool IsValidSessionId(string? sessionId) =>
        !string.IsNullOrEmpty(sessionId) && SessionIdPattern.IsMatch(sessionId);

    public static string NewSessionId(DateTimeOffset utcNow)
    {
        string stamp = utcNow.ToUniversalTime().ToString("yyyyMMdd-HHmmss", CultureInfo.InvariantCulture);
        byte[] random = RandomNumberGenerator.GetBytes(4);
        return stamp + "-" + Convert.ToHexString(random).ToLowerInvariant();
    }

    public static string BuildTitle(string? firstQuestion)
    {
        if (string.IsNullOrWhiteSpace(firstQuestion))
        {
            return "New chat";
        }

        string collapsed = WhitespaceRun.Replace(firstQuestion, " ").Trim();
        if (collapsed.Length == 0)
        {
            return "New chat";
        }

        int max = ChatSessionLimits.MaxTitleLength;
        return collapsed.Length > max ? collapsed[..max] + "..." : collapsed;
    }

    public static string FormatTimestamp(DateTimeOffset utcNow) =>
        utcNow.ToUniversalTime().ToString("O", CultureInfo.InvariantCulture);

    public static DateTimeOffset? ParseTimestamp(string? value)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            return null;
        }

        return DateTimeOffset.TryParse(
            value,
            CultureInfo.InvariantCulture,
            DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal,
            out DateTimeOffset parsed)
            ? parsed
            : null;
    }
}
