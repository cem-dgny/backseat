using System.Text;
using Backseat.Core.Contracts;
using Backseat.Core.Poe2;
using Backseat.Core.Tests.Infrastructure;
using Xunit;

namespace Backseat.Core.Tests.Poe2;

public sealed class ClientLogPollerTests
{
    private static readonly UTF8Encoding Utf8NoBom = new(encoderShouldEmitUTF8Identifier: false);

    private static string LogLine(string message)
    {
        return $"2026/01/01 12:00:00 [INFO Client 1234] : {message}\n";
    }

    [Fact]
    public void Map_state_connected_logic()
    {
        ClientLogState withPath = ClientLogPoller.MapState(new Poe2LiveState(), @"C:\fake\Client.txt");
        Assert.True(withPath.Connected);
        Assert.Equal(@"C:\fake\Client.txt", withPath.Path);

        ClientLogState empty = ClientLogPoller.MapState(new Poe2LiveState(), "");
        Assert.False(empty.Connected);
        Assert.Equal("", empty.Path);

        ClientLogState zoneOnly = ClientLogPoller.MapState(new Poe2LiveState { Zone = "Clearfell" }, "");
        Assert.True(zoneOnly.Connected);

        ClientLogState deathOnly = ClientLogPoller.MapState(new Poe2LiveState { Deaths = 1 }, "");
        Assert.True(deathOnly.Connected);

        ClientLogState mapped = ClientLogPoller.MapState(
            new Poe2LiveState
            {
                Zone = "Clearfell",
                AreaLevel = 2,
                Character = "Exile",
                CharacterClass = "Ranger",
                Level = 5,
                Deaths = 0,
            },
            "");
        Assert.Equal("Clearfell", mapped.Zone);
        Assert.Equal(2, mapped.AreaLevel);
        Assert.Equal("Exile", mapped.Character);
        Assert.Equal("Ranger", mapped.CharacterClass);
        Assert.Equal(5, mapped.Level);
        Assert.Equal(0, mapped.Deaths);
    }

    [Fact]
    public void Poll_once_emits_only_changed_state()
    {
        using var temp = new TempDirectory();
        string logPath = temp.Combine("Client.txt");
        File.WriteAllText(
            logPath,
            LogLine("You have entered Clearfell.") + LogLine("Exile (Ranger) is now level 5"),
            Utf8NoBom);
        var tracker = new ClientLogTracker(logPath);
        var sink = new RecordingSink();
        var poller = new ClientLogPoller(tracker, sink, intervalSeconds: 0.01);

        ClientLogState first = poller.PollOnce();
        Assert.Equal("Clearfell", first.Zone);
        Assert.Equal("Exile", first.Character);
        Assert.Equal(5, first.Level);
        Assert.Equal("Ranger", first.CharacterClass);
        Assert.True(first.Connected);
        Assert.Equal(logPath, first.Path);
        Assert.Single(sink.Emitted);
        Assert.Equal(first, sink.Emitted[0]);

        poller.PollOnce();
        Assert.Single(sink.Emitted);

        File.AppendAllText(logPath, LogLine("Exile has been slain."), Utf8NoBom);
        ClientLogState changed = poller.PollOnce();
        Assert.Equal(2, sink.Emitted.Count);
        Assert.Equal(changed, sink.Emitted[1]);
        Assert.Equal(1, changed.Deaths);
    }

    [Fact]
    public void First_poll_compares_against_initial_snapshot()
    {
        using var temp = new TempDirectory();
        string logPath = temp.Combine("Client.txt");
        File.WriteAllText(
            logPath,
            LogLine("You have entered Clearfell.") + LogLine("Exile (Ranger) is now level 5"),
            Utf8NoBom);
        var tracker = new ClientLogTracker(logPath);
        var sink = new RecordingSink();
        var initial = new ClientLogState
        {
            Zone = "Clearfell",
            Character = "Exile",
            CharacterClass = "Ranger",
            Level = 5,
            Connected = true,
            Path = logPath,
        };
        var poller = new ClientLogPoller(tracker, sink, initialSnapshot: initial);

        poller.PollOnce();
        Assert.Empty(sink.Emitted);

        File.AppendAllText(logPath, LogLine("Exile has been slain."), Utf8NoBom);
        poller.PollOnce();
        Assert.Single(sink.Emitted);
        Assert.Equal(1, sink.Emitted[0].Deaths);
    }

    [Fact]
    public void Clamps_interval_to_minimum()
    {
        using var temp = new TempDirectory();
        var tracker = new ClientLogTracker(temp.Combine("Client.txt"), discoveryFn: _ => null);
        var sink = new RecordingSink();
        Assert.Equal(0.01, new ClientLogPoller(tracker, sink, intervalSeconds: 0.001).IntervalSeconds);
        Assert.Equal(0.01, new ClientLogPoller(tracker, sink, intervalSeconds: -5).IntervalSeconds);
        Assert.Equal(0.01, new ClientLogPoller(tracker, sink, intervalSeconds: double.NaN).IntervalSeconds);
        Assert.Equal(2.0, new ClientLogPoller(tracker, sink).IntervalSeconds);
    }

    [Fact]
    public async Task Start_is_idempotent_and_stop_awaits_loop()
    {
        using var temp = new TempDirectory();
        string logPath = temp.Combine("Client.txt");
        File.WriteAllText(logPath, LogLine("You have entered Clearfell."), Utf8NoBom);
        var tracker = new ClientLogTracker(logPath);
        var sink = new RecordingSink();
        var poller = new ClientLogPoller(tracker, sink, intervalSeconds: 0.01);

        await poller.StartAsync();
        await poller.StartAsync();
        await sink.FirstEvent.Task.WaitAsync(TimeSpan.FromSeconds(5));

        Assert.NotEmpty(sink.Emitted);
        Assert.Equal("Clearfell", sink.Emitted[0].Zone);

        await poller.StopAsync();
        await poller.StopAsync();
    }

    private sealed class RecordingSink : IUiEventSink
    {
        public List<ClientLogState> Emitted { get; } = [];

        public TaskCompletionSource<bool> FirstEvent { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public void EmitClientLog(ClientLogState state)
        {
            lock (Emitted)
            {
                Emitted.Add(state);
            }

            FirstEvent.TrySetResult(true);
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
}
