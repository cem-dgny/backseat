using Backseat.Core.Llm;
using Xunit;

namespace Backseat.Core.Tests.Llm;

public sealed class LlmModelDiscoveryServiceTests
{
    private static readonly TimeSpan SlowCiTimeout = TimeSpan.FromSeconds(30);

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
        resolveBinary ??= provider => provider == "agy" ? "C:/fake/agy.exe" : "C:/fake/omp.exe";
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
    public async Task Refresh_omp_parses_json_filters_chat_and_maps_metadata()
    {
        const string json = """
            {
              "models": [
                {
                  "provider": "opencode-go",
                  "kind": "chat",
                  "id": "deepseek-v4.1-flash",
                  "selector": "opencode-go/deepseek-v4.1-flash",
                  "name": "DeepSeek V4.1 Flash",
                  "contextWindow": 1000000,
                  "thinking": ["low", "high", "max"],
                  "input": ["text", "image"]
                },
                {
                  "provider": "llama-local",
                  "kind": "chat",
                  "id": "qwen4-35b-a3b",
                  "name": "",
                  "contextWindow": 131072,
                  "thinking": []
                },
                {
                  "provider": "opencode-go",
                  "kind": "embedding",
                  "id": "gemini-embedding-2",
                  "selector": "opencode-go/gemini-embedding-2",
                  "name": "Gemini Embedding 2"
                },
                {
                  "provider": "opencode-go",
                  "kind": "chat",
                  "id": "duplicate",
                  "selector": "opencode-go/deepseek-v4.1-flash",
                  "name": "Duplicate"
                },
                {
                  "provider": "opencode-go",
                  "kind": "chat",
                  "id": "no-selector",
                  "name": "No Selector"
                }
              ]
            }
            """;
        var clock = new FakeClock { MonotonicSeconds = 1000 };
        var probe = new Probe
        {
            Handler = (_, _) => Task.FromResult(Ok(json)),
        };
        using LlmModelDiscoveryService service = CreateService(probe, clock);

        LlmModelDiscoverySnapshot snapshot = await service.RefreshAsync("omp");

        Assert.Null(snapshot.Error);
        Assert.Equal(["C:/fake/omp.exe", "models", "--json"], probe.Commands[0]);
        Assert.Equal(
            [
                "opencode-go/deepseek-v4.1-flash",
                "llama-local/qwen4-35b-a3b",
                "opencode-go/no-selector",
            ],
            snapshot.Models.Select(model => model.Id));
        Assert.Equal(
            ["DeepSeek V4.1 Flash", "qwen4-35b-a3b", "No Selector"],
            snapshot.Models.Select(model => model.Label));
        Assert.Equal(1_000_000, snapshot.Models[0].ContextWindowTokens);
        Assert.Equal(["low", "high", "max"], snapshot.Models[0].ThinkingEfforts);
        Assert.Equal(131_072, snapshot.Models[1].ContextWindowTokens);
        Assert.Null(snapshot.Models[1].ThinkingEfforts);
        Assert.Null(snapshot.Models[2].ContextWindowTokens);
        Assert.All(snapshot.Models, model => Assert.Equal("omp", model.Provider));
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

        probe.Handler = (_, _) => Task.FromResult(Ok("{not-json"));
        LlmModelDiscoverySnapshot brokenJson = await service.RefreshAsync("omp");
        Assert.Contains("Malformed", brokenJson.Error, StringComparison.Ordinal);
        Assert.False(brokenJson.FromCache);
        Assert.Empty(brokenJson.Models);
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

    [Theory]
    [InlineData("claude")]
    [InlineData("codex")]
    public async Task Refresh_claude_and_codex_do_not_spawn_and_return_empty(string provider)
    {
        var clock = new FakeClock { MonotonicSeconds = 1000 };
        var probe = new Probe();
        using LlmModelDiscoveryService service = CreateService(probe, clock);
        int events = 0;
        service.ModelsChanged += (_, _) => events++;

        LlmModelDiscoverySnapshot snapshot = await service.RefreshAsync(provider);

        Assert.Equal(provider, snapshot.Provider);
        Assert.Empty(snapshot.Models);
        Assert.Null(snapshot.Error);
        Assert.False(snapshot.FromCache);
        Assert.False(snapshot.Stale);
        Assert.Empty(probe.Commands);
        Assert.Null(service.GetCached(provider));
        Assert.Equal(0, events);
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
