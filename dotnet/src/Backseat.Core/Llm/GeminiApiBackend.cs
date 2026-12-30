using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Backseat.Core.Contracts;
using Backseat.Core.Memory;
using Backseat.Core.Security;
using Microsoft.Extensions.Logging;

namespace Backseat.Core.Llm;

/// <summary>
/// Direct Google Gemini REST API backend. Uses <c>x-goog-api-key</c> headers
/// (never query-string keys), inline base64 image parts, optional Search
/// grounding, and SSE streaming with zero extra NuGet packages.
/// </summary>
public sealed class GeminiApiBackend : HttpConversationBackendBase
{
    public const string BaseEndpoint = LlmProviderCatalog.GeminiBaseEndpoint;
    public const double DefaultTemperature = 0.6;

    public GeminiApiBackend(
        LlmConfig cfg,
        ISecretStore secretStore,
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
    }

    public override string ProviderKey => LlmProviderCatalog.Gemini;

    protected override string ProviderDisplayName => "Google Gemini";

    protected override bool SearchGroundingEnabled => Config.GeminiSearchGrounding;

    protected override HttpRequestMessage BuildModelListRequest(string apiKey)
    {
        var request = new HttpRequestMessage(HttpMethod.Get, $"{BaseEndpoint}/models?pageSize=50");
        request.Headers.TryAddWithoutValidation("x-goog-api-key", apiKey);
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
        string json = BuildGenerateBody(systemPrompt, history, currentTurn, compactionText: null);
        string modelId = Uri.EscapeDataString(NormalizeModelId(model));
        return CreatePostRequest(
            $"{BaseEndpoint}/models/{modelId}:streamGenerateContent?alt=sse",
            apiKey,
            json,
            streaming: true);
    }

    protected override HttpRequestMessage BuildCompactionRequest(
        string apiKey,
        string model,
        string systemPrompt,
        IReadOnlyList<HttpChatTurn> history,
        string requestText)
    {
        string json = BuildGenerateBody(systemPrompt, history, currentTurn: null, compactionText: requestText);
        string modelId = Uri.EscapeDataString(NormalizeModelId(model));
        return CreatePostRequest(
            $"{BaseEndpoint}/models/{modelId}:generateContent",
            apiKey,
            json,
            streaming: false);
    }

    protected override bool IsStreamEndMarker(string data) => false;

    protected override IReadOnlyList<DiscoveredLlmModel> ParseModelsResponse(string body, string? apiKey)
    {
        using JsonDocument doc = JsonDocument.Parse(body);
        JsonElement root = doc.RootElement;
        if (root.ValueKind == JsonValueKind.Object
            && root.TryGetProperty("error", out JsonElement errorElement)
            && errorElement.ValueKind == JsonValueKind.Object)
        {
            throw HttpLlmErrors.FromProviderErrorObject(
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

            string id = NormalizeModelId(ReadString(item, "name"));
            if (id.Length == 0 || !seen.Add(id))
            {
                continue;
            }

            if (item.TryGetProperty("supportedGenerationMethods", out JsonElement methods)
                && methods.ValueKind == JsonValueKind.Array)
            {
                bool supportsGenerate = false;
                foreach (JsonElement method in methods.EnumerateArray())
                {
                    if (method.ValueKind == JsonValueKind.String
                        && string.Equals(
                            method.GetString(),
                            "generateContent",
                            StringComparison.OrdinalIgnoreCase))
                    {
                        supportsGenerate = true;
                        break;
                    }
                }

                if (!supportsGenerate)
                {
                    continue;
                }
            }

            string lower = id.ToLowerInvariant();
            if (lower.Contains("embedding", StringComparison.Ordinal)
                || lower.Contains("aqa", StringComparison.Ordinal)
                || lower.Contains("imagen", StringComparison.Ordinal)
                || lower.Contains("veo", StringComparison.Ordinal))
            {
                continue;
            }

            string label = ReadString(item, "displayName") is { Length: > 0 } displayName
                ? displayName.Trim()
                : id;
            long? contextWindow = ReadContextWindow(item, "inputTokenLimit");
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
            throw HttpLlmErrors.FromProviderErrorObject(
                ProviderKey,
                errorElement,
                model,
                SearchGroundingEnabled,
                Redactor);
        }

        var deltas = new List<string>();
        AppendCandidateText(root, deltas);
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
            throw HttpLlmErrors.FromProviderErrorObject(
                ProviderKey,
                errorElement,
                model,
                SearchGroundingEnabled,
                Redactor);
        }

        var builder = new StringBuilder();
        var deltas = new List<string>();
        AppendCandidateText(root, deltas);
        foreach (string delta in deltas)
        {
            builder.Append(delta);
        }

        (HttpTokenUsage? usage, IReadOnlyDictionary<string, long>? rawUsage) = ParseUsage(root);
        return new HttpCompletionResult(builder.ToString(), usage, rawUsage);
    }

    private string BuildGenerateBody(
        string systemPrompt,
        IReadOnlyList<HttpChatTurn> history,
        HttpChatTurn? currentTurn,
        string? compactionText)
    {
        var contents = new JsonArray();
        foreach (HttpChatTurn turn in history)
        {
            contents.Add(new JsonObject
            {
                ["role"] = turn.IsUser ? "user" : "model",
                ["parts"] = new JsonArray
                {
                    new JsonObject { ["text"] = turn.Text },
                },
            });
        }

        if (currentTurn is not null)
        {
            var parts = new JsonArray();
            if (currentTurn.Images is { Count: > 0 } images)
            {
                foreach (CapturedImage image in images)
                {
                    parts.Add(new JsonObject
                    {
                        ["inlineData"] = new JsonObject
                        {
                            ["mimeType"] = NormalizeImageMime(image.Mime),
                            ["data"] = Convert.ToBase64String(image.Data),
                        },
                    });
                }
            }

            parts.Add(new JsonObject { ["text"] = currentTurn.Text });
            contents.Add(new JsonObject
            {
                ["role"] = "user",
                ["parts"] = parts,
            });
        }
        else if (compactionText is not null)
        {
            contents.Add(new JsonObject
            {
                ["role"] = "user",
                ["parts"] = new JsonArray
                {
                    new JsonObject { ["text"] = compactionText },
                },
            });
        }

        var root = new JsonObject
        {
            ["systemInstruction"] = new JsonObject
            {
                ["parts"] = new JsonArray
                {
                    new JsonObject { ["text"] = systemPrompt },
                },
            },
            ["contents"] = contents,
            ["generationConfig"] = new JsonObject
            {
                ["temperature"] = DefaultTemperature,
            },
        };

        if (Config.GeminiSearchGrounding)
        {
            root["tools"] = new JsonArray
            {
                new JsonObject
                {
                    ["google_search"] = new JsonObject(),
                },
            };
        }

        return root.ToJsonString();
    }

    private static HttpRequestMessage CreatePostRequest(
        string url,
        string apiKey,
        string json,
        bool streaming)
    {
        var request = new HttpRequestMessage(HttpMethod.Post, url)
        {
            Content = new StringContent(json, Encoding.UTF8, "application/json"),
        };
        request.Headers.TryAddWithoutValidation("x-goog-api-key", apiKey);
        request.Headers.Accept.Add(
            new MediaTypeWithQualityHeaderValue(streaming ? "text/event-stream" : "application/json"));
        return request;
    }

    private static void AppendCandidateText(JsonElement root, List<string> deltas)
    {
        if (root.ValueKind != JsonValueKind.Object
            || !root.TryGetProperty("candidates", out JsonElement candidates)
            || candidates.ValueKind != JsonValueKind.Array)
        {
            return;
        }

        foreach (JsonElement candidate in candidates.EnumerateArray())
        {
            if (candidate.ValueKind != JsonValueKind.Object
                || !candidate.TryGetProperty("content", out JsonElement content)
                || content.ValueKind != JsonValueKind.Object
                || !content.TryGetProperty("parts", out JsonElement parts)
                || parts.ValueKind != JsonValueKind.Array)
            {
                continue;
            }

            foreach (JsonElement part in parts.EnumerateArray())
            {
                if (part.ValueKind != JsonValueKind.Object)
                {
                    continue;
                }

                string? text = ReadString(part, "text");
                if (!string.IsNullOrEmpty(text))
                {
                    deltas.Add(text);
                }
            }
        }
    }

    private static (HttpTokenUsage? Usage, IReadOnlyDictionary<string, long>? Raw) ParseUsage(JsonElement root)
    {
        if (root.ValueKind != JsonValueKind.Object
            || !root.TryGetProperty("usageMetadata", out JsonElement metadata)
            || metadata.ValueKind != JsonValueKind.Object)
        {
            return (null, null);
        }

        long prompt = ReadLong(metadata, "promptTokenCount");
        long candidates = ReadLong(metadata, "candidatesTokenCount");
        long total = ReadLong(metadata, "totalTokenCount");
        long cached = ReadLong(metadata, "cachedContentTokenCount");
        long thoughts = ReadLong(metadata, "thoughtsTokenCount");
        if (prompt == 0 && candidates == 0 && total == 0 && cached == 0 && thoughts == 0)
        {
            return (null, null);
        }

        var raw = new Dictionary<string, long>(StringComparer.Ordinal)
        {
            ["promptTokenCount"] = prompt,
            ["candidatesTokenCount"] = candidates,
            ["totalTokenCount"] = total,
            ["cachedContentTokenCount"] = cached,
            ["thoughtsTokenCount"] = thoughts,
        };
        var usage = new HttpTokenUsage(
            prompt,
            candidates,
            total > 0 ? total : prompt + candidates,
            cached,
            0,
            thoughts);
        return (usage, raw);
    }

    private static string NormalizeModelId(string? raw)
    {
        string id = (raw ?? string.Empty).Trim();
        const string prefix = "models/";
        if (id.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
        {
            id = id[prefix.Length..];
        }

        return id;
    }
}
