using System.Runtime.CompilerServices;
using Backseat.Core.Contracts;
using Backseat.Core.Llm;
using Xunit;

namespace Backseat.Core.Tests.Llm;

public sealed class SwitchableLlmBackendTests
{
    private static readonly GameProfile Profile = AgyTestSupport.TestProfile();

    private sealed class FakeBackend : ILlmBackend
    {
        private readonly List<string> _events;

        public FakeBackend(
            string key,
            List<string> events,
            bool supportsCompaction = true,
            ContextUsageInfo? usage = null)
        {
            Key = key;
            _events = events;
            SupportsCompaction = supportsCompaction;
            LastContextUsage = usage;
        }

        public string Key { get; }

        public int StartCalls { get; private set; }

        public int ResetCalls { get; private set; }

        public int CloseCalls { get; private set; }

        public int AskCalls { get; private set; }

        public int CompactCalls { get; private set; }

        public Exception? StartFailure { get; set; }

        public Exception? ResetFailure { get; set; }

        public Exception? CloseFailure { get; set; }

        public TaskCompletionSource<bool>? StartEntered { get; set; }

        public Task? StartGate { get; set; }

        public List<string> AskedTranscripts { get; } = [];

        public bool SupportsCompaction { get; }

        public ContextUsageInfo? LastContextUsage { get; }

        public async Task StartAsync(GameProfile profile, CancellationToken ct = default)
        {
            _events.Add($"start:{Key}");
            StartCalls++;
            StartEntered?.TrySetResult(true);
            if (StartGate is not null)
            {
                await StartGate.ConfigureAwait(false);
            }

            if (StartFailure is not null)
            {
                throw StartFailure;
            }
        }

        public Task ResetAsync(GameProfile profile, CancellationToken ct = default)
        {
            _events.Add($"reset:{Key}");
            ResetCalls++;
            return ResetFailure is null
                ? Task.CompletedTask
                : Task.FromException(ResetFailure);
        }

        public async IAsyncEnumerable<string> AskStreamAsync(
            CopilotRequest request,
            [EnumeratorCancellation] CancellationToken ct = default)
        {
            AskCalls++;
            AskedTranscripts.Add(request.Transcript);
            await Task.Yield();
            yield return $"{Key}:{request.Transcript}";
        }

        public Task<CompactResult> CompactAsync(
            string requestText,
            Func<string, ApplyResult> accept,
            CancellationToken ct,
            double timeoutSeconds)
        {
            CompactCalls++;
            return Task.FromResult(new CompactResult("done", requestText, true));
        }

        public Task CloseAsync()
        {
            _events.Add($"close:{Key}");
            CloseCalls++;
            return CloseFailure is null
                ? Task.CompletedTask
                : Task.FromException(CloseFailure);
        }

        public ValueTask DisposeAsync() => ValueTask.CompletedTask;
    }

    [Fact]
    public async Task Start_creates_backend_for_configured_provider_and_starts_it()
    {
        var events = new List<string>();
        var backend = new FakeBackend("claude", events, supportsCompaction: false);
        var config = new LlmConfig { Provider = "  Claude  " };
        var factoryKeys = new List<string>();
        await using var switchable = new SwitchableLlmBackend(config, key =>
        {
            factoryKeys.Add(key);
            return backend;
        });

        Assert.Equal("", switchable.ActiveProvider);
        Assert.True(switchable.SupportsCompaction);
        Assert.Null(switchable.LastContextUsage);

        await switchable.StartAsync(Profile);

        Assert.Equal(["claude"], factoryKeys);
        Assert.Equal(1, backend.StartCalls);
        Assert.Equal("claude", switchable.ActiveProvider);
        Assert.False(switchable.SupportsCompaction);
        Assert.Equal(["start:claude"], events);
    }

    [Fact]
    public async Task AskStream_delegates_to_active_and_throws_before_start()
    {
        var events = new List<string>();
        var backend = new FakeBackend("claude", events);
        var config = new LlmConfig { Provider = "claude" };
        await using var switchable = new SwitchableLlmBackend(config, _ => backend);
        var request = FakeCliTestSupport.Voice("hello");

        Assert.Throws<InvalidOperationException>(() => switchable.AskStreamAsync(request));
        CompactResult skipped = await switchable.CompactAsync("req", _ => new ApplyResult(), CancellationToken.None, 1.0);
        Assert.Equal("skipped", skipped.Outcome);

        await switchable.StartAsync(Profile);
        string answer = await FakeCliTestSupport.AskAsync(switchable, request);
        Assert.Equal("claude:hello", answer);
        Assert.Equal(1, backend.AskCalls);
        Assert.Equal(["hello"], backend.AskedTranscripts);

        CompactResult compact = await switchable.CompactAsync(
            "compact-req",
            _ => new ApplyResult(),
            CancellationToken.None,
            2.0);
        Assert.Equal(new CompactResult("done", "compact-req", true), compact);
        Assert.Equal(1, backend.CompactCalls);
    }

    [Fact]
    public async Task Same_provider_start_and_reset_delegate_without_creating_new_backend()
    {
        var events = new List<string>();
        var backend = new FakeBackend("claude", events);
        var config = new LlmConfig { Provider = "claude" };
        int factoryCalls = 0;
        await using var switchable = new SwitchableLlmBackend(config, _ =>
        {
            factoryCalls++;
            return backend;
        });

        await switchable.StartAsync(Profile);
        await switchable.StartAsync(Profile);
        await switchable.ResetAsync(Profile);

        Assert.Equal(1, factoryCalls);
        Assert.Equal(2, backend.StartCalls);
        Assert.Equal(1, backend.ResetCalls);
        Assert.Equal(0, backend.CloseCalls);
        Assert.Equal(["start:claude", "start:claude", "reset:claude"], events);
    }

    [Fact]
    public async Task Provider_switch_starts_candidate_before_closing_old()
    {
        var events = new List<string>();
        var created = new Dictionary<string, FakeBackend>(StringComparer.Ordinal);
        var config = new LlmConfig { Provider = "claude" };
        var factoryKeys = new List<string>();
        await using var switchable = new SwitchableLlmBackend(config, key =>
        {
            factoryKeys.Add(key);
            var fake = new FakeBackend(key, events);
            created[key] = fake;
            return fake;
        });

        await switchable.StartAsync(Profile);
        config.Provider = "omp";
        await switchable.ResetAsync(Profile);

        Assert.Equal(["claude", "omp"], factoryKeys);
        Assert.Equal(["start:claude", "start:omp", "close:claude"], events);
        Assert.Equal("omp", switchable.ActiveProvider);
        Assert.Equal(1, created["claude"].CloseCalls);
        Assert.Equal(0, created["omp"].CloseCalls);
        Assert.Equal(1, created["claude"].StartCalls);
        Assert.Equal(1, created["omp"].StartCalls);

        string answer = await FakeCliTestSupport.AskAsync(switchable, FakeCliTestSupport.Voice("q"));
        Assert.Equal("omp:q", answer);
        Assert.Equal(1, created["omp"].AskCalls);
        Assert.Equal(0, created["claude"].AskCalls);
    }

    [Fact]
    public async Task Failed_provider_switch_closes_candidate_and_keeps_old_backend_warm()
    {
        var events = new List<string>();
        var oldBackend = new FakeBackend("claude", events);
        var candidate = new FakeBackend("omp", events)
        {
            StartFailure = new InvalidOperationException("omp missing"),
        };
        var config = new LlmConfig { Provider = "claude" };
        await using var switchable = new SwitchableLlmBackend(config, key => key == "claude" ? oldBackend : candidate);

        await switchable.StartAsync(Profile);
        config.Provider = "omp";

        InvalidOperationException error = await Assert.ThrowsAsync<InvalidOperationException>(
            () => switchable.ResetAsync(Profile));

        Assert.Equal("omp missing", error.Message);
        Assert.Equal(1, candidate.StartCalls);
        Assert.Equal(1, candidate.CloseCalls);
        Assert.Equal(0, oldBackend.CloseCalls);
        Assert.Equal("claude", switchable.ActiveProvider);
        Assert.Equal(["start:claude", "start:omp", "close:omp"], events);

        string answer = await FakeCliTestSupport.AskAsync(switchable, FakeCliTestSupport.Voice("still-here"));
        Assert.Equal("claude:still-here", answer);
        Assert.Equal(1, oldBackend.AskCalls);

        config.Provider = "claude";
        await switchable.ResetAsync(Profile);
        Assert.Equal(1, oldBackend.ResetCalls);
        Assert.Equal(0, candidate.AskCalls);
    }

    [Fact]
    public async Task Failed_close_of_previous_backend_does_not_fail_switch()
    {
        var events = new List<string>();
        var oldBackend = new FakeBackend("claude", events)
        {
            CloseFailure = new InvalidOperationException("close boom"),
        };
        var nextBackend = new FakeBackend("omp", events);
        var config = new LlmConfig { Provider = "claude" };
        await using var switchable = new SwitchableLlmBackend(config, key => key == "claude" ? oldBackend : nextBackend);

        await switchable.StartAsync(Profile);
        config.Provider = "omp";
        await switchable.ResetAsync(Profile);

        Assert.Equal("omp", switchable.ActiveProvider);
        Assert.Equal(1, oldBackend.CloseCalls);
        Assert.Equal(0, nextBackend.CloseCalls);
    }

    [Fact]
    public async Task Same_provider_reset_failure_keeps_active_and_allows_retry()
    {
        var events = new List<string>();
        var backend = new FakeBackend("claude", events)
        {
            ResetFailure = new InvalidOperationException("reset boom"),
        };
        var config = new LlmConfig { Provider = "claude" };
        await using var switchable = new SwitchableLlmBackend(config, _ => backend);

        await switchable.StartAsync(Profile);
        await Assert.ThrowsAsync<InvalidOperationException>(() => switchable.ResetAsync(Profile));

        Assert.Equal("claude", switchable.ActiveProvider);
        Assert.Equal(0, backend.CloseCalls);
        Assert.Equal(1, backend.ResetCalls);

        string answer = await FakeCliTestSupport.AskAsync(switchable, FakeCliTestSupport.Voice("retry"));
        Assert.Equal("claude:retry", answer);

        backend.ResetFailure = null;
        await switchable.ResetAsync(Profile);
        Assert.Equal(2, backend.ResetCalls);
    }

    [Fact]
    public async Task Close_is_idempotent_clears_state_and_rejects_restart()
    {
        var events = new List<string>();
        var backend = new FakeBackend("claude", events);
        var config = new LlmConfig { Provider = "claude" };
        var switchable = new SwitchableLlmBackend(config, _ => backend);

        await switchable.StartAsync(Profile);
        await switchable.CloseAsync();

        Assert.Equal(1, backend.CloseCalls);
        Assert.Equal("", switchable.ActiveProvider);
        Assert.Throws<InvalidOperationException>(() => switchable.AskStreamAsync(FakeCliTestSupport.Voice("q")));

        await switchable.CloseAsync();
        Assert.Equal(1, backend.CloseCalls);

        await Assert.ThrowsAsync<ObjectDisposedException>(() => switchable.StartAsync(Profile));
        await Assert.ThrowsAsync<ObjectDisposedException>(() => switchable.ResetAsync(Profile));
        await switchable.DisposeAsync();
        Assert.Equal(1, backend.CloseCalls);
    }

    [Fact]
    public async Task Dispose_closes_active_backend_once_and_rejects_start()
    {
        var events = new List<string>();
        var backend = new FakeBackend("omp", events);
        var switchable = new SwitchableLlmBackend(new LlmConfig { Provider = "omp" }, _ => backend);

        await switchable.StartAsync(Profile);
        await switchable.DisposeAsync();

        Assert.Equal(1, backend.CloseCalls);
        await switchable.DisposeAsync();
        Assert.Equal(1, backend.CloseCalls);
        await Assert.ThrowsAsync<ObjectDisposedException>(() => switchable.StartAsync(Profile));
        await Assert.ThrowsAsync<ObjectDisposedException>(() => switchable.ResetAsync(Profile));
    }

    [Fact]
    public async Task Close_swallows_backend_close_error()
    {
        var events = new List<string>();
        var backend = new FakeBackend("claude", events)
        {
            CloseFailure = new InvalidOperationException("close boom"),
        };
        var switchable = new SwitchableLlmBackend(new LlmConfig { Provider = "claude" }, _ => backend);

        await switchable.StartAsync(Profile);
        await switchable.CloseAsync();

        Assert.Equal(1, backend.CloseCalls);
        Assert.Equal("", switchable.ActiveProvider);
    }

    [Fact]
    public async Task Close_does_not_wait_for_hung_candidate_start_and_rejects_it()
    {
        var events = new List<string>();
        var entered = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        var gate = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        var backend = new FakeBackend("claude", events)
        {
            StartEntered = entered,
            StartGate = gate.Task,
        };
        var switchable = new SwitchableLlmBackend(new LlmConfig { Provider = "claude" }, _ => backend);

        Task startTask = switchable.StartAsync(Profile);
        await entered.Task.WaitAsync(TimeSpan.FromSeconds(5));

        await switchable.CloseAsync().WaitAsync(TimeSpan.FromSeconds(5));

        gate.SetResult(true);
        await Assert.ThrowsAsync<ObjectDisposedException>(() => startTask.WaitAsync(TimeSpan.FromSeconds(5)));
        Assert.Equal(1, backend.CloseCalls);
        Assert.Equal("", switchable.ActiveProvider);
        Assert.Throws<InvalidOperationException>(() => switchable.AskStreamAsync(FakeCliTestSupport.Voice("q")));
    }

    [Fact]
    public async Task Unknown_provider_is_rejected_without_calling_factory()
    {
        int factoryCalls = 0;
        await using var switchable = new SwitchableLlmBackend(
            new LlmConfig { Provider = "bogus" },
            _ =>
            {
                factoryCalls++;
                return new FakeBackend("bogus", []);
            });

        await Assert.ThrowsAsync<ArgumentOutOfRangeException>(() => switchable.StartAsync(Profile));
        Assert.Equal(0, factoryCalls);
    }
}
