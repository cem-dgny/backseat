using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;
using Backseat.Core.Imaging;
using Backseat.Core.Memory;
using Backseat.Core.Security;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;

namespace Backseat.Core.Packs.Runtime;

/// <summary>
/// Matches clipboard text against declarative Game Pack clipboard rules. Cheap
/// prefilters run before regex so rejected everyday copies stay near zero CPU,
/// and rejected clipboard contents are never logged.
/// </summary>
public sealed class GenericClipboardMatcher
{
    public const int MaxTemplateChars = 60;

    public const int MaxConsecutiveTimeouts = 3;

    private readonly ClipboardMatcherSpec _spec;
    private readonly ILogger _logger;
    private readonly string _displayName;
    private readonly List<CompiledRule> _rules = [];

    public GenericClipboardMatcher(ClipboardMatcherSpec spec, ILogger? logger = null)
    {
        ArgumentNullException.ThrowIfNull(spec);
        _spec = spec;
        _logger = logger ?? NullLogger.Instance;
        _displayName = (spec.DisplayName ?? "").Trim();
        MaxBytes = spec.MaxBytes <= 0
            ? StagingManager.MaxItemTextBytes
            : Math.Min(spec.MaxBytes, StagingManager.MaxItemTextBytes);

        if (spec.Rules is null)
        {
            return;
        }

        foreach (ClipboardRuleSpec rule in spec.Rules)
        {
            Regex? regex = null;
            string pattern = rule.Pattern ?? "";
            if (pattern.Length > 0)
            {
                try
                {
                    regex = new Regex(
                        pattern,
                        RegexOptions.CultureInvariant,
                        GamePackLimits.RegexMatchTimeout);
                }
                catch (ArgumentException ex)
                {
                    _logger.LogWarning(
                        "Ignoring invalid clipboard rule '{RuleId}' in '{Matcher}': {Reason}",
                        rule.Id,
                        _displayName,
                        ex.Message);
                }
            }

            _rules.Add(new CompiledRule
            {
                Id = rule.Id ?? "",
                Kind = rule.Kind ?? "",
                StartsWith = rule.StartsWith ?? "",
                ContainsAll = rule.ContainsAll is null ? [] : [.. rule.ContainsAll],
                Regex = regex,
                MinLength = rule.MinLength,
                MaxLength = rule.MaxLength,
                LabelTemplate = rule.LabelTemplate ?? "",
                DetailTemplate = rule.DetailTemplate ?? "",
                LlmPrefix = rule.LlmPrefix ?? "",
            });
        }
    }

    public string DisplayName => _displayName;

    public int MaxBytes { get; }

    public bool TryMatch(string? text, out PackClipboardMatch? match)
    {
        match = null;
        if (string.IsNullOrEmpty(text))
        {
            return false;
        }

        if (Encoding.UTF8.GetByteCount(text) > MaxBytes)
        {
            return false;
        }

        foreach (CompiledRule rule in _rules)
        {
            if (rule.Disabled || rule.Regex is null)
            {
                continue;
            }

            if (!PassesPrefilters(rule, text))
            {
                continue;
            }

            Match regexMatch;
            try
            {
                regexMatch = rule.Regex.Match(text);
                rule.ConsecutiveTimeouts = 0;
            }
            catch (RegexMatchTimeoutException)
            {
                rule.ConsecutiveTimeouts++;
                if (rule.ConsecutiveTimeouts >= MaxConsecutiveTimeouts)
                {
                    rule.Disabled = true;
                    _logger.LogWarning(
                        "Clipboard rule '{RuleId}' in '{Matcher}' timed out {Count} consecutive times and was disabled for this session.",
                        rule.Id,
                        _displayName,
                        rule.ConsecutiveTimeouts);
                }
                else
                {
                    _logger.LogWarning(
                        "Clipboard rule '{RuleId}' in '{Matcher}' timed out ({Count}/{Max}); continuing.",
                        rule.Id,
                        _displayName,
                        rule.ConsecutiveTimeouts,
                        MaxConsecutiveTimeouts);
                }

                continue;
            }
            catch (Exception ex) when (ex is ArgumentException or InvalidOperationException)
            {
                _logger.LogDebug(ex, "Clipboard rule '{RuleId}' failed while matching", rule.Id);
                continue;
            }

            if (!regexMatch.Success)
            {
                continue;
            }

            match = BuildMatch(rule, regexMatch, text);
            return true;
        }

        return false;
    }

    internal static string RenderTemplate(string? template, Match match, string text)
    {
        if (string.IsNullOrEmpty(template) || match is null)
        {
            return "";
        }

        var builder = new StringBuilder(template.Length + 16);
        int index = 0;
        while (index < template.Length)
        {
            char current = template[index];
            if (current == '$' && index + 1 < template.Length)
            {
                char next = template[index + 1];
                if (next >= '1' && next <= '6')
                {
                    int groupNumber = next - '0';
                    if (groupNumber < match.Groups.Count && match.Groups[groupNumber].Success)
                    {
                        builder.Append(match.Groups[groupNumber].Value);
                    }

                    index += 2;
                    continue;
                }
            }

            if (current == '{')
            {
                int close = template.IndexOf('}', index + 1);
                if (close > index)
                {
                    string inner = template[(index + 1)..close];
                    if (string.Equals(inner, "length", StringComparison.Ordinal))
                    {
                        builder.Append(text.Length.ToString(CultureInfo.InvariantCulture));
                        index = close + 1;
                        continue;
                    }

                    if (string.Equals(inner, "lines", StringComparison.Ordinal))
                    {
                        builder.Append(CountLines(text).ToString(CultureInfo.InvariantCulture));
                        index = close + 1;
                        continue;
                    }
                }
            }

            builder.Append(current);
            index++;
        }

        return builder.ToString();
    }

    private static bool PassesPrefilters(CompiledRule rule, string text)
    {
        if (rule.MinLength.HasValue && text.Length < rule.MinLength.Value)
        {
            return false;
        }

        if (rule.MaxLength.HasValue && text.Length > rule.MaxLength.Value)
        {
            return false;
        }

        if (rule.StartsWith.Length > 0
            && !text.StartsWith(rule.StartsWith, StringComparison.Ordinal))
        {
            return false;
        }

        foreach (string required in rule.ContainsAll)
        {
            if (!string.IsNullOrEmpty(required)
                && !text.Contains(required, StringComparison.Ordinal))
            {
                return false;
            }
        }

        return true;
    }

    private PackClipboardMatch BuildMatch(CompiledRule rule, Match regexMatch, string text)
    {
        string label = SanitizeTemplateResult(RenderTemplate(rule.LabelTemplate, regexMatch, text));
        if (label.Length == 0)
        {
            label = SanitizeTemplateResult(
                !string.IsNullOrWhiteSpace(rule.Kind) ? rule.Kind : _displayName);
        }

        if (label.Length == 0)
        {
            label = "Clipboard item";
        }

        string detail = SanitizeTemplateResult(RenderTemplate(rule.DetailTemplate, regexMatch, text));
        string llmPrefix = SanitizeLlmPrefix(rule.LlmPrefix);

        return new PackClipboardMatch
        {
            RuleId = rule.Id,
            Kind = rule.Kind,
            Label = label,
            Detail = detail,
            LlmPrefix = llmPrefix,
            Text = text,
        };
    }

    private static string SanitizeLlmPrefix(string? raw)
    {
        string prefix = (raw ?? "").Trim();
        if (prefix.Length == 0)
        {
            return "";
        }

        foreach (char ch in prefix)
        {
            if (char.IsControl(ch))
            {
                return "";
            }
        }

        if (MemoryGuardrails.ContainsReservedPromptTag(prefix)
            || MemoryGuardrails.ContainsOverridePrefix(prefix))
        {
            return "";
        }

        foreach (string reserved in GamePackLimits.ReservedPromptTagPrefixes)
        {
            if (prefix.Contains(reserved, StringComparison.OrdinalIgnoreCase))
            {
                return "";
            }
        }

        return prefix;
    }

    private static string SanitizeTemplateResult(string? raw)
    {
        if (string.IsNullOrEmpty(raw))
        {
            return "";
        }

        var builder = new StringBuilder(raw.Length);
        foreach (char ch in raw)
        {
            if (!char.IsControl(ch))
            {
                builder.Append(ch);
            }
        }

        string value = GenericLogTracker.StripPromptTags(builder.ToString());
        value = SecretRedactor.Shared.Redact(value).Trim();
        if (value.Length == 0)
        {
            return "";
        }

        return TruncateRunes(value, MaxTemplateChars);
    }

    private static int CountLines(string text)
    {
        if (string.IsNullOrEmpty(text))
        {
            return 0;
        }

        string normalized = text
            .Replace("\r\n", "\n", StringComparison.Ordinal)
            .Replace('\r', '\n');
        int lines = 1;
        foreach (char ch in normalized)
        {
            if (ch == '\n')
            {
                lines++;
            }
        }

        return lines;
    }

    private static string TruncateRunes(string value, int maxRunes)
    {
        if (value.Length <= maxRunes)
        {
            return value;
        }

        int count = 0;
        int index = 0;
        foreach (Rune rune in value.EnumerateRunes())
        {
            if (count >= maxRunes)
            {
                break;
            }

            index += rune.Utf16SequenceLength;
            count++;
        }

        return value[..index];
    }

    private sealed class CompiledRule
    {
        public string Id { get; init; } = "";

        public string Kind { get; init; } = "";

        public string StartsWith { get; init; } = "";

        public List<string> ContainsAll { get; init; } = [];

        public Regex? Regex { get; init; }

        public int? MinLength { get; init; }

        public int? MaxLength { get; init; }

        public string LabelTemplate { get; init; } = "";

        public string DetailTemplate { get; init; } = "";

        public string LlmPrefix { get; init; } = "";

        public int ConsecutiveTimeouts { get; set; }

        public bool Disabled { get; set; }
    }
}
