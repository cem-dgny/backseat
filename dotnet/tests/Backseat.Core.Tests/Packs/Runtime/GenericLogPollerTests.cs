using Backseat.Core.Contracts;
using Backseat.Core.Packs;
using Backseat.Core.Packs.Runtime;
using Backseat.Core.Tests.Infrastructure;
using Xunit;

namespace Backseat.Core.Tests.Packs.Runtime;

internal sealed class RecordingPackSink : IUiEventSink
{
    private readonly object _lock = new();
    private readonly List<PackLiveState?> _states = [];

    public IReadOnlyList<PackLiveState?> States
    {
        get
        {
            lock (_lock)
            {
                return [.. _states];
            }
        }
    }

    public bool WaitUntil(Func<IReadOnlyList<PackLiveState?>, bool> predicate, int timeoutMs = 4000)
    {
        DateTime deadline = DateTime.UtcNow.AddMilliseconds(timeoutMs);
        while (DateTime.UtcNow <= deadline)
        {
            lock (_lock)
            {
                if (predicate(_states))
                {
                    return true;
                }
            }

            Thread.Sleep(20);
        }

        lock (_lock)
        {
            return predicate(_states);
        }
    }

    public void EmitPackLiveState(PackLiveState? state)
    {
        lock (_lock)
        {
            _states.Add(state);
        }
    }

    public void EmitState(UiState state, PttMode? mode = null, string detail = "", double? startedAt = null)
    {
    }

    public void EmitMicLevel(double level, double elapsedSeconds)
    {
    }

    public void EmitTranscript(
        string turnId,
        string text,
        PttMode mode,
        IReadOnlyList<AttachmentSummary> attachments)
    {
    }

    public void EmitToolStep(string turnId, string label, bool done)
    {
    }

    public void EmitToken(string turnId, string text)
    {
    }

    public void EmitTurnDone(
        string turnId,
        string answer,
        TurnTimings timings,
        string model,
        int turnCount,
        int maxTurns)
    {
    }

    public void EmitStaging(StagingState staging)
    {
    }

    public void EmitClientLog(ClientLogState state)
    {
    }

    public void EmitGearUpdated(IReadOnlyList<GearSlotInfo> slots, string? savedSlot = null)
    {
    }

    public void EmitProfileChanged(
        string activeKey,
        IReadOnlyList<ProfileSummary> profiles,
        int turnCount,
        int maxTurns)
    {
    }

    public void EmitEngine(EngineStatus engine)
    {
    }

    public void EmitError(UiErrorInfo? error)
    {
    }

    public void EmitSessionReset(int turnCount, int maxTurns)
    {
    }

    public void EmitMemoryUpdated(
        MemoryView memory,
        IReadOnlyList<MemoryChangeInfo> changes,
        string? turnId = null,
        bool handoffProvided = false,
        HandoffInfo? handoff = null)
    {
    }

    public void EmitCompaction(
        CompactionState state,
        HandoffInfo? handoff = null,
        int? turnCount = null,
        int? maxTurns = null,
        CompactionMarker? marker = null)
    {
    }
}

public sealed class GenericLogPollerTests : IDisposable
{
    private readonly TempDirectory _temp = new();

    public void Dispose()
    {
        _temp.Dispose();
        GC.SuppressFinalize(this);
    }

    private GenericLogTracker CreateTracker(out string logPath, double pollIntervalSeconds = 2.0)
    {
        string appdata = _temp.CreateDirectory("appdata");
        _temp.CreateDirectory("appdata", "FakeGame");
        logPath = _temp.Combine("appdata", "FakeGame", "game.log");
        if (!File.Exists(logPath))
        {
            File.WriteAllText(logPath, "");
        }

        var spec = new LogWatcherSpec
        {
            DisplayName = "Test Log",
            PollIntervalSeconds = pollIntervalSeconds,
            CandidatePaths = ["%APPDATA%/FakeGame/game.log"],
            StateSchema = new Dictionary<string, LogStateFieldSpec>(StringComparer.Ordinal)
            {
                ["version"] = new LogStateFieldSpec { Type = "string", Label = "Version" },
            },
            Rules =
            [
                new LogRuleSpec
                {
                    Id = "version",
                    Pattern = @"Version ([0-9.]+)",
                    Sets = new Dictionary<string, string> { ["version"] = "$1" },
                },
            ],
            ContextSummary = new LogContextSummarySpec
            {
                Header = "LIVE TEST STATE",
                Fields = [new LogContextFieldSpec { Key = "version", Label = "Version" }],
            },
        };
        var pack = new InstalledGamePack
        {
            PackId = "test-game",
            Manifest = new GamePackManifest
            {
                Id = "test-game",
                Name = "Test Game",
                Version = "1.0.0",
                Author = "Community Author",
                LogWatcher = spec,
                Capabilities = new PackCapabilities { ReadsGameLog = true },
            },
        };
        var resolver = new SafePackPathResolver(new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
        {
            ["%APPDATA%"] = appdata,
        });
        return new GenericLogTracker(pack, resolver);
    }

    [Fact]
    public void Interval_is_clamped_between_half_second_and_thirty_seconds()
    {
        GenericLogTracker tracker = CreateTracker(out _, pollIntervalSeconds: 2.0);
        var sink = new RecordingPackSink();

        Assert.Equal(2.0, new GenericLogPoller(tracker, sink).IntervalSeconds);
        Assert.Equal(0.5, new GenericLogPoller(tracker, sink, intervalSeconds: 0.01).IntervalSeconds);
        Assert.Equal(0.5, new GenericLogPoller(tracker, sink, intervalSeconds: double.NaN).IntervalSeconds);
        Assert.Equal(30.0, new GenericLogPoller(tracker, sink, intervalSeconds: 999.0).IntervalSeconds);

        GenericLogTracker fastTracker = CreateTracker(out _, pollIntervalSeconds: 0.01);
        Assert.Equal(0.5, new GenericLogPoller(fastTracker, sink).IntervalSeconds);
        GenericLogTracker slowTracker = CreateTracker(out _, pollIntervalSeconds: 120.0);
        Assert.Equal(30.0, new GenericLogPoller(slowTracker, sink).IntervalSeconds);
    }

    [Fact]
    public void PollOnce_emits_only_when_meaningful_state_changes()
    {
        GenericLogTracker tracker = CreateTracker(out string logPath);
        var sink = new RecordingPackSink();
        var poller = new GenericLogPoller(tracker, sink, intervalSeconds: 1.0);

        File.AppendAllText(logPath, "Version 1.0.0\n");
        PackLiveState first = poller.PollOnce();
        Assert.Equal("1.0.0", first.GetValue("version"));
        Assert.Single(sink.States);

        PackLiveState second = poller.PollOnce();
        Assert.Single(sink.States);
        Assert.Equal("1.0.0", second.GetValue("version"));

        File.AppendAllText(logPath, "Version 2.0.0\n");
        PackLiveState third = poller.PollOnce();
        Assert.Equal("2.0.0", third.GetValue("version"));
        Assert.Equal(2, sink.States.Count);
    }

    [Fact]
    public async Task Start_polls_in_background_and_StopAsync_stops_emissions()
    {
        GenericLogTracker tracker = CreateTracker(out string logPath);
        var sink = new RecordingPackSink();
        var poller = new GenericLogPoller(tracker, sink, intervalSeconds: 0.5);

        File.AppendAllText(logPath, "Version 1.0.0\n");
        poller.Start();
        Assert.True(sink.WaitUntil(states => states.Any(state =>
            state is not null && state.GetValue("version") == "1.0.0")));

        File.AppendAllText(logPath, "Version 2.0.0\n");
        Assert.True(sink.WaitUntil(states => states.Any(state =>
            state is not null && state.GetValue("version") == "2.0.0")));

        await poller.StopAsync();
        int countAfterStop = sink.States.Count;
        File.AppendAllText(logPath, "Version 3.0.0\n");

        // StopAsync joins the background loop; an explicit tracker poll proves
        // the new log content is readable but is no longer emitted.
        Assert.True(tracker.PollOnce());
        Assert.Equal("3.0.0", tracker.Snapshot().GetValue("version"));
        Assert.Equal(countAfterStop, sink.States.Count);
        Assert.Equal("2.0.0", poller.LastState?.GetValue("version"));
        await poller.DisposeAsync();
    }

    [Fact]
    public async Task Missing_log_file_never_throws_out_of_background_loop()
    {
        string appdata = _temp.CreateDirectory("appdata");
        var spec = new LogWatcherSpec
        {
            DisplayName = "Missing Log",
            PollIntervalSeconds = 0.5,
            CandidatePaths = ["%APPDATA%/Missing/game.log"],
            StateSchema = new Dictionary<string, LogStateFieldSpec>(StringComparer.Ordinal)
            {
                ["version"] = new LogStateFieldSpec { Type = "string", Label = "Version" },
            },
            Rules =
            [
                new LogRuleSpec
                {
                    Id = "version",
                    Pattern = @"Version ([0-9.]+)",
                    Sets = new Dictionary<string, string> { ["version"] = "$1" },
                },
            ],
        };
        var pack = new InstalledGamePack
        {
            PackId = "missing-log",
            Manifest = new GamePackManifest
            {
                Id = "missing-log",
                Name = "Missing Log",
                Version = "1.0.0",
                Author = "Community Author",
                LogWatcher = spec,
                Capabilities = new PackCapabilities { ReadsGameLog = true },
            },
        };
        var resolver = new SafePackPathResolver(new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
        {
            ["%APPDATA%"] = appdata,
        });
        var tracker = new GenericLogTracker(pack, resolver);
        var sink = new RecordingPackSink();
        var poller = new GenericLogPoller(tracker, sink, intervalSeconds: 0.5);

        poller.Start();
        Assert.True(sink.WaitUntil(states => states.Count >= 1));

        PackLiveState state = poller.PollOnce();
        Assert.False(state.IsLogConnected);
        Assert.False(Assert.IsType<PackLiveState>(sink.States[^1]).IsLogConnected);
        await poller.StopAsync();
        await poller.DisposeAsync();
    }
}
