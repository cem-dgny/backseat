using Backseat.Core.Contracts;
using Backseat.Core.Llm;
using Backseat.Core.Security;
using Xunit;

namespace Backseat.Core.Tests.Llm;

public sealed class LlmModelDiscoveryServiceTests
{
    private static readonly TimeSpan SlowCiTimeout = TimeSpan.FromSeconds(30);

    private sealed class InfiniteHangHttpHandler : HttpMessageHandler
    {
        private readonly TaskCompletionSource<bool> _requestStarted =
            new(TaskCreationOptions.RunContinuationsAsynchronously);
        private readonly TaskCompletionSource<bool> _requestCanceled =
            new(TaskCreationOptions.RunContinuationsAsynchronously);
        private int _requestCount;
        private int _canceled;

        public Task RequestStarted => _requestStarted.Task;

        public Task RequestCanceled => _requestCanceled.Task;

        public int RequestCount => Volatile.Read(ref _requestCount);

        public bool CancellationObserved => Volatile.Read(ref _canceled) != 0;

        protected override async Task<HttpResponseMessage> SendAsync(
            HttpRequestMessage request,
            CancellationToken cancellationToken)
        {
            Interlocked.Increment(ref _requestCount);
            _requestStarted.TrySetResult(true);
            try
            {
                await Task.Delay(Timeout.InfiniteTimeSpan, cancellationToken).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                Interlocked.Exchange(ref _canceled, 1);
                _requestCanceled.TrySetResult(true);
                throw;
            }

            return new HttpResponseMessage(System.Net.HttpStatusCode.OK);
        }
    }

    private sealed class Probe
    {
        public List<IReadOnlyList<string>> Commands { get; } = [];

        public List<string> Directories { get; } = [];

        public List<TimeSpan> Timeouts { get; } = [];

        public List<CancellationToken> Tokens { get; } = [];

        public Func<IReadOnlyList<string>, CancellationToken, Task<CliProcessCaptureResult>> Handler { get; set; } =
            (_, _) => Task.FromResult(Ok(""));

        public Task<CliProcessCaptureResult> RunAsync(
            IReadOnlyList<string> command,
            string workingDirectory,
            TimeSpan timeout,
            CancellationToken ct)
        {
            Commands.Add(command.ToArray());
            Directories.Add(workingDirectory);
            Timeouts.Add(timeout);
            Tokens.Add(ct);
            return Handler(command, ct);
        }
    }

    private static CliProcessCaptureResult Ok(string stdout, string stderr = "")
        => new(0, stdout, stderr, false, false, false, false);

    private static CliProcessCaptureResult Exit(int code, string stderr = "")
        => new(code, string.Empty, stderr, false, false, false, false);

    private static LlmModelDiscoveryService CreateService(
        Probe probe,
        FakeClock clock,
        TimeSpan? cacheTtl = null,
        TimeSpan? commandTimeout = null,
        Func<string, string?>? resolveBinary = null)
    {
        resolveBinary ??= provider => provider == "agy" ? "C:/fake/agy.exe" : "C:/fake/pi.exe";
        return new LlmModelDiscoveryService(
            config: null,
            logger: null,
            clock: clock,
            cacheTtl: cacheTtl ?? TimeSpan.FromMinutes(15),
            commandTimeout: commandTimeout ?? TimeSpan.FromSeconds(10),
            resolveBinary: resolveBinary,
            runProcess: probe.RunAsync,
            workingDirectory: ".");
    }

    [Fact]
    public async Task Refresh_agy_parses_tsv_ignores_stderr_noise_dedupes_and_trims()
    {
        var clock = new FakeClock { MonotonicSeconds = 1000 };
        var probe = new Probe
        {
            Handler = (_, _) => Task.FromResult(Ok(
                "\r\n  gemini-4-neon-low \t Gemini Neon (Low) \r\n"
                + "gemini-4-neon-low\tDuplicate label\r\n"
                + "gemini-helium-high\tGemini Helium (High)\r\n"
                + "\r\n",
                "Fetching available models...")),
        };
        using LlmModelDiscoveryService service = CreateService(probe, clock);

        LlmModelDiscoverySnapshot snapshot = await service.RefreshAsync("agy");

        Assert.Null(snapshot.Error);
        Assert.Equal("agy", snapshot.Provider);
        Assert.False(snapshot.FromCache);
        Assert.False(snapshot.Stale);
        Assert.Equal(clock.UtcNow, snapshot.FetchedAt);
        Assert.Equal(
            ["gemini-4-neon-low", "gemini-helium-high"],
            snapshot.Models.Select(model => model.Id));
        Assert.Equal(
            ["Gemini Neon (Low)", "Gemini Helium (High)"],
            snapshot.Models.Select(model => model.Label));
        Assert.All(snapshot.Models, model => Assert.Equal("agy", model.Provider));

        Assert.Single(probe.Commands);
        Assert.Equal(["C:/fake/agy.exe", "models"], probe.Commands[0]);
        Assert.Equal(["."], probe.Directories);
        Assert.Equal(TimeSpan.FromSeconds(10), probe.Timeouts[0]);

        LlmModelDiscoverySnapshot cached = Assert.IsType<LlmModelDiscoverySnapshot>(service.GetCached("agy"));
        Assert.True(cached.FromCache);
        Assert.False(cached.Stale);
        Assert.Equal(snapshot.Models, cached.Models);
        Assert.Equal(snapshot.FetchedAt, cached.FetchedAt);

        LlmModelDiscoverySnapshot second = await service.RefreshAsync("agy");
        Assert.True(second.FromCache);
        Assert.False(second.Stale);
        Assert.Single(probe.Commands);
    }

    [Fact]
    public async Task Refresh_pi_parses_offline_list_models_table_and_dedupes()
    {
        const string table = """
            provider      model                      context  max-out  thinking  images
            anthropic     claude-sonnet-5             1M       128K     yes       yes
            opencode-go   deepseek-v4.1-flash         1M       64K      yes       yes
            basalt        qwen4-35b-a3b               128K     8K       no        no
            anthropic     claude-sonnet-5             1M       128K     yes       yes
            """;
        var clock = new FakeClock { MonotonicSeconds = 1000 };
        var probe = new Probe
        {
            Handler = (_, _) => Task.FromResult(Ok(table)),
        };
        using LlmModelDiscoveryService service = CreateService(probe, clock);

        LlmModelDiscoverySnapshot snapshot = await service.RefreshAsync("pi");

        Assert.Null(snapshot.Error);
        Assert.Equal(["C:/fake/pi.exe", "--offline", "--list-models"], probe.Commands[0]);
        Assert.Equal(
            [
                "anthropic/claude-sonnet-5",
                "opencode-go/deepseek-v4.1-flash",
                "basalt/qwen4-35b-a3b",
            ],
            snapshot.Models.Select(model => model.Id));
        Assert.Equal(
            [
                "anthropic/claude-sonnet-5",
                "opencode-go/deepseek-v4.1-flash",
                "basalt/qwen4-35b-a3b",
            ],
            snapshot.Models.Select(model => model.Label));
        Assert.Equal(1_000_000, snapshot.Models[0].ContextWindowTokens);
        Assert.Equal(1_000_000, snapshot.Models[1].ContextWindowTokens);
        Assert.Equal(128_000, snapshot.Models[2].ContextWindowTokens);
        Assert.All(snapshot.Models, model => Assert.Equal("pi", model.Provider));

        LlmModelDiscoverySnapshot legacyAlias = await service.RefreshAsync("omp", forceRefresh: true);
        Assert.Equal("pi", legacyAlias.Provider);
        Assert.Null(legacyAlias.Error);
    }

    [Fact]
    public async Task Refresh_failures_return_error_and_preserve_stale_cache_without_throwing()
    {
        var clock = new FakeClock { MonotonicSeconds = 1000 };
        var probe = new Probe
        {
            Handler = (_, _) => Task.FromResult(Ok("gemini-4-neon-low\tGemini Neon (Low)\n")),
        };
        using LlmModelDiscoveryService service = CreateService(
            probe,
            clock,
            cacheTtl: TimeSpan.FromMinutes(1));

        LlmModelDiscoverySnapshot initial = await service.RefreshAsync("agy");
        Assert.Null(initial.Error);
        clock.Advance(61);

        probe.Handler = (_, _) => Task.FromResult(Exit(2, "boom line\n"));
        LlmModelDiscoverySnapshot nonzero = await service.RefreshAsync("agy");
        Assert.Contains("exited with code 2", nonzero.Error, StringComparison.Ordinal);
        Assert.Contains("boom line", nonzero.Error, StringComparison.Ordinal);
        Assert.True(nonzero.FromCache);
        Assert.True(nonzero.Stale);
        Assert.Equal(initial.FetchedAt, nonzero.FetchedAt);
        Assert.Equal(["gemini-4-neon-low"], nonzero.Models.Select(model => model.Id));

        probe.Handler = (_, _) => Task.FromResult(
            new CliProcessCaptureResult(-1, string.Empty, string.Empty, true, false, false, false));
        LlmModelDiscoverySnapshot timedOut = await service.RefreshAsync("agy", forceRefresh: true);
        Assert.Contains("timed out", timedOut.Error, StringComparison.Ordinal);
        Assert.True(timedOut.FromCache);
        Assert.True(timedOut.Stale);
        Assert.Equal(initial.FetchedAt, timedOut.FetchedAt);
        Assert.Equal(["gemini-4-neon-low"], timedOut.Models.Select(model => model.Id));

        probe.Handler = (_, _) => Task.FromResult(Ok("not-a-tsv-line\n"));
        LlmModelDiscoverySnapshot malformed = await service.RefreshAsync("agy", forceRefresh: true);
        Assert.Contains("Malformed", malformed.Error, StringComparison.Ordinal);
        Assert.True(malformed.FromCache);
        Assert.True(malformed.Stale);
        Assert.Equal(["gemini-4-neon-low"], malformed.Models.Select(model => model.Id));

        probe.Handler = (_, _) => Task.FromResult(Ok("not-a-table-line\n"));
        LlmModelDiscoverySnapshot brokenTable = await service.RefreshAsync("pi");
        Assert.Contains("Malformed", brokenTable.Error, StringComparison.Ordinal);
        Assert.False(brokenTable.FromCache);
        Assert.Empty(brokenTable.Models);
    }

    [Fact]
    public async Task Refresh_missing_binary_launch_failure_and_empty_output_return_error_without_throwing()
    {
        var clock = new FakeClock { MonotonicSeconds = 1000 };
        var probe = new Probe();
        using LlmModelDiscoveryService missing = CreateService(
            probe,
            clock,
            resolveBinary: _ => string.Empty);

        LlmModelDiscoverySnapshot missingSnapshot = await missing.RefreshAsync("agy");
        Assert.Contains("not found", missingSnapshot.Error, StringComparison.OrdinalIgnoreCase);
        Assert.Empty(missingSnapshot.Models);
        Assert.False(missingSnapshot.FromCache);
        Assert.False(missingSnapshot.Stale);
        Assert.Empty(probe.Commands);

        probe.Handler = (_, _) => Task.FromException<CliProcessCaptureResult>(
            new InvalidOperationException("launch failed"));
        using LlmModelDiscoveryService failing = CreateService(probe, clock);
        LlmModelDiscoverySnapshot launchSnapshot = await failing.RefreshAsync("agy");
        Assert.Contains("launch failed", launchSnapshot.Error, StringComparison.Ordinal);
        Assert.Empty(launchSnapshot.Models);
        Assert.Single(probe.Commands);

        probe.Handler = (_, _) => Task.FromResult(Ok("\n\n"));
        LlmModelDiscoverySnapshot emptySnapshot = await failing.RefreshAsync("agy", forceRefresh: true);
        Assert.Contains("returned no models", emptySnapshot.Error, StringComparison.Ordinal);
        Assert.Empty(emptySnapshot.Models);
    }

    [Fact]
    public async Task Refresh_unknown_provider_returns_error_without_spawning()
    {
        var clock = new FakeClock { MonotonicSeconds = 1000 };
        var probe = new Probe();
        using LlmModelDiscoveryService service = CreateService(probe, clock);

        LlmModelDiscoverySnapshot snapshot = await service.RefreshAsync("bogus");

        Assert.Contains("Unknown LLM provider", snapshot.Error, StringComparison.Ordinal);
        Assert.Empty(snapshot.Models);
        Assert.Empty(probe.Commands);
        Assert.Null(service.GetCached("bogus"));
    }

    [Fact]
    public async Task Refresh_local_uses_default_ollama_endpoint_and_retains_text_only_models()
    {
        var clock = new FakeClock { MonotonicSeconds = 1000 };
        var store = new InMemorySecretStore();
        var handler = new StubHttpHandler();
        handler.EnqueueJson(
            System.Net.HttpStatusCode.OK,
            """
            {
              "data": [
                {
                  "id": "llama3.2:latest",
                  "name": "Llama 3.2",
                  "context_length": 131072,
                  "architecture": { "input_modalities": ["text"] }
                },
                { "id": "text-embedding-nomic-embed-text-v1.5", "name": "Embedding" },
                { "id": "whisper-large-v3", "name": "Whisper" }
              ]
            }
            """);
        var cfg = new LlmConfig { Provider = LlmProviderCatalog.Local };
        using var service = new LlmModelDiscoveryService(
            config: cfg,
            clock: clock,
            secretStore: store,
            httpMessageHandler: handler);

        LlmModelDiscoverySnapshot snapshot = await service.RefreshAsync("local");

        Assert.Null(snapshot.Error);
        Assert.Equal("local", snapshot.Provider);
        DiscoveredLlmModel model = Assert.Single(snapshot.Models);
        Assert.Equal("llama3.2:latest", model.Id);
        Assert.Equal("Llama 3.2", model.Label);
        Assert.Equal(131_072, model.ContextWindowTokens);
        Assert.Equal("local", model.Provider);
        CapturedHttpRequest request = Assert.Single(handler.Requests);
        Assert.Equal(HttpMethod.Get, request.Method);
        Assert.Equal("http://localhost:11434/v1/models", request.Uri.ToString());
        Assert.Null(request.Header("Authorization"));
    }

    [Fact]
    public async Task Refresh_local_uses_configured_loopback_url_and_optional_bearer_key()
    {
        var clock = new FakeClock { MonotonicSeconds = 1000 };
        var store = new InMemorySecretStore();
        store.SetSecret(SecretKeys.LocalApiKey, "local-secret-key");
        var handler = new StubHttpHandler();
        handler.EnqueueJson(
            System.Net.HttpStatusCode.OK,
            """{"data":[{"id":"qwen2.5-vl-7b","name":"Qwen VL"}]}""");
        var cfg = new LlmConfig
        {
            Provider = LlmProviderCatalog.Local,
            ApiBaseUrl = " http://127.0.0.1:1234/v1/ ",
        };
        using var service = new LlmModelDiscoveryService(
            config: cfg,
            clock: clock,
            secretStore: store,
            httpMessageHandler: handler);

        LlmModelDiscoverySnapshot snapshot = await service.RefreshAsync("local");

        Assert.Null(snapshot.Error);
        Assert.Equal("qwen2.5-vl-7b", Assert.Single(snapshot.Models).Id);
        CapturedHttpRequest request = Assert.Single(handler.Requests);
        Assert.Equal("http://127.0.0.1:1234/v1/models", request.Uri.ToString());
        Assert.Equal("Bearer local-secret-key", request.Header("Authorization"));
    }

    [Fact]
    public async Task Refresh_local_errors_return_snapshot_errors_without_throwing()
    {
        var clock = new FakeClock { MonotonicSeconds = 1000 };
        var handler = new StubHttpHandler();
        using (var service = new LlmModelDiscoveryService(
            config: new LlmConfig { Provider = LlmProviderCatalog.Local },
            clock: clock,
            httpMessageHandler: handler))
        {
            handler.EnqueueJson(System.Net.HttpStatusCode.InternalServerError, "server down");
            LlmModelDiscoverySnapshot failed = await service.RefreshAsync("local");
            Assert.Contains("HTTP 500", failed.Error, StringComparison.Ordinal);
            Assert.Empty(failed.Models);

            handler.EnqueueResponse(new HttpResponseMessage(System.Net.HttpStatusCode.Found)
            {
                Headers = { Location = new Uri("https://api.openai.com/v1/models") },
            });
            LlmModelDiscoverySnapshot redirect = await service.RefreshAsync("local", forceRefresh: true);
            Assert.Contains("redirect", redirect.Error, StringComparison.OrdinalIgnoreCase);
            Assert.Empty(redirect.Models);

            handler.EnqueueJson(System.Net.HttpStatusCode.OK, """{"data":[]}""");
            LlmModelDiscoverySnapshot empty = await service.RefreshAsync("local", forceRefresh: true);
            Assert.Contains("no models", empty.Error, StringComparison.Ordinal);

            handler.Enqueue((_, _) => Task.FromException<HttpResponseMessage>(
                new HttpRequestException("connection refused")));
            LlmModelDiscoverySnapshot network = await service.RefreshAsync("local", forceRefresh: true);
            Assert.Contains("Couldn't reach Local LLM", network.Error, StringComparison.Ordinal);
        }

        var badConfig = new LlmConfig
        {
            Provider = LlmProviderCatalog.Local,
            ApiBaseUrl = "https://api.openai.com/v1",
        };
        var unusedHandler = new StubHttpHandler();
        using (var service = new LlmModelDiscoveryService(
            config: badConfig,
            clock: clock,
            httpMessageHandler: unusedHandler))
        {
            LlmModelDiscoverySnapshot rejected = await service.RefreshAsync("local");
            Assert.Contains("llm.api_base_url", rejected.Error, StringComparison.Ordinal);
            Assert.Empty(unusedHandler.Requests);
        }
    }

    [Fact]
    public async Task Refresh_local_times_out_after_command_timeout()
    {
        var clock = new FakeClock { MonotonicSeconds = 1000 };
        var handler = new InfiniteHangHttpHandler();
        using var service = new LlmModelDiscoveryService(
            config: new LlmConfig { Provider = LlmProviderCatalog.Local },
            clock: clock,
            commandTimeout: TimeSpan.FromMilliseconds(100),
            httpMessageHandler: handler);

        // The independent watchdog only guards against a hang; the service
        // timeout alone should complete the call.
        LlmModelDiscoverySnapshot timedOut = await service.RefreshAsync("local")
            .WaitAsync(TimeSpan.FromSeconds(15));

        await handler.RequestStarted.WaitAsync(TimeSpan.FromSeconds(5));
        await handler.RequestCanceled.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.True(handler.CancellationObserved);
        Assert.Equal(1, handler.RequestCount);
        Assert.Contains("timed out", timedOut.Error, StringComparison.Ordinal);
        Assert.Empty(timedOut.Models);
    }

    [Fact]
    public async Task Refresh_local_redacts_optional_api_key_from_error_body()
    {
        const string secret = "local-super-secret-key-123456";
        var clock = new FakeClock { MonotonicSeconds = 1000 };
        var store = new InMemorySecretStore();
        store.SetSecret(SecretKeys.LocalApiKey, secret);
        var handler = new StubHttpHandler();
        handler.EnqueueJson(
            System.Net.HttpStatusCode.Unauthorized,
            $"{{\"error\":{{\"message\":\"invalid key {secret}\"}}}}");
        using var service = new LlmModelDiscoveryService(
            config: new LlmConfig { Provider = LlmProviderCatalog.Local },
            clock: clock,
            secretStore: store,
            httpMessageHandler: handler);

        LlmModelDiscoverySnapshot snapshot = await service.RefreshAsync("local");

        Assert.NotNull(snapshot.Error);
        Assert.DoesNotContain(secret, snapshot.Error!, StringComparison.Ordinal);
        Assert.Contains(SecretRedactor.RedactedPlaceholder, snapshot.Error!, StringComparison.Ordinal);
        Assert.Contains("HTTP 401", snapshot.Error!, StringComparison.Ordinal);
        Assert.Empty(snapshot.Models);
    }

    [Theory]
    [InlineData("No models available. Use /login to add models or configure models.json.\nSee C:\\Users\\Test User\\docs\\models.md\n")]
    [InlineData("No models matching \"qwen\".\nNo models matching the current filter.\n")]
    public async Task Refresh_pi_empty_and_informational_output_reports_no_models_cleanly(string stdout)
    {
        var clock = new FakeClock { MonotonicSeconds = 1000 };
        var probe = new Probe
        {
            Handler = (_, _) => Task.FromResult(Ok(stdout)),
        };
        using LlmModelDiscoveryService service = CreateService(probe, clock);

        LlmModelDiscoverySnapshot snapshot = await service.RefreshAsync("pi");

        Assert.Contains("returned no models", snapshot.Error, StringComparison.Ordinal);
        Assert.DoesNotContain("Malformed", snapshot.Error, StringComparison.Ordinal);
        Assert.DoesNotContain("No/models", snapshot.Models.Select(model => model.Id));
        Assert.Empty(snapshot.Models);
    }

    [Fact]
    public async Task Refresh_local_cache_is_scoped_by_endpoint()
    {
        var clock = new FakeClock { MonotonicSeconds = 1000 };
        var handler = new StubHttpHandler();
        handler.EnqueueJson(
            System.Net.HttpStatusCode.OK,
            """{"data":[{"id":"model-a"}]}""");
        handler.EnqueueJson(
            System.Net.HttpStatusCode.OK,
            """{"data":[{"id":"model-b"}]}""");
        var cfg = new LlmConfig
        {
            Provider = LlmProviderCatalog.Local,
            ApiBaseUrl = "http://127.0.0.1:11434/v1",
        };
        using var service = new LlmModelDiscoveryService(
            config: cfg,
            clock: clock,
            httpMessageHandler: handler);

        LlmModelDiscoverySnapshot first = await service.RefreshAsync("local");
        Assert.False(first.FromCache);
        Assert.Equal("model-a", Assert.Single(first.Models).Id);
        Assert.Equal("http://127.0.0.1:11434/v1/models", handler.Requests[0].Uri.ToString());

        cfg.ApiBaseUrl = "http://127.0.0.1:11434/v1/";
        LlmModelDiscoverySnapshot sameEndpoint = Assert.IsType<LlmModelDiscoverySnapshot>(
            service.GetCached("local"));
        Assert.True(sameEndpoint.FromCache);
        Assert.Equal("model-a", Assert.Single(sameEndpoint.Models).Id);

        cfg.ApiBaseUrl = "http://127.0.0.1:1234/v1";
        Assert.Null(service.GetCached("local"));
        LlmModelDiscoverySnapshot second = await service.RefreshAsync("local");
        Assert.False(second.FromCache);
        Assert.Equal("model-b", Assert.Single(second.Models).Id);
        Assert.Equal("http://127.0.0.1:1234/v1/models", handler.Requests[1].Uri.ToString());

        LlmModelDiscoverySnapshot secondCached = Assert.IsType<LlmModelDiscoverySnapshot>(
            service.GetCached("local"));
        Assert.True(secondCached.FromCache);
        Assert.Equal("model-b", Assert.Single(secondCached.Models).Id);
    }

    [Fact]
    public async Task Refresh_single_flight_shares_flight_and_caller_cancellation_is_isolated()
    {
        var clock = new FakeClock { MonotonicSeconds = 1000 };
        var started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var gate = new TaskCompletionSource<CliProcessCaptureResult>(
            TaskCreationOptions.RunContinuationsAsynchronously);
        int calls = 0;
        var probe = new Probe
        {
            Handler = (_, _) =>
            {
                Interlocked.Increment(ref calls);
                started.TrySetResult();
                return gate.Task;
            },
        };
        using LlmModelDiscoveryService service = CreateService(probe, clock);
        var events = new List<LlmModelDiscoverySnapshot>();
        using var eventSignaled = new SemaphoreSlim(0);
        service.ModelsChanged += (_, snapshot) =>
        {
            lock (events)
            {
                events.Add(snapshot);
            }

            eventSignaled.Release();
        };

        using var canceledCaller = new CancellationTokenSource();
        Task<LlmModelDiscoverySnapshot> first = service.RefreshAsync(
            "agy",
            forceRefresh: true,
            ct: canceledCaller.Token);
        Task<LlmModelDiscoverySnapshot> second = service.RefreshAsync(
            "agy",
            forceRefresh: true,
            ct: CancellationToken.None);

        await started.Task.WaitAsync(SlowCiTimeout);
        canceledCaller.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => first);
        Assert.False(second.IsCompleted);

        gate.SetResult(Ok("gemini-4-neon-low\tGemini Neon (Low)\n"));
        LlmModelDiscoverySnapshot result = await second.WaitAsync(SlowCiTimeout);
        Assert.True(
            await eventSignaled.WaitAsync(SlowCiTimeout),
            "Expected ModelsChanged to be raised for the completed flight.");

        Assert.Equal(1, calls);
        Assert.Null(result.Error);
        Assert.Equal(["gemini-4-neon-low"], result.Models.Select(model => model.Id));
        Assert.Single(events);
        Assert.False(probe.Tokens[0].IsCancellationRequested);

        probe.Handler = (_, _) =>
        {
            Interlocked.Increment(ref calls);
            return Task.FromResult(Ok("gemini-helium-high\tGemini Helium (High)\n"));
        };
        LlmModelDiscoverySnapshot refreshed = await service.RefreshAsync("agy", forceRefresh: true);
        Assert.True(
            await eventSignaled.WaitAsync(SlowCiTimeout),
            "Expected ModelsChanged to be raised for the forced refresh.");
        Assert.Equal(2, calls);
        Assert.Equal(["gemini-helium-high"], refreshed.Models.Select(model => model.Id));
        Assert.Equal(2, events.Count);
    }

    [Fact]
    public async Task Refresh_ttl_cache_hit_and_force_refresh_and_expiry()
    {
        var clock = new FakeClock { MonotonicSeconds = 1000 };
        int calls = 0;
        var probe = new Probe
        {
            Handler = (_, _) =>
            {
                calls++;
                return Task.FromResult(Ok($"model-{calls}\tModel {calls}\n"));
            },
        };
        using LlmModelDiscoveryService service = CreateService(
            probe,
            clock,
            cacheTtl: TimeSpan.FromMinutes(1));

        LlmModelDiscoverySnapshot first = await service.RefreshAsync("agy");
        Assert.False(first.FromCache);
        Assert.Equal("model-1", Assert.Single(first.Models).Id);

        clock.Advance(30);
        LlmModelDiscoverySnapshot cached = await service.RefreshAsync("agy");
        Assert.True(cached.FromCache);
        Assert.False(cached.Stale);
        Assert.Equal("model-1", Assert.Single(cached.Models).Id);
        Assert.Equal(1, calls);

        LlmModelDiscoverySnapshot forced = await service.RefreshAsync("agy", forceRefresh: true);
        Assert.False(forced.FromCache);
        Assert.Equal("model-2", Assert.Single(forced.Models).Id);
        Assert.Equal(2, calls);

        clock.Advance(61);
        LlmModelDiscoverySnapshot expiredCached = Assert.IsType<LlmModelDiscoverySnapshot>(service.GetCached("agy"));
        Assert.True(expiredCached.FromCache);
        Assert.True(expiredCached.Stale);

        LlmModelDiscoverySnapshot afterExpiry = await service.RefreshAsync("agy");
        Assert.False(afterExpiry.FromCache);
        Assert.Equal("model-3", Assert.Single(afterExpiry.Models).Id);
        Assert.Equal(3, calls);
    }

    [Fact]
    public async Task Refresh_claude_does_not_spawn_and_returns_empty()
    {
        var clock = new FakeClock { MonotonicSeconds = 1000 };
        var probe = new Probe();
        using LlmModelDiscoveryService service = CreateService(probe, clock);
        int events = 0;
        service.ModelsChanged += (_, _) => events++;

        LlmModelDiscoverySnapshot snapshot = await service.RefreshAsync("claude");

        Assert.Equal("claude", snapshot.Provider);
        Assert.Empty(snapshot.Models);
        Assert.Null(snapshot.Error);
        Assert.False(snapshot.FromCache);
        Assert.False(snapshot.Stale);
        Assert.Empty(probe.Commands);
        Assert.Null(service.GetCached("claude"));
        Assert.Equal(0, events);
    }

    [Fact]
    public async Task Refresh_codex_parses_debug_models_json_filters_hidden_and_uses_visible_slugs()
    {
        const string catalog = """
            {
              "models": [
                { "slug": "gpt-6.3-astra", "display_name": "GPT-6.3-Astra", "visibility": "list", "context_window": 272000 },
                { "slug": "gpt-reserve", "display_name": "GPT-Reserve", "visibility": "hide", "context_window": 272000 },
                { "slug": "gpt-6-luna", "display_name": "GPT-6-Luna", "visibility": "list", "context_window": 272000 },
                { "slug": "gpt-6-luna", "display_name": "Duplicate", "visibility": "list" },
                { "slug": "gpt-5.6-luna", "visibility": "list" },
                { "slug": "codex-auto-review", "display_name": "Codex Auto Review", "visibility": "hide" },
                { "slug": "", "display_name": "Empty", "visibility": "list" }
              ]
            }
            """;
        var clock = new FakeClock { MonotonicSeconds = 1000 };
        var probe = new Probe
        {
            Handler = (_, _) => Task.FromResult(Ok(catalog)),
        };
        using LlmModelDiscoveryService service = CreateService(
            probe,
            clock,
            resolveBinary: provider => provider == "codex" ? "C:/fake/codex.exe" : "C:/fake/pi.exe");

        LlmModelDiscoverySnapshot snapshot = await service.RefreshAsync("codex");

        Assert.Null(snapshot.Error);
        Assert.Equal("codex", snapshot.Provider);
        Assert.Equal(
            ["gpt-6.3-astra", "gpt-6-luna", "gpt-5.6-luna"],
            snapshot.Models.Select(model => model.Id));
        Assert.Equal(
            ["GPT-6.3-Astra", "GPT-6-Luna", "gpt-5.6-luna"],
            snapshot.Models.Select(model => model.Label));
        Assert.All(snapshot.Models, model => Assert.Equal("codex", model.Provider));
        Assert.Equal(272000, snapshot.Models[0].ContextWindowTokens);
        Assert.Equal(["C:/fake/codex.exe", "debug", "models"], probe.Commands[0]);
    }

    [Fact]
    public async Task Refresh_codex_malformed_or_only_hidden_models_returns_error_without_throwing()
    {
        var clock = new FakeClock { MonotonicSeconds = 1000 };
        var probe = new Probe
        {
            Handler = (_, _) => Task.FromResult(Ok("not-json")),
        };
        using LlmModelDiscoveryService service = CreateService(
            probe,
            clock,
            resolveBinary: _ => "C:/fake/codex.exe");

        LlmModelDiscoverySnapshot malformed = await service.RefreshAsync("codex");
        Assert.Contains("Malformed", malformed.Error, StringComparison.Ordinal);
        Assert.Empty(malformed.Models);
        Assert.False(malformed.FromCache);

        probe.Handler = (_, _) => Task.FromResult(Ok(
            """{ "models": [ { "slug": "codex-auto-review", "visibility": "hide" } ] }"""));
        LlmModelDiscoverySnapshot hidden = await service.RefreshAsync("codex", forceRefresh: true);
        Assert.Contains("returned no models", hidden.Error, StringComparison.Ordinal);
        Assert.Empty(hidden.Models);
        Assert.Null(service.GetCached("codex"));
    }

    [Theory]
    [InlineData("gemini-4-neon-low", true)]
    [InlineData("gemini-4-neon-medium", true)]
    [InlineData("gemini-4-neon-high", true)]
    [InlineData("gemini-4-neon-xhigh", true)]
    [InlineData("gemini-4-carbon-medium", true)]
    [InlineData("gemini-4-hydrogen-medium", true)]
    [InlineData("gemini-4-hydrogen-xhigh", true)]
    [InlineData("gemini-helium-low", true)]
    [InlineData("gemini-helium-medium", true)]
    [InlineData("gemini-helium-high", true)]
    [InlineData("gemini-helium-xhigh", true)]
    [InlineData("claude-opus-5-5-low", true)]
    [InlineData("claude-opus-5-5-medium", true)]
    [InlineData("claude-opus-5-5-high", true)]
    [InlineData("claude-sonnet-5-5-medium", true)]
    [InlineData("GEMINI-HELIUM-XHIGH", true)]
    [InlineData("  gemini-4-neon-low  ", true)]
    [InlineData("gemini-pro-orchestrator", false)]
    [InlineData("gemini-pro-orchestrator-neon", false)]
    [InlineData("gemini-4-neon", false)]
    [InlineData("claude-opus-5-5", false)]
    [InlineData("custom-model", false)]
    [InlineData("", false)]
    [InlineData("   ", false)]
    [InlineData(null, false)]
    public void AgyCommand_HasEffortSuffix_recognizes_suffixed_and_base_models(string? model, bool expected)
    {
        Assert.Equal(expected, AgyCommand.HasEffortSuffix(model));
    }

    [Fact]
    public void Catalog_agy_seed_contains_all_live_models_with_live_labels()
    {
        IReadOnlyList<LlmModelOption> models = LlmProviderCatalog.ModelsFor("agy");
        string[] expectedIds =
        [
            "gemini-4-neon-low",
            "gemini-4-neon-medium",
            "gemini-4-neon-high",
            "gemini-4-neon-xhigh",
            "gemini-4-hydrogen-low",
            "gemini-4-hydrogen-medium",
            "gemini-4-hydrogen-high",
            "gemini-4-hydrogen-xhigh",
            "gemini-4-carbon-low",
            "gemini-4-carbon-medium",
            "gemini-4-carbon-high",
            "gemini-helium-low",
            "gemini-helium-medium",
            "gemini-helium-high",
            "gemini-helium-xhigh",
            "gemini-pro-orchestrator-neon",
            "gemini-pro-orchestrator",
            "claude-sonnet-5-5-low",
            "claude-sonnet-5-5-medium",
            "claude-sonnet-5-5-high",
            "claude-opus-5-5-low",
            "claude-opus-5-5-medium",
            "claude-opus-5-5-high",
        ];
        Assert.Equal(expectedIds, models.Select(model => model.Value));
        Assert.Equal(expectedIds.Length, models.Select(model => model.Value).Distinct(StringComparer.Ordinal).Count());
    }
}
