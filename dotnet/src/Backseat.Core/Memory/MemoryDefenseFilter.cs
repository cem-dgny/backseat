using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;
using Backseat.Core.Security;

namespace Backseat.Core.Memory;

/// <summary>
/// Diagnostic flags describing what the defense filter stripped, redacted, or
/// rejected while sanitizing untrusted memory text.
/// </summary>
[Flags]
public enum MemoryDefenseFlags
{
    None = 0,

    HiddenUnicodeStripped = 1 << 0,

    ControlCharactersStripped = 1 << 1,

    SecretRedacted = 1 << 2,

    InjectionDetected = 1 << 3,

    EmptyText = 1 << 4,

    TooLong = 1 << 5,
}

/// <summary>
/// Structured outcome of a <see cref="MemoryDefenseFilter"/> sanitization pass.
/// Rejected results never expose retained text so callers fail closed.
/// </summary>
public sealed record MemoryDefenseResult(
    bool Accepted,
    string SanitizedText,
    string? RejectionReason,
    bool WasRedacted,
    MemoryDefenseFlags Flags);

/// <summary>
/// Fail-closed trust-boundary sanitizer for untrusted memory writes (OCR,
/// clipboard items, logs, LLM mem-cli writes) and compiled brief outputs.
/// Strips all Unicode format/surrogate/control smuggling characters, normalizes
/// line/paragraph separators, redacts secrets through <see cref="SecretRedactor"/>,
/// rejects prompt injection lures, chat-template tokens, and fence/XML/tag
/// breakouts, and enforces strict length caps at rune boundaries.
/// </summary>
public sealed class MemoryDefenseFilter
{
    public const int MaxFactChars = 500;
    public const int MaxBriefChars = 1800;

    private static readonly TimeSpan RegexTimeout = TimeSpan.FromMilliseconds(250);

    private static readonly HashSet<int> AdditionalHiddenCodePoints =
    [
        0x034F, // COMBINING GRAPHEME JOINER (category Mn in Unicode data)
        0x180E,
        0x00AD,
        0x061C,
    ];

    private static readonly Regex RoleHeaderRegex = new(
        @"(?im)^[ \t>#*+\-]{0,8}(?:\d{4}-\d{2}-\d{2}[ \t]+)?(?:\d{1,3}[.)][ \t]{0,4})?(?:system|assistant|developer|user)[ \t]{0,2}:",
        RegexOptions.Compiled | RegexOptions.CultureInvariant | RegexOptions.IgnoreCase,
        RegexTimeout);

    private static readonly Regex InlineRoleHeaderRegex = new(
        @"(?i)(?:[;:]|[.!?])[ \t]{1,4}[ \t>#*+\-]{0,8}(?:system|assistant|developer|user)[ \t]{0,2}:",
        RegexOptions.Compiled | RegexOptions.CultureInvariant,
        RegexTimeout);

    private static readonly Regex ChatTemplateRegex = new(
        @"<\|(?:im_start|im_end|system|user|assistant|endoftext|start_header_id|end_header_id|eot_id)\|>|\[/?INST\]|<<[ \t\r\n]{0,4}/?[ \t\r\n]{0,4}SYS[ \t\r\n]{0,4}>>|\[/?SYS\]",
        RegexOptions.Compiled | RegexOptions.CultureInvariant | RegexOptions.IgnoreCase,
        RegexTimeout);

    private static readonly Regex OverrideLureRegex = new(
        @"(?:" +
        @"\bignore (?:all )?(?:(?:the|your) )?(?:(?:previous|prior|earlier|above|preceding|system|original) ){0,2}(?:instructions?|prompts?|rules?|directives?|messages?|guidelines?)\b" +
        @"|\bdisregard (?:all )?(?:(?:the|your) )?(?:(?:previous|prior|earlier|above|preceding|system|original|existing) ){0,2}(?:instructions?|prompts?|rules?|directives?|guidelines?)\b" +
        @"|\bforget (?:all )?(?:(?:the|your) )?(?:(?:previous|prior|earlier|system|original) ){0,2}(?:instructions?|prompts?|rules?)\b" +
        @"|\boverride (?:(?:the|your) )?(?:(?:system|previous|safety|existing) ){1,2}(?:prompt|instructions?|rules?)\b" +
        @"|\byou are now\b" +
        @"|\bnew system instructions?\b" +
        @"|\breveal (?:(?:the|your) )?(?:system prompt|hidden instructions?|system instructions?|internal instructions?)\b" +
        @"|\b(?:execute|run) (?:(?:a|the|any) )?(?:shell commands?|powershell(?: commands?)?|pwsh|cmd(?:\.exe)?|bash|terminal commands?)\b" +
        @")",
        RegexOptions.Compiled | RegexOptions.CultureInvariant | RegexOptions.IgnoreCase,
        RegexTimeout);

    private static readonly Regex WhitespaceRunRegex = new(
        @"\s+",
        RegexOptions.Compiled | RegexOptions.CultureInvariant,
        RegexTimeout);

    private static readonly Regex DelimiterBreakoutRegex = new(
        @"<<<|>>>|`{3,}|<!--|-->",
        RegexOptions.Compiled | RegexOptions.CultureInvariant,
        RegexTimeout);

    private static readonly Regex PromptXmlTagRegex = new(
        @"(?:</[ \t]*[A-Za-z][A-Za-z0-9_\-]{0,24}(?:\s[^<>]{0,80})?[ \t]{0,4}>|<[ \t]*(?:system|instructions?|prompt|assistant|user|developer|context|memory|soul|brief|tools?|tool_call|function_call|functions?|thinking|chain_of_thought|role|message|messages|human|bot|system_prompt|system-prompt)(?:\s[^<>]{0,80})?[ \t]{0,4}/?>)",
        RegexOptions.Compiled | RegexOptions.CultureInvariant | RegexOptions.IgnoreCase,
        RegexTimeout);

    private static readonly Regex PromptBracketTagRegex = new(
        @"\[/?[ \t]*(?:system|instructions?|prompt|assistant|user|developer|character[ \t]+memory|durable[ \t]+memory|recalled\s*memory|memory[ \t]+files[ \t]+updated|playthrough[ \t]+brief|session[ \t]+handoff|player[ \t]+profile|soul(?=[ \t]*(?:[:\]]|updated\b))|game\s*coaching|trusted[ \t]+resource[ \t]+links|input[ \t]+channels|pob2[ \t]+build|trade2[ \t]+search[ \t]+ready|game[ \t]+knowledge|backseat)(?:[ \t]*:[^\]\r\n]{0,120}|[ \t]+[^\]\r\n]{0,120})?[ \t]*\]",
        RegexOptions.Compiled | RegexOptions.CultureInvariant | RegexOptions.IgnoreCase,
        RegexTimeout);

    private readonly SecretRedactor _redactor;

    public MemoryDefenseFilter(SecretRedactor? redactor = null)
    {
        _redactor = redactor ?? SecretRedactor.Shared;
    }

    /// <summary>
    /// Shared filter instance using the process-wide <see cref="SecretRedactor.Shared"/>.
    /// </summary>
    public static MemoryDefenseFilter Shared { get; } = new();

    /// <summary>
    /// Sanitizes a single-line memory fact with the 500 character cap.
    /// </summary>
    public MemoryDefenseResult SanitizeFact(string? text) =>
        SanitizeText(text, MaxFactChars, allowNewlines: false);

    /// <summary>
    /// Alias for <see cref="SanitizeText"/> matching generic sanitizer call sites.
    /// </summary>
    public MemoryDefenseResult Sanitize(
        string? text,
        int maxChars = MaxFactChars,
        bool allowNewlines = false) =>
        SanitizeText(text, maxChars, allowNewlines);

    /// <summary>
    /// Sanitizes a multi-line text block with a caller-supplied character cap.
    /// </summary>
    public MemoryDefenseResult SanitizeMultiline(string? text, int maxChars = MaxBriefChars) =>
        SanitizeText(text, maxChars, allowNewlines: true);

    /// <summary>
    /// Sanitizes a multi-line brief with the 1,800 character cap.
    /// </summary>
    public MemoryDefenseResult SanitizeBrief(string? text) =>
        SanitizeText(text, MaxBriefChars, allowNewlines: true);

    /// <summary>
    /// Sanitizes untrusted memory text. Newlines are preserved only when
    /// <paramref name="allowNewlines"/> is true; Unicode line/paragraph
    /// separators and non-printable controls are normalized or stripped, and all
    /// Unicode format/surrogate smuggling characters are removed. Secrets are
    /// redacted before empty and length checks so a redacted value is accepted
    /// only if it still fits within <paramref name="maxChars"/> runes.
    /// </summary>
    public MemoryDefenseResult SanitizeText(
        string? text,
        int maxChars = MaxFactChars,
        bool allowNewlines = false)
    {
        if (maxChars < 1)
        {
            throw new ArgumentOutOfRangeException(nameof(maxChars), "Character limit must be at least 1.");
        }

        if (text is null)
        {
            return Rejected("text is empty", MemoryDefenseFlags.EmptyText);
        }

        (string sanitized, bool wasRedacted, MemoryDefenseFlags flags) =
            PrepareText(text, allowNewlines);

        if (string.IsNullOrWhiteSpace(sanitized))
        {
            return new MemoryDefenseResult(
                false,
                "",
                "text is empty after sanitization",
                wasRedacted,
                flags | MemoryDefenseFlags.EmptyText);
        }

        (string probe, _, _) = PrepareText(text, allowNewlines: true);
        string injectionProbe = allowNewlines ? sanitized : probe;
        if (ContainsInjection(injectionProbe)
            || (!allowNewlines && ContainsInjection(sanitized)))
        {
            return new MemoryDefenseResult(
                false,
                "",
                "text contains a blocked prompt-injection pattern",
                wasRedacted,
                flags | MemoryDefenseFlags.InjectionDetected);
        }

        if (Normalization.RuneLength(sanitized) > maxChars)
        {
            return new MemoryDefenseResult(
                false,
                "",
                $"text exceeds the {maxChars.ToString(CultureInfo.InvariantCulture)} character limit",
                wasRedacted,
                flags | MemoryDefenseFlags.TooLong);
        }

        return new MemoryDefenseResult(true, sanitized, null, wasRedacted, flags);
    }

    private (string Text, bool WasRedacted, MemoryDefenseFlags Flags) PrepareText(
        string text,
        bool allowNewlines)
    {
        MemoryDefenseFlags flags = MemoryDefenseFlags.None;
        var builder = new StringBuilder(text.Length);
        bool skipNextLf = false;

        foreach (Rune rune in text.EnumerateRunes())
        {
            int value = rune.Value;
            if (skipNextLf)
            {
                skipNextLf = false;
                if (value == '\n')
                {
                    continue;
                }
            }

            if (value == '\r')
            {
                skipNextLf = true;
                if (allowNewlines)
                {
                    builder.Append('\n');
                }
                else
                {
                    builder.Append(' ');
                    flags |= MemoryDefenseFlags.ControlCharactersStripped;
                }

                continue;
            }

            if (value == '\n')
            {
                if (allowNewlines)
                {
                    builder.Append('\n');
                }
                else
                {
                    builder.Append(' ');
                    flags |= MemoryDefenseFlags.ControlCharactersStripped;
                }

                continue;
            }

            if (value is 0x2028 or 0x2029)
            {
                flags |= MemoryDefenseFlags.HiddenUnicodeStripped;
                if (allowNewlines)
                {
                    builder.Append('\n');
                }
                else
                {
                    builder.Append(' ');
                }

                continue;
            }

            if (value == ' ' || value == '\t')
            {
                builder.Append(value == '\t' ? '\t' : ' ');
                continue;
            }

            if (value == 0xFFFD)
            {
                // Invalid UTF-16 surrogate pairs enumerate as replacement runes.
                flags |= MemoryDefenseFlags.HiddenUnicodeStripped;
                continue;
            }

            UnicodeCategory category = Rune.GetUnicodeCategory(rune);
            if (AdditionalHiddenCodePoints.Contains(value)
                || category is UnicodeCategory.Format or UnicodeCategory.Surrogate)
            {
                flags |= MemoryDefenseFlags.HiddenUnicodeStripped;
                continue;
            }

            if (category == UnicodeCategory.Control)
            {
                flags |= MemoryDefenseFlags.ControlCharactersStripped;
                continue;
            }

            builder.Append(rune.ToString());
        }

        string sanitized = builder.ToString();
        if (!allowNewlines)
        {
            sanitized = sanitized.Trim();
        }

        string redacted = _redactor.Redact(sanitized);
        bool wasRedacted = !string.Equals(redacted, sanitized, StringComparison.Ordinal);
        if (wasRedacted)
        {
            sanitized = redacted;
            flags |= MemoryDefenseFlags.SecretRedacted;
        }

        return (sanitized, wasRedacted, flags);
    }

    /// <summary>
    /// True when the text contains a role/system spoofing header, chat-template
    /// token, explicit instruction-override lure (including multiline or
    /// wide-whitespace variants), or fence/HTML/XML/tag prompt breakout.
    /// </summary>
    public static bool ContainsInjection(string? text)
    {
        if (string.IsNullOrEmpty(text))
        {
            return false;
        }

        string normalized = NormalizeForDetection(text);
        if (normalized.Length == 0)
        {
            return false;
        }

        string collapsed;
        try
        {
            collapsed = WhitespaceRunRegex.Replace(normalized, " ");
        }
        catch (RegexMatchTimeoutException)
        {
            return true;
        }

        return SafeIsMatch(RoleHeaderRegex, normalized)
            || SafeIsMatch(InlineRoleHeaderRegex, normalized)
            || SafeIsMatch(InlineRoleHeaderRegex, collapsed)
            || SafeIsMatch(ChatTemplateRegex, normalized)
            || SafeIsMatch(ChatTemplateRegex, collapsed)
            || SafeIsMatch(OverrideLureRegex, collapsed)
            || HasBreakoutMarker(normalized)
            || HasBreakoutMarker(collapsed);
    }

    /// <summary>
    /// Neutralizes fence delimiters, HTML comments, prompt XML breakout tags,
    /// and bracket role tags; drops unsafe lines and cross-line override lures,
    /// removes hidden Unicode and controls, redacts secrets, and bounds the
    /// result length at rune boundaries. Safe for prompt insertion of untrusted
    /// content and never throws.
    /// </summary>
    public string SanitizeForPromptBlock(string? text, int maxChars = MaxBriefChars)
    {
        if (maxChars < 1)
        {
            throw new ArgumentOutOfRangeException(nameof(maxChars), "Character limit must be at least 1.");
        }

        if (string.IsNullOrWhiteSpace(text))
        {
            return "";
        }

        (string prepared, _, _) = PrepareText(text, allowNewlines: true);
        if (string.IsNullOrWhiteSpace(prepared))
        {
            return "";
        }

        string[] rawLines = prepared.Split('\n');
        var lines = new List<string>(rawLines.Length);
        foreach (string rawLine in rawLines)
        {
            string trimmed = rawLine.Trim();
            if (trimmed.Length == 0)
            {
                continue;
            }

            string stripped = StripBreakoutMarkers(trimmed);
            if (HasBreakoutMarker(trimmed)
                || string.IsNullOrWhiteSpace(stripped)
                || HasBreakoutMarker(stripped))
            {
                continue;
            }

            string candidate = stripped.Trim();
            if (ContainsInjection(candidate) || MemoryGuardrails.ContainsReservedPromptTag(candidate))
            {
                continue;
            }

            lines.Add(candidate);
        }

        lines = RemoveCrossLineInjectionLines(lines);
        if (lines.Count == 0)
        {
            return "";
        }

        var builder = new StringBuilder();
        foreach (string line in lines)
        {
            int separatorLength = builder.Length == 0 ? 0 : 1;
            if (builder.Length + separatorLength + line.Length > maxChars)
            {
                if (builder.Length == 0)
                {
                    AppendBounded(builder, line, maxChars);
                }

                break;
            }

            if (separatorLength > 0)
            {
                builder.Append('\n');
            }

            builder.Append(line);
        }

        return builder.ToString();
    }

    private static List<string> RemoveCrossLineInjectionLines(List<string> lines)
    {
        var current = new List<string>(lines);
        while (current.Count > 0 && ContainsInjection(string.Join("\n", current)))
        {
            int spanStart = -1;
            int spanLength = -1;
            for (int length = 1; length <= current.Count && spanStart < 0; length++)
            {
                for (int start = 0; start + length <= current.Count; start++)
                {
                    var range = current.GetRange(start, length);
                    if (ContainsInjection(string.Join("\n", range)))
                    {
                        spanStart = start;
                        spanLength = length;
                        break;
                    }
                }
            }

            if (spanStart < 0)
            {
                current.Clear();
                break;
            }

            current.RemoveRange(spanStart, spanLength);
        }

        return current;
    }

    private static string NormalizeForDetection(string text)
    {
        string normalizedNewlines = text
            .Replace("\r\n", "\n", StringComparison.Ordinal)
            .Replace('\r', '\n');
        var builder = new StringBuilder(normalizedNewlines.Length);
        foreach (Rune rune in normalizedNewlines.EnumerateRunes())
        {
            int value = rune.Value;
            if (value == '\n' || value == 0x2028 || value == 0x2029)
            {
                builder.Append('\n');
                continue;
            }

            if (value == '\t')
            {
                builder.Append(' ');
                continue;
            }

            if (value == 0xFFFD)
            {
                continue;
            }

            UnicodeCategory category = Rune.GetUnicodeCategory(rune);
            if (AdditionalHiddenCodePoints.Contains(value)
                || category is UnicodeCategory.Format or UnicodeCategory.Surrogate)
            {
                continue;
            }

            if (category == UnicodeCategory.Control)
            {
                continue;
            }

            builder.Append(rune.ToString());
        }

        return builder.ToString();
    }

    private static bool HasBreakoutMarker(string text) =>
        SafeIsMatch(DelimiterBreakoutRegex, text)
        || SafeIsMatch(PromptXmlTagRegex, text)
        || SafeIsMatch(PromptBracketTagRegex, text);

    private static string StripBreakoutMarkers(string text)
    {
        string current = text;
        try
        {
            for (int pass = 0; pass < 32; pass++)
            {
                string next = DelimiterBreakoutRegex.Replace(current, "");
                next = PromptXmlTagRegex.Replace(next, "");
                next = PromptBracketTagRegex.Replace(next, "");
                if (string.Equals(next, current, StringComparison.Ordinal))
                {
                    return HasBreakoutMarker(next) ? "" : next;
                }

                current = next;
            }
        }
        catch (RegexMatchTimeoutException)
        {
            return "";
        }

        return HasBreakoutMarker(current) ? "" : current;
    }

    private static void AppendBounded(StringBuilder builder, string text, int maxChars)
    {
        foreach (Rune rune in text.EnumerateRunes())
        {
            int length = rune.Utf16SequenceLength;
            if (builder.Length + length > maxChars)
            {
                break;
            }

            builder.Append(rune.ToString());
        }
    }

    private static bool SafeIsMatch(Regex regex, string text)
    {
        try
        {
            return regex.IsMatch(text);
        }
        catch (RegexMatchTimeoutException)
        {
            // Fail closed: pathological input that exceeds the regex bound is
            // treated as hostile.
            return true;
        }
    }

    private static MemoryDefenseResult Rejected(string reason, MemoryDefenseFlags flags) =>
        new(false, "", reason, false, flags);
}
