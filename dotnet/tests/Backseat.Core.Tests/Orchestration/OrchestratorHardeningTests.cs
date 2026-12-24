using System.Diagnostics;
using Backseat.Core.Contracts;
using Backseat.Core.Events;
using Backseat.Core.Orchestration;
using Backseat.Core.Poe2;
using Backseat.Core.Tests.Infrastructure;
using Microsoft.Extensions.Logging;
using Xunit;

namespace Backseat.Core.Tests.Orchestration;

public sealed class OrchestratorHardeningTests
{
    private static AppConfig GearCfg(TempDirectory temp)
    {
        var cfg = new AppConfig();
        cfg.Profiles["poe2"].GearFile = temp.Combine("poe2_gear.md");
        return cfg;
    }

    [Fact]
    public async Task Blocked_action_serializes_following_stop_speaking_until_released()
    {
        var h = new OrchestratorHarness(clipboard: "Item A");
        using var gate = new ManualResetEventSlim(false);
        h.Clipboard.Gate = gate;
        try
        {
            await h.Orch.HandlePttAsync(
                new PttEvent(PttMode.Voice, PttAction.Press, 0.0));
            Assert.Equal(CopilotState.Recording, h.Orch.State);

            Task snap = h.Orch.HandleActionAsync(
                new ActionEvent(HotkeyActionKind.SnapClipboard, 0.5));
            await Task.Run(() => h.Clipboard.GateEntered.Wait(5000))
                .WaitAsync(TimeSpan.FromSeconds(2));

            Task stop = h.Orch.HandleActionAsync(
                new ActionEvent(HotkeyActionKind.StopSpeaking, 1.0));
            Assert.False(stop.IsCompleted);
            Assert.Equal(0, h.Recorder.Ends);
            Assert.Equal(CopilotState.Recording, h.Orch.State);

            gate.Set();
            await Task.WhenAll(snap, stop).WaitAsync(TimeSpan.FromSeconds(2));
            Assert.Equal(1, h.Recorder.Ends);
            Assert.Equal(CopilotState.Idle, h.Orch.State);
        }
        finally
        {
            gate.Set();
            await h.Orch.CloseAsync();
        }
    }

    [Fact]
    public async Task Concurrent_press_and_release_wait_for_prior_action_and_finish_idle()
    {
        using var temp = new TempDirectory();
        AppConfig cfg = GearCfg(temp);
        var h = new OrchestratorHarness(cfg: cfg, clipboard: "Item A");
        using var gate = new ManualResetEventSlim(false);
        h.Clipboard.Gate = gate;
        try
        {
            Task snap = h.Orch.HandleActionAsync(
                new ActionEvent(HotkeyActionKind.SnapClipboard, 0.0));
            await Task.Run(() => h.Clipboard.GateEntered.Wait(5000))
                .WaitAsync(TimeSpan.FromSeconds(2));

            Task press = h.Orch.HandlePttAsync(
                new PttEvent(PttMode.Voice, PttAction.Press, 1.0));
            Task release = h.Orch.HandlePttAsync(
                new PttEvent(PttMode.Voice, PttAction.Release, 2.0));

            Assert.Equal(0, h.Recorder.Begins);
            Assert.Equal(CopilotState.Idle, h.Orch.State);

            gate.Set();
            await Task.WhenAll(snap, press, release).WaitAsync(TimeSpan.FromSeconds(2));
            await h.Orch.WaitForTurnIdleAsync().WaitAsync(TimeSpan.FromSeconds(2));

            Assert.Equal(1, h.Recorder.Begins);
            Assert.Equal(1, h.Recorder.Ends);
            Assert.Equal(CopilotState.Idle, h.Orch.State);
            Assert.NotNull(h.Orch.Snapshot);
        }
        finally
        {
            gate.Set();
            await h.Orch.CloseAsync();
        }
    }

    [Fact]
    public async Task Rapid_press_release_and_press_stop_pairs_never_leave_recording()
    {
        var h = new OrchestratorHarness();
        try
        {
            for (int index = 0; index < 10; index++)
            {
                Task press = h.Orch.HandlePttAsync(
                    new PttEvent(PttMode.Voice, PttAction.Press, index * 10.0));
                Task second = index % 2 == 0
                    ? h.Orch.HandlePttAsync(
                        new PttEvent(PttMode.Voice, PttAction.Release, index * 10.0 + 1.0))
                    : h.Orch.HandleActionAsync(
                        new ActionEvent(HotkeyActionKind.StopSpeaking, index * 10.0 + 0.5));

                await Task.WhenAll(press, second).WaitAsync(TimeSpan.FromSeconds(2));
                await h.Orch.WaitForTurnIdleAsync().WaitAsync(TimeSpan.FromSeconds(2));
                Assert.Equal(CopilotState.Idle, h.Orch.State);
            }
        }
        finally
        {
            await h.Orch.CloseAsync();
        }
    }

    [Fact]
    public async Task Fallback_gear_save_and_remove_work_when_memory_is_disabled()
    {
        using var temp = new TempDirectory();
        AppConfig cfg = GearCfg(temp);
        string gearFile = cfg.Profiles["poe2"].GearFile;
        var sink = new FakeSink();
        var h = new OrchestratorHarness(
            cfg: cfg,
            clipboard: TestItems.Helmet,
            gearLocker: new GearLocker(gearFile),
            eventSink: sink);
        try
        {
            GearSaveResult saved = await h.Orch.SaveGearFromClipboardAsync();
            Assert.True(saved.Saved);
            Assert.Equal("Helm", saved.Slot);
            Assert.Equal("Gale Crown", saved.ItemName);
            Assert.False(saved.Replaced);
            Assert.Equal("", saved.Error);
            Assert.True(File.Exists(gearFile));
            Assert.Contains("Gale Crown", File.ReadAllText(gearFile));
            (IReadOnlyList<GearSlotInfo> slots, string? savedSlot) = sink.GearUpdates[^1];
            Assert.Equal("Helm", savedSlot);
            Assert.Contains(slots, slot => slot.Occupied && slot.Name == "Gale Crown");

            GearSaveResult replaced = await h.Orch.SaveGearFromClipboardAsync();
            Assert.True(replaced.Saved);
            Assert.True(replaced.Replaced);

            int gearEvents = sink.GearUpdates.Count;
            h.Clipboard.Value = "   ";
            GearSaveResult empty = await h.Orch.SaveGearFromClipboardAsync();
            Assert.False(empty.Saved);
            Assert.NotEmpty(empty.Error);
            Assert.Equal(gearEvents, sink.GearUpdates.Count);

            h.Clipboard.Value = "just some chat text";
            GearSaveResult nonItem = await h.Orch.SaveGearFromClipboardAsync();
            Assert.False(nonItem.Saved);
            Assert.NotEmpty(nonItem.Error);
            Assert.Equal(gearEvents, sink.GearUpdates.Count);
            Assert.Contains("Gale Crown", File.ReadAllText(gearFile));

            bool removed = await h.Orch.RemoveGearSlotAsync("Helm");
            Assert.True(removed);
            Assert.Equal("Helm", sink.GearUpdates[^1].SavedSlot);
            Assert.DoesNotContain(h.Orch.GetGearSlots(), slot => slot.Occupied);
            Assert.False(await h.Orch.RemoveGearSlotAsync("Helm"));
            Assert.False(await h.Orch.RemoveGearSlotAsync("  "));
        }
        finally
        {
            await h.Orch.CloseAsync();
        }
    }

    [Fact]
    public async Task Gear_ui_save_and_remove_route_through_memory_when_present()
    {
        var memory = new FakeMemory
        {
            GearSlotData =
            [
                new GearSlotInfo
                {
                    Slot = "Helm",
                    Group = "equipment",
                    Occupied = true,
                    Name = "Gale Crown",
                },
            ],
        };
        var h = new OrchestratorHarness(memory: memory, clipboard: TestItems.Helmet);
        try
        {
            GearSaveResult saved = await h.Orch.SaveGearFromClipboardAsync();
            Assert.True(saved.Saved);
            Assert.Equal("Helm", saved.Slot);
            Assert.Equal("Gale Crown", saved.ItemName);
            Assert.True(saved.Replaced);
            (string profileKey, OpsRequest request, MemoryOrigin origin) = Assert.Single(memory.Applies);
            Assert.Equal("poe2", profileKey);
            Assert.Equal(MemoryOrigin.Ui, origin);
            Assert.Equal("gear.set", request.Ops[0]["op"]?.GetValue<string>());
            Assert.Equal(TestItems.Helmet, request.Ops[0]["item_text"]?.GetValue<string>());

            bool removed = await h.Orch.RemoveGearSlotAsync("Helm");
            Assert.True(removed);
            Assert.Equal(2, memory.Applies.Count);
            Assert.Equal("gear.remove", memory.Applies[1].Request.Ops[0]["op"]?.GetValue<string>());
            Assert.Equal("Helm", memory.Applies[1].Request.Ops[0]["slot"]?.GetValue<string>());
        }
        finally
        {
            await h.Orch.CloseAsync();
        }
    }

    [Fact]
    public async Task Fallback_gear_locker_mutations_and_reads_are_thread_safe()
    {
        using var temp = new TempDirectory();
        AppConfig cfg = GearCfg(temp);
        var h = new OrchestratorHarness(
            cfg: cfg,
            clipboard: TestItems.Helmet,
            gearLockerFactory: path => new GearLocker(path));
        try
        {
            Task[] tasks = Enumerable.Range(0, 16)
                .Select(index => Task.Run(async () =>
                {
                    if (index % 3 == 0)
                    {
                        await h.Orch.RemoveGearSlotAsync("Helm");
                    }
                    else
                    {
                        await h.Orch.SaveGearFromClipboardAsync();
                    }

                    _ = h.Orch.GetGearSlots();
                }))
                .ToArray();
            await Task.WhenAll(tasks).WaitAsync(TimeSpan.FromSeconds(5));

            string gearFile = cfg.Profiles["poe2"].GearFile;
            if (File.Exists(gearFile))
            {
                string text = File.ReadAllText(gearFile);
                Assert.Contains(GearLocker.MarkdownHeader, text);
            }
        }
        finally
        {
            await h.Orch.CloseAsync();
        }
    }

    [Fact]
    public async Task Playback_exception_logs_warning_and_returns_to_ready()
    {
        var logger = new CapturingLogger();
        var h = new OrchestratorHarness(logger: logger);
        h.Player.WaitError = new InvalidOperationException("WASAPI output device disconnected");
        try
        {
            await h.RunPttAsync(PttMode.Voice, 0.0, 1.0);

            Assert.Equal(CopilotState.Idle, h.Orch.State);
            Assert.Equal(UiState.Ready, h.Orch.Snapshot.State);
            Assert.NotNull(h.Player.LastTimeout);
            Assert.True(h.Player.LastTimeout > TimeSpan.FromSeconds(1));
            Assert.Contains(logger.Entries, entry =>
                entry.Level == LogLevel.Warning
                && entry.Message.Contains("TTS playback failed", StringComparison.Ordinal));
        }
        finally
        {
            await h.Orch.CloseAsync();
        }
    }

    [Fact]
    public async Task Playback_stall_beyond_bound_logs_warning_and_returns_to_ready()
    {
        var logger = new CapturingLogger();
        var h = new OrchestratorHarness(logger: logger);
        h.Player.Stall = true;
        var stopwatch = Stopwatch.StartNew();
        try
        {
            await h.RunPttAsync(PttMode.Voice, 0.0, 1.0);
            stopwatch.Stop();

            Assert.True(stopwatch.Elapsed < TimeSpan.FromSeconds(6));
            Assert.Equal(CopilotState.Idle, h.Orch.State);
            Assert.Equal(UiState.Ready, h.Orch.Snapshot.State);
            Assert.NotNull(h.Player.LastTimeout);
            Assert.True(h.Player.LastTimeout <= TimeSpan.FromSeconds(10));
            Assert.Contains(logger.Entries, entry =>
                entry.Level == LogLevel.Warning
                && entry.Message.Contains("TTS playback failed or timed out", StringComparison.Ordinal));
        }
        finally
        {
            await h.Orch.CloseAsync();
        }
    }

    [Fact]
    public async Task Stop_speaking_marks_speaking_turn_finished_before_ready()
    {
        var bus = new UiEventBus();
        var h = new OrchestratorHarness(eventSink: bus, blockPlayer: true);
        try
        {
            await h.Orch.HandlePttAsync(
                new PttEvent(PttMode.Voice, PttAction.Press, 0.0));
            await h.Orch.HandlePttAsync(
                new PttEvent(PttMode.Voice, PttAction.Release, 1.0));
            await h.Player.WaitStarted.Task.WaitAsync(TimeSpan.FromSeconds(2));

            UiSnapshot before = bus.GetSnapshot();
            Assert.Equal(UiState.Speaking, before.State);
            Assert.Equal("speaking", Assert.Single(before.Turns).Status);

            await h.Orch.HandleActionAsync(
                new ActionEvent(HotkeyActionKind.StopSpeaking, 2.0));

            UiSnapshot after = bus.GetSnapshot();
            Assert.Equal(UiState.Ready, after.State);
            TurnRecord turn = Assert.Single(after.Turns);
            Assert.NotEqual("speaking", turn.Status);
            Assert.NotEqual("thinking", turn.Status);
            Assert.Equal("cancelled", turn.Status);
        }
        finally
        {
            await h.Orch.CloseAsync();
        }
    }

    [Fact]
    public async Task Stop_speaking_during_thinking_clears_turn_status_before_ready()
    {
        var bus = new UiEventBus();
        var llm = new StallingLlm();
        var h = new OrchestratorHarness(llm: llm, eventSink: bus);
        try
        {
            await h.Orch.HandlePttAsync(
                new PttEvent(PttMode.Voice, PttAction.Press, 0.0));
            await h.Orch.HandlePttAsync(
                new PttEvent(PttMode.Voice, PttAction.Release, 1.0));
            await llm.Stalled.Task.WaitAsync(TimeSpan.FromSeconds(2));

            UiSnapshot before = bus.GetSnapshot();
            Assert.Equal(UiState.Thinking, before.State);
            Assert.Equal("thinking", Assert.Single(before.Turns).Status);

            await h.Orch.HandleActionAsync(
                new ActionEvent(HotkeyActionKind.StopSpeaking, 2.0));

            UiSnapshot after = bus.GetSnapshot();
            Assert.Equal(UiState.Ready, after.State);
            TurnRecord turn = Assert.Single(after.Turns);
            Assert.NotEqual("thinking", turn.Status);
            Assert.NotEqual("speaking", turn.Status);
            Assert.Equal("cancelled", turn.Status);
        }
        finally
        {
            await h.Orch.CloseAsync();
        }
    }

    [Fact]
    public async Task Cancelled_background_stt_fault_is_observed_without_unhandled_exception()
    {
        string marker = "stt-fault-" + Guid.NewGuid().ToString("N");
        var logger = new CapturingLogger();
        var llm = new StallingLlm();
        var h = new OrchestratorHarness(logger: logger, llm: llm);
        using var entered = new ManualResetEventSlim(false);
        using var release = new ManualResetEventSlim(false);
        h.Stt.Handler = (_, _) =>
        {
            entered.Set();
            release.Wait(5000);
            throw new InvalidOperationException(marker);
        };

        var unobserved = new List<string>();
        EventHandler<UnobservedTaskExceptionEventArgs> handler = (_, args) =>
        {
            lock (unobserved)
            {
                foreach (Exception ex in args.Exception.Flatten().InnerExceptions)
                {
                    unobserved.Add(ex.Message);
                }
            }

            args.SetObserved();
        };
        TaskScheduler.UnobservedTaskException += handler;
        try
        {
            await h.Orch.HandlePttAsync(
                new PttEvent(PttMode.Voice, PttAction.Press, 0.0));
            Task releaseTask = h.Orch.HandlePttAsync(
                new PttEvent(PttMode.Voice, PttAction.Release, 1.0));
            await releaseTask.WaitAsync(TimeSpan.FromSeconds(2));
            await Task.Run(() => entered.Wait(5000)).WaitAsync(TimeSpan.FromSeconds(2));

            await h.Orch.HandleActionAsync(
                new ActionEvent(HotkeyActionKind.StopSpeaking, 2.0));

            release.Set();
            await logger.WarningSignal.Task.WaitAsync(TimeSpan.FromSeconds(2));

            for (int index = 0; index < 3; index++)
            {
                GC.Collect();
                GC.WaitForPendingFinalizers();
                GC.Collect();
            }

            await Task.Delay(50);
            lock (unobserved)
            {
                Assert.DoesNotContain(
                    unobserved,
                    message => message.Contains(marker, StringComparison.Ordinal));
            }

            Assert.Contains(logger.Entries, entry =>
                entry.Level == LogLevel.Warning
                && entry.Message.Contains("Background STT failed after cancellation", StringComparison.Ordinal));
            Assert.Equal(CopilotState.Idle, h.Orch.State);
        }
        finally
        {
            release.Set();
            TaskScheduler.UnobservedTaskException -= handler;
            await h.Orch.CloseAsync();
        }
    }

    private sealed class CapturingLogger : ILogger
    {
        private readonly object _gate = new();

        public List<(LogLevel Level, string Message)> Entries { get; } = [];

        public TaskCompletionSource<string> WarningSignal { get; } =
            new(TaskCreationOptions.RunContinuationsAsynchronously);

        public IDisposable? BeginScope<TState>(TState state)
            where TState : notnull => null;

        public bool IsEnabled(LogLevel logLevel) => true;

        public void Log<TState>(
            LogLevel logLevel,
            EventId eventId,
            TState state,
            Exception? exception,
            Func<TState, Exception?, string> formatter)
        {
            string message = formatter(state, exception);
            lock (_gate)
            {
                Entries.Add((logLevel, message));
            }

            if (logLevel == LogLevel.Warning)
            {
                WarningSignal.TrySetResult(message);
            }
        }
    }
}
