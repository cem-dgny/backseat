using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Backseat.Core.Config;
using Backseat.Core.Contracts;
using Backseat.Core.Memory;
using Backseat.Core.Security;
using Microsoft.Extensions.Logging;

namespace Backseat.Core.Llm;

/// <summary>
/// Direct OpenAI-compatible <c>/chat/completions</c> backend covering OpenAI
/// and OpenRouter, plus optional validated <c>llm.api_base_url</c> gateways.
/// </summary>
public sealed class OpenAiCompatibleBackend : HttpConversationBackendBase
{
    private readonly string _providerKey;

    public OpenAiCompatibleBackend(
        LlmConfig cfg,
        ISecretStore secretStore,
        string? providerKey = null,
        HttpMessageHandler? httpMessageHandler = null,
        ILogger? logger = null,
        IMemoryService? memory = null,
        MemoryConfig? memoryConfig = null,
        SoulStore? soulStore = null,
        TrustedResourceLinksStore? resourceLinksStore = null,
        IClock? clock = null,
        SecretRedactor? redactor = null,
        GameCoachingStore? coachingStore = null)
        : base(
            cfg,
            secretStore,
            httpMessageHandler,
            logger,
            memory,
            memoryConfig,
            soulStore,
            resourceLinksStore,
            clock,
            redactor,
            coachingStore)
    {
        if (string.IsNullOrWhiteSpace(providerKey))
        {
            string configured = LlmProviderCatalog.NormalizeKey(cfg.Provider);
            _providerKey = string.Equals(configured, LlmProviderCatalog.OpenRouter, StringComparison.Ordinal)
                ? LlmProviderCatalog.OpenRouter
                : LlmProviderCatalog.OpenAi;
        }
        else
        {
            string resolved = LlmProviderCatalog.NormalizeKey(providerKey);
            if (resolved is not (LlmProviderCatalog.OpenAi or LlmProviderCatalog.OpenRouter))
            {
                throw new ArgumentOutOfRangeException(
                    nameof(providerKey),
                    providerKey,
                    "OpenAiCompatibleBackend supports only 'openai' and 'openrouter'.");
            }

            _providerKey = resolved;
        }
    }

    public override string ProviderKey => _providerKey;

    protected override string ProviderDisplayName => _providerKey == LlmProviderCatalog.OpenRouter
        ? "OpenRouter"
        : "OpenAI";

    protected override bool SearchGroundingEnabled => false;

    protected override HttpRequestMessage BuildModelListRequest(string apiKey)
    {
        var request = new HttpRequestMessage(HttpMethod.Get, $"{ResolveBaseUrl()}/models");
        ApplyAuthHeaders(request, apiKey);
        request.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("application/json"));
        return request;
    }

    protected override HttpRequestMessage BuildStreamingRequest(
        string apiKey,
        string model,
        string systemPrompt,
        IReadOnlyList<HttpChatTurn> history,
        HttpChatTurn currentTurn)
    {
        string json = BuildChatBody(
            model,
            systemPrompt,
            history,
            currentTurn,
            compactionText: null,
            stream: true);
        return CreateChatRequest(apiKey, json);
    }

    protected override HttpRequestMessage BuildCompactionRequest(
        string apiKey,
        string model,
        string systemPrompt,
        IReadOnlyList<HttpChatTurn> history,
        string requestText)
    {
        string json = BuildChatBody(
            model,
            systemPrompt,
            history,
            currentTurn: null,
            compactionText: requestText,
            stream: false);
        return CreateChatRequest(apiKey, json);
    }

    protected override bool IsStreamEndMarker(string data)
        => string.Equals(data.Trim(), "[DONE]", StringComparison.Ordinal);

    protected override IReadOnlyList<DiscoveredLlmModel> ParseModelsResponse(string body, string? apiKey)
    {
        using JsonDocument doc = JsonDocument.Parse(body);
        JsonElement root = doc.RootElement;
        if (root.ValueKind == JsonValueKind.Object
            && root.TryGetProperty("error", out JsonElement errorElement)
            && errorElement.ValueKind != JsonValueKind.Null)
        {
            throw HttpLlmErrors.FromOpenAiErrorObject(
                ProviderKey,
                errorElement,
                model: null,
                SearchGroundingEnabled,
                Redactor);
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
            if (item.TryGetProperty("architecture", out JsonElement architecture)
                && architecture.ValueKind == JsonValueKind.Object
                && architecture.TryGetProperty("input_modalities", out JsonElement modalities)
                && modalities.ValueKind == JsonValueKind.Array)
            {
                hasModalityMetadata = true;
                bool acceptsImage = false;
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

                if (!acceptsImage)
                {
                    continue;
                }
            }

            if (!hasModalityMetadata && IsNonChatModelId(id))
            {
                continue;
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
            models.Add(new DiscoveredLlmModel(ProviderKey, id, label, contextWindow));
        }

        return models;
    }

    protected override HttpStreamChunk ParseStreamChunk(string data, string model)
    {
        using JsonDocument doc = JsonDocument.Parse(data);
        JsonElement root = doc.RootElement;
        if (root.ValueKind != JsonValueKind.Object)
        {
            return new HttpStreamChunk([]);
        }

        if (root.TryGetProperty("error", out JsonElement errorElement)
            && errorElement.ValueKind != JsonValueKind.Null)
        {
            throw HttpLlmErrors.FromOpenAiErrorObject(
                ProviderKey,
                errorElement,
                model,
                SearchGroundingEnabled,
                Redactor);
        }

        var deltas = new List<string>();
        if (root.TryGetProperty("choices", out JsonElement choices)
            && choices.ValueKind == JsonValueKind.Array)
        {
            foreach (JsonElement choice in choices.EnumerateArray())
            {
                if (choice.ValueKind != JsonValueKind.Object
                    || !choice.TryGetProperty("delta", out JsonElement delta)
                    || delta.ValueKind != JsonValueKind.Object)
                {
                    continue;
                }

                AppendContentText(delta, "content", deltas);
            }
        }

        (HttpTokenUsage? usage, IReadOnlyDictionary<string, long>? rawUsage) = ParseUsage(root);
        return new HttpStreamChunk(deltas, usage, rawUsage);
    }

    protected override HttpCompletionResult ParseCompletion(string body, string model)
    {
        using JsonDocument doc = JsonDocument.Parse(body);
        JsonElement root = doc.RootElement;
        if (root.ValueKind == JsonValueKind.Object
            && root.TryGetProperty("error", out JsonElement errorElement)
            && errorElement.ValueKind != JsonValueKind.Null)
        {
            throw HttpLlmErrors.FromOpenAiErrorObject(
                ProviderKey,
                errorElement,
                model,
                SearchGroundingEnabled,
                Redactor);
        }

        var deltas = new List<string>();
        if (root.ValueKind == JsonValueKind.Object
            && root.TryGetProperty("choices", out JsonElement choices)
            && choices.ValueKind == JsonValueKind.Array)
        {
            foreach (JsonElement choice in choices.EnumerateArray())
            {
                if (choice.ValueKind != JsonValueKind.Object)
                {
                    continue;
                }

                if (choice.TryGetProperty("message", out JsonElement message)
                    && message.ValueKind == JsonValueKind.Object)
                {
                    AppendContentText(message, "content", deltas);
                }
                else
                {
                    string? text = ReadString(choice, "text");
                    if (!string.IsNullOrEmpty(text))
                    {
                        deltas.Add(text);
                    }
                }
            }
        }

        var builder = new StringBuilder();
        foreach (string delta in deltas)
        {
            builder.Append(delta);
        }

        (HttpTokenUsage? usage, IReadOnlyDictionary<string, long>? rawUsage) = ParseUsage(root);
        return new HttpCompletionResult(builder.ToString(), usage, rawUsage);
    }

    private string ResolveBaseUrl()
    {
        string configured = ConfigValidator.ValidateApiBaseUrlValue(Config.ApiBaseUrl);
        if (configured.Length > 0)
        {
            return configured.TrimEnd('/');
        }

        return _providerKey == LlmProviderCatalog.OpenRouter
            ? LlmProviderCatalog.OpenRouterBaseEndpoint
            : LlmProviderCatalog.OpenAiBaseEndpoint;
    }

    private void ApplyAuthHeaders(HttpRequestMessage request, string apiKey)
    {
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", apiKey);
        if (_providerKey == LlmProviderCatalog.OpenRouter)
        {
            request.Headers.TryAddWithoutValidation("HTTP-Referer", LlmProviderCatalog.OpenRouterReferer);
            request.Headers.TryAddWithoutValidation("X-Title", LlmProviderCatalog.OpenRouterTitle);
        }
    }

    private HttpRequestMessage CreateChatRequest(string apiKey, string json)
    {
        var request = new HttpRequestMessage(
            HttpMethod.Post,
            $"{ResolveBaseUrl()}/chat/completions")
        {
            Content = new StringContent(json, Encoding.UTF8, "application/json"),
        };
        ApplyAuthHeaders(request, apiKey);
        request.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("application/json"));
        return request;
    }

    private string BuildChatBody(
        string model,
        string systemPrompt,
        IReadOnlyList<HttpChatTurn> history,
        HttpChatTurn? currentTurn,
        string? compactionText,
        bool stream)
    {
        var messages = new JsonArray();
        if (!string.IsNullOrEmpty(systemPrompt))
        {
            messages.Add(new JsonObject
            {
                ["role"] = "system",
                ["content"] = systemPrompt,
            });
        }

        foreach (HttpChatTurn turn in history)
        {
            messages.Add(new JsonObject
            {
                ["role"] = turn.IsUser ? "user" : "assistant",
                ["content"] = turn.Text,
            });
        }

        if (currentTurn is not null)
        {
            messages.Add(BuildUserMessage(currentTurn));
        }
        else if (compactionText is not null)
        {
            messages.Add(new JsonObject
            {
                ["role"] = "user",
                ["content"] = compactionText,
            });
        }

        var root = new JsonObject
        {
            ["model"] = model,
            ["stream"] = stream,
            ["messages"] = messages,
        };
        if (stream)
        {
            root["stream_options"] = new JsonObject
            {
                ["include_usage"] = true,
            };
        }

        if (TryResolveReasoningEffort(model, out string? effort) && effort is not null)
        {
            root["reasoning_effort"] = effort;
        }

        return root.ToJsonString();
    }

    private static JsonObject BuildUserMessage(HttpChatTurn turn)
    {
        if (turn.Images is not { Count: > 0 } images)
        {
            return new JsonObject
            {
                ["role"] = "user",
                ["content"] = turn.Text,
            };
        }

        var content = new JsonArray();
        if (!string.IsNullOrEmpty(turn.Text))
        {
            content.Add(new JsonObject
            {
                ["type"] = "text",
                ["text"] = turn.Text,
            });
        }

        foreach (CapturedImage image in images)
        {
            string mime = NormalizeImageMime(image.Mime);
            string dataUri = $"data:{mime};base64,{Convert.ToBase64String(image.Data)}";
            content.Add(new JsonObject
            {
                ["type"] = "image_url",
                ["image_url"] = new JsonObject
                {
                    ["url"] = dataUri,
                    ["detail"] = "auto",
                },
            });
        }

        return new JsonObject
        {
            ["role"] = "user",
            ["content"] = content,
        };
    }

    private bool TryResolveReasoningEffort(string model, out string? effort)
    {
        effort = null;
        if (_providerKey != LlmProviderCatalog.OpenAi)
        {
            return false;
        }

        string normalizedModel = (model ?? string.Empty).Trim().ToLowerInvariant();
        bool reasoningModel = normalizedModel.StartsWith("gpt-5", StringComparison.Ordinal)
            || normalizedModel.StartsWith("o1", StringComparison.Ordinal)
            || normalizedModel.StartsWith("o3", StringComparison.Ordinal)
            || normalizedModel.StartsWith("o4", StringComparison.Ordinal);
        if (!reasoningModel)
        {
            return false;
        }

        string configured = (Config.Effort ?? string.Empty).Trim().ToLowerInvariant();
        if (configured.Length == 0 || configured == "none")
        {
            return false;
        }

        effort = configured switch
        {
            "low" => "low",
            "medium" => "medium",
            "high" or "xhigh" or "max" => "high",
            _ => null,
        };
        return effort is not null;
    }

    private static void AppendContentText(JsonElement element, string property, List<string> deltas)
    {
        if (element.ValueKind != JsonValueKind.Object
            || !element.TryGetProperty(property, out JsonElement content))
        {
            return;
        }

        if (content.ValueKind == JsonValueKind.String)
        {
            string? text = content.GetString();
            if (!string.IsNullOrEmpty(text))
            {
                deltas.Add(text);
            }
        }
        else if (content.ValueKind == JsonValueKind.Array)
        {
            foreach (JsonElement part in content.EnumerateArray())
            {
                if (part.ValueKind == JsonValueKind.Object)
                {
                    string? text = ReadString(part, "text");
                    if (!string.IsNullOrEmpty(text))
                    {
                        deltas.Add(text);
                    }
                }
                else if (part.ValueKind == JsonValueKind.String)
                {
                    string? text = part.GetString();
                    if (!string.IsNullOrEmpty(text))
                    {
                        deltas.Add(text);
                    }
                }
            }
        }
    }

    private static (HttpTokenUsage? Usage, IReadOnlyDictionary<string, long>? Raw) ParseUsage(JsonElement root)
    {
        if (root.ValueKind != JsonValueKind.Object
            || !root.TryGetProperty("usage", out JsonElement usageElement)
            || usageElement.ValueKind != JsonValueKind.Object)
        {
            return (null, null);
        }

        long prompt = ReadLong(usageElement, "prompt_tokens");
        long completion = ReadLong(usageElement, "completion_tokens");
        long total = ReadLong(usageElement, "total_tokens");
        long cached = 0;
        if (usageElement.TryGetProperty("prompt_tokens_details", out JsonElement promptDetails)
            && promptDetails.ValueKind == JsonValueKind.Object)
        {
            cached = ReadLong(promptDetails, "cached_tokens");
        }

        long reasoning = 0;
        if (usageElement.TryGetProperty("completion_tokens_details", out JsonElement completionDetails)
            && completionDetails.ValueKind == JsonValueKind.Object)
        {
            reasoning = ReadLong(completionDetails, "reasoning_tokens");
        }

        if (prompt == 0 && completion == 0 && total == 0 && cached == 0 && reasoning == 0)
        {
            return (null, null);
        }

        var raw = new Dictionary<string, long>(StringComparer.Ordinal)
        {
            ["prompt_tokens"] = prompt,
            ["completion_tokens"] = completion,
            ["total_tokens"] = total,
            ["cached_tokens"] = cached,
            ["reasoning_tokens"] = reasoning,
        };
        var usage = new HttpTokenUsage(
            prompt,
            completion,
            total > 0 ? total : prompt + completion,
            cached,
            0,
            reasoning);
        return (usage, raw);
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
