using System.Globalization;
using System.Text.RegularExpressions;
using System.Text.Json.Nodes;
using Backseat.Core.Contracts;

namespace Backseat.Core.Memory;

/// <summary>
/// Lightweight provenance for structured character build facts.
/// Legacy character files without these fields deserialize as <see cref="FactConfidence.Observed"/>.
/// </summary>
public enum FactConfidence
{
    Observed = 0,
    Confirmed = 1,
    Unsure = 2,
}

/// <summary>
/// Distinguishes a reason the player explicitly stated from one Backseat inferred.
/// Inferred reasons are never presented as confirmed player intent.
/// </summary>
public enum IntentOrigin
{
    Unspecified = 0,
    ExplicitPlayer = 1,
    Inferred = 2,
}

/// <summary>
/// Reads, normalizes, and writes optional build provenance metadata inside
/// Character Memory JSON objects while remaining backward compatible with
/// legacy files that do not contain these keys.
/// </summary>
public static class BuildProvenance
{
    public const string ConfidenceKey = "confidence";
    public const string SourceKey = "source";
    public const string UpdatedAtKey = "updated_at";
    public const string UpdatedAtUtcKey = "updated_at_utc";
    public const string DeviationReasonKey = "deviation_reason";
    public const string NoteKey = "note";
    public const string IntentOriginKey = "intent_origin";
    public const string DeviationAtUtcKey = "deviation_at_utc";

    public const string SourceChat = "chat";
    public const string SourceManual = "manual";
    public const string SourcePob2 = "pob2";
    public const string SourceScreenshot = "screenshot";

    public const string WireConfirmed = "confirmed";
    public const string WireObserved = "observed";
    public const string WireUnsure = "unsure";
    public const string WireExplicitPlayer = "explicit_player";
    public const string WireInferred = "inferred";
    public const string WireUnspecified = "unspecified";

    private const string TimestampFormat = "yyyy-MM-ddTHH:mm:ss.fffZ";

    public static string ToWire(FactConfidence confidence) => confidence switch
    {
        FactConfidence.Confirmed => WireConfirmed,
        FactConfidence.Unsure => WireUnsure,
        _ => WireObserved,
    };

    public static bool TryParseConfidence(string? raw, out FactConfidence confidence)
    {
        confidence = FactConfidence.Observed;
        if (string.IsNullOrWhiteSpace(raw))
        {
            return false;
        }

        switch (raw.Trim().ToLowerInvariant())
        {
            case WireConfirmed:
            case "confirm":
                confidence = FactConfidence.Confirmed;
                return true;
            case WireUnsure:
            case "stale":
            case "unknown":
                confidence = FactConfidence.Unsure;
                return true;
            case WireObserved:
                confidence = FactConfidence.Observed;
                return true;
            default:
                return false;
        }
    }

    public static FactConfidence ParseConfidence(string? raw) =>
        TryParseConfidence(raw, out FactConfidence confidence)
            ? confidence
            : FactConfidence.Observed;

    public static string ToWire(IntentOrigin origin) => origin switch
    {
        IntentOrigin.ExplicitPlayer => WireExplicitPlayer,
        IntentOrigin.Inferred => WireInferred,
        _ => WireUnspecified,
    };

    public static bool TryParseIntentOrigin(string? raw, out IntentOrigin origin)
    {
        origin = IntentOrigin.Unspecified;
        if (string.IsNullOrWhiteSpace(raw))
        {
            return false;
        }

        switch (raw.Trim().ToLowerInvariant())
        {
            case WireExplicitPlayer:
            case "explicit":
            case "player":
                origin = IntentOrigin.ExplicitPlayer;
                return true;
            case WireInferred:
            case "infer":
                origin = IntentOrigin.Inferred;
                return true;
            case WireUnspecified:
                origin = IntentOrigin.Unspecified;
                return true;
            default:
                return false;
        }
    }

    public static IntentOrigin ParseIntentOrigin(string? raw)
    {
        if (TryParseIntentOrigin(raw, out IntentOrigin origin))
        {
            return origin;
        }

        return IntentOrigin.Unspecified;
    }

    public static string FormatTimestamp(DateTimeOffset value) =>
        value.ToUniversalTime().ToString(TimestampFormat, CultureInfo.InvariantCulture);

    public static DateTimeOffset? ParseTimestamp(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw))
        {
            return null;
        }

        if (DateTimeOffset.TryParse(
                raw.Trim(),
                CultureInfo.InvariantCulture,
                DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal,
                out DateTimeOffset parsed))
        {
            return parsed;
        }

        return null;
    }

    /// <summary>
    /// Sensible legacy default: explicit player channels are Confirmed, synced
    /// or captured channels are Observed.
    /// </summary>
    public static FactConfidence DefaultConfidenceForSource(string? source)
    {
        string normalized = (source ?? "").Trim().ToLowerInvariant();
        return normalized is "ui" or "manual" or "chat" or "voice"
            ? FactConfidence.Confirmed
            : FactConfidence.Observed;
    }

    public static FactConfidence ReadConfidence(JsonObject obj, FactConfidence fallback = FactConfidence.Observed)
    {
        if (obj.TryGetPropertyValue(ConfidenceKey, out JsonNode? node)
            && JsonHelpers.TryGetString(node, out string? raw)
            && TryParseConfidence(raw, out FactConfidence parsed))
        {
            return parsed;
        }

        return fallback;
    }

    public static string ReadSource(JsonObject obj, string fallback = "")
    {
        if (obj.TryGetPropertyValue(SourceKey, out JsonNode? node)
            && JsonHelpers.TryGetString(node, out string? raw)
            && !string.IsNullOrWhiteSpace(raw))
        {
            return raw.Trim();
        }

        return fallback;
    }

    public static DateTimeOffset? ReadUpdatedAtUtc(JsonObject obj)
    {
        if (obj.TryGetPropertyValue(UpdatedAtUtcKey, out JsonNode? utcNode)
            && JsonHelpers.TryGetString(utcNode, out string? utcRaw)
            && ParseTimestamp(utcRaw) is DateTimeOffset utc)
        {
            return utc;
        }

        if (obj.TryGetPropertyValue(UpdatedAtKey, out JsonNode? legacyNode)
            && JsonHelpers.TryGetString(legacyNode, out string? legacyRaw))
        {
            return ParseTimestamp(legacyRaw);
        }

        return null;
    }

    public static string ReadDeviationReason(JsonObject obj)
    {
        if (obj.TryGetPropertyValue(DeviationReasonKey, out JsonNode? node)
            && JsonHelpers.TryGetString(node, out string? raw))
        {
            return raw.Trim();
        }

        return "";
    }

    public static string ReadNote(JsonObject obj)
    {
        if (obj.TryGetPropertyValue(NoteKey, out JsonNode? node)
            && JsonHelpers.TryGetString(node, out string? raw))
        {
            return raw.Trim();
        }

        return "";
    }

    public static IntentOrigin ReadIntentOrigin(JsonObject obj)
    {
        if (obj.TryGetPropertyValue(IntentOriginKey, out JsonNode? node)
            && JsonHelpers.TryGetString(node, out string? raw)
            && TryParseIntentOrigin(raw, out IntentOrigin parsed))
        {
            return parsed;
        }

        return IntentOrigin.Unspecified;
    }

    public static bool HasProvenance(JsonObject obj) =>
        obj.ContainsKey(ConfidenceKey)
        || obj.ContainsKey(UpdatedAtUtcKey)
        || obj.ContainsKey(DeviationReasonKey)
        || obj.ContainsKey(NoteKey)
        || obj.ContainsKey(IntentOriginKey);

    public static string ConfidenceMarker(FactConfidence confidence) => confidence switch
    {
        FactConfidence.Confirmed => "[Confirmed]",
        FactConfidence.Unsure => "[Unsure]",
        _ => "[Observed]",
    };

    public static string IntentOriginLabel(IntentOrigin origin) => origin switch
    {
        IntentOrigin.ExplicitPlayer => "player stated",
        IntentOrigin.Inferred => "inferred",
        _ => "",
    };

    /// <summary>
    /// Resolves the intent origin written beside a reason. When the caller did
    /// not state an origin, a reason defaults to Inferred and is never promoted
    /// to ExplicitPlayer based on confidence. Callers must pass
    /// <see cref="IntentOrigin.ExplicitPlayer"/> explicitly for player-stated intent.
    /// </summary>
    public static IntentOrigin ResolveIntentOrigin(
        IntentOrigin requested,
        string? reason,
        FactConfidence confidence,
        bool confirmedByPlayer = false)
    {
        _ = confidence;
        if (requested != IntentOrigin.Unspecified)
        {
            return requested;
        }

        if (string.IsNullOrWhiteSpace(reason))
        {
            return IntentOrigin.Unspecified;
        }

        return confirmedByPlayer ? IntentOrigin.ExplicitPlayer : IntentOrigin.Inferred;
    }

    /// <summary>
    /// Removes stale deviation provenance when socket state no longer supports it.
    /// </summary>
    public static void RemoveDeviationMetadata(JsonObject target)
    {
        target.Remove(DeviationReasonKey);
        target.Remove(IntentOriginKey);
        target.Remove(DeviationAtUtcKey);
    }

    /// <summary>
    /// Single-line prompt-safe display sanitizer used for untrusted legacy JSON
    /// values and PoB2-derived names/supports/conflicts. Strips prompt markers
    /// and delimiter breakouts first so a name like "Spark [CHARACTER MEMORY]"
    /// keeps its safe remainder, then drops injection lures and control
    /// characters through <see cref="MemoryDefenseFilter"/> and caps at a rune boundary.
    /// </summary>
    public static string SanitizeUntrustedDisplay(string? raw, int maxChars)
    {
        if (string.IsNullOrWhiteSpace(raw) || maxChars < 1)
        {
            return "";
        }

        string stripped = StripPromptBreakoutMarkers(raw);
        if (string.IsNullOrWhiteSpace(stripped))
        {
            return "";
        }

        string sanitized = MemoryDefenseFilter.Shared.SanitizeForPromptBlock(stripped, maxChars);
        string collapsed = string.Join(
            ' ',
            sanitized.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));
        if (collapsed.Length == 0)
        {
            return "";
        }

        return Normalization.RuneLength(collapsed) > maxChars
            ? Normalization.TakeRunes(collapsed, maxChars)
            : collapsed;
    }

    private static readonly Regex PromptMarkerStripRegex = new(
        @"\[/?(?:[A-Z][A-Z0-9 _-]{1,}|(?:system|instructions?|prompt|assistant|user|developer|character\s+memory|durable\s+memory|recalled\s+memory|memory\s+files\s+updated|playthrough\s+brief|session\s+handoff|player\s+profile|soul|game\s+coaching|trusted\s+resource\s+links|input\s+channels|pob2\s+build|trade2\s+search\s+ready|game\s+knowledge|backseat)(?:\s*:[^\]\r\n]{0,120}|\s+[^\]\r\n]{0,120})?)\]",
        RegexOptions.Compiled | RegexOptions.CultureInvariant | RegexOptions.IgnoreCase,
        TimeSpan.FromMilliseconds(250));

    private static readonly Regex DelimiterStripRegex = new(
        @"<<<|>>>|`{3,}|<!--|-->|<\|[^|\r\n]{1,40}\|>|\[/?INST\]|<</?\s*SYS\s*>>|\[/?SYS\]|</?[A-Za-z][A-Za-z0-9_\-]{0,24}(?:\s[^<>]{0,80})?/?>",
        RegexOptions.Compiled | RegexOptions.CultureInvariant | RegexOptions.IgnoreCase,
        TimeSpan.FromMilliseconds(250));

    private static string StripPromptBreakoutMarkers(string raw)
    {
        string current = raw;
        for (int pass = 0; pass < 8; pass++)
        {
            string next;
            try
            {
                next = PromptMarkerStripRegex.Replace(current, " ");
                next = DelimiterStripRegex.Replace(next, " ");
            }
            catch (RegexMatchTimeoutException)
            {
                return "";
            }

            if (string.Equals(next, current, StringComparison.Ordinal))
            {
                return next;
            }

            current = next;
        }

        return current;
    }

    public static bool ContainsPromptInjection(string? value) =>
        !string.IsNullOrWhiteSpace(value) && MemoryDefenseFilter.ContainsInjection(value);

    /// <summary>
    /// Writes optional provenance fields onto an existing JSON object. A null
    /// or empty deviation reason does not erase an existing recorded reason.
    /// </summary>
    public static void ApplyMetadata(
        JsonObject target,
        FactConfidence confidence,
        string source,
        DateTimeOffset? updatedAtUtc,
        string? deviationReason = null,
        IntentOrigin intentOrigin = IntentOrigin.Unspecified,
        string? note = null)
    {
        target[ConfidenceKey] = JsonValue.Create(ToWire(confidence));
        if (!string.IsNullOrWhiteSpace(source))
        {
            target[SourceKey] = JsonValue.Create(source.Trim());
        }

        if (updatedAtUtc.HasValue)
        {
            string formatted = FormatTimestamp(updatedAtUtc.Value);
            target[UpdatedAtUtcKey] = JsonValue.Create(formatted);
            target[UpdatedAtKey] = JsonValue.Create(formatted);
        }

        if (!string.IsNullOrWhiteSpace(deviationReason))
        {
            target[DeviationReasonKey] = JsonValue.Create(deviationReason.Trim());
            target[DeviationAtUtcKey] = updatedAtUtc.HasValue
                ? JsonValue.Create(FormatTimestamp(updatedAtUtc.Value))
                : target[DeviationAtUtcKey]?.DeepClone();
            IntentOrigin resolved = intentOrigin != IntentOrigin.Unspecified
                ? intentOrigin
                : ReadIntentOrigin(target);
            if (resolved != IntentOrigin.Unspecified)
            {
                target[IntentOriginKey] = JsonValue.Create(ToWire(resolved));
            }
        }
        else if (intentOrigin != IntentOrigin.Unspecified)
        {
            target[IntentOriginKey] = JsonValue.Create(ToWire(intentOrigin));
        }

        if (!string.IsNullOrWhiteSpace(note))
        {
            target[NoteKey] = JsonValue.Create(note.Trim());
        }
    }

    public static FactConfidence FromConfidenceWireOrThrow(string? raw)
    {
        if (TryParseConfidence(raw, out FactConfidence parsed))
        {
            return parsed;
        }

        throw new MemoryOpError(
            MemoryErrorCodes.ValidationError,
            "confidence must be confirmed, observed, or unsure");
    }

    public static IntentOrigin FromIntentOriginWireOrThrow(string? raw)
    {
        if (TryParseIntentOrigin(raw, out IntentOrigin parsed))
        {
            return parsed;
        }

        throw new MemoryOpError(
            MemoryErrorCodes.ValidationError,
            "intent_origin must be explicit_player, inferred, or unspecified");
    }
}
