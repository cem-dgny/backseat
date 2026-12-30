using System.Net;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Backseat.Core.Config;
using Backseat.Core.Contracts;
using Backseat.Core.Llm;
using Backseat.Core.Memory;
using Backseat.Core.Packs;
using Backseat.Core.Profiles;
using Backseat.Core.Security;
using Backseat.Core.Tests.Config;
using Backseat.Core.Tests.Infrastructure;
using Backseat.Core.Tests.Packs;
using Xunit;

namespace Backseat.Core.Tests.Llm;

public sealed class OpenAiCompatibleBackendTests
{
    [Fact]
    public async Task Streams_deltas_parses_usage_and_sends_bearer_auth()
    {
        var store = new InMemorySecretStore();
        store.SetSecret(SecretKeys.OpenAiApiKey, HttpTestData.OpenAiKey);
        var handler = new StubHttpHandler();
        handler.EnqueueSse(
            HttpTestData.OpenAiChunk("Hello"),
            HttpTestData.OpenAiChunk("!"),
            HttpTestData.OpenAiChunk(null, prompt: 14, completion: 3, total: 17));

        await using var backend = new OpenAiCompatibleBackend(
            HttpTestData.OpenAiConfig(),
            store,
            httpMessageHandler: handler);
        await backend.StartAsync(HttpTestData.Profile());

        string reply = await HttpTestData.CollectAsync(
            backend,
            HttpTestData.Request("Should I exalt this ring?"));

        Assert.Equal("Hello!", reply);
        Assert.Equal(1, backend.TurnCount);
        CapturedHttpRequest request = Assert.Single(handler.Requests);
        Assert.Equal(HttpMethod.Post, request.Method);
        Assert.Equal("https://api.openai.com/v1/chat/completions", request.Uri.ToString());
        Assert.Equal($"Bearer {HttpTestData.OpenAiKey}", request.Header("Authorization"));
        Assert.Null(request.Header("HTTP-Referer"));
        Assert.Null(request.Header("X-Title"));

        using JsonDocument doc = JsonDocument.Parse(request.Body);
        JsonElement root = doc.RootElement;
        Assert.Equal("gpt-5.4-mini", root.GetProperty("model").GetString());
        Assert.True(root.GetProperty("stream").GetBoolean());
        Assert.True(root.GetProperty("stream_options").GetProperty("include_usage").GetBoolean());
        Assert.False(root.TryGetProperty("reasoning_effort", out _));
        JsonElement messages = root.GetProperty("messages");
        Assert.Equal("system", messages[0].GetProperty("role").GetString());
        Assert.Equal("user", messages[1].GetProperty("role").GetString());
        Assert.Contains(
            "User question: Should I exalt this ring?",
            messages[1].GetProperty("content").GetString(),
            StringComparison.Ordinal);

        ContextUsageInfo usage = Assert.IsType<ContextUsageInfo>(backend.LastContextUsage);
        Assert.Equal(14, usage.InputTokens);
        Assert.Equal(3, usage.OutputTokens);
        Assert.Equal(17, usage.TotalTokens);
        Assert.Equal("gpt-5.4-mini", usage.Model);
    }

    [Fact]
    public async Task OpenRouter_sends_attribution_headers_and_default_base_url()
    {
        var store = new InMemorySecretStore();
        store.SetSecret(SecretKeys.OpenRouterApiKey, HttpTestData.OpenRouterKey);
        var handler = new StubHttpHandler();
        handler.EnqueueSse(HttpTestData.OpenAiChunk("Router reply"));
        await using var backend = new OpenAiCompatibleBackend(
            HttpTestData.OpenAiConfig(
                provider: LlmProviderCatalog.OpenRouter,
                model: "google/gemini-2.5-flash"),
            store,
            httpMessageHandler: handler);
        await backend.StartAsync(HttpTestData.Profile());

        string reply = await HttpTestData.CollectAsync(backend, HttpTestData.Request("Hi"));

        Assert.Equal("Router reply", reply);
        CapturedHttpRequest request = Assert.Single(handler.Requests);
        Assert.Equal("https://openrouter.ai/api/v1/chat/completions", request.Uri.ToString());
        Assert.Equal($"Bearer {HttpTestData.OpenRouterKey}", request.Header("Authorization"));
        Assert.Equal("https://github.com/cem-dgny/backseat", request.Header("HTTP-Referer"));
        Assert.Equal("Backseat", request.Header("X-Title"));
        foreach (KeyValuePair<string, string> header in request.Headers)
        {
            Assert.DoesNotContain("do" + "gan", header.Value, StringComparison.OrdinalIgnoreCase);
        }

        using JsonDocument doc = JsonDocument.Parse(request.Body);
        Assert.Equal("google/gemini-2.5-flash", doc.RootElement.GetProperty("model").GetString());
    }

    [Theory]
    [InlineData("openai", "", "gpt-5.4-mini")]
    [InlineData("openai", "gemini-4-neon-low", "gpt-5.4-mini")]
    [InlineData("openrouter", "", "google/gemini-2.5-flash")]
    [InlineData("openrouter", "gemini-4-neon-low", "google/gemini-2.5-flash")]
    public async Task Uses_provider_default_model_when_config_model_is_empty_or_agy_default(
        string provider,
        string configuredModel,
        string expectedModel)
    {
        string body = await CaptureRequestBodyAsync(
            HttpTestData.OpenAiConfig(provider: provider, model: configuredModel),
            provider,
            provider == LlmProviderCatalog.OpenRouter
                ? SecretKeys.OpenRouterApiKey
                : SecretKeys.OpenAiApiKey,
            provider == LlmProviderCatalog.OpenRouter
                ? HttpTestData.OpenRouterKey
                : HttpTestData.OpenAiKey);

        using JsonDocument doc = JsonDocument.Parse(body);
        Assert.Equal(expectedModel, doc.RootElement.GetProperty("model").GetString());
    }

    [Fact]
    public async Task Sends_data_uri_image_and_replaces_it_with_placeholder_on_later_turn()
    {
        var store = new InMemorySecretStore();
        store.SetSecret(SecretKeys.OpenAiApiKey, HttpTestData.OpenAiKey);
        var handler = new StubHttpHandler();
        handler.EnqueueSse(HttpTestData.OpenAiChunk("First"));
        handler.EnqueueSse(HttpTestData.OpenAiChunk("Second"));
        await using var backend = new OpenAiCompatibleBackend(
            HttpTestData.OpenAiConfig(),
            store,
            httpMessageHandler: handler);
        await backend.StartAsync(HttpTestData.Profile());

        byte[] imageBytes = [9, 8, 7, 6];
        await HttpTestData.CollectAsync(
            backend,
            HttpTestData.Request("Compare these two rings.", HttpTestData.Image(imageBytes)));
        await HttpTestData.CollectAsync(backend, HttpTestData.Request("Which is better?"));

        using (JsonDocument firstDoc = JsonDocument.Parse(handler.Requests[0].Body))
        {
            JsonElement messages = firstDoc.RootElement.GetProperty("messages");
            JsonElement content = messages[1].GetProperty("content");
            Assert.Equal(JsonValueKind.Array, content.ValueKind);
            Assert.Equal("text", content[0].GetProperty("type").GetString());
            Assert.Equal(
                "User question: Compare these two rings.",
                content[0].GetProperty("text").GetString());
            Assert.Equal("image_url", content[1].GetProperty("type").GetString());
            Assert.Equal(
                $"data:image/jpeg;base64,{Convert.ToBase64String(imageBytes)}",
                content[1].GetProperty("image_url").GetProperty("url").GetString());
            Assert.Equal("auto", content[1].GetProperty("image_url").GetProperty("detail").GetString());
        }

        string secondBody = handler.Requests[1].Body;
        Assert.DoesNotContain("image_url", secondBody, StringComparison.Ordinal);
        Assert.DoesNotContain(Convert.ToBase64String(imageBytes), secondBody, StringComparison.Ordinal);
        using (JsonDocument secondDoc = JsonDocument.Parse(secondBody))
        {
            JsonElement messages = secondDoc.RootElement.GetProperty("messages");
            Assert.Equal(4, messages.GetArrayLength());
            Assert.Equal("user", messages[1].GetProperty("role").GetString());
            string storedUser = messages[1].GetProperty("content").GetString() ?? "";
            Assert.Contains("Compare these two rings.", storedUser, StringComparison.Ordinal);
            Assert.Contains(
                HttpConversationState.EarlierImagePlaceholder,
                storedUser,
                StringComparison.Ordinal);
            Assert.Equal("assistant", messages[2].GetProperty("role").GetString());
            Assert.Equal("First", messages[2].GetProperty("content").GetString());
            Assert.Equal("User question: Which is better?", messages[3].GetProperty("content").GetString());
        }

        Assert.Equal(2, backend.TurnCount);
    }

    [Theory]
    [InlineData("openai", "gpt-5.4-mini", "high", "high")]
    [InlineData("openai", "gpt-5.4-mini", "xhigh", "high")]
    [InlineData("openai", "gpt-5.4-mini", "none", null)]
    [InlineData("openai", "gpt-5.4-mini", "", null)]
    [InlineData("openai", "gpt-4o-mini", "high", null)]
    [InlineData("openrouter", "openai/gpt-5.4-mini", "high", null)]
    public async Task Reasoning_effort_is_sent_only_for_openai_reasoning_models(
        string provider,
        string model,
        string effort,
        string? expectedEffort)
    {
        string body = await CaptureRequestBodyAsync(
            HttpTestData.OpenAiConfig(provider: provider, model: model, effort: effort),
            provider,
            provider == LlmProviderCatalog.OpenRouter
                ? SecretKeys.OpenRouterApiKey
                : SecretKeys.OpenAiApiKey,
            provider == LlmProviderCatalog.OpenRouter
                ? HttpTestData.OpenRouterKey
                : HttpTestData.OpenAiKey);

        using JsonDocument doc = JsonDocument.Parse(body);
        if (expectedEffort is null)
        {
            Assert.False(doc.RootElement.TryGetProperty("reasoning_effort", out _));
        }
        else
        {
            Assert.Equal(expectedEffort, doc.RootElement.GetProperty("reasoning_effort").GetString());
        }
    }

    [Fact]
    public async Task System_prompt_includes_memory_blocks_grounding_and_backseat_mem_contract()
    {
        using var temp = new TempDirectory();
        string soulPath = temp.WriteFile("SOUL.md", "# Custom Soul\n\nStay concise.");
        var soulStore = new SoulStore(soulPath);
        var linksStore = new TrustedResourceLinksStore(temp.CreateDirectory("memory"));
        linksStore.Save("poe2", "- https://maxroll.gg/poe2 - Maxroll PoE2\n");

        var memory = new FakeHttpMemoryService();
        memory.Facts.Add(new MemoryFactLine
        {
            Date = "2026-02-03",
            Text = "Prefers short spoken answers",
        });
        var characterJson = new JsonObject
        {
            ["rev"] = 4,
            ["character"] = new JsonObject { ["class"] = "Ranger", ["level"] = 22 },
        };
        memory.PromptParts.Add(MemoryRender.RenderCharacterMemory(characterJson));
        memory.PromptParts.Add("[SESSION HANDOFF]\nAct 2 started.\n[/SESSION HANDOFF]");

        var store = new InMemorySecretStore();
        store.SetSecret(SecretKeys.OpenAiApiKey, HttpTestData.OpenAiKey);
        var handler = new StubHttpHandler();
        handler.EnqueueSse(HttpTestData.OpenAiChunk("Ready."));
        await using var backend = new OpenAiCompatibleBackend(
            HttpTestData.OpenAiConfig(),
            store,
            httpMessageHandler: handler,
            memory: memory,
            memoryConfig: new MemoryConfig(),
            soulStore: soulStore,
            resourceLinksStore: linksStore);
        await backend.StartAsync(new GameProfile("poe2", "Path of Exile 2")
        {
            SystemPrompt = "PROFILE PROMPT LINE",
        });

        await HttpTestData.CollectAsync(backend, HttpTestData.Request("Hello"));

        string system = HttpTestData.OpenAiSystemPrompt(handler.Requests[0].Body);
        Assert.Contains("Stay concise.", system, StringComparison.Ordinal);
        Assert.Contains(MemoryRender.InputModalityGroundingLine, system, StringComparison.Ordinal);
        Assert.Contains("PROFILE PROMPT LINE", system, StringComparison.Ordinal);
        Assert.Contains("[DURABLE MEMORY", system, StringComparison.Ordinal);
        Assert.Contains("Prefers short spoken answers", system, StringComparison.Ordinal);
        Assert.Contains("[CHARACTER MEMORY", system, StringComparison.Ordinal);
        Assert.Contains("Ranger", system, StringComparison.Ordinal);
        Assert.Contains("[SESSION HANDOFF]", system, StringComparison.Ordinal);
        Assert.Contains("[TRUSTED RESOURCE LINKS", system, StringComparison.Ordinal);
        Assert.Contains("https://maxroll.gg/poe2", system, StringComparison.Ordinal);
        Assert.Contains("[BACKSEAT MEMORY]", system, StringComparison.Ordinal);
        Assert.Contains("<backseat-mem>", system, StringComparison.Ordinal);
        Assert.Contains(
            "Only emit {\"op\":\"soul.update\",...} when the player explicitly asks",
            system,
            StringComparison.Ordinal);
        Assert.Contains(
            "Soul update rules: emit soul.update only for lasting standing preferences",
            system,
            StringComparison.Ordinal);
        Assert.Contains("never for one-off per-question asks", system, StringComparison.Ordinal);
        Assert.Contains(
            "use add_custom_instruction instead of forcing an unrelated preset chip",
            system,
            StringComparison.Ordinal);
        Assert.Contains(
            "keep game-specific build and reminder facts in per-game Saved Notes unless the player asks to put them in Soul or memory is disabled/stateless",
            system,
            StringComparison.Ordinal);
        Assert.DoesNotContain("\u2014", system);
    }

    [Fact]
    public async Task Http_system_prompt_preserves_installed_pack_coaching_focus_options()
    {
        using var temp = new TempDirectory();
        string workspace = temp.CreateDirectory("workspace");
        string packDir = Path.Combine(workspace, "profiles", "packs", "factorio");
        Directory.CreateDirectory(packDir);
        JsonObject manifest = PackTestData.MinimalManifest("factorio");
        manifest["name"] = "Factorio Pack";
        manifest["coachingFocusOptions"] = new JsonArray("Bases & Builds", "Boss Routes");
        File.WriteAllText(Path.Combine(packDir, "pack.json"), manifest.ToJsonString());
        File.WriteAllText(Path.Combine(packDir, "prompt.md"), "# Factorio Copilot\n");
        var packStore = new GamePackStore(workspace);
        Assert.True(packStore.TryGetInstalled("factorio", out InstalledGamePack? installed));

        string memoryRoot = Path.Combine(workspace, "profiles", "memory");
        var coaching = new GameCoachingStore(
            memoryRoot,
            focusOptionsProvider: (key, display) =>
                string.Equals(key, "factorio", StringComparison.OrdinalIgnoreCase)
                    ? GameCoachingFocusCatalog.Resolve(key, display, "generic", installed.Manifest)
                    : GameCoachingFocusCatalog.Resolve(key, display, "generic"));
        var soulStore = new SoulStore(
            Path.Combine(workspace, SoulStore.FileName),
            coachingStore: coaching);
        soulStore.EnsureSeeded();
        coaching.SaveState(
            "factorio",
            new GameCoachingState(
                SoulSpoilerGuard.LightHints,
                ["Boss Routes"],
                "Pack reminder."),
            "Factorio",
            "generic");

        var secretStore = new InMemorySecretStore();
        secretStore.SetSecret(SecretKeys.OpenAiApiKey, HttpTestData.OpenAiKey);
        var handler = new StubHttpHandler();
        handler.EnqueueSse(HttpTestData.OpenAiChunk("Use a main bus."));
        await using var backend = new OpenAiCompatibleBackend(
            HttpTestData.OpenAiConfig(),
            secretStore,
            httpMessageHandler: handler,
            memoryConfig: new MemoryConfig { Enabled = false },
            soulStore: soulStore,
            coachingStore: coaching);
        var profile = new GameProfile("factorio", "Factorio")
        {
            PackId = "factorio",
            MemorySchema = "generic",
            SystemPrompt = "FACTORIO PROFILE LINE",
        };
        await backend.StartAsync(profile);

        await HttpTestData.CollectAsync(backend, HttpTestData.Request("How should I route belts?"));

        string system = HttpTestData.OpenAiSystemPrompt(handler.Requests[0].Body);
        Assert.Contains("[GAME COACHING: Factorio]", system, StringComparison.Ordinal);
        Assert.Contains("- Coaching focus: Boss Routes", system, StringComparison.Ordinal);
        Assert.Contains("Pack reminder.", system, StringComparison.Ordinal);
        Assert.Contains("FACTORIO PROFILE LINE", system, StringComparison.Ordinal);
        Assert.DoesNotContain("\u2014", system);
    }

    [Fact]
    public async Task Backseat_mem_side_channel_tag_passes_through_stream_for_orchestrator_filter()
    {
        const string payload = "{\"reason\":\"level up\",\"ops\":[]}";
        var store = new InMemorySecretStore();
        store.SetSecret(SecretKeys.OpenAiApiKey, HttpTestData.OpenAiKey);
        var handler = new StubHttpHandler();
        handler.EnqueueSse(
            HttpTestData.OpenAiChunk("Nice level. "),
            HttpTestData.OpenAiChunk($"<backseat-mem>{payload}</backseat-mem>"),
            "[DONE]");
        await using var backend = new OpenAiCompatibleBackend(
            HttpTestData.OpenAiConfig(),
            store,
            httpMessageHandler: handler);
        await backend.StartAsync(HttpTestData.Profile());

        string reply = await HttpTestData.CollectAsync(backend, HttpTestData.Request("Level 15"));

        Assert.Contains("<backseat-mem>", reply, StringComparison.Ordinal);
        var filter = new MemorySideChannelFilter();
        string visible = filter.Feed(reply) + filter.Flush();
        Assert.Equal("Nice level.", visible.Trim());
        string captured = Assert.Single(filter.CapturedPayloads);
        Assert.Equal(payload, captured);
    }

    [Fact]
    public async Task Compaction_uses_non_streaming_chat_completion_resets_history_and_rebuilds_prompt()
    {
        using var temp = new TempDirectory();
        string soulPath = temp.WriteFile("SOUL.md", "# Soul\n\nVersion one soul.");
        var soulStore = new SoulStore(soulPath);
        var store = new InMemorySecretStore();
        store.SetSecret(SecretKeys.OpenAiApiKey, HttpTestData.OpenAiKey);
        var handler = new StubHttpHandler();
        handler.EnqueueSse(HttpTestData.OpenAiChunk("First answer"));
        handler.EnqueueJson(
            HttpStatusCode.OK,
            HttpTestData.OpenAiCompletion("{\"handoff\":\"ok\"}"));
        handler.EnqueueSse(HttpTestData.OpenAiChunk("After compaction"));
        await using var backend = new OpenAiCompatibleBackend(
            HttpTestData.OpenAiConfig(),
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
            30);

        Assert.Equal("done", result.Outcome);
        Assert.Equal("{\"handoff\":\"ok\"}", accepted);
        Assert.Equal(0, backend.TurnCount);
        Assert.Null(backend.LastContextUsage);

        CapturedHttpRequest compactionRequest = handler.Requests[1];
        Assert.Equal("https://api.openai.com/v1/chat/completions", compactionRequest.Uri.ToString());
        using (JsonDocument compactionDoc = JsonDocument.Parse(compactionRequest.Body))
        {
            JsonElement root = compactionDoc.RootElement;
            Assert.False(root.GetProperty("stream").GetBoolean());
            Assert.False(root.TryGetProperty("stream_options", out _));
            JsonElement messages = root.GetProperty("messages");
            Assert.Equal(4, messages.GetArrayLength());
            Assert.Equal("system", messages[0].GetProperty("role").GetString());
            Assert.Equal("User question: First question", messages[1].GetProperty("content").GetString());
            Assert.Equal("assistant", messages[2].GetProperty("role").GetString());
            Assert.Equal("First answer", messages[2].GetProperty("content").GetString());
            Assert.Equal("COMPACT REQUEST", messages[3].GetProperty("content").GetString());
        }

        File.WriteAllText(soulPath, "# Soul\n\nVersion two soul.");
        await HttpTestData.CollectAsync(backend, HttpTestData.Request("Next question"));

        CapturedHttpRequest nextRequest = handler.Requests[2];
        string system = HttpTestData.OpenAiSystemPrompt(nextRequest.Body);
        Assert.Contains("Version two soul.", system, StringComparison.Ordinal);
        Assert.DoesNotContain("Version one soul.", system, StringComparison.Ordinal);
        using (JsonDocument nextDoc = JsonDocument.Parse(nextRequest.Body))
        {
            JsonElement messages = nextDoc.RootElement.GetProperty("messages");
            Assert.Equal(2, messages.GetArrayLength());
            Assert.Equal("User question: Next question", messages[1].GetProperty("content").GetString());
        }

        Assert.Equal(1, backend.TurnCount);
    }

    [Fact]
    public async Task Compaction_skips_without_turns_and_returns_cancelled_when_canceled()
    {
        var store = new InMemorySecretStore();
        store.SetSecret(SecretKeys.OpenAiApiKey, HttpTestData.OpenAiKey);
        var handler = new StubHttpHandler();
        await using var backend = new OpenAiCompatibleBackend(
            HttpTestData.OpenAiConfig(),
            store,
            httpMessageHandler: handler);
        await backend.StartAsync(HttpTestData.Profile());

        CompactResult skipped = await backend.CompactAsync(
            "COMPACT",
            _ => new ApplyResult(),
            CancellationToken.None,
            30);
        Assert.Equal("skipped", skipped.Outcome);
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
        store.SetSecret(SecretKeys.OpenAiApiKey, HttpTestData.OpenAiKey);
        var handler = new StubHttpHandler();
        handler.EnqueueJson(
            status,
            $"{{\"error\":{{\"message\":\"Incorrect API key provided: {HttpTestData.OpenAiKey}\",\"type\":\"invalid_request_error\",\"code\":\"invalid_api_key\"}}}}");
        await using var backend = new OpenAiCompatibleBackend(
            HttpTestData.OpenAiConfig(),
            store,
            httpMessageHandler: handler);
        await backend.StartAsync(HttpTestData.Profile());

        HttpLlmException ex = await HttpTestData.CollectErrorAsync(backend, HttpTestData.Request("Hi"));

        Assert.Equal(HttpLlmErrorCodes.Unauthorized, ex.ErrorCode);
        Assert.Equal(
            "That API key wasn't accepted by OpenAI. Paste a valid key and test again.",
            ex.Message);
        Assert.DoesNotContain(HttpTestData.OpenAiKey, ex.Message, StringComparison.Ordinal);
        Assert.Single(handler.Requests);
    }

    [Fact]
    public async Task OpenRouter_errors_use_openrouter_display_name()
    {
        var store = new InMemorySecretStore();
        store.SetSecret(SecretKeys.OpenRouterApiKey, HttpTestData.OpenRouterKey);
        var handler = new StubHttpHandler();
        handler.EnqueueJson(
            HttpStatusCode.Unauthorized,
            "{\"error\":{\"message\":\"No auth credentials found\"}}");
        await using var backend = new OpenAiCompatibleBackend(
            HttpTestData.OpenAiConfig(provider: LlmProviderCatalog.OpenRouter),
            store,
            httpMessageHandler: handler);
        await backend.StartAsync(HttpTestData.Profile());

        HttpLlmException ex = await HttpTestData.CollectErrorAsync(backend, HttpTestData.Request("Hi"));

        Assert.Equal(HttpLlmErrorCodes.Unauthorized, ex.ErrorCode);
        Assert.Equal(
            "That API key wasn't accepted by OpenRouter. Paste a valid key and test again.",
            ex.Message);
    }

    [Fact]
    public async Task NotFound_reports_model_name_without_retry()
    {
        var store = new InMemorySecretStore();
        store.SetSecret(SecretKeys.OpenAiApiKey, HttpTestData.OpenAiKey);
        var handler = new StubHttpHandler();
        handler.EnqueueJson(
            HttpStatusCode.NotFound,
            "{\"error\":{\"message\":\"The model 'gpt-5.4-mini' does not exist\",\"code\":\"model_not_found\"}}");
        await using var backend = new OpenAiCompatibleBackend(
            HttpTestData.OpenAiConfig(),
            store,
            httpMessageHandler: handler);
        await backend.StartAsync(HttpTestData.Profile());

        HttpLlmException ex = await HttpTestData.CollectErrorAsync(backend, HttpTestData.Request("Hi"));

        Assert.Equal(HttpLlmErrorCodes.ModelNotFound, ex.ErrorCode);
        Assert.Equal(
            "Model 'gpt-5.4-mini' isn't available for this key. Pick another model from the dropdown.",
            ex.Message);
        Assert.Single(handler.Requests);
    }

    [Fact]
    public async Task Rate_limit_retries_once_when_retry_after_is_short()
    {
        var store = new InMemorySecretStore();
        store.SetSecret(SecretKeys.OpenAiApiKey, HttpTestData.OpenAiKey);
        var handler = new StubHttpHandler();
        handler.Enqueue(_ =>
        {
            var response = new HttpResponseMessage((HttpStatusCode)429)
            {
                Content = new StringContent(
                    "{\"error\":{\"message\":\"Rate limit reached\",\"type\":\"rate_limit_error\"}}",
                    Encoding.UTF8,
                    "application/json"),
            };
            response.Headers.TryAddWithoutValidation("Retry-After", "0");
            return Task.FromResult(response);
        });
        handler.EnqueueSse(HttpTestData.OpenAiChunk("Recovered"));
        await using var backend = new OpenAiCompatibleBackend(
            HttpTestData.OpenAiConfig(),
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
        store.SetSecret(SecretKeys.OpenAiApiKey, HttpTestData.OpenAiKey);
        var handler = new StubHttpHandler();
        handler.Enqueue(_ =>
        {
            var response = new HttpResponseMessage((HttpStatusCode)429)
            {
                Content = new StringContent(
                    "{\"error\":{\"message\":\"Rate limit reached\",\"type\":\"rate_limit_error\"}}",
                    Encoding.UTF8,
                    "application/json"),
            };
            response.Headers.TryAddWithoutValidation("Retry-After", "12");
            return Task.FromResult(response);
        });
        await using var backend = new OpenAiCompatibleBackend(
            HttpTestData.OpenAiConfig(),
            store,
            httpMessageHandler: handler);
        await backend.StartAsync(HttpTestData.Profile());

        HttpLlmException ex = await HttpTestData.CollectErrorAsync(backend, HttpTestData.Request("Hi"));

        Assert.Equal(HttpLlmErrorCodes.RateLimited, ex.ErrorCode);
        Assert.Equal("Rate limit reached on OpenAI. Wait 12s and try again.", ex.Message);
        Assert.Equal(12.0, ex.RetryAfterSeconds ?? -1);
        Assert.Single(handler.Requests);
    }

    [Fact]
    public async Task Quota_exhausted_429_returns_quota_message_without_retry()
    {
        var store = new InMemorySecretStore();
        store.SetSecret(SecretKeys.OpenAiApiKey, HttpTestData.OpenAiKey);
        var handler = new StubHttpHandler();
        handler.EnqueueJson(
            (HttpStatusCode)429,
            "{\"error\":{\"message\":\"You exceeded your current quota\",\"type\":\"insufficient_quota\",\"code\":\"insufficient_quota\"}}");
        await using var backend = new OpenAiCompatibleBackend(
            HttpTestData.OpenAiConfig(),
            store,
            httpMessageHandler: handler);
        await backend.StartAsync(HttpTestData.Profile());

        HttpLlmException ex = await HttpTestData.CollectErrorAsync(backend, HttpTestData.Request("Hi"));

        Assert.Equal(HttpLlmErrorCodes.QuotaExhausted, ex.ErrorCode);
        Assert.Contains("quota limit", ex.Message, StringComparison.Ordinal);
        Assert.Single(handler.Requests);
    }

    [Fact]
    public async Task Bad_request_scrubs_provider_message_and_redacts_key()
    {
        var store = new InMemorySecretStore();
        store.SetSecret(SecretKeys.OpenAiApiKey, HttpTestData.OpenAiKey);
        var handler = new StubHttpHandler();
        handler.EnqueueJson(
            HttpStatusCode.BadRequest,
            $"{{\"error\":{{\"message\":\"Unsupported image for key {HttpTestData.OpenAiKey}\",\"type\":\"invalid_request_error\"}}}}");
        await using var backend = new OpenAiCompatibleBackend(
            HttpTestData.OpenAiConfig(),
            store,
            httpMessageHandler: handler);
        await backend.StartAsync(HttpTestData.Profile());

        HttpLlmException ex = await HttpTestData.CollectErrorAsync(backend, HttpTestData.Request("Hi"));

        Assert.Equal(HttpLlmErrorCodes.BadRequest, ex.ErrorCode);
        Assert.Contains("Unsupported image", ex.Message, StringComparison.Ordinal);
        Assert.DoesNotContain(HttpTestData.OpenAiKey, ex.Message, StringComparison.Ordinal);
        Assert.Contains(SecretRedactor.RedactedPlaceholder, ex.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Timeout_and_network_errors_return_friendly_message()
    {
        var store = new InMemorySecretStore();
        store.SetSecret(SecretKeys.OpenAiApiKey, HttpTestData.OpenAiKey);
        var timeoutHandler = new StubHttpHandler();
        timeoutHandler.Enqueue(_ => Task.FromException<HttpResponseMessage>(
            new TaskCanceledException("simulated timeout")));
        await using var timeoutBackend = new OpenAiCompatibleBackend(
            HttpTestData.OpenAiConfig(),
            store,
            httpMessageHandler: timeoutHandler);
        await timeoutBackend.StartAsync(HttpTestData.Profile());
        HttpLlmException timeout = await HttpTestData.CollectErrorAsync(
            timeoutBackend,
            HttpTestData.Request("Hi"));
        Assert.Equal(HttpLlmErrorCodes.Timeout, timeout.ErrorCode);
        Assert.Equal(
            "Couldn't reach OpenAI. Check your connection and try again.",
            timeout.Message);

        var networkHandler = new StubHttpHandler();
        networkHandler.Enqueue(_ => Task.FromException<HttpResponseMessage>(
            new HttpRequestException("connection refused")));
        await using var networkBackend = new OpenAiCompatibleBackend(
            HttpTestData.OpenAiConfig(),
            store,
            httpMessageHandler: networkHandler);
        await networkBackend.StartAsync(HttpTestData.Profile());
        HttpLlmException network = await HttpTestData.CollectErrorAsync(
            networkBackend,
            HttpTestData.Request("Hi"));
        Assert.Equal(HttpLlmErrorCodes.Network, network.ErrorCode);
        Assert.Equal(
            "Couldn't reach OpenAI. Check your connection and try again.",
            network.Message);
    }

    [Fact]
    public async Task TestConnection_lists_openai_models_with_bearer_auth()
    {
        var store = new InMemorySecretStore();
        store.SetSecret(SecretKeys.OpenAiApiKey, HttpTestData.OpenAiKey);
        var handler = new StubHttpHandler();
        handler.EnqueueJson(
            HttpStatusCode.OK,
            """
            {
              "object": "list",
              "data": [
                { "id": "gpt-5.4-mini", "object": "model" },
                { "id": "gpt-4o", "object": "model" },
                { "id": "text-embedding-3-small", "object": "model" },
                { "id": "dall-e-3", "object": "model" }
              ]
            }
            """);
        await using var backend = new OpenAiCompatibleBackend(
            HttpTestData.OpenAiConfig(),
            store,
            httpMessageHandler: handler);

        HttpConnectionTestResult result = await backend.TestConnectionAsync();

        Assert.True(result.Ok);
        Assert.Null(result.ErrorCode);
        Assert.Equal(
            new[] { "gpt-5.4-mini", "gpt-4o" },
            result.Models.Select(static model => model.Id));
        Assert.Equal("openai", result.Models[0].Provider);
        CapturedHttpRequest request = Assert.Single(handler.Requests);
        Assert.Equal(HttpMethod.Get, request.Method);
        Assert.Equal("https://api.openai.com/v1/models", request.Uri.ToString());
        Assert.Equal($"Bearer {HttpTestData.OpenAiKey}", request.Header("Authorization"));
        Assert.Null(request.Header("HTTP-Referer"));
    }

    [Fact]
    public async Task TestConnection_filters_openrouter_models_to_image_input_when_metadata_available()
    {
        var store = new InMemorySecretStore();
        store.SetSecret(SecretKeys.OpenRouterApiKey, HttpTestData.OpenRouterKey);
        var handler = new StubHttpHandler();
        handler.EnqueueJson(
            HttpStatusCode.OK,
            """
            {
              "data": [
                {
                  "id": "google/gemini-2.5-flash",
                  "name": "Google: Gemini 2.5 Flash",
                  "context_length": 1048576,
                  "architecture": { "input_modalities": ["text", "image"] }
                },
                {
                  "id": "text-only/model",
                  "name": "Text Only Model",
                  "architecture": { "input_modalities": ["text"] }
                },
                {
                  "id": "no-metadata/model",
                  "name": "No Metadata Model"
                }
              ]
            }
            """);
        await using var backend = new OpenAiCompatibleBackend(
            HttpTestData.OpenAiConfig(provider: LlmProviderCatalog.OpenRouter),
            store,
            httpMessageHandler: handler);

        HttpConnectionTestResult result = await backend.TestConnectionAsync();

        Assert.True(result.Ok);
        Assert.Equal(
            new[] { "google/gemini-2.5-flash", "no-metadata/model" },
            result.Models.Select(static model => model.Id));
        Assert.Equal("Google: Gemini 2.5 Flash", result.Models[0].Label);
        Assert.Equal(1048576, result.Models[0].ContextWindowTokens);
        Assert.Equal("openrouter", result.Models[0].Provider);
        CapturedHttpRequest request = Assert.Single(handler.Requests);
        Assert.Equal("https://openrouter.ai/api/v1/models", request.Uri.ToString());
        Assert.Equal($"Bearer {HttpTestData.OpenRouterKey}", request.Header("Authorization"));
        Assert.Equal("https://github.com/cem-dgny/backseat", request.Header("HTTP-Referer"));
        Assert.Equal("Backseat", request.Header("X-Title"));
    }

    [Fact]
    public async Task Api_base_url_override_is_used_for_models_and_chat_completions()
    {
        var store = new InMemorySecretStore();
        store.SetSecret(SecretKeys.OpenAiApiKey, HttpTestData.OpenAiKey);
        var handler = new StubHttpHandler();
        handler.EnqueueJson(
            HttpStatusCode.OK,
            "{\"data\":[{\"id\":\"local-model\",\"name\":\"Local Model\"}]}");
        handler.EnqueueSse(HttpTestData.OpenAiChunk("Local reply"));
        await using var backend = new OpenAiCompatibleBackend(
            HttpTestData.OpenAiConfig(apiBaseUrl: "http://127.0.0.1:1234/v1/"),
            store,
            httpMessageHandler: handler);

        HttpConnectionTestResult result = await backend.TestConnectionAsync();
        Assert.True(result.Ok);
        Assert.Equal("local-model", Assert.Single(result.Models).Id);
        Assert.Equal(
            "http://127.0.0.1:1234/v1/models",
            handler.Requests[0].Uri.ToString());

        await backend.StartAsync(HttpTestData.Profile());
        string reply = await HttpTestData.CollectAsync(backend, HttpTestData.Request("Hi"));
        Assert.Equal("Local reply", reply);
        Assert.Equal(
            "http://127.0.0.1:1234/v1/chat/completions",
            handler.Requests[1].Uri.ToString());
    }

    [Fact]
    public async Task TestConnection_without_key_returns_missing_key_result()
    {
        var store = new InMemorySecretStore();
        var handler = new StubHttpHandler();
        await using var backend = new OpenAiCompatibleBackend(
            HttpTestData.OpenAiConfig(),
            store,
            httpMessageHandler: handler);

        HttpConnectionTestResult result = await backend.TestConnectionAsync();

        Assert.False(result.Ok);
        Assert.Equal(HttpLlmErrorCodes.MissingKey, result.ErrorCode);
        Assert.Contains("No API key saved", result.Summary, StringComparison.Ordinal);
        Assert.Empty(handler.Requests);
    }

    [Fact]
    public async Task TestConnection_uses_override_key_without_touching_secret_store()
    {
        var store = new InMemorySecretStore();
        var handler = new StubHttpHandler();
        handler.EnqueueJson(
            HttpStatusCode.OK,
            "{\"data\":[{\"id\":\"gpt-5.4-mini\"}]}");
        await using var backend = new OpenAiCompatibleBackend(
            HttpTestData.OpenAiConfig(),
            store,
            httpMessageHandler: handler);

        HttpConnectionTestResult result = await backend.TestConnectionAsync(HttpTestData.OpenAiKey);

        Assert.True(result.Ok);
        Assert.Equal(
            $"Bearer {HttpTestData.OpenAiKey}",
            Assert.Single(handler.Requests).Header("Authorization"));
        Assert.False(store.HasSecret(SecretKeys.OpenAiApiKey));
    }

    [Fact]
    public async Task Local_provider_uses_default_endpoint_and_never_sends_empty_bearer()
    {
        var store = new InMemorySecretStore();
        var handler = new StubHttpHandler();
        handler.EnqueueJson(
            HttpStatusCode.OK,
            """{"data":[{"id":"llama3.2:latest","name":"Llama 3.2"}]}""");
        handler.EnqueueSse(HttpTestData.OpenAiChunk("Local reply"));
        await using var backend = new OpenAiCompatibleBackend(
            HttpTestData.OpenAiConfig(provider: LlmProviderCatalog.Local, model: "llama3.2:latest"),
            store,
            httpMessageHandler: handler);

        HttpConnectionTestResult tested = await backend.TestConnectionAsync();

        Assert.True(tested.Ok);
        Assert.Contains("Local LLM", tested.Summary, StringComparison.Ordinal);
        Assert.Equal("llama3.2:latest", Assert.Single(tested.Models).Id);
        Assert.Equal("http://localhost:11434/v1/models", handler.Requests[0].Uri.ToString());
        Assert.Null(handler.Requests[0].Header("Authorization"));

        await backend.StartAsync(HttpTestData.Profile());
        string reply = await HttpTestData.CollectAsync(backend, HttpTestData.Request("Hi"));

        Assert.Equal("Local reply", reply);
        CapturedHttpRequest chat = handler.Requests[1];
        Assert.Equal("http://localhost:11434/v1/chat/completions", chat.Uri.ToString());
        Assert.Null(chat.Header("Authorization"));
        foreach (KeyValuePair<string, string> header in chat.Headers)
        {
            Assert.DoesNotContain("Bearer", header.Value, StringComparison.OrdinalIgnoreCase);
        }
    }

    [Fact]
    public async Task Local_provider_uses_configured_loopback_url_and_optional_key()
    {
        var store = new InMemorySecretStore();
        store.SetSecret(SecretKeys.LocalApiKey, "local-optional-key");
        var handler = new StubHttpHandler();
        handler.EnqueueJson(
            HttpStatusCode.OK,
            """{"data":[{"id":"qwen2.5-vl-7b","name":"Qwen VL"}]}""");
        handler.EnqueueSse(HttpTestData.OpenAiChunk("Configured reply"));
        await using var backend = new OpenAiCompatibleBackend(
            HttpTestData.OpenAiConfig(
                provider: LlmProviderCatalog.Local,
                model: "qwen2.5-vl-7b",
                apiBaseUrl: "http://127.0.0.1:1234/v1/"),
            store,
            httpMessageHandler: handler);

        HttpConnectionTestResult tested = await backend.TestConnectionAsync();
        Assert.True(tested.Ok);
        Assert.Equal("http://127.0.0.1:1234/v1/models", handler.Requests[0].Uri.ToString());
        Assert.Equal("Bearer local-optional-key", handler.Requests[0].Header("Authorization"));

        await backend.StartAsync(HttpTestData.Profile());
        await HttpTestData.CollectAsync(backend, HttpTestData.Request("Hi"));
        Assert.Equal("http://127.0.0.1:1234/v1/chat/completions", handler.Requests[1].Uri.ToString());
        Assert.Equal("Bearer local-optional-key", handler.Requests[1].Header("Authorization"));
    }

    [Fact]
    public async Task Local_provider_keeps_text_only_models_and_filters_non_chat_ids()
    {
        var store = new InMemorySecretStore();
        var handler = new StubHttpHandler();
        handler.EnqueueJson(
            HttpStatusCode.OK,
            """
            {
              "data": [
                {
                  "id": "llama3.2:latest",
                  "name": "Llama 3.2",
                  "context_length": 131072,
                  "architecture": { "input_modalities": ["text"] }
                },
                {
                  "id": "llava-vision:7b",
                  "name": "LLaVA Vision",
                  "architecture": { "input_modalities": ["text", "image"] }
                },
                { "id": "nomic-embed-text", "name": "Embedding" },
                { "id": "whisper-large-v3", "name": "Whisper" },
                { "id": "flux-image-gen", "name": "Image Gen" }
              ]
            }
            """);
        await using var backend = new OpenAiCompatibleBackend(
            HttpTestData.OpenAiConfig(provider: LlmProviderCatalog.Local, model: "llama3.2:latest"),
            store,
            httpMessageHandler: handler);

        HttpConnectionTestResult tested = await backend.TestConnectionAsync();

        Assert.True(tested.Ok);
        Assert.Equal(
            ["llama3.2:latest", "llava-vision:7b"],
            tested.Models.Select(static model => model.Id));
        Assert.Equal(131_072, tested.Models[0].ContextWindowTokens);
        Assert.Equal("local", tested.Models[0].Provider);
    }

    [Fact]
    public async Task Local_provider_empty_model_fails_pre_network_with_friendly_message()
    {
        var store = new InMemorySecretStore();
        var handler = new StubHttpHandler();
        await using var backend = new OpenAiCompatibleBackend(
            HttpTestData.OpenAiConfig(provider: LlmProviderCatalog.Local, model: "  "),
            store,
            httpMessageHandler: handler);
        await backend.StartAsync(HttpTestData.Profile());

        HttpLlmException error = await HttpTestData.CollectErrorAsync(
            backend,
            HttpTestData.Request("Hello"));

        Assert.Equal(HttpLlmErrorCodes.BadRequest, error.ErrorCode);
        Assert.Equal(
            "No model selected for Local LLM. Open Settings -> AI & Model and detect models.",
            error.Message);
        Assert.Empty(handler.Requests);
    }

    [Fact]
    public async Task Local_provider_rejects_non_loopback_base_url_at_request_time()
    {
        var store = new InMemorySecretStore();
        var handler = new StubHttpHandler();
        await using var backend = new OpenAiCompatibleBackend(
            HttpTestData.OpenAiConfig(
                provider: LlmProviderCatalog.Local,
                model: "llama3.2:latest",
                apiBaseUrl: "https://api.openai.com/v1"),
            store,
            httpMessageHandler: handler);

        HttpConnectionTestResult tested = await backend.TestConnectionAsync();

        Assert.False(tested.Ok);
        Assert.Contains("llm.api_base_url", tested.Summary, StringComparison.Ordinal);
        Assert.Empty(handler.Requests);
    }

    [Fact]
    public async Task Http_handlers_disable_redirects_and_local_handler_disables_proxy()
    {
        var store = new InMemorySecretStore();
        await using var local = new OpenAiCompatibleBackend(
            HttpTestData.OpenAiConfig(provider: LlmProviderCatalog.Local, model: "llama3.2:latest"),
            store);
        SocketsHttpHandler localHandler = ExtractHandler(local);
        Assert.False(localHandler.AllowAutoRedirect);
        Assert.False(localHandler.UseProxy);

        store.SetSecret(SecretKeys.OpenAiApiKey, HttpTestData.OpenAiKey);
        await using var remote = new OpenAiCompatibleBackend(
            HttpTestData.OpenAiConfig(),
            store);
        SocketsHttpHandler remoteHandler = ExtractHandler(remote);
        Assert.False(remoteHandler.AllowAutoRedirect);
    }

    private static SocketsHttpHandler ExtractHandler(HttpConversationBackendBase backend)
    {
        const System.Reflection.BindingFlags Flags =
            System.Reflection.BindingFlags.Instance
            | System.Reflection.BindingFlags.NonPublic
            | System.Reflection.BindingFlags.Public;
        System.Reflection.FieldInfo httpField = typeof(HttpConversationBackendBase)
            .GetField("_http", Flags)
            ?? throw new InvalidOperationException("HttpClient field not found");
        HttpClient client = (HttpClient)httpField.GetValue(backend)!;
        return FindSocketsHandler(client, depth: 0)
            ?? throw new InvalidOperationException("SocketsHttpHandler not found on HttpClient");
    }

    private static SocketsHttpHandler? FindSocketsHandler(object? value, int depth)
    {
        if (value is null || depth > 6)
        {
            return null;
        }

        if (value is SocketsHttpHandler sockets)
        {
            return sockets;
        }

        Type type = value.GetType();
        if (depth > 0
            && type.Namespace is not null
            && !type.Namespace.StartsWith("System.Net", StringComparison.Ordinal))
        {
            return null;
        }

        foreach (System.Reflection.FieldInfo field in type.GetFields(
            System.Reflection.BindingFlags.Instance
            | System.Reflection.BindingFlags.NonPublic
            | System.Reflection.BindingFlags.Public))
        {
            if (field.FieldType.IsPrimitive || field.FieldType == typeof(string))
            {
                continue;
            }

            SocketsHttpHandler? found = FindSocketsHandler(field.GetValue(value), depth + 1);
            if (found is not null)
            {
                return found;
            }
        }

        Type? baseType = type.BaseType;
        if (baseType is not null && baseType != typeof(object))
        {
            foreach (System.Reflection.FieldInfo field in baseType.GetFields(
                System.Reflection.BindingFlags.Instance
                | System.Reflection.BindingFlags.NonPublic
                | System.Reflection.BindingFlags.Public))
            {
                if (field.FieldType.IsPrimitive || field.FieldType == typeof(string))
                {
                    continue;
                }

                SocketsHttpHandler? found = FindSocketsHandler(field.GetValue(value), depth + 1);
                if (found is not null)
                {
                    return found;
                }
            }
        }

        return null;
    }

    [Fact]
    public async Task Local_provider_retries_once_without_images_and_remembers_text_only_model()
    {
        var store = new InMemorySecretStore();
        var handler = new StubHttpHandler();
        handler.EnqueueJson(
            HttpStatusCode.BadRequest,
            """{"error":{"message":"This model does not support image input"}}""");
        handler.EnqueueSse(HttpTestData.OpenAiChunk("Answer without screenshot"));
        handler.EnqueueSse(HttpTestData.OpenAiChunk("Second reply"));
        await using var backend = new OpenAiCompatibleBackend(
            HttpTestData.OpenAiConfig(provider: LlmProviderCatalog.Local, model: "llama3.2:latest"),
            store,
            httpMessageHandler: handler);
        await backend.StartAsync(HttpTestData.Profile());
        byte[] imageBytes = [4, 3, 2, 1];

        string first = await HttpTestData.CollectAsync(
            backend,
            HttpTestData.Request("What is this?", HttpTestData.Image(imageBytes)));

        Assert.Contains(HttpConversationBackendBase.ScreenshotOmittedNote, first, StringComparison.Ordinal);
        Assert.Contains("Answer without screenshot", first, StringComparison.Ordinal);
        Assert.Equal(2, handler.Requests.Count);
        Assert.Contains("image_url", handler.Requests[0].Body, StringComparison.Ordinal);
        Assert.Contains(Convert.ToBase64String(imageBytes), handler.Requests[0].Body, StringComparison.Ordinal);
        Assert.DoesNotContain("image_url", handler.Requests[1].Body, StringComparison.Ordinal);
        Assert.DoesNotContain(Convert.ToBase64String(imageBytes), handler.Requests[1].Body, StringComparison.Ordinal);
        Assert.Contains(
            HttpConversationBackendBase.ScreenshotOmittedNote,
            handler.Requests[1].Body,
            StringComparison.Ordinal);
        using (JsonDocument retryDoc = JsonDocument.Parse(handler.Requests[1].Body))
        {
            JsonElement retryUser = retryDoc.RootElement.GetProperty("messages")[1];
            Assert.Equal("user", retryUser.GetProperty("role").GetString());
            Assert.Equal(JsonValueKind.String, retryUser.GetProperty("content").ValueKind);
        }

        string second = await HttpTestData.CollectAsync(
            backend,
            HttpTestData.Request("Another screenshot?", HttpTestData.Image([9, 9, 9])));

        Assert.Contains(HttpConversationBackendBase.ScreenshotOmittedNote, second, StringComparison.Ordinal);
        Assert.Contains("Second reply", second, StringComparison.Ordinal);
        Assert.Equal(3, handler.Requests.Count);
        Assert.DoesNotContain("image_url", handler.Requests[2].Body, StringComparison.Ordinal);
        Assert.Contains(
            HttpConversationBackendBase.ScreenshotOmittedNote,
            handler.Requests[2].Body,
            StringComparison.Ordinal);
        Assert.Equal(2, backend.TurnCount);
    }

    [Fact]
    public async Task Local_text_only_vision_memo_is_scoped_by_endpoint_and_model()
    {
        var store = new InMemorySecretStore();
        var handler = new StubHttpHandler();
        handler.EnqueueJson(
            HttpStatusCode.BadRequest,
            """{"error":{"message":"This model does not support image input"}}""");
        handler.EnqueueSse(HttpTestData.OpenAiChunk("First endpoint reply"));
        handler.EnqueueSse(HttpTestData.OpenAiChunk("Second endpoint reply"));
        LlmConfig cfg = HttpTestData.OpenAiConfig(
            provider: LlmProviderCatalog.Local,
            model: "llama3.2:latest",
            apiBaseUrl: "http://127.0.0.1:11434/v1");
        await using var backend = new OpenAiCompatibleBackend(
            cfg,
            store,
            httpMessageHandler: handler);
        GameProfile profile = HttpTestData.Profile();
        await backend.StartAsync(profile);

        string first = await HttpTestData.CollectAsync(
            backend,
            HttpTestData.Request("First?", HttpTestData.Image([1, 2, 3])));

        Assert.Contains("First endpoint reply", first, StringComparison.Ordinal);
        Assert.Equal(2, handler.Requests.Count);
        Assert.Contains("image_url", handler.Requests[0].Body, StringComparison.Ordinal);
        Assert.DoesNotContain("image_url", handler.Requests[1].Body, StringComparison.Ordinal);

        cfg.ApiBaseUrl = "http://127.0.0.1:1234/v1";
        await backend.ResetAsync(profile);
        byte[] secondImage = [7, 8, 9];
        string second = await HttpTestData.CollectAsync(
            backend,
            HttpTestData.Request("Second?", HttpTestData.Image(secondImage)));

        Assert.Contains("Second endpoint reply", second, StringComparison.Ordinal);
        Assert.Equal(3, handler.Requests.Count);
        Assert.Equal("http://127.0.0.1:1234/v1/chat/completions", handler.Requests[2].Uri.ToString());
        Assert.Contains("image_url", handler.Requests[2].Body, StringComparison.Ordinal);
        Assert.Contains(Convert.ToBase64String(secondImage), handler.Requests[2].Body, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Local_provider_does_not_retry_non_vision_bad_request_or_fail_twice()
    {
        var store = new InMemorySecretStore();
        var handler = new StubHttpHandler();
        handler.EnqueueJson(
            HttpStatusCode.BadRequest,
            """{"error":{"message":"invalid request parameter"}}""");
        await using (var backend = new OpenAiCompatibleBackend(
            HttpTestData.OpenAiConfig(provider: LlmProviderCatalog.Local, model: "llama3.2:latest"),
            store,
            httpMessageHandler: handler))
        {
            await backend.StartAsync(HttpTestData.Profile());
            HttpLlmException error = await HttpTestData.CollectErrorAsync(
                backend,
                HttpTestData.Request("Hi", HttpTestData.Image()));
            Assert.Equal(HttpLlmErrorCodes.BadRequest, error.ErrorCode);
            Assert.Single(handler.Requests);
        }

        var visionHandler = new StubHttpHandler();
        visionHandler.EnqueueJson(
            HttpStatusCode.BadRequest,
            """{"error":{"message":"image input is not supported"}}""");
        visionHandler.EnqueueJson(
            HttpStatusCode.UnprocessableEntity,
            """{"error":{"message":"vision is still not supported"}}""");
        await using var visionBackend = new OpenAiCompatibleBackend(
            HttpTestData.OpenAiConfig(provider: LlmProviderCatalog.Local, model: "llama3.2:latest"),
            store,
            httpMessageHandler: visionHandler);
        await visionBackend.StartAsync(HttpTestData.Profile());

        HttpLlmException retryError = await HttpTestData.CollectErrorAsync(
            visionBackend,
            HttpTestData.Request("Hi", HttpTestData.Image()));
        Assert.Equal(HttpLlmErrorCodes.Unknown, retryError.ErrorCode);
        Assert.Equal(2, visionHandler.Requests.Count);
    }

    private static async Task<string> CaptureRequestBodyAsync(
        LlmConfig cfg,
        string providerKey,
        string secretKey,
        string apiKey,
        string transcript = "Hi")
    {
        var store = new InMemorySecretStore();
        store.SetSecret(secretKey, apiKey);
        var handler = new StubHttpHandler();
        handler.EnqueueSse(HttpTestData.OpenAiChunk("ok"));
        await using var backend = new OpenAiCompatibleBackend(
            cfg,
            store,
            providerKey: providerKey,
            httpMessageHandler: handler);
        await backend.StartAsync(HttpTestData.Profile());
        await HttpTestData.CollectAsync(backend, HttpTestData.Request(transcript));
        return handler.Requests[0].Body;
    }
}

public sealed class HttpBackendConfigTests
{
    [Fact]
    public void Defaults_for_new_llm_keys_are_empty_and_off()
    {
        var config = new LlmConfig();
        Assert.False(config.GeminiSearchGrounding);
        Assert.Equal("", config.ApiBaseUrl);

        var view = new LlmConfigView();
        Assert.False(view.GeminiSearchGrounding);
        Assert.Equal("", view.ApiBaseUrl);

        var dto = new LlmConfigPatch();
        Assert.Null(dto.GeminiSearchGrounding);
        Assert.Null(dto.ApiBaseUrl);

        ConfigView defaultView = ConfigDefaultsCatalog.CreateDefaultView();
        Assert.False(defaultView.Llm.GeminiSearchGrounding);
        Assert.Equal("", defaultView.Llm.ApiBaseUrl);
    }

    [Theory]
    [InlineData("gemini", "gemini-2.5-flash")]
    [InlineData("openai", "gpt-5.4-mini")]
    [InlineData("openrouter", "google/gemini-2.5-flash")]
    public void Load_accepts_http_providers_and_seeds_default_models(string provider, string defaultModel)
    {
        using var temp = new TempDirectory();
        string path = temp.WriteFile(
            "config.toml",
            $"[llm]\nprovider = \"{provider}\"\nmodel = \"{defaultModel}\"\n");

        AppConfig cfg = new ConfigLoader().Load(path);

        Assert.Equal(provider, cfg.Llm.Provider);
        Assert.Equal(defaultModel, cfg.Llm.Model);
        Assert.False(cfg.Llm.GeminiSearchGrounding);
        Assert.Equal("", cfg.Llm.ApiBaseUrl);
        Assert.Equal(defaultModel, LlmProviderCatalog.DefaultModelFor(provider));
    }

    [Fact]
    public void Load_reads_new_llm_keys_and_normalizes_api_base_url()
    {
        using var temp = new TempDirectory();
        string path = temp.WriteFile(
            "config.toml",
            "[llm]\n"
            + "provider = \"gemini\"\n"
            + "model = \"gemini-2.5-flash\"\n"
            + "gemini_search_grounding = true\n"
            + "api_base_url = \"  http://127.0.0.1:1234/v1/  \"\n");

        AppConfig cfg = new ConfigLoader().Load(path);

        Assert.True(cfg.Llm.GeminiSearchGrounding);
        Assert.Equal("http://127.0.0.1:1234/v1", cfg.Llm.ApiBaseUrl);
    }

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("https://example.com/v1")]
    [InlineData("https://api.openai.com/v1/")]
    [InlineData("http://127.0.0.1:11434/v1")]
    [InlineData("http://localhost:1234/v1")]
    public void ValidateLlmConfig_accepts_empty_https_and_loopback_http_urls(string raw)
    {
        var llm = new LlmConfig { Provider = "openai", ApiBaseUrl = raw };

        ConfigValidator.ValidateLlmConfig(llm);

        Assert.Equal(raw.Trim().TrimEnd('/'), llm.ApiBaseUrl);
    }

    [Theory]
    [InlineData("http://example.com/v1")]
    [InlineData("http://127.0.0.2:1234/v1")]
    [InlineData("ftp://example.com/v1")]
    [InlineData("not-a-url")]
    [InlineData("https://")]
    public void ValidateLlmConfig_rejects_unsafe_or_malformed_api_base_urls(string raw)
    {
        var llm = new LlmConfig { Provider = "openai", ApiBaseUrl = raw };

        ConfigValidationException ex = Assert.Throws<ConfigValidationException>(
            () => ConfigValidator.ValidateLlmConfig(llm));

        Assert.Contains("llm.api_base_url", ex.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Patch_new_llm_keys_hot_reloads_persists_and_preserves_example_comments()
    {
        using var temp = new TempDirectory();
        string path = temp.Combine("config.toml");
        File.Copy(ConfigTestSupport.ExampleConfigPath, path);
        AppConfig cfg = new ConfigLoader().Load(path);
        var service = new ConfigService(path, cfg);

        ConfigPatchResult result = await service.PatchAsync(new ConfigPatch
        {
            Llm = new LlmConfigPatch
            {
                GeminiSearchGrounding = true,
                ApiBaseUrl = "https://gateway.example.com/v1/",
            },
        });

        Assert.Empty(result.RestartRequired);
        Assert.True(result.Config.Llm.GeminiSearchGrounding);
        Assert.Equal("https://gateway.example.com/v1", result.Config.Llm.ApiBaseUrl);
        Assert.True(cfg.Llm.GeminiSearchGrounding);
        Assert.Equal("https://gateway.example.com/v1", cfg.Llm.ApiBaseUrl);
        string updated = File.ReadAllText(path);
        Assert.Equal(60, updated.Count(static c => c == '#'));
        Assert.Contains("gemini_search_grounding = true", updated, StringComparison.Ordinal);
        Assert.Contains("api_base_url = \"https://gateway.example.com/v1\"", updated, StringComparison.Ordinal);

        AppConfig reloaded = new ConfigLoader().Load(path);
        Assert.True(reloaded.Llm.GeminiSearchGrounding);
        Assert.Equal("https://gateway.example.com/v1", reloaded.Llm.ApiBaseUrl);
    }

    [Fact]
    public async Task Patch_invalid_api_base_url_rejects_entire_patch_without_disk_or_memory_changes()
    {
        using var temp = new TempDirectory();
        const string original =
            "[llm]\nprovider = \"openai\"\nmodel = \"gpt-5.4-mini\"\napi_base_url = \"\"\n";
        string path = temp.WriteFile("config.toml", original);
        AppConfig cfg = new ConfigLoader().Load(path);
        var service = new ConfigService(path, cfg);

        ConfigValidationException ex = await Assert.ThrowsAsync<ConfigValidationException>(
            () => service.PatchAsync(new ConfigPatch
            {
                Llm = new LlmConfigPatch
                {
                    GeminiSearchGrounding = true,
                    ApiBaseUrl = "http://example.com/v1",
                },
                Tts = new TtsConfigPatch { Speed = 1.3 },
            }));

        Assert.Contains("llm.api_base_url", ex.Message, StringComparison.Ordinal);
        Assert.False(cfg.Llm.GeminiSearchGrounding);
        Assert.Equal("", cfg.Llm.ApiBaseUrl);
        Assert.Equal(1.08, cfg.Tts.Speed);
        Assert.Equal(original, File.ReadAllText(path));
    }

    [Fact]
    public async Task Patch_provider_to_http_provider_hot_reloads_and_roundtrips()
    {
        using var temp = new TempDirectory();
        string path = temp.WriteFile(
            "config.toml",
            "[llm]\nprovider = \"agy\"\nmodel = \"gemini-4-neon-low\"\n");
        AppConfig cfg = new ConfigLoader().Load(path);
        var service = new ConfigService(path, cfg);

        ConfigPatchResult result = await service.PatchAsync(new ConfigPatch
        {
            Llm = new LlmConfigPatch
            {
                Provider = "openrouter",
                Model = "google/gemini-2.5-flash",
            },
        });

        Assert.Empty(result.RestartRequired);
        Assert.Equal("openrouter", result.Config.Llm.Provider);
        Assert.Equal("google/gemini-2.5-flash", result.Config.Llm.Model);
        AppConfig reloaded = new ConfigLoader().Load(path);
        Assert.Equal("openrouter", reloaded.Llm.Provider);
        Assert.Equal("google/gemini-2.5-flash", reloaded.Llm.Model);
    }

    [Fact]
    public async Task ConfigDefaultsCatalog_resets_and_detects_new_llm_keys()
    {
        using var temp = new TempDirectory();
        string path = temp.WriteFile("config.toml", "");
        AppConfig cfg = new ConfigLoader().Load(path);
        var service = new ConfigService(path, cfg);

        ConfigPatchResult patched = await service.PatchAsync(new ConfigPatch
        {
            Llm = new LlmConfigPatch
            {
                GeminiSearchGrounding = true,
                ApiBaseUrl = "https://gateway.example.com/v1",
            },
        });

        Assert.False(ConfigDefaultsCatalog.IsAiAndModelDefault(patched.Config));

        ConfigPatch resetPatch = ConfigDefaultsCatalog.BuildAiAndModelResetPatch();
        Assert.NotNull(resetPatch.Llm);
        Assert.False(resetPatch.Llm.GeminiSearchGrounding ?? true);
        Assert.Equal("", resetPatch.Llm.ApiBaseUrl);

        ConfigPatchResult reset = await service.PatchAsync(resetPatch);
        Assert.Empty(reset.RestartRequired);
        Assert.True(ConfigDefaultsCatalog.IsAiAndModelDefault(reset.Config));
        Assert.False(cfg.Llm.GeminiSearchGrounding);
        Assert.Equal("", cfg.Llm.ApiBaseUrl);
    }
}
