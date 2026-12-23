using System.Text.RegularExpressions;

namespace Backseat.Core.Security;

/// <summary>
/// Thread-safe secret redactor that scrubs known provider key shapes, auth
/// headers, query-string keys, and registered runtime secret values before text
/// is logged or surfaced to the UI.
/// </summary>
public sealed class SecretRedactor
{
    public const string RedactedPlaceholder = "[REDACTED]";
    public const int MinimumSecretLength = 6;

    private static readonly Regex GeminiKeyRegex = new(
        @"AIza[A-Za-z0-9_-]{20,}",
        RegexOptions.Compiled | RegexOptions.CultureInvariant);

    private static readonly Regex OpenRouterKeyRegex = new(
        @"sk-or-(?:v1-)?[A-Za-z0-9_-]{16,}",
        RegexOptions.Compiled | RegexOptions.CultureInvariant);

    private static readonly Regex OpenAiProjectKeyRegex = new(
        @"sk-proj-[A-Za-z0-9_-]{16,}",
        RegexOptions.Compiled | RegexOptions.CultureInvariant);

    private static readonly Regex AnthropicKeyRegex = new(
        @"sk-ant-[A-Za-z0-9_-]{16,}",
        RegexOptions.Compiled | RegexOptions.CultureInvariant);

    private static readonly Regex GenericSkKeyRegex = new(
        @"sk-[A-Za-z0-9_-]{20,}",
        RegexOptions.Compiled | RegexOptions.CultureInvariant);

    private static readonly Regex AuthorizationBearerRegex = new(
        @"(?<prefix>\bAuthorization\s*:\s*Bearer\s+)\S+",
        RegexOptions.Compiled | RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

    private static readonly Regex StandaloneBearerRegex = new(
        @"(?<prefix>\bBearer\s+)[A-Za-z0-9._~+/=-]{6,}",
        RegexOptions.Compiled | RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

    private static readonly Regex GoogleApiKeyHeaderRegex = new(
        @"(?<prefix>\bx-goog-api-key\s*[:=]\s*)\S+",
        RegexOptions.Compiled | RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

    private static readonly Regex QueryKeyRegex = new(
        @"(?<prefix>[?&]key=)[^&\s]+",
        RegexOptions.Compiled | RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

    private readonly object _secretLock = new();
    private readonly HashSet<string> _secrets = new(StringComparer.Ordinal);

    /// <summary>
    /// Optional process-wide redactor for callers that do not own an instance.
    /// </summary>
    public static SecretRedactor Shared { get; } = new();

    /// <summary>
    /// Registers an arbitrary secret value to scrub from text. Values null,
    /// whitespace, or shorter than six characters are ignored.
    /// </summary>
    public void RegisterSecret(string? secret)
    {
        if (string.IsNullOrWhiteSpace(secret) || secret.Length < MinimumSecretLength)
        {
            return;
        }

        lock (_secretLock)
        {
            _secrets.Add(secret);
        }
    }

    /// <summary>
    /// Removes all registered runtime secret values.
    /// </summary>
    public void ClearSecrets()
    {
        lock (_secretLock)
        {
            _secrets.Clear();
        }
    }

    /// <summary>
    /// Scrubs known key shapes, auth headers, and registered secret values from
    /// <paramref name="text"/>. Safe for null and empty input.
    /// </summary>
    public string Redact(string? text)
    {
        if (string.IsNullOrEmpty(text))
        {
            return string.Empty;
        }

        string result = text;

        string[] registered;
        lock (_secretLock)
        {
            registered = [.. _secrets];
        }

        if (registered.Length > 0)
        {
            Array.Sort(registered, static (left, right) =>
            {
                int lengthCompare = right.Length.CompareTo(left.Length);
                return lengthCompare != 0
                    ? lengthCompare
                    : string.CompareOrdinal(left, right);
            });

            foreach (string secret in registered)
            {
                if (result.Contains(secret, StringComparison.Ordinal))
                {
                    result = result.Replace(secret, RedactedPlaceholder, StringComparison.Ordinal);
                }
            }
        }

        result = GeminiKeyRegex.Replace(result, RedactedPlaceholder);
        result = OpenRouterKeyRegex.Replace(result, RedactedPlaceholder);
        result = OpenAiProjectKeyRegex.Replace(result, RedactedPlaceholder);
        result = AnthropicKeyRegex.Replace(result, RedactedPlaceholder);
        result = GenericSkKeyRegex.Replace(result, RedactedPlaceholder);
        result = AuthorizationBearerRegex.Replace(
            result,
            static match => match.Groups["prefix"].Value + RedactedPlaceholder);
        result = StandaloneBearerRegex.Replace(
            result,
            static match => match.Groups["prefix"].Value + RedactedPlaceholder);
        result = GoogleApiKeyHeaderRegex.Replace(
            result,
            static match => match.Groups["prefix"].Value + RedactedPlaceholder);
        result = QueryKeyRegex.Replace(
            result,
            static match => match.Groups["prefix"].Value + RedactedPlaceholder);
        return result;
    }
}
