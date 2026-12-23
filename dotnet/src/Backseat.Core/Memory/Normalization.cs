using System.Diagnostics.CodeAnalysis;
using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using Backseat.Core.Contracts;

namespace Backseat.Core.Memory;

/// <summary>
/// Text normalization, prompt-marker protection, and JSON helpers shared by the
/// memory schema, renderer, and handoff codec. Mirrors Python memory/schema.py.
/// </summary>
public static partial class Normalization
{
    [GeneratedRegex(@"\[/?[A-Z][A-Z0-9 _-]{2,}\]", RegexOptions.CultureInvariant)]
    private static partial Regex PromptMarkerRegex();

    public static MemoryOpError ValidationError(string path, string message) =>
        new(MemoryErrorCodes.ValidationError, $"{path}: {message}");

    /// <summary>Unicode NFC, trim, collapse internal whitespace.</summary>
    public static string NormalizeText(string value)
    {
        if (string.IsNullOrEmpty(value))
        {
            return "";
        }

        string raw = value.Normalize(NormalizationForm.FormC);
        return string.Join(' ', raw.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));
    }

    /// <summary>Python casefold applied to normalized display text.</summary>
    public static string NormalizeKey(string value) => CaseFold(NormalizeText(value));

    public static string CaseFold(string value)
    {
        if (string.IsNullOrEmpty(value))
        {
            return "";
        }

        var builder = new StringBuilder(value.Length);
        foreach (Rune rune in value.EnumerateRunes())
        {
            switch (rune.Value)
            {
                case 0x00DF:
                case 0x1E9E:
                    builder.Append("ss");
                    break;
                case 0x00B5:
                    builder.Append('\u03BC');
                    break;
                case 0x0130:
                    builder.Append("i\u0307");
                    break;
                case 0x017F:
                    builder.Append('s');
                    break;
                case 0x0345:
                    builder.Append('\u03B9');
                    break;
                case 0x03C2:
                    builder.Append('\u03C3');
                    break;
                case 0xFB00:
                    builder.Append("ff");
                    break;
                case 0xFB01:
                    builder.Append("fi");
                    break;
                case 0xFB02:
                    builder.Append("fl");
                    break;
                case 0xFB03:
                    builder.Append("ffi");
                    break;
                case 0xFB04:
                    builder.Append("ffl");
                    break;
                case 0xFB05:
                case 0xFB06:
                    builder.Append("st");
                    break;
                default:
                    builder.Append(Rune.ToLowerInvariant(rune).ToString());
                    break;
            }
        }

        return builder.ToString();
    }

    public static bool HasControlCharacters(string value)
    {
        for (int i = 0; i < value.Length;)
        {
            UnicodeCategory category = CharUnicodeInfo.GetUnicodeCategory(value, i);
            if (category is UnicodeCategory.Control
                or UnicodeCategory.Format
                or UnicodeCategory.Surrogate
                or UnicodeCategory.PrivateUse
                or UnicodeCategory.OtherNotAssigned)
            {
                return true;
            }

            i += char.IsSurrogatePair(value, i) ? 2 : 1;
        }

        return false;
    }

    public static int RuneLength(string value)
    {
        if (string.IsNullOrEmpty(value))
        {
            return 0;
        }

        int count = 0;
        foreach (Rune _ in value.EnumerateRunes())
        {
            count++;
        }

        return count;
    }

    public static string TakeRunes(string value, int count)
    {
        if (string.IsNullOrEmpty(value) || count <= 0)
        {
            return "";
        }

        int seen = 0;
        int index = 0;
        while (index < value.Length && seen < count)
        {
            index += char.IsSurrogatePair(value, index) ? 2 : 1;
            seen++;
        }

        return seen < count ? value : value[..index];
    }

    public static bool HasReservedPromptMarkers(string? value)
    {
        if (string.IsNullOrEmpty(value))
        {
            return false;
        }

        return PromptMarkerRegex().IsMatch(value) || value.Contains("```", StringComparison.Ordinal);
    }

    public static void CheckPromptMarkers(string value, string path = "value")
    {
        if (HasReservedPromptMarkers(value))
        {
            throw ValidationError(path, "must not contain reserved prompt markers");
        }
    }

    public static string NormalizeDisplay(
        JsonNode? value,
        string path,
        int minLen = 1,
        int maxLen = 80,
        bool allowEmpty = false)
    {
        if (!JsonHelpers.TryGetString(value, out string? text) || text is null)
        {
            throw ValidationError(path, "must be a string");
        }

        return NormalizeDisplayString(text, path, minLen, maxLen, allowEmpty);
    }

    public static string NormalizeDisplay(
        string? value,
        string path,
        int minLen = 1,
        int maxLen = 80,
        bool allowEmpty = false)
    {
        if (value is null)
        {
            throw ValidationError(path, "must be a string");
        }

        return NormalizeDisplayString(value, path, minLen, maxLen, allowEmpty);
    }

    private static string NormalizeDisplayString(
        string value,
        string path,
        int minLen,
        int maxLen,
        bool allowEmpty)
    {
        string raw = value.Normalize(NormalizationForm.FormC);
        if (HasControlCharacters(raw))
        {
            throw ValidationError(path, "must not contain line breaks or control characters");
        }

        string normalized = string.Join(
            ' ',
            raw.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));
        if (normalized.Length == 0)
        {
            if (allowEmpty)
            {
                return "";
            }

            throw ValidationError(path, "must not be empty");
        }

        int length = RuneLength(normalized);
        if (length < minLen)
        {
            throw ValidationError(path, $"must be at least {minLen} characters");
        }

        if (length > maxLen)
        {
            throw ValidationError(path, $"must be at most {maxLen} characters");
        }

        CheckPromptMarkers(normalized, path);
        return normalized;
    }

    public static IReadOnlyList<string> SplitWhitespace(string? value)
    {
        if (string.IsNullOrEmpty(value))
        {
            return [];
        }

        return value.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
    }

    internal static string PythonStrip(string? value)
    {
        if (string.IsNullOrEmpty(value))
        {
            return "";
        }

        return value.Trim();
    }

    internal static string JsonScalarToString(JsonNode? node, string fallback = "")
    {
        if (node is null)
        {
            return fallback;
        }

        if (node is JsonValue value)
        {
            if (value.TryGetValue<string>(out string? text))
            {
                return text ?? "";
            }

            if (value.GetValueKind() == JsonValueKind.True)
            {
                return "True";
            }

            if (value.GetValueKind() == JsonValueKind.False)
            {
                return "False";
            }

            if (value.GetValueKind() == JsonValueKind.Null)
            {
                return fallback;
            }

            return value.ToJsonString();
        }

        return node.ToJsonString();
    }

    internal static string PythonStr(JsonNode? node)
    {
        if (node is null)
        {
            return "None";
        }

        if (node is JsonValue value)
        {
            if (value.TryGetValue<string>(out string? text))
            {
                return text ?? "";
            }

            if (value.GetValueKind() == JsonValueKind.Null)
            {
                return "None";
            }

            if (value.GetValueKind() == JsonValueKind.True)
            {
                return "True";
            }

            if (value.GetValueKind() == JsonValueKind.False)
            {
                return "False";
            }

            return value.ToJsonString();
        }

        return node.ToJsonString();
    }
}

internal static class JsonHelpers
{
    public static bool TryGetString(JsonNode? node, [NotNullWhen(true)] out string? value)
    {
        value = null;
        if (node is JsonValue jsonValue && jsonValue.TryGetValue<string>(out string? text))
        {
            value = text ?? "";
            return true;
        }

        return false;
    }

    public static bool TryGetInt(JsonNode? node, out int value)
    {
        value = 0;
        if (node is not JsonValue jsonValue)
        {
            return false;
        }

        JsonValueKind kind = jsonValue.GetValueKind();
        if (kind != JsonValueKind.Number)
        {
            return false;
        }

        string raw = jsonValue.ToJsonString();
        if (raw.Contains('.', StringComparison.Ordinal)
            || raw.Contains('e', StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }

        return jsonValue.TryGetValue(out value);
    }

    public static bool IsTruthy(JsonNode? node)
    {
        if (node is null)
        {
            return false;
        }

        if (node is JsonObject obj)
        {
            return obj.Count > 0;
        }

        if (node is JsonArray arr)
        {
            return arr.Count > 0;
        }

        if (node is JsonValue value)
        {
            JsonValueKind kind = value.GetValueKind();
            if (kind == JsonValueKind.Null)
            {
                return false;
            }

            if (kind == JsonValueKind.False)
            {
                return false;
            }

            if (kind == JsonValueKind.True)
            {
                return true;
            }

            if (kind == JsonValueKind.String)
            {
                return (value.TryGetValue<string>(out string? text) ? text : null)?.Length > 0;
            }

            if (kind == JsonValueKind.Number)
            {
                if (value.TryGetValue<decimal>(out decimal dec))
                {
                    return dec != 0m;
                }

                return true;
            }
        }

        return true;
    }

    public static bool JsonEquals(JsonNode? left, JsonNode? right)
    {
        if (ReferenceEquals(left, right))
        {
            return true;
        }

        if (left is null || right is null)
        {
            return false;
        }

        JsonValueKind leftKind = left.GetValueKind();
        JsonValueKind rightKind = right.GetValueKind();
        if (leftKind != rightKind)
        {
            return false;
        }

        switch (leftKind)
        {
            case JsonValueKind.Null:
                return true;
            case JsonValueKind.True:
            case JsonValueKind.False:
                return true;
            case JsonValueKind.String:
                return string.Equals(
                    left.GetValue<string>(),
                    right.GetValue<string>(),
                    StringComparison.Ordinal);
            case JsonValueKind.Number:
                if (left is JsonValue lv && right is JsonValue rv)
                {
                    if (lv.TryGetValue<decimal>(out decimal ld) && rv.TryGetValue<decimal>(out decimal rd))
                    {
                        return ld == rd;
                    }

                    if (lv.TryGetValue<double>(out double ldouble) && rv.TryGetValue<double>(out double rdouble))
                    {
                        return ldouble == rdouble;
                    }
                }

                return string.Equals(
                    left.ToJsonString(),
                    right.ToJsonString(),
                    StringComparison.Ordinal);
            case JsonValueKind.Array:
            {
                JsonArray la = (JsonArray)left;
                JsonArray ra = (JsonArray)right;
                if (la.Count != ra.Count)
                {
                    return false;
                }

                for (int i = 0; i < la.Count; i++)
                {
                    if (!JsonEquals(la[i], ra[i]))
                    {
                        return false;
                    }
                }

                return true;
            }

            case JsonValueKind.Object:
            {
                JsonObject lo = (JsonObject)left;
                JsonObject ro = (JsonObject)right;
                if (lo.Count != ro.Count)
                {
                    return false;
                }

                foreach (KeyValuePair<string, JsonNode?> pair in lo)
                {
                    if (!ro.TryGetPropertyValue(pair.Key, out JsonNode? rightValue))
                    {
                        return false;
                    }

                    if (!JsonEquals(pair.Value, rightValue))
                    {
                        return false;
                    }
                }

                return true;
            }

            default:
                return false;
        }
    }

    public static JsonArray CloneStringArray(IEnumerable<string> values)
    {
        var array = new JsonArray();
        foreach (string value in values)
        {
            array.Add(JsonValue.Create(value));
        }

        return array;
    }

    public static List<T> DedupeOrdered<T>(IEnumerable<T> items, Func<T, string> keySelector)
    {
        var list = new List<T>();
        var positions = new Dictionary<string, int>(StringComparer.Ordinal);
        foreach (T item in items)
        {
            string key = keySelector(item);
            if (positions.TryGetValue(key, out int position))
            {
                list[position] = item;
            }
            else
            {
                positions[key] = list.Count;
                list.Add(item);
            }
        }

        return list;
    }

    public static List<string> DedupeNames(IEnumerable<string> names)
    {
        return DedupeOrdered(names, Normalization.NormalizeKey);
    }
}
