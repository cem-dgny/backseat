using System.Runtime.InteropServices;
using System.Text;
using System.Text.RegularExpressions;
using Backseat.Core.Cli;
using Backseat.Core.Contracts;
using Backseat.Core.Llm;
using Backseat.Core.Security;

namespace Backseat.Core.Diagnostics;

/// <summary>
/// Builds the plain-text diagnostic summary copied from Settings -&gt; Feedback.
/// Only safe configuration facts are accepted, then the final text is scrubbed
/// again as defense in depth before it can reach the clipboard.
/// </summary>
public static class SanitizedDebugInfoBuilder
{
    private const string Redacted = "[REDACTED]";
    private const string RedactedPath = "[REDACTED_PATH]";
    private const int MaxFieldLength = 160;
    private const int MaxRawFieldLength = 4096;

    private static readonly TimeSpan RegexTimeout = TimeSpan.FromMilliseconds(250);

    // Paths and URLs are redacted fail-closed through end-of-line so spaces,
    // delimiter characters inside a real path, and query fragments never leave
    // trailing leaks. Normal safe lines contain no path or URL prefix.
    private const string SpanTail = @"[^\r\n]*";

    private static readonly Regex FileUriRegex = new(
        @"(?i)\bfile://" + SpanTail,
        RegexOptions.Compiled | RegexOptions.CultureInvariant,
        RegexTimeout);

    private static readonly Regex HttpUrlRegex = new(
        @"(?i)\bhttps?://" + SpanTail,
        RegexOptions.Compiled | RegexOptions.CultureInvariant,
        RegexTimeout);

    private static readonly Regex WindowsDrivePathRegex = new(
        @"(?i)(?<![A-Za-z0-9])[A-Z]:[\\/]" + SpanTail,
        RegexOptions.Compiled | RegexOptions.CultureInvariant,
        RegexTimeout);

    private static readonly Regex UncPathRegex = new(
        @"(?i)\\\\" + SpanTail,
        RegexOptions.Compiled | RegexOptions.CultureInvariant,
        RegexTimeout);

    private static readonly Regex PosixHomePathRegex = new(
        @"(?i)(?<![A-Za-z0-9_])/(?:Users|home)/" + SpanTail,
        RegexOptions.Compiled | RegexOptions.CultureInvariant,
        RegexTimeout);

    private static readonly Regex TildeHomePathRegex = new(
        @"(?i)(?<![A-Za-z0-9_])~[/\\]" + SpanTail,
        RegexOptions.Compiled | RegexOptions.CultureInvariant,
        RegexTimeout);

    private static readonly Regex AuthorizationHeaderRegex = new(
        @"(?i)\bAuthorization\s*:\s*[^\r\n]+",
        RegexOptions.Compiled | RegexOptions.CultureInvariant,
        RegexTimeout);

    private static readonly Regex GoogleApiKeyHeaderRegex = new(
        @"(?i)\bx-goog-api-key\s*[:=]\s*" + SpanTail,
        RegexOptions.Compiled | RegexOptions.CultureInvariant,
        RegexTimeout);

    private static readonly Regex BearerTokenRegex = new(
        @"(?i)\bBearer\s+" + SpanTail,
        RegexOptions.Compiled | RegexOptions.CultureInvariant,
        RegexTimeout);

    private static readonly Regex SkKeyRegex = new(
        @"\bsk-[A-Za-z0-9._-]+",
        RegexOptions.Compiled | RegexOptions.CultureInvariant,
        RegexTimeout);

    private static readonly Regex GeminiKeyRegex = new(
        @"AIza[A-Za-z0-9_-]*",
        RegexOptions.Compiled | RegexOptions.CultureInvariant,
        RegexTimeout);

    private static readonly Regex LoopbackHostRegex = new(
        @"(?i)\b(?:localhost|127(?:\.\d{1,3}){3}|\[::1\])(?::\d+)?",
        RegexOptions.Compiled | RegexOptions.CultureInvariant,
        RegexTimeout);

    private static readonly Regex SensitiveAssignmentRegex = new(
        @"(?i)\b(?:api[_-]?key|access[_-]?token|secret|password)\s*[:=]\s*" + SpanTail,
        RegexOptions.Compiled | RegexOptions.CultureInvariant,
        RegexTimeout);

    private static readonly Regex WhitespaceRegex = new(
        @"\s+",
        RegexOptions.Compiled | RegexOptions.CultureInvariant,
        RegexTimeout);

    public static string Build(
        SanitizedDebugInfoInput? input = null,
        SecretRedactor? redactor = null)
    {
        input ??= new SanitizedDebugInfoInput();
        var lines = new List<string>(16)
        {
            "Backseat Debug Info",
            $"Version: {SanitizeText(ResolveVersion(input.AppVersion))}",
        };

        string installMode = SanitizeText(input.InstallMode);
        if (installMode.Length > 0)
        {
            lines.Add($"Install mode: {installMode}");
        }

        lines.Add($"OS: {SanitizeText(ResolveOs(input.OsVersion, input.Architecture))}");
        lines.Add($".NET runtime: {SanitizeText(ResolveRuntime(input.DotNetRuntime))}");

        string gameLine = FormatGame(input.GameName, input.ProfileKey);
        lines.Add($"Game: {gameLine}");

        string provider = SanitizeName(input.ProviderId);
        bool isLocal = string.Equals(provider, LlmProviderCatalog.Local, StringComparison.OrdinalIgnoreCase);
        string providerLine = isLocal
            ? "local (loopback)"
            : provider.Length > 0 ? provider : "Unknown";
        lines.Add($"AI provider: {providerLine}");

        string model = SanitizeName(input.Model);
        lines.Add($"Model: {(model.Length > 0 ? model : "(not set)")}");

        string sttEngine = SanitizeName(input.SttEngine);
        lines.Add($"STT engine: {(sttEngine.Length > 0 ? sttEngine : "Whisper")}");
        string sttModel = SanitizeName(input.SttModel);
        lines.Add($"STT model: {(sttModel.Length > 0 ? sttModel : "(not set)")}");

        string ttsEngine = SanitizeName(input.TtsEngine);
        lines.Add($"TTS engine: {(ttsEngine.Length > 0 ? ttsEngine : "Unknown")}");
        string ttsVoice = SanitizeName(input.TtsVoice);
        lines.Add($"TTS voice: {(ttsVoice.Length > 0 ? ttsVoice : "(not set)")}");

        lines.Add($"Theme: {ResolveTheme(input.Theme)}");
        lines.Add($"Auto-compact: {(input.AutoCompact ? "On" : "Off")}");

        string combined = string.Join('\n', lines);
        return ScrubFinal(combined, redactor ?? SecretRedactor.Shared);
    }

    private static string ResolveVersion(string? overrideVersion)
    {
        if (!string.IsNullOrWhiteSpace(overrideVersion))
        {
            return overrideVersion.Trim();
        }

        return CliParser.ResolveVersion();
    }

    private static string ResolveOs(string? overrideOs, string? overrideArchitecture)
    {
        string architecture = string.IsNullOrWhiteSpace(overrideArchitecture)
            ? RuntimeInformation.OSArchitecture.ToString()
            : overrideArchitecture.Trim();

        string os;
        if (!string.IsNullOrWhiteSpace(overrideOs))
        {
            os = overrideOs.Trim();
        }
        else if (RuntimeInformation.IsOSPlatform(OSPlatform.Windows))
        {
            os = RuntimeInformation.OSDescription.Trim();
            if (os.StartsWith("Microsoft ", StringComparison.OrdinalIgnoreCase))
            {
                os = os["Microsoft ".Length..];
            }

            if (os.Length == 0 || !os.StartsWith("Windows", StringComparison.OrdinalIgnoreCase))
            {
                Version version = Environment.OSVersion.Version;
                os = $"Windows {version.Major}.{version.Minor}.{version.Build}";
            }
        }
        else
        {
            os = RuntimeInformation.OSDescription.Trim();
            if (os.Length == 0)
            {
                os = RuntimeInformation.OSArchitecture.ToString();
            }
        }

        return $"{os} ({architecture})";
    }

    private static string ResolveRuntime(string? overrideRuntime)
    {
        return string.IsNullOrWhiteSpace(overrideRuntime)
            ? RuntimeInformation.FrameworkDescription
            : overrideRuntime.Trim();
    }

    private static string FormatGame(string? gameName, string? profileKey)
    {
        string name = SanitizeName(gameName);
        string key = SanitizeName(profileKey);
        if (name.Length > 0
            && key.Length > 0
            && !string.Equals(name, key, StringComparison.OrdinalIgnoreCase))
        {
            return $"{name} ({key})";
        }

        if (name.Length > 0)
        {
            return name;
        }

        return key.Length > 0 ? key : "Unknown";
    }

    private static string ResolveTheme(string? rawTheme)
    {
        string sanitized = SanitizeText(rawTheme);
        if (sanitized.Length == 0)
        {
            return ThemeCatalog.GetDescriptor(null).Label;
        }

        return ThemeCatalog.IsKnownTheme(sanitized)
            ? ThemeCatalog.GetDescriptor(sanitized).Label
            : sanitized;
    }

    private static string SanitizeName(string? raw)
    {
        string text = SanitizeText(raw, maxLength: 400);
        if (text.Length == 0)
        {
            return string.Empty;
        }

        bool pathLike = text.Contains('\\')
            || text.StartsWith('/')
            || text.StartsWith("~/", StringComparison.Ordinal)
            || text.StartsWith(RedactedPath, StringComparison.OrdinalIgnoreCase)
            || (text.Length >= 2 && char.IsLetter(text[0]) && text[1] == ':');
        if (pathLike)
        {
            int lastSlash = text.LastIndexOfAny(['\\', '/']);
            if (lastSlash >= 0 && lastSlash < text.Length - 1)
            {
                text = text[(lastSlash + 1)..];
            }
            else if (text.StartsWith(RedactedPath, StringComparison.OrdinalIgnoreCase))
            {
                return RedactedPath;
            }
        }

        text = text.Trim();
        if (text.Length > MaxFieldLength)
        {
            text = text[..MaxFieldLength].TrimEnd();
        }

        return text;
    }

    private static string SanitizeText(string? raw, int maxLength = MaxFieldLength)
    {
        if (string.IsNullOrWhiteSpace(raw))
        {
            return string.Empty;
        }

        if (raw.Length > MaxRawFieldLength)
        {
            raw = raw[..MaxRawFieldLength];
        }

        var builder = new StringBuilder(raw.Length);
        foreach (char c in raw)
        {
            builder.Append(char.IsControl(c) ? ' ' : c);
        }

        string text = builder.ToString();
        text = FileUriRegex.Replace(text, RedactedPath);
        text = HttpUrlRegex.Replace(text, Redacted);
        text = WindowsDrivePathRegex.Replace(text, RedactedPath);
        text = UncPathRegex.Replace(text, RedactedPath);
        text = PosixHomePathRegex.Replace(text, RedactedPath);
        text = TildeHomePathRegex.Replace(text, RedactedPath);
        text = AuthorizationHeaderRegex.Replace(text, Redacted);
        text = GoogleApiKeyHeaderRegex.Replace(text, Redacted);
        text = BearerTokenRegex.Replace(text, Redacted);
        text = SkKeyRegex.Replace(text, Redacted);
        text = GeminiKeyRegex.Replace(text, Redacted);
        text = LoopbackHostRegex.Replace(text, Redacted);
        text = SensitiveAssignmentRegex.Replace(text, Redacted);
        text = WhitespaceRegex.Replace(text, " ").Trim();
        if (text.Length > maxLength)
        {
            text = text[..maxLength].TrimEnd();
        }

        return text;
    }

    private static string ScrubFinal(string text, SecretRedactor redactor)
    {
        string result = redactor.Redact(text);
        result = FileUriRegex.Replace(result, RedactedPath);
        result = HttpUrlRegex.Replace(result, Redacted);
        result = WindowsDrivePathRegex.Replace(result, RedactedPath);
        result = UncPathRegex.Replace(result, RedactedPath);
        result = PosixHomePathRegex.Replace(result, RedactedPath);
        result = TildeHomePathRegex.Replace(result, RedactedPath);
        result = AuthorizationHeaderRegex.Replace(result, Redacted);
        result = GoogleApiKeyHeaderRegex.Replace(result, Redacted);
        result = BearerTokenRegex.Replace(result, Redacted);
        result = SkKeyRegex.Replace(result, Redacted);
        result = GeminiKeyRegex.Replace(result, Redacted);
        result = LoopbackHostRegex.Replace(result, Redacted);
        result = SensitiveAssignmentRegex.Replace(result, Redacted);
        result = ScrubCurrentIdentity(result);
        result = result.Replace('\u2014', '-');
        return result.TrimEnd();
    }

    private static string ScrubCurrentIdentity(string text)
    {
        try
        {
            return ScrubIdentityText(text, Environment.UserName, Environment.MachineName);
        }
        catch (Exception ex) when (
            ex is PlatformNotSupportedException
                or InvalidOperationException
                or System.Security.SecurityException)
        {
            return text;
        }
    }

    internal static string ScrubIdentityText(string text, string? userName, string? machineName)
    {
        if (string.IsNullOrEmpty(text))
        {
            return string.Empty;
        }

        var tokens = new List<string>(2);
        AddIdentityToken(tokens, machineName);
        AddIdentityToken(tokens, userName);
        if (tokens.Count == 0)
        {
            return text;
        }

        tokens.Sort(static (left, right) => right.Length.CompareTo(left.Length));
        var pattern = new StringBuilder();
        foreach (string token in tokens)
        {
            if (pattern.Length > 0)
            {
                pattern.Append('|');
            }

            string escaped = Regex.Escape(token);
            if (token.Length >= 3)
            {
                pattern.Append(escaped);
            }
            else
            {
                pattern.Append(@"(?<![A-Za-z0-9])")
                    .Append(escaped)
                    .Append(@"(?![A-Za-z0-9])");
            }
        }

        return Regex.Replace(
            text,
            pattern.ToString(),
            Redacted,
            RegexOptions.IgnoreCase | RegexOptions.CultureInvariant,
            RegexTimeout);
    }

    private static void AddIdentityToken(List<string> tokens, string? rawToken)
    {
        if (string.IsNullOrWhiteSpace(rawToken))
        {
            return;
        }

        string token = rawToken.Trim();
        if (token.Length == 0)
        {
            return;
        }

        foreach (string existing in tokens)
        {
            if (string.Equals(existing, token, StringComparison.OrdinalIgnoreCase))
            {
                return;
            }
        }

        tokens.Add(token);
    }
}
