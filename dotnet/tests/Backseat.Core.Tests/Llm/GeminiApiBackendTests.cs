using System.Net;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Backseat.Core.Contracts;
using Backseat.Core.Llm;
using Backseat.Core.Memory;
using Backseat.Core.Security;
using Backseat.Core.Tests.Infrastructure;
using Xunit;

namespace Backseat.Core.Tests.Llm;

public sealed class GeminiApiBackendTests
{
    [Theory]
    [InlineData("")]
    [InlineData("gemini-4-neon-low")]
    public async Task Uses_default_gemini_model_when_config_model_is_empty_or_agy_default(string configuredModel)
    {
        var store = new InMemorySecretStore();
        store.SetSecret(SecretKeys.GeminiApiKey, HttpTestData.GeminiKey);
        var handler = new StubHttpHandler();
        handler.EnqueueSse(HttpTestData.GeminiChunk("ok"));
        await using var backend = new GeminiApiBackend(
            HttpTestData.GeminiConfig(model: configuredModel),
            store,
            httpMessageHandler: handler);
        await backend.StartAsync(HttpTestData.Profile());

        await HttpTestData.CollectAsync(backend, HttpTestData.Request("Hi"));

        Assert.Equal(
            "https://generativelanguage.googleapis.com/v1beta/models/gemini-2.5-flash:streamGenerateContent?alt=sse",
            Assert.Single(handler.Requests).Uri.ToString());
    }

    [Fact]
    public async Task Streams_deltas_and_records_usage_with_header_auth_and_no_key_in_url()
    {
        var store = new InMemorySecretStore();
        store.SetSecret(SecretKeys.GeminiApiKey, HttpTestData.GeminiKey);
        var handler = new StubHttpHandler();
        handler.EnqueueSse(
            HttpTestData.GeminiChunk("Hello"),
            HttpTestData.GeminiChunk(" world", prompt: 12, candidates: 4, total: 16));

        await using var backend = new GeminiApiBackend(
            HttpTestData.GeminiConfig(),
            store,
            httpMessageHandler: handler);
        await backend.StartAsync(HttpTestData.Profile());

        string reply = await HttpTestData.CollectAsync(
            backend,
            HttpTestData.Request("Should I exalt this ring?"));

        Assert.Equal("Hello world", reply);
        Assert.Equal(1, backend.TurnCount);
        CapturedHttpRequest request = Assert.Single(handler.Requests);
        Assert.Equal(HttpMethod.Post, request.Method);
        Assert.Equal(
            "https://generativelanguage.googleapis.com/v1beta/models/gemini-2.5-flash:streamGenerateContent?alt=sse",
            request.Uri.ToString());
        Assert.DoesNotContain(HttpTestData.GeminiKey, request.Uri.ToString(), StringComparison.Ordinal);
        Assert.Equal(HttpTestData.GeminiKey, request.Header("x-goog-api-key"));

        using JsonDocument doc = JsonDocument.Parse(request.Body);
        JsonElement root = doc.RootElement;
        Assert.True(root.TryGetProperty("systemInstruction", out _));
        JsonElement contents = root.GetProperty("contents");
        Assert.Equal(1, contents.GetArrayLength());
        JsonElement first = contents[0];
        Assert.Equal("user", first.GetProperty("role").GetString());
        Assert.Contains(
            "User question: Should I exalt this ring?",
            first.GetProperty("parts")[0].GetProperty("text").GetString(),
            StringComparison.Ordinal);
        Assert.False(root.TryGetProperty("tools", out _));

        ContextUsageInfo usage = Assert.IsType<ContextUsageInfo>(backend.LastContextUsage);
        Assert.Equal(12, usage.InputTokens);
        Assert.Equal(4, usage.OutputTokens);
        Assert.Equal(16, usage.TotalTokens);
        Assert.Equal(1048576, usage.ContextWindowTokens);
        Assert.Equal("gemini-2.5-flash", usage.Model);
    }

    [Fact]
    public async Task Sends_inline_base64_image_and_replaces_it_with_placeholder_on_later_turn()
    {
        var store = new InMemorySecretStore();
        store.SetSecret(SecretKeys.GeminiApiKey, HttpTestData.GeminiKey);
        var handler = new StubHttpHandler();
        handler.EnqueueSse(HttpTestData.GeminiChunk("First reply"));
        handler.EnqueueSse(HttpTestData.GeminiChunk("Second reply"));

        await using var backend = new GeminiApiBackend(
            HttpTestData.GeminiConfig(),
            store,
            httpMessageHandler: handler);
        await backend.StartAsync(HttpTestData.Profile());

        byte[] imageBytes = [1, 2, 3, 4, 5];
        await HttpTestData.CollectAsync(
            backend,
            HttpTestData.Request("What ring is this?", HttpTestData.Image(imageBytes)));
        await HttpTestData.CollectAsync(
            backend,
            HttpTestData.Request("Is it worth it?"));

        using JsonDocument firstDoc = JsonDocument.Parse(handler.Requests[0].Body);
        JsonElement firstContents = firstDoc.RootElement.GetProperty("contents");
        JsonElement firstUser = firstContents[0];
        JsonElement imagePart = firstUser.GetProperty("parts")[0];
        Assert.Equal("image/jpeg", imagePart.GetProperty("inlineData").GetProperty("mimeType").GetString());
        Assert.Equal(
            Convert.ToBase64String(imageBytes),
            imagePart.GetProperty("inlineData").GetProperty("data").GetString());
        Assert.Contains(
            "What ring is this?",
            firstUser.GetProperty("parts")[1].GetProperty("text").GetString(),
            StringComparison.Ordinal);

        string secondBody = handler.Requests[1].Body;
        Assert.DoesNotContain("\"inlineData\"", secondBody, StringComparison.Ordinal);
        Assert.DoesNotContain(Convert.ToBase64String(imageBytes), secondBody, StringComparison.Ordinal);
        using JsonDocument secondDoc = JsonDocument.Parse(secondBody);
        JsonElement secondContents = secondDoc.RootElement.GetProperty("contents");
        Assert.Equal(3, secondContents.GetArrayLength());
        JsonElement storedFirstUser = secondContents[0];
        Assert.Equal("user", storedFirstUser.GetProperty("role").GetString());
        string storedText = storedFirstUser.GetProperty("parts")[0].GetProperty("text").GetString() ?? "";
        Assert.Contains("What ring is this?", storedText, StringComparison.Ordinal);
        Assert.Contains(HttpConversationState.EarlierImagePlaceholder, storedText, StringComparison.Ordinal);
        Assert.Equal("model", secondContents[1].GetProperty("role").GetString());
        Assert.Equal("First reply", secondContents[1].GetProperty("parts")[0].GetProperty("text").GetString());
        Assert.Equal(
            "User question: Is it worth it?",
            secondContents[2].GetProperty("parts")[0].GetProperty("text").GetString());
        Assert.Equal(2, backend.TurnCount);
    }

    [Fact]
    public async Task System_prompt_includes_soul_durable_memory_character_memory_resources_and_side_channel_contract()
    {
        using var temp = new TempDirectory();
        string soulPath = temp.WriteFile("SOUL.md", "# Custom Soul\n\nBe calm and brief.");
        var soulStore = new SoulStore(soulPath);
        var linksStore = new TrustedResourceLinksStore(temp.CreateDirectory("memory"));
        linksStore.Save("poe2", "- https://www.poe2wiki.net/ - Path of Exile 2 Wiki\n");

        var memory = new FakeHttpMemoryService();
        memory.Facts.Add(new MemoryFactLine
        {
            Date = "2026-01-02",
            Text = "New to PoE2 crafting; explain currency terms briefly",
        });
        var characterJson = new JsonObject
        {
            ["rev"] = 3,
            ["character"] = new JsonObject
            {
                ["class"] = "Witch",
                ["ascendancy"] = "Stormweaver",
                ["level"] = 14,
            },
            ["skills"] = new JsonArray
            {
                new JsonObject { ["name"] = "Spark", ["level"] = 4 },
            },
        };
        memory.PromptParts.Add(MemoryRender.RenderCharacterMemory(characterJson));
        memory.PromptParts.Add("[SESSION HANDOFF]\nKilled Count Geonor.\n[/SESSION HANDOFF]");

        var store = new InMemorySecretStore();
        store.SetSecret(SecretKeys.GeminiApiKey, HttpTestData.GeminiKey);
        var handler = new StubHttpHandler();
        handler.EnqueueSse(HttpTestData.GeminiChunk("Ready."));

        await using var backend = new GeminiApiBackend(
            HttpTestData.GeminiConfig(),
            store,
            httpMessageHandler: handler,
            memory: memory,
            memoryConfig: new MemoryConfig(),
            soulStore: soulStore,
            resourceLinksStore: linksStore);
        var profile = new GameProfile("poe2", "Path of Exile 2")
        {
            SystemPrompt = "PROFILE PROMPT LINE",
        };
        await backend.StartAsync(profile);
        await HttpTestData.CollectAsync(backend, HttpTestData.Request("Hello"));

        string system = HttpTestData.GeminiSystemPrompt(handler.Requests[0].Body);
        Assert.Contains("Be calm and brief.", system, StringComparison.Ordinal);
        Assert.Contains(MemoryRender.InputModalityGroundingLine, system, StringComparison.Ordinal);
        Assert.Contains("PROFILE PROMPT LINE", system, StringComparison.Ordinal);
        Assert.Contains("[DURABLE MEMORY", system, StringComparison.Ordinal);
        Assert.Contains("New to PoE2 crafting", system, StringComparison.Ordinal);
        Assert.Contains("[CHARACTER MEMORY", system, StringComparison.Ordinal);
        Assert.Contains("Witch", system, StringComparison.Ordinal);
        Assert.Contains("Spark", system, StringComparison.Ordinal);
        Assert.Contains("[SESSION HANDOFF]", system, StringComparison.Ordinal);
        Assert.Contains("[TRUSTED RESOURCE LINKS", system, StringComparison.Ordinal);
        Assert.Contains("https://www.poe2wiki.net/", system, StringComparison.Ordinal);
        Assert.Contains("[BACKSEAT MEMORY]", system, StringComparison.Ordinal);
        Assert.Contains("<backseat-mem>", system, StringComparison.Ordinal);
        Assert.Contains("Auto-capture is ON", system, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Search_grounding_tool_is_only_sent_when_enabled()
    {
        var store = new InMemorySecretStore();
        store.SetSecret(SecretKeys.GeminiApiKey, HttpTestData.GeminiKey);

        var disabledHandler = new StubHttpHandler();
        disabledHandler.EnqueueSse(HttpTestData.GeminiChunk("No tools"));
        await using (var disabled = new GeminiApiBackend(
            HttpTestData.GeminiConfig(grounding: false),
            store,
            httpMessageHandler: disabledHandler))
        {
            await disabled.StartAsync(HttpTestData.Profile());
            await HttpTestData.CollectAsync(disabled, HttpTestData.Request("Hi"));
        }

        using (JsonDocument disabledDoc = JsonDocument.Parse(disabledHandler.Requests[0].Body))
        {
            Assert.False(disabledDoc.RootElement.TryGetProperty("tools", out _));
        }

        var enabledHandler = new StubHttpHandler();
        enabledHandler.EnqueueSse(HttpTestData.GeminiChunk("With tools"));
        await using (var enabled = new GeminiApiBackend(
            HttpTestData.GeminiConfig(grounding: true),
            store,
            httpMessageHandler: enabledHandler))
        {
            await enabled.StartAsync(HttpTestData.Profile());
            await HttpTestData.CollectAsync(enabled, HttpTestData.Request("Hi"));
        }

        using (JsonDocument enabledDoc = JsonDocument.Parse(enabledHandler.Requests[0].Body))
        {
            JsonElement tools = enabledDoc.RootElement.GetProperty("tools");
            Assert.Equal(1, tools.GetArrayLength());
            Assert.True(tools[0].TryGetProperty("google_search", out JsonElement search));
            Assert.Equal(JsonValueKind.Object, search.ValueKind);
        }
    }

    [Fact]
    public async Task Backseat_mem_side_channel_tag_passes_through_stream_for_orchestrator_filter()
    {
        const string payload = "{\"reason\":\"ring check\",\"ops\":[]}";
        var store = new InMemorySecretStore();
        store.SetSecret(SecretKeys.GeminiApiKey, HttpTestData.GeminiKey);
        var handler = new StubHttpHandler();
        handler.EnqueueSse(
            HttpTestData.GeminiChunk("Check your ring. "),
            HttpTestData.GeminiChunk($"<backseat-mem>{payload}</backseat-mem>"));

        await using var backend = new GeminiApiBackend(
            HttpTestData.GeminiConfig(),
            store,
            httpMessageHandler: handler);
        await backend.StartAsync(HttpTestData.Profile());
        string reply = await HttpTestData.CollectAsync(backend, HttpTestData.Request("Ring check"));

        Assert.Contains("<backseat-mem>", reply, StringComparison.Ordinal);
        Assert.Contains(payload, reply, StringComparison.Ordinal);

        var filter = new MemorySideChannelFilter();
        string visible = filter.Feed(reply) + filter.Flush();
        Assert.Equal("Check your ring.", visible.Trim());
        string captured = Assert.Single(filter.CapturedPayloads);
        Assert.Equal(payload, captured);
    }

    [Fact]
    public async Task Compaction_sends_non_streaming_turn_resets_history_and_rebuilds_prompt_from_disk()
    {
        using var temp = new TempDirectory();
        string soulPath = temp.WriteFile("SOUL.md", "# Soul\n\nVersion one soul.");
        var soulStore = new SoulStore(soulPath);
        var store = new InMemorySecretStore();
        store.SetSecret(SecretKeys.GeminiApiKey, HttpTestData.GeminiKey);
        var handler = new StubHttpHandler();
        handler.EnqueueSse(HttpTestData.GeminiChunk("First answer"));
        handler.EnqueueJson(HttpStatusCode.OK, HttpTestData.GeminiCompletion("{\"handoff\":\"ok\"}"));
        handler.EnqueueSse(HttpTestData.GeminiChunk("After compaction"));

        await using var backend = new GeminiApiBackend(
            HttpTestData.GeminiConfig(),
            store,
            httpMessageHandler: handler,
            soulStore: soulStore);
        await backend.StartAsync(HttpTestData.Profile());
        await HttpTestData.CollectAsync(backend, HttpTestData.Request("First question"));

        string? accepted = null;
        CompactResult result = await backend.CompactAsync(
            "COMPACT REQUEST",
            text =>
            {
                accepted = text;
                return new ApplyResult { Rev = 1, Summary = "ok" };
            },
            CancellationToken.None,
            timeoutSeconds: 30);

        Assert.Equal("done", result.Outcome);
        Assert.Equal("{\"handoff\":\"ok\"}", accepted);
        Assert.Equal(0, backend.TurnCount);
        Assert.Null(backend.LastContextUsage);

        CapturedHttpRequest compactionRequest = handler.Requests[1];
        Assert.EndsWith(
            "/v1beta/models/gemini-2.5-flash:generateContent",
            compactionRequest.Uri.ToString(),
            StringComparison.Ordinal);
        using (JsonDocument compactionDoc = JsonDocument.Parse(compactionRequest.Body))
        {
            JsonElement contents = compactionDoc.RootElement.GetProperty("contents");
            Assert.Equal(3, contents.GetArrayLength());
            Assert.Equal(
                "User question: First question",
                contents[0].GetProperty("parts")[0].GetProperty("text").GetString());
            Assert.Equal("First answer", contents[1].GetProperty("parts")[0].GetProperty("text").GetString());
            Assert.Equal("COMPACT REQUEST", contents[2].GetProperty("parts")[0].GetProperty("text").GetString());
        }

        File.WriteAllText(soulPath, "# Soul\n\nVersion two soul.");
        await HttpTestData.CollectAsync(backend, HttpTestData.Request("Next question"));

        CapturedHttpRequest nextRequest = handler.Requests[2];
        string system = HttpTestData.GeminiSystemPrompt(nextRequest.Body);
        Assert.Contains("Version two soul.", system, StringComparison.Ordinal);
        Assert.DoesNotContain("Version one soul.", system, StringComparison.Ordinal);
        using (JsonDocument nextDoc = JsonDocument.Parse(nextRequest.Body))
        {
            JsonElement contents = nextDoc.RootElement.GetProperty("contents");
            Assert.Equal(1, contents.GetArrayLength());
            Assert.Equal(
                "User question: Next question",
                contents[0].GetProperty("parts")[0].GetProperty("text").GetString());
        }

        Assert.Equal(1, backend.TurnCount);
    }

    [Fact]
    public async Task Compaction_skips_without_turns_and_returns_cancelled_when_canceled()
    {
        var store = new InMemorySecretStore();
        store.SetSecret(SecretKeys.GeminiApiKey, HttpTestData.GeminiKey);
        var handler = new StubHttpHandler();
        await using var backend = new GeminiApiBackend(
            HttpTestData.GeminiConfig(),
            store,
            httpMessageHandler: handler);
        await backend.StartAsync(HttpTestData.Profile());

        bool accepted = false;
        CompactResult skipped = await backend.CompactAsync(
            "COMPACT",
            _ =>
            {
                accepted = true;
                return new ApplyResult();
            },
            CancellationToken.None,
            30);
        Assert.Equal("skipped", skipped.Outcome);
        Assert.False(accepted);
        Assert.Empty(handler.Requests);

        using var canceled = new CancellationTokenSource();
        canceled.Cancel();
        CompactResult cancelled = await backend.CompactAsync(
            "COMPACT",
            _ => new ApplyResult(),
            canceled.Token,
            30);
        Assert.Equal("cancelled", cancelled.Outcome);
    }

    [Theory]
    [InlineData(HttpStatusCode.Unauthorized)]
    [InlineData(HttpStatusCode.Forbidden)]
    public async Task Auth_errors_return_friendly_scrubbed_message(HttpStatusCode status)
    {
        var store = new InMemorySecretStore();
        store.SetSecret(SecretKeys.GeminiApiKey, HttpTestData.GeminiKey);
        var handler = new StubHttpHandler();
        handler.EnqueueJson(
            status,
            $"{{\"error\":{{\"code\":{(int)status},\"message\":\"Invalid key {HttpTestData.GeminiKey}\"}}}}");
        await using var backend = new GeminiApiBackend(
            HttpTestData.GeminiConfig(),
            store,
            httpMessageHandler: handler);
        await backend.StartAsync(HttpTestData.Profile());

        HttpLlmException ex = await HttpTestData.CollectErrorAsync(backend, HttpTestData.Request("Hi"));

        Assert.Equal(HttpLlmErrorCodes.Unauthorized, ex.ErrorCode);
        Assert.Equal(
            "That API key wasn't accepted by Google Gemini. Paste a valid key and test again.",
            ex.Message);
        Assert.DoesNotContain(HttpTestData.GeminiKey, ex.Message, StringComparison.Ordinal);
        Assert.DoesNotContain(HttpTestData.GeminiKey, ex.FriendlyHint ?? string.Empty, StringComparison.Ordinal);
        Assert.Equal(0, backend.TurnCount);
        Assert.Single(handler.Requests);
    }

    [Fact]
    public async Task NotFound_reports_model_name_without_retry()
    {
        var store = new InMemorySecretStore();
        store.SetSecret(SecretKeys.GeminiApiKey, HttpTestData.GeminiKey);
        var handler = new StubHttpHandler();
        handler.EnqueueJson(
            HttpStatusCode.NotFound,
            "{\"error\":{\"code\":404,\"message\":\"models/gemini-2.5-flash is not found\"}}");
        await using var backend = new GeminiApiBackend(
            HttpTestData.GeminiConfig(),
            store,
            httpMessageHandler: handler);
        await backend.StartAsync(HttpTestData.Profile());

        HttpLlmException ex = await HttpTestData.CollectErrorAsync(backend, HttpTestData.Request("Hi"));

        Assert.Equal(HttpLlmErrorCodes.ModelNotFound, ex.ErrorCode);
        Assert.Equal(
            "Model 'gemini-2.5-flash' isn't available for this key. Pick another model from the dropdown.",
            ex.Message);
        Assert.Single(handler.Requests);
    }

    [Fact]
    public async Task Rate_limit_retries_once_when_retry_after_is_short()
    {
        var store = new InMemorySecretStore();
        store.SetSecret(SecretKeys.GeminiApiKey, HttpTestData.GeminiKey);
        var handler = new StubHttpHandler();
        handler.Enqueue(_ =>
        {
            var response = new HttpResponseMessage((HttpStatusCode)429)
            {
                Content = new StringContent(
                    "{\"error\":{\"message\":\"Rate limit exceeded\"}}",
                    Encoding.UTF8,
                    "application/json"),
            };
            response.Headers.TryAddWithoutValidation("Retry-After", "0");
            return Task.FromResult(response);
        });
        handler.EnqueueSse(HttpTestData.GeminiChunk("Recovered"));
        await using var backend = new GeminiApiBackend(
            HttpTestData.GeminiConfig(),
            store,
            httpMessageHandler: handler);
        await backend.StartAsync(HttpTestData.Profile());

        string reply = await HttpTestData.CollectAsync(backend, HttpTestData.Request("Hi"));

        Assert.Equal("Recovered", reply);
        Assert.Equal(2, handler.Requests.Count);
        Assert.Equal(1, backend.TurnCount);
    }

    [Fact]
    public async Task Rate_limit_with_long_retry_after_does_not_retry()
    {
        var store = new InMemorySecretStore();
        store.SetSecret(SecretKeys.GeminiApiKey, HttpTestData.GeminiKey);
        var handler = new StubHttpHandler();
        handler.Enqueue(_ =>
        {
            var response = new HttpResponseMessage((HttpStatusCode)429)
            {
                Content = new StringContent(
                    "{\"error\":{\"message\":\"Rate limit exceeded\"}}",
                    Encoding.UTF8,
                    "application/json"),
            };
            response.Headers.TryAddWithoutValidation("Retry-After", "10");
            return Task.FromResult(response);
        });
        await using var backend = new GeminiApiBackend(
            HttpTestData.GeminiConfig(),
            store,
            httpMessageHandler: handler);
        await backend.StartAsync(HttpTestData.Profile());

        HttpLlmException ex = await HttpTestData.CollectErrorAsync(backend, HttpTestData.Request("Hi"));

        Assert.Equal(HttpLlmErrorCodes.RateLimited, ex.ErrorCode);
        Assert.Equal("Rate limit reached on Google Gemini. Wait 10s and try again.", ex.Message);
        Assert.Equal(10.0, ex.RetryAfterSeconds ?? -1);
        Assert.Single(handler.Requests);
    }

    [Fact]
    public async Task Quota_exhausted_429_returns_daily_limit_without_retry()
    {
        var store = new InMemorySecretStore();
        store.SetSecret(SecretKeys.GeminiApiKey, HttpTestData.GeminiKey);
        var handler = new StubHttpHandler();
        handler.EnqueueJson(
            (HttpStatusCode)429,
            "{\"error\":{\"code\":429,\"message\":\"Quota exceeded\",\"status\":\"RESOURCE_EXHAUSTED\"}}");
        await using var backend = new GeminiApiBackend(
            HttpTestData.GeminiConfig(),
            store,
            httpMessageHandler: handler);
        await backend.StartAsync(HttpTestData.Profile());

        HttpLlmException ex = await HttpTestData.CollectErrorAsync(backend, HttpTestData.Request("Hi"));

        Assert.Equal(HttpLlmErrorCodes.QuotaExhausted, ex.ErrorCode);
        Assert.Contains("free daily limit", ex.Message, StringComparison.Ordinal);
        Assert.Contains("midnight Pacific", ex.Message, StringComparison.Ordinal);
        Assert.Contains("Google AI Studio", ex.Message, StringComparison.Ordinal);
        Assert.Single(handler.Requests);
    }

    [Fact]
    public async Task Grounding_429_returns_billing_hint_without_retry()
    {
        var store = new InMemorySecretStore();
        store.SetSecret(SecretKeys.GeminiApiKey, HttpTestData.GeminiKey);
        var handler = new StubHttpHandler();
        handler.EnqueueJson(
            (HttpStatusCode)429,
            "{\"error\":{\"code\":429,\"message\":\"Google Search grounding requires billing\",\"status\":\"RESOURCE_EXHAUSTED\"}}");
        await using var backend = new GeminiApiBackend(
            HttpTestData.GeminiConfig(grounding: true),
            store,
            httpMessageHandler: handler);
        await backend.StartAsync(HttpTestData.Profile());

        HttpLlmException ex = await HttpTestData.CollectErrorAsync(backend, HttpTestData.Request("Hi"));

        Assert.Equal(HttpLlmErrorCodes.QuotaExhausted, ex.ErrorCode);
        Assert.Contains("billed Google AI Studio project", ex.FriendlyHint ?? string.Empty, StringComparison.Ordinal);
        Assert.Contains("Turn off Search grounding", ex.FriendlyHint ?? string.Empty, StringComparison.Ordinal);
        Assert.Single(handler.Requests);
    }

    [Fact]
    public async Task Bad_request_scrubs_provider_message_and_redacts_key()
    {
        var store = new InMemorySecretStore();
        store.SetSecret(SecretKeys.GeminiApiKey, HttpTestData.GeminiKey);
        var handler = new StubHttpHandler();
        handler.EnqueueJson(
            HttpStatusCode.BadRequest,
            $"{{\"error\":{{\"message\":\"Invalid image payload for key {HttpTestData.GeminiKey}\"}}}}");
        await using var backend = new GeminiApiBackend(
            HttpTestData.GeminiConfig(),
            store,
            httpMessageHandler: handler);
        await backend.StartAsync(HttpTestData.Profile());

        HttpLlmException ex = await HttpTestData.CollectErrorAsync(backend, HttpTestData.Request("Hi"));

        Assert.Equal(HttpLlmErrorCodes.BadRequest, ex.ErrorCode);
        Assert.Contains("Invalid image payload", ex.Message, StringComparison.Ordinal);
        Assert.DoesNotContain(HttpTestData.GeminiKey, ex.Message, StringComparison.Ordinal);
        Assert.Contains(SecretRedactor.RedactedPlaceholder, ex.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Timeout_and_network_errors_return_friendly_message()
    {
        var store = new InMemorySecretStore();
        store.SetSecret(SecretKeys.GeminiApiKey, HttpTestData.GeminiKey);
        var timeoutHandler = new StubHttpHandler();
        timeoutHandler.Enqueue(_ => Task.FromException<HttpResponseMessage>(
            new TaskCanceledException("simulated timeout")));
        await using var timeoutBackend = new GeminiApiBackend(
            HttpTestData.GeminiConfig(),
            store,
            httpMessageHandler: timeoutHandler);
        await timeoutBackend.StartAsync(HttpTestData.Profile());
        HttpLlmException timeout = await HttpTestData.CollectErrorAsync(
            timeoutBackend,
            HttpTestData.Request("Hi"));
        Assert.Equal(HttpLlmErrorCodes.Timeout, timeout.ErrorCode);
        Assert.Equal(
            "Couldn't reach Google Gemini. Check your connection and try again.",
            timeout.Message);

        var networkHandler = new StubHttpHandler();
        networkHandler.Enqueue(_ => Task.FromException<HttpResponseMessage>(
            new HttpRequestException("connection refused")));
        await using var networkBackend = new GeminiApiBackend(
            HttpTestData.GeminiConfig(),
            store,
            httpMessageHandler: networkHandler);
        await networkBackend.StartAsync(HttpTestData.Profile());
        HttpLlmException network = await HttpTestData.CollectErrorAsync(
            networkBackend,
            HttpTestData.Request("Hi"));
        Assert.Equal(HttpLlmErrorCodes.Network, network.ErrorCode);
        Assert.Equal(
            "Couldn't reach Google Gemini. Check your connection and try again.",
            network.Message);
    }

    [Fact]
    public async Task TestConnection_discovers_generate_content_models_with_get_and_zero_generation()
    {
        var store = new InMemorySecretStore();
        var handler = new StubHttpHandler();
        handler.EnqueueJson(
            HttpStatusCode.OK,
            """
            {
              "models": [
                {
                  "name": "models/gemini-2.5-flash",
                  "displayName": "Gemini 2.5 Flash",
                  "supportedGenerationMethods": ["generateContent", "countTokens"],
                  "inputTokenLimit": 1048576
                },
                {
                  "name": "models/gemini-embedding-001",
                  "displayName": "Gemini Embedding",
                  "supportedGenerationMethods": ["embedContent"],
                  "inputTokenLimit": 2048
                },
                {
                  "name": "models/gemini-2.5-pro",
                  "displayName": "Gemini 2.5 Pro",
                  "supportedGenerationMethods": ["generateContent"],
                  "inputTokenLimit": 2097152
                }
              ]
            }
            """);
        await using var backend = new GeminiApiBackend(
            HttpTestData.GeminiConfig(),
            store,
            httpMessageHandler: handler);

        HttpConnectionTestResult result = await backend.TestConnectionAsync(HttpTestData.GeminiKey);

        Assert.True(result.Ok);
        Assert.Null(result.ErrorCode);
        Assert.Equal(
            new[] { "gemini-2.5-flash", "gemini-2.5-pro" },
            result.Models.Select(static model => model.Id));
        Assert.Equal("Gemini 2.5 Flash", result.Models[0].Label);
        Assert.Equal(1048576, result.Models[0].ContextWindowTokens);
        Assert.Equal("gemini", result.Models[0].Provider);
        Assert.Contains("2 models available", result.Summary, StringComparison.Ordinal);
        CapturedHttpRequest request = Assert.Single(handler.Requests);
        Assert.Equal(HttpMethod.Get, request.Method);
        Assert.Equal(
            "https://generativelanguage.googleapis.com/v1beta/models?pageSize=50",
            request.Uri.ToString());
        Assert.Equal(HttpTestData.GeminiKey, request.Header("x-goog-api-key"));
        Assert.DoesNotContain(HttpTestData.GeminiKey, request.Uri.ToString(), StringComparison.Ordinal);
        Assert.Equal(0, backend.TurnCount);
    }

    [Fact]
    public async Task TestConnection_without_key_returns_missing_key_result()
    {
        var store = new InMemorySecretStore();
        var handler = new StubHttpHandler();
        await using var backend = new GeminiApiBackend(
            HttpTestData.GeminiConfig(),
            store,
            httpMessageHandler: handler);

        HttpConnectionTestResult result = await backend.TestConnectionAsync();

        Assert.False(result.Ok);
        Assert.Equal(HttpLlmErrorCodes.MissingKey, result.ErrorCode);
        Assert.Contains("No API key saved", result.Summary, StringComparison.Ordinal);
        Assert.Empty(result.Models);
        Assert.Empty(handler.Requests);
    }

    [Fact]
    public async Task TestConnection_uses_saved_secret_and_scrubs_401_response()
    {
        var store = new InMemorySecretStore();
        store.SetSecret(SecretKeys.GeminiApiKey, HttpTestData.GeminiKey);
        var handler = new StubHttpHandler();
        handler.EnqueueJson(
            HttpStatusCode.Unauthorized,
            $"{{\"error\":{{\"code\":401,\"message\":\"API key {HttpTestData.GeminiKey} not valid\"}}}}");
        await using var backend = new GeminiApiBackend(
            HttpTestData.GeminiConfig(),
            store,
            httpMessageHandler: handler);

        HttpConnectionTestResult result = await backend.TestConnectionAsync();

        Assert.False(result.Ok);
        Assert.Equal(HttpLlmErrorCodes.Unauthorized, result.ErrorCode);
        Assert.Equal(
            "That API key wasn't accepted by Google Gemini. Paste a valid key and test again.",
            result.Summary);
        Assert.DoesNotContain(HttpTestData.GeminiKey, result.Summary, StringComparison.Ordinal);
        CapturedHttpRequest request = Assert.Single(handler.Requests);
        Assert.Equal(HttpTestData.GeminiKey, request.Header("x-goog-api-key"));
    }
}

internal sealed record CapturedHttpRequest(
    HttpMethod Method,
    Uri Uri,
    string Body,
    IReadOnlyDictionary<string, string> Headers)
{
    public string? Header(string name)
        => Headers.TryGetValue(name, out string? value) ? value : null;
}

internal sealed class StubHttpHandler : HttpMessageHandler
{
    private readonly Queue<Func<HttpRequestMessage, string, Task<HttpResponseMessage>>> _responders = new();
    private readonly List<CapturedHttpRequest> _requests = [];

    public IReadOnlyList<CapturedHttpRequest> Requests => _requests;

    public StubHttpHandler Enqueue(Func<HttpRequestMessage, string, Task<HttpResponseMessage>> responder)
    {
        _responders.Enqueue(responder);
        return this;
    }

    public StubHttpHandler Enqueue(Func<HttpRequestMessage, Task<HttpResponseMessage>> responder)
        => Enqueue((request, _) => responder(request));

    public StubHttpHandler EnqueueResponse(HttpResponseMessage response)
        => Enqueue((_, _) => Task.FromResult(response));

    public StubHttpHandler EnqueueJson(HttpStatusCode status, string json)
        => EnqueueResponse(new HttpResponseMessage(status)
        {
            Content = new StringContent(json, Encoding.UTF8, "application/json"),
        });

    public StubHttpHandler EnqueueSse(params string[] payloads)
        => EnqueueResponse(HttpTestData.SseResponse(payloads));

    protected override async Task<HttpResponseMessage> SendAsync(
        HttpRequestMessage request,
        CancellationToken cancellationToken)
    {
        string body = request.Content is null
            ? string.Empty
            : await request.Content.ReadAsStringAsync(cancellationToken);
        var headers = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (KeyValuePair<string, IEnumerable<string>> header in request.Headers)
        {
            headers[header.Key] = string.Join(",", header.Value);
        }

        if (request.Content is not null)
        {
            foreach (KeyValuePair<string, IEnumerable<string>> header in request.Content.Headers)
            {
                headers[header.Key] = string.Join(",", header.Value);
            }
        }

        _requests.Add(new CapturedHttpRequest(
            request.Method,
            request.RequestUri ?? new Uri("http://localhost/"),
            body,
            headers));
        if (_responders.Count == 0)
        {
            throw new InvalidOperationException("No stub HTTP response was queued.");
        }

        return await _responders.Dequeue()(request, body);
    }
}

internal static class HttpTestData
{
    public const string GeminiKey = "AIzaSyA12345678901234567890123456789012";
    public const string OpenAiKey = "sk-proj-1234567890abcdefghijklmnopqrstuv";
    public const string OpenRouterKey = "sk-or-v1-1234567890abcdefghijklmnopqrstuv";

    public static LlmConfig GeminiConfig(
        bool grounding = false,
        string model = "gemini-2.5-flash",
        int timeoutSeconds = 10)
        => new()
        {
            Provider = LlmProviderCatalog.Gemini,
            Model = model,
            GeminiSearchGrounding = grounding,
            TurnTimeoutSeconds = timeoutSeconds,
        };

    public static LlmConfig OpenAiConfig(
        string provider = LlmProviderCatalog.OpenAi,
        string model = "gpt-5.4-mini",
        string effort = "",
        string apiBaseUrl = "",
        int timeoutSeconds = 10)
        => new()
        {
            Provider = provider,
            Model = model,
            Effort = effort,
            ApiBaseUrl = apiBaseUrl,
            TurnTimeoutSeconds = timeoutSeconds,
        };

    public static GameProfile Profile(string key = "poe2", string systemPrompt = "PROFILE PROMPT")
        => new(key, key)
        {
            SystemPrompt = systemPrompt,
        };

    public static CopilotRequest Request(
        string transcript,
        params CapturedImage[] images)
        => new(transcript, PttMode.Vision, images, [], "");

    public static CapturedImage Image(
        byte[]? data = null,
        string mime = "image/jpeg")
        => new(data ?? [1, 2, 3, 4], mime, 0, 0, 1, 1);

    public static async Task<string> CollectAsync(ILlmBackend backend, CopilotRequest request)
    {
        var builder = new StringBuilder();
        await foreach (string token in backend.AskStreamAsync(request, CancellationToken.None))
        {
            builder.Append(token);
        }

        return builder.ToString();
    }

    public static async Task<HttpLlmException> CollectErrorAsync(
        ILlmBackend backend,
        CopilotRequest request)
    {
        return await Assert.ThrowsAsync<HttpLlmException>(async () =>
        {
            await foreach (string _ in backend.AskStreamAsync(request, CancellationToken.None))
            {
            }
        });
    }

    public static HttpResponseMessage SseResponse(params string[] payloads)
    {
        var builder = new StringBuilder();
        foreach (string payload in payloads)
        {
            builder.Append("data: ").Append(payload).Append("\n\n");
        }

        return new HttpResponseMessage(HttpStatusCode.OK)
        {
            Content = new StringContent(builder.ToString(), Encoding.UTF8, "text/event-stream"),
        };
    }

    public static string GeminiChunk(
        string text,
        long prompt = 0,
        long candidates = 0,
        long total = 0)
    {
        var root = new JsonObject
        {
            ["candidates"] = new JsonArray
            {
                new JsonObject
                {
                    ["content"] = new JsonObject
                    {
                        ["role"] = "model",
                        ["parts"] = new JsonArray
                        {
                            new JsonObject { ["text"] = text },
                        },
                    },
                },
            },
        };
        if (prompt > 0 || candidates > 0 || total > 0)
        {
            root["usageMetadata"] = new JsonObject
            {
                ["promptTokenCount"] = prompt,
                ["candidatesTokenCount"] = candidates,
                ["totalTokenCount"] = total,
            };
        }

        return root.ToJsonString();
    }

    public static string GeminiCompletion(string text)
    {
        var root = new JsonObject
        {
            ["candidates"] = new JsonArray
            {
                new JsonObject
                {
                    ["content"] = new JsonObject
                    {
                        ["role"] = "model",
                        ["parts"] = new JsonArray
                        {
                            new JsonObject { ["text"] = text },
                        },
                    },
                },
            },
            ["usageMetadata"] = new JsonObject
            {
                ["promptTokenCount"] = 5,
                ["candidatesTokenCount"] = 2,
                ["totalTokenCount"] = 7,
            },
        };
        return root.ToJsonString();
    }

    public static string OpenAiChunk(
        string? content,
        long prompt = 0,
        long completion = 0,
        long total = 0)
    {
        var root = new JsonObject();
        if (content is null)
        {
            root["choices"] = new JsonArray();
        }
        else
        {
            root["choices"] = new JsonArray
            {
                new JsonObject
                {
                    ["index"] = 0,
                    ["delta"] = new JsonObject { ["content"] = content },
                },
            };
        }

        if (prompt > 0 || completion > 0 || total > 0)
        {
            root["usage"] = new JsonObject
            {
                ["prompt_tokens"] = prompt,
                ["completion_tokens"] = completion,
                ["total_tokens"] = total,
            };
        }

        return root.ToJsonString();
    }

    public static string OpenAiCompletion(string text)
    {
        var root = new JsonObject
        {
            ["choices"] = new JsonArray
            {
                new JsonObject
                {
                    ["message"] = new JsonObject
                    {
                        ["role"] = "assistant",
                        ["content"] = text,
                    },
                },
            },
            ["usage"] = new JsonObject
            {
                ["prompt_tokens"] = 5,
                ["completion_tokens"] = 2,
                ["total_tokens"] = 7,
            },
        };
        return root.ToJsonString();
    }

    public static string GeminiSystemPrompt(string requestBody)
    {
        using JsonDocument doc = JsonDocument.Parse(requestBody);
        return doc.RootElement
            .GetProperty("systemInstruction")
            .GetProperty("parts")[0]
            .GetProperty("text")
            .GetString() ?? string.Empty;
    }

    public static string OpenAiSystemPrompt(string requestBody)
    {
        using JsonDocument doc = JsonDocument.Parse(requestBody);
        JsonElement messages = doc.RootElement.GetProperty("messages");
        foreach (JsonElement message in messages.EnumerateArray())
        {
            if (string.Equals(
                    message.GetProperty("role").GetString(),
                    "system",
                    StringComparison.Ordinal))
            {
                return message.GetProperty("content").GetString() ?? string.Empty;
            }
        }

        return string.Empty;
    }
}

internal sealed class FakeHttpMemoryService : IMemoryService
{
    public List<MemoryFactLine> Facts { get; } = [];

    public List<string> PromptParts { get; } = [];

    public IReadOnlyList<MemoryFactLine> GetMemoryFacts(string profileKey) => Facts;

    public IReadOnlyList<string> RenderPromptParts(string profileKey, string liveCharacter = "")
        => PromptParts;

    public MemoryView View(string profileKey) => new() { Profile = profileKey };

    public IReadOnlyList<GearSlotInfo> GearSlots(string profileKey) => [];

    public ApplyResult Apply(
        string profileKey,
        OpsRequest request,
        MemoryOrigin origin,
        string? sessionId = null)
        => new();

    public ApplyResult Undo(
        string profileKey,
        int? rev = null,
        MemoryOrigin origin = MemoryOrigin.Undo)
        => new();

    public IReadOnlyList<MemoryHistoryEntry> History(string profileKey, int limit = 20) => [];

    public HandoffInfo? GetHandoff(string profileKey) => null;

    public ApplyResult WriteHandoff(
        string profileKey,
        Handoff handoff,
        MemoryOrigin origin = MemoryOrigin.Compaction)
        => new();

    public ApplyResult? ClearHandoff(string profileKey, MemoryOrigin origin) => null;

    public string RenderUpdateContext(string profileKey, IReadOnlySet<ChangeKind> kinds) => string.Empty;

    public void BeginTurn(TurnContext ctx)
    {
    }

    public void EndTurn(string turnId)
    {
    }

    public void BindSession(string sessionId, string profileKey)
    {
    }

    public string? SessionProfile(string sessionId) => null;

    public MemoryEvent? Reconcile(string profileKey) => null;

    public void AddListener(Action<MemoryEvent> listener)
    {
    }

    public void Close()
    {
    }

    public void Dispose()
    {
    }
}
