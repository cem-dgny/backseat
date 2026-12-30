using System.Globalization;
using System.Text.Json;
using Backseat.Core.Contracts;
using Backseat.Core.Security;

namespace Backseat.Core.Llm;

/// <summary>
/// Outcome of a zero-generation-cost provider connection test.
/// </summary>
public sealed record HttpConnectionTestResult(
    bool Ok,
    string Summary,
    IReadOnlyList<DiscoveredLlmModel> Models,
    string? ErrorCode = null,
    string? FriendlyHint = null);

/// <summary>
/// Direct HTTP multimodal LLM backend contract for optional BYOK providers.
/// </summary>
public interface IHttpLlmBackend : ILlmBackend
{
    string ProviderKey { get; }

    Task<HttpConnectionTestResult> TestConnectionAsync(
        string? overrideApiKey = null,
        CancellationToken ct = default);
}

/// <summary>
/// Well-known error codes surfaced by HTTP LLM backends.
/// </summary>
public static class HttpLlmErrorCodes
{
    public const string MissingKey = "missing_key";
    public const string Unauthorized = "unauthorized";
    public const string ModelNotFound = "model_not_found";
    public const string RateLimited = "rate_limited";
    public const string QuotaExhausted = "quota_exhausted";
    public const string BadRequest = "bad_request";
    public const string ServerError = "server_error";
    public const string Timeout = "timeout";
    public const string Network = "network";
    public const string InvalidResponse = "invalid_response";
    public const string Unknown = "unknown";
}

/// <summary>
/// Expected, user-facing HTTP provider failure. The message is always scrubbed
/// of API keys and auth headers before it is thrown.
/// </summary>
public sealed class HttpLlmException : InvalidOperationException
{
    public HttpLlmException(
        string errorCode,
        string message,
        string? friendlyHint = null,
        double? retryAfterSeconds = null,
        int? httpStatus = null,
        Exception? innerException = null)
        : base(message, innerException)
    {
        ErrorCode = string.IsNullOrWhiteSpace(errorCode) ? HttpLlmErrorCodes.Unknown : errorCode;
        FriendlyHint = friendlyHint;
        RetryAfterSeconds = retryAfterSeconds;
        HttpStatus = httpStatus;
    }

    public string ErrorCode { get; }

    public string? FriendlyHint { get; }

    public double? RetryAfterSeconds { get; }

    public int? HttpStatus { get; }
}

/// <summary>
/// Normalized token accounting from Gemini usageMetadata or OpenAI usage.
/// </summary>
public sealed record HttpTokenUsage(
    long InputTokens,
    long OutputTokens,
    long TotalTokens,
    long CacheReadTokens = 0,
    long CacheCreationTokens = 0,
    long ThinkingTokens = 0);

internal static class HttpLlmErrors
{
    public const string GroundingBillingHint =
        "Google Search grounding requires a billed Google AI Studio project. "
        + "Turn off Search grounding in Settings to keep using the free tier.";

    private const int MaxDetailLength = 300;

    public static string DisplayName(string providerKey) => providerKey switch
    {
        LlmProviderCatalog.Gemini => "Google Gemini",
        LlmProviderCatalog.OpenRouter => "OpenRouter",
        LlmProviderCatalog.OpenAi => "OpenAI",
        LlmProviderCatalog.Local => "Local LLM",
        _ => "the provider",
    };

    public static HttpLlmException MissingKey(string providerKey, SecretRedactor redactor)
    {
        string displayName = DisplayName(providerKey);
        string message = redactor.Redact(
            $"No API key saved for {displayName}. Paste a valid key and test again.");
        return new HttpLlmException(
            HttpLlmErrorCodes.MissingKey,
            message,
            "Open Settings -> AI & Model to save a key.");
    }

    public static HttpLlmException Timeout(string providerKey, SecretRedactor redactor)
    {
        string displayName = DisplayName(providerKey);
        return new HttpLlmException(
            HttpLlmErrorCodes.Timeout,
            redactor.Redact($"Couldn't reach {displayName}. Check your connection and try again."));
    }

    public static HttpLlmException Network(string providerKey, SecretRedactor redactor, Exception? inner = null)
    {
        string displayName = DisplayName(providerKey);
        return new HttpLlmException(
            HttpLlmErrorCodes.Network,
            redactor.Redact($"Couldn't reach {displayName}. Check your connection and try again."),
            innerException: inner);
    }

    public static HttpLlmException FromStatus(
        string providerKey,
        int status,
        string? body,
        string? retryAfterHeader,
        string? model,
        bool searchGrounding,
        SecretRedactor redactor,
        bool endpointMissingMessage = false)
    {
        string displayName = DisplayName(providerKey);
        string rawLower = (body ?? string.Empty).ToLowerInvariant();
        string detail = ScrubDetail(body, redactor);

        if (status is 401 or 403)
        {
            return new HttpLlmException(
                HttpLlmErrorCodes.Unauthorized,
                redactor.Redact(
                    $"That API key wasn't accepted by {displayName}. Paste a valid key and test again."),
                "Open Settings -> AI & Model and save a valid key.",
                httpStatus: status);
        }

        if (status == 404)
        {
            string message = endpointMissingMessage || string.IsNullOrWhiteSpace(model)
                ? $"Couldn't find the {displayName} API endpoint. Check the API base URL in Settings."
                : $"Model '{model!.Trim()}' isn't available for this key. Pick another model from the dropdown.";
            return new HttpLlmException(
                endpointMissingMessage ? HttpLlmErrorCodes.InvalidResponse : HttpLlmErrorCodes.ModelNotFound,
                redactor.Redact(message),
                "Refresh the model list and choose another model.",
                httpStatus: status);
        }

        if (status == 429)
        {
            bool quotaExhausted = IsQuotaExhausted(rawLower);
            if (quotaExhausted)
            {
                string quotaMessage = providerKey == LlmProviderCatalog.Gemini
                    ? "You've reached Google Gemini's free daily limit (resets at midnight Pacific). "
                        + "Try again tomorrow, switch to another provider, or add billing in Google AI Studio."
                    : $"You've reached {displayName}'s quota limit. Try again later, switch to another provider, "
                        + $"or check billing with {displayName}.";
                string? quotaHint = searchGrounding ? GroundingBillingHint : null;
                return new HttpLlmException(
                    HttpLlmErrorCodes.QuotaExhausted,
                    redactor.Redact(quotaMessage),
                    quotaHint,
                    httpStatus: status);
            }

            double? retryAfter = ParseRetryAfter(retryAfterHeader);
            string rateMessage = retryAfter is double waitSeconds
                ? $"Rate limit reached on {displayName}. Wait {FormatWait(waitSeconds)}s and try again."
                : $"Rate limit reached on {displayName}. Wait a moment and try again.";
            string? rateHint = searchGrounding ? GroundingBillingHint : null;
            return new HttpLlmException(
                HttpLlmErrorCodes.RateLimited,
                redactor.Redact(rateMessage),
                rateHint,
                retryAfterSeconds: retryAfter,
                httpStatus: status);
        }

        if (status == 400)
        {
            string message = detail.Length > 0
                ? detail
                : $"The request was rejected by {displayName}.";
            string? hint = searchGrounding && MentionsGroundingOrBilling(rawLower)
                ? GroundingBillingHint
                : "Check the selected model or attached screenshot, then try again.";
            return new HttpLlmException(
                HttpLlmErrorCodes.BadRequest,
                message,
                hint,
                httpStatus: status);
        }

        if (status >= 500)
        {
            return new HttpLlmException(
                HttpLlmErrorCodes.ServerError,
                redactor.Redact(
                    $"{displayName} returned a temporary error ({status}). Try again in a moment."),
                detail.Length > 0 ? detail : null,
                httpStatus: status);
        }

        if (status is >= 300 and < 400)
        {
            return new HttpLlmException(
                HttpLlmErrorCodes.InvalidResponse,
                redactor.Redact(
                    $"{displayName} returned a redirect ({status}). Redirects are not allowed for LLM API requests."),
                "Check the API base URL in Settings.",
                httpStatus: status);
        }

        string fallback = detail.Length > 0
            ? detail
            : $"{displayName} returned an unexpected error ({status}).";
        return new HttpLlmException(
            HttpLlmErrorCodes.Unknown,
            redactor.Redact(fallback),
            httpStatus: status);
    }

    public static HttpLlmException FromProviderErrorObject(
        string providerKey,
        JsonElement errorObject,
        string? model,
        bool searchGrounding,
        SecretRedactor redactor,
        int fallbackStatus = 400)
    {
        int status = fallbackStatus;
        string raw = errorObject.ValueKind == JsonValueKind.Object
            ? errorObject.GetRawText()
            : errorObject.ToString();
        string combined = raw;

        if (errorObject.ValueKind == JsonValueKind.Object)
        {
            string? message = GetString(errorObject, "message");
            string statusText = GetString(errorObject, "status") ?? string.Empty;
            combined = BuildCombinedDetail(message, statusText, null, raw);

            if (errorObject.TryGetProperty("code", out JsonElement codeElement))
            {
                if (codeElement.ValueKind == JsonValueKind.Number
                    && codeElement.TryGetInt32(out int numericCode))
                {
                    status = numericCode;
                }
                else if (codeElement.ValueKind == JsonValueKind.String
                    && int.TryParse(
                        codeElement.GetString(),
                        NumberStyles.Integer,
                        CultureInfo.InvariantCulture,
                        out int parsedCode))
                {
                    status = parsedCode;
                }
            }

            if (status is < 400 or > 599)
            {
                status = InferStatusFromText(statusText, combined, fallbackStatus);
            }
        }
        else
        {
            status = InferStatusFromText(raw, combined, fallbackStatus);
        }

        return FromStatus(
            providerKey,
            status,
            combined,
            retryAfterHeader: null,
            model,
            searchGrounding,
            redactor);
    }

    public static HttpLlmException FromOpenAiErrorObject(
        string providerKey,
        JsonElement errorObject,
        string? model,
        bool searchGrounding,
        SecretRedactor redactor,
        int fallbackStatus = 400)
    {
        int status = fallbackStatus;
        string raw = errorObject.ValueKind == JsonValueKind.Object
            ? errorObject.GetRawText()
            : errorObject.ToString();
        string combined = raw;

        if (errorObject.ValueKind == JsonValueKind.Object)
        {
            string? message = GetString(errorObject, "message");
            string typeText = GetString(errorObject, "type") ?? string.Empty;
            string codeText = GetString(errorObject, "code") ?? string.Empty;
            combined = BuildCombinedDetail(message, typeText, codeText, raw);

            if (errorObject.TryGetProperty("code", out JsonElement codeElement))
            {
                if (codeElement.ValueKind == JsonValueKind.Number
                    && codeElement.TryGetInt32(out int numericCode))
                {
                    status = numericCode;
                }
                else if (codeElement.ValueKind == JsonValueKind.String)
                {
                    string rawCode = codeElement.GetString() ?? string.Empty;
                    int inferred = InferOpenAiStatus(rawCode);
                    if (inferred > 0)
                    {
                        status = inferred;
                    }
                }
            }

            if (status is < 400 or > 599 || status == fallbackStatus)
            {
                int inferred = InferOpenAiStatus(typeText);
                if (inferred > 0)
                {
                    status = inferred;
                }
            }
        }
        else
        {
            status = InferOpenAiStatus(raw);
            if (status < 400 || status > 599)
            {
                status = fallbackStatus;
            }
        }

        return FromStatus(
            providerKey,
            status,
            combined,
            retryAfterHeader: null,
            model,
            searchGrounding,
            redactor);
    }

    public static double? ParseRetryAfter(string? header)
    {
        if (string.IsNullOrWhiteSpace(header))
        {
            return null;
        }

        string trimmed = header.Trim();
        if (double.TryParse(
                trimmed,
                NumberStyles.Float,
                CultureInfo.InvariantCulture,
                out double seconds)
            && double.IsFinite(seconds))
        {
            return seconds < 0 ? 0 : seconds;
        }

        if (DateTimeOffset.TryParse(
                trimmed,
                CultureInfo.InvariantCulture,
                DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal,
                out DateTimeOffset retryAt))
        {
            double delta = (retryAt - DateTimeOffset.UtcNow).TotalSeconds;
            return delta > 0 ? delta : 0;
        }

        return null;
    }

    private static string ScrubDetail(string? body, SecretRedactor redactor)
    {
        string detail = ExtractErrorDetail(body);
        if (detail.Length == 0)
        {
            return string.Empty;
        }

        string scrubbed = redactor.Redact(detail).Trim();
        if (scrubbed.Length > MaxDetailLength)
        {
            scrubbed = scrubbed[..MaxDetailLength].TrimEnd() + "...";
        }

        return scrubbed;
    }

    private static string ExtractErrorDetail(string? body)
    {
        if (string.IsNullOrWhiteSpace(body))
        {
            return string.Empty;
        }

        string trimmed = body.Trim();
        try
        {
            using JsonDocument doc = JsonDocument.Parse(trimmed);
            JsonElement root = doc.RootElement;
            if (root.ValueKind == JsonValueKind.Object)
            {
                if (root.TryGetProperty("error", out JsonElement errorElement))
                {
                    if (errorElement.ValueKind == JsonValueKind.Object
                        && errorElement.TryGetProperty("message", out JsonElement messageElement)
                        && messageElement.ValueKind == JsonValueKind.String)
                    {
                        return (messageElement.GetString() ?? string.Empty).Trim();
                    }

                    if (errorElement.ValueKind == JsonValueKind.String)
                    {
                        return (errorElement.GetString() ?? string.Empty).Trim();
                    }
                }

                if (root.TryGetProperty("message", out JsonElement rootMessage)
                    && rootMessage.ValueKind == JsonValueKind.String)
                {
                    return (rootMessage.GetString() ?? string.Empty).Trim();
                }
            }
        }
        catch (JsonException)
        {
        }

        return trimmed;
    }

    private static bool IsQuotaExhausted(string rawLower)
    {
        return rawLower.Contains("resource_exhausted", StringComparison.Ordinal)
            || rawLower.Contains("insufficient_quota", StringComparison.Ordinal)
            || rawLower.Contains("daily limit", StringComparison.Ordinal)
            || rawLower.Contains("per day", StringComparison.Ordinal)
            || rawLower.Contains("requestsperday", StringComparison.Ordinal)
            || rawLower.Contains("requests_per_day", StringComparison.Ordinal);
    }

    private static bool MentionsGroundingOrBilling(string rawLower)
    {
        return rawLower.Contains("grounding", StringComparison.Ordinal)
            || rawLower.Contains("google_search", StringComparison.Ordinal)
            || rawLower.Contains("google search", StringComparison.Ordinal)
            || rawLower.Contains("search tool", StringComparison.Ordinal)
            || rawLower.Contains("billing", StringComparison.Ordinal)
            || rawLower.Contains("billed", StringComparison.Ordinal)
            || rawLower.Contains("free tier", StringComparison.Ordinal);
    }

    private static int InferStatusFromText(string statusText, string raw, int fallbackStatus)
    {
        string lower = (statusText + " " + raw).ToLowerInvariant();
        if (lower.Contains("resource_exhausted", StringComparison.Ordinal)
            || lower.Contains("rate limit", StringComparison.Ordinal)
            || lower.Contains("too_many_requests", StringComparison.Ordinal))
        {
            return 429;
        }

        if (lower.Contains("unauthenticated", StringComparison.Ordinal)
            || lower.Contains("invalid_api_key", StringComparison.Ordinal)
            || lower.Contains("api key not valid", StringComparison.Ordinal))
        {
            return 401;
        }

        if (lower.Contains("permission_denied", StringComparison.Ordinal))
        {
            return 403;
        }

        if (lower.Contains("not_found", StringComparison.Ordinal))
        {
            return 404;
        }

        if (lower.Contains("invalid_argument", StringComparison.Ordinal)
            || lower.Contains("bad_request", StringComparison.Ordinal))
        {
            return 400;
        }

        return fallbackStatus;
    }

    private static int InferOpenAiStatus(string text)
    {
        string lower = (text ?? string.Empty).ToLowerInvariant();
        if (lower.Contains("rate_limit", StringComparison.Ordinal)
            || lower.Contains("insufficient_quota", StringComparison.Ordinal)
            || lower.Contains("resource_exhausted", StringComparison.Ordinal))
        {
            return 429;
        }

        if (lower.Contains("invalid_api_key", StringComparison.Ordinal)
            || lower.Contains("authentication", StringComparison.Ordinal))
        {
            return 401;
        }

        if (lower.Contains("permission", StringComparison.Ordinal))
        {
            return 403;
        }

        if (lower.Contains("model_not_found", StringComparison.Ordinal)
            || lower.Contains("not_found", StringComparison.Ordinal))
        {
            return 404;
        }

        if (lower.Contains("invalid_request", StringComparison.Ordinal)
            || lower.Contains("bad_request", StringComparison.Ordinal))
        {
            return 400;
        }

        return 0;
    }

    private static string FormatWait(double seconds)
    {
        double rounded = Math.Ceiling(seconds);
        return rounded.ToString("0", CultureInfo.InvariantCulture);
    }

    private static string? GetString(JsonElement element, string property)
    {
        if (element.ValueKind == JsonValueKind.Object
            && element.TryGetProperty(property, out JsonElement value)
            && value.ValueKind == JsonValueKind.String)
        {
            return value.GetString();
        }

        return null;
    }

    private static string BuildCombinedDetail(
        string? message,
        string? statusOrType,
        string? codeText,
        string fallback)
    {
        var parts = new List<string>(3);
        if (!string.IsNullOrWhiteSpace(message))
        {
            parts.Add(message.Trim());
        }

        if (!string.IsNullOrWhiteSpace(statusOrType))
        {
            parts.Add(statusOrType.Trim());
        }

        if (!string.IsNullOrWhiteSpace(codeText))
        {
            parts.Add(codeText.Trim());
        }

        return parts.Count > 0 ? string.Join(" ", parts) : fallback;
    }
}

/// <summary>
/// Shared OpenAI-compatible <c>/models</c> response parser used by direct HTTP
/// backends and Local LLM model discovery.
/// </summary>
internal static class OpenAiModelListParser
{
    public static IReadOnlyList<DiscoveredLlmModel> Parse(
        string providerKey,
        string body,
        bool includeTextOnly,
        SecretRedactor redactor,
        bool searchGrounding = false)
    {
        using JsonDocument doc = JsonDocument.Parse(body);
        JsonElement root = doc.RootElement;
        if (root.ValueKind == JsonValueKind.Object
            && root.TryGetProperty("error", out JsonElement errorElement)
            && errorElement.ValueKind != JsonValueKind.Null)
        {
            throw HttpLlmErrors.FromOpenAiErrorObject(
                providerKey,
                errorElement,
                model: null,
                searchGrounding,
                redactor);
        }

        JsonElement modelsArray;
        if (root.ValueKind == JsonValueKind.Array)
        {
            modelsArray = root;
        }
        else if (root.ValueKind == JsonValueKind.Object
            && root.TryGetProperty("data", out JsonElement dataProperty)
            && dataProperty.ValueKind == JsonValueKind.Array)
        {
            modelsArray = dataProperty;
        }
        else if (root.ValueKind == JsonValueKind.Object
            && root.TryGetProperty("models", out JsonElement modelsProperty)
            && modelsProperty.ValueKind == JsonValueKind.Array)
        {
            modelsArray = modelsProperty;
        }
        else
        {
            return [];
        }

        var models = new List<DiscoveredLlmModel>();
        var seen = new HashSet<string>(StringComparer.Ordinal);
        foreach (JsonElement item in modelsArray.EnumerateArray())
        {
            if (item.ValueKind != JsonValueKind.Object)
            {
                continue;
            }

            string id = (ReadString(item, "id") ?? ReadString(item, "name") ?? string.Empty).Trim();
            if (id.Length == 0 || !seen.Add(id))
            {
                continue;
            }

            bool hasModalityMetadata = false;
            bool acceptsImage = false;
            if (item.TryGetProperty("architecture", out JsonElement architecture)
                && architecture.ValueKind == JsonValueKind.Object
                && architecture.TryGetProperty("input_modalities", out JsonElement modalities)
                && modalities.ValueKind == JsonValueKind.Array)
            {
                hasModalityMetadata = true;
                foreach (JsonElement modality in modalities.EnumerateArray())
                {
                    if (modality.ValueKind == JsonValueKind.String
                        && string.Equals(
                            modality.GetString(),
                            "image",
                            StringComparison.OrdinalIgnoreCase))
                    {
                        acceptsImage = true;
                        break;
                    }
                }
            }

            if (includeTextOnly)
            {
                if (IsNonChatModelId(id))
                {
                    continue;
                }
            }
            else
            {
                if (hasModalityMetadata && !acceptsImage)
                {
                    continue;
                }

                if (!hasModalityMetadata && IsNonChatModelId(id))
                {
                    continue;
                }
            }

            string label = ReadString(item, "name") is { Length: > 0 } displayName
                ? displayName.Trim()
                : id;
            long? contextWindow = ReadContextWindow(
                item,
                "context_length",
                "context_window",
                "max_context_length",
                "inputTokenLimit");
            models.Add(new DiscoveredLlmModel(providerKey, id, label, contextWindow));
        }

        return models;
    }

    private static string? ReadString(JsonElement element, string property)
    {
        if (element.ValueKind == JsonValueKind.Object
            && element.TryGetProperty(property, out JsonElement value)
            && value.ValueKind == JsonValueKind.String)
        {
            return value.GetString();
        }

        return null;
    }

    private static long? ReadContextWindow(JsonElement item, params string[] propertyNames)
    {
        foreach (string propertyName in propertyNames)
        {
            if (item.ValueKind == JsonValueKind.Object
                && item.TryGetProperty(propertyName, out JsonElement value)
                && value.ValueKind == JsonValueKind.Number
                && value.TryGetInt64(out long parsed)
                && parsed > 0)
            {
                return parsed;
            }
        }

        return null;
    }

    private static bool IsNonChatModelId(string id)
    {
        string lower = id.ToLowerInvariant();
        return lower.Contains("embedding", StringComparison.Ordinal)
            || lower.Contains("embed", StringComparison.Ordinal)
            || lower.Contains("whisper", StringComparison.Ordinal)
            || lower.Contains("transcribe", StringComparison.Ordinal)
            || lower.Contains("moderation", StringComparison.Ordinal)
            || lower.Contains("dall-e", StringComparison.Ordinal)
            || lower.Contains("tts", StringComparison.Ordinal)
            || lower.Contains("audio", StringComparison.Ordinal)
            || lower.Contains("realtime", StringComparison.Ordinal)
            || lower.Contains("image", StringComparison.Ordinal)
            || lower.Contains("davinci", StringComparison.Ordinal)
            || lower.Contains("babbage", StringComparison.Ordinal)
            || lower.Contains("curie", StringComparison.Ordinal)
            || string.Equals(lower, "ada", StringComparison.Ordinal);
    }
}
