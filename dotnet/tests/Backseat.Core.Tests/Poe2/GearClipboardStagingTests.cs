using Backseat.Core.Config;
using Backseat.Core.Contracts;
using Backseat.Core.Events;
using Backseat.Core.Imaging;
using Backseat.Core.Poe2;
using Backseat.Core.Tests.Orchestration;
using Xunit;

namespace Backseat.Core.Tests.Poe2;

public sealed class GearClipboardStagingTests
{
    private const string WandText =
        "Item Class: Wands\n" +
        "Rarity: Rare\n" +
        "Phoenix Bane\n" +
        "Withered Wand\n" +
        "--------\n" +
        "+3 to Level of all Spell Skills";

    private const string RingText =
        "Item Class: Rings\n" +
        "Rarity: Rare\n" +
        "Storm Coil\n" +
        "Gold Ring\n" +
        "--------\n" +
        "+40 to Maximum Life";

    [Fact]
    public async Task Controller_suppresses_poe2_auto_stage_while_gear_auto_equip_is_active_and_resumes_when_off()
    {
        AppConfig cfg = StageConfig();
        var clock = new ManualClock();
        var clipboard = new TestClipboard { Value = WandText };
        var staging = new StagingManager(cfg.Screen, clock);
        var orchestrator = new StagingOrchestrator(staging);
        var watcher = new TestWatcher();
        bool gearActive = true;
        using var controller = new ClipboardAutoStageController(
            cfg,
            clipboard,
            orchestrator,
            watcher,
            clock: clock,
            extraWatcherDemand: () => gearActive,
            suppressPoe2AutoStage: () => gearActive);

        controller.Start();
        Assert.True(watcher.IsRunning);
        Assert.False(await controller.ProcessClipboardChangeAsync(1));
        Assert.Equal(0, clipboard.ReadCalls);
        Assert.Equal(0, orchestrator.AutoStageCalls);
        Assert.Equal(0, staging.ClipCount);

        gearActive = false;
        controller.NotifyConfigChanged();
        Assert.True(watcher.IsRunning);
        Assert.True(await controller.ProcessClipboardChangeAsync(2));
        Assert.Equal(1, orchestrator.AutoStageCalls);
        Assert.Equal(1, staging.ClipCount);
        Assert.Contains("Phoenix Bane", staging.ListItems().Clips[0].ItemText, StringComparison.Ordinal);

        gearActive = true;
        controller.NotifyConfigChanged();
        Assert.True(watcher.IsRunning);
        clipboard.Value = RingText;
        Assert.False(await controller.ProcessClipboardChangeAsync(3));
        Assert.Equal(1, orchestrator.AutoStageCalls);
        Assert.Equal(1, staging.ClipCount);
        Assert.DoesNotContain(staging.ListItems().Clips, clip => clip.ItemText.Contains("Storm Coil", StringComparison.Ordinal));
    }

    [Fact]
    public async Task Controller_rechecks_suppression_synchronously_before_staging()
    {
        AppConfig cfg = StageConfig();
        var clock = new ManualClock();
        var clipboard = new TestClipboard { Value = WandText };
        var staging = new StagingManager(cfg.Screen, clock);
        var orchestrator = new StagingOrchestrator(staging);
        int suppressionChecks = 0;
        bool gearActive = false;
        using var controller = new ClipboardAutoStageController(
            cfg,
            clipboard,
            orchestrator,
            clock: clock,
            suppressPoe2AutoStage: () =>
            {
                suppressionChecks++;
                if (suppressionChecks == 4)
                {
                    // Gate checks 1-3 pass before validation; the 4th is the
                    // synchronous re-check immediately before staging.
                    gearActive = true;
                }

                return gearActive;
            });

        Assert.False(await controller.ProcessClipboardChangeAsync(1));
        Assert.Equal(4, suppressionChecks);
        Assert.Equal(1, clipboard.ReadCalls);
        Assert.Equal(0, orchestrator.AutoStageCalls);
        Assert.Equal(0, staging.ClipCount);
    }

    [Fact]
    public void Staging_remove_clipboard_by_text_matches_normalized_text_and_keeps_unrelated_items()
    {
        var clock = new ManualClock();
        var staging = new StagingManager(new ScreenConfig(), clock);
        staging.AddImage(new CapturedImage([1, 2, 3], "image/jpeg", 0, 0.0, 0, 0));
        staging.AddClipboard("unrelated loot one");
        staging.AddClipboard(WandText.Replace("\n", "\r\n", StringComparison.Ordinal));
        staging.AddClipboard(RingText);
        staging.AddClipboard("unrelated loot two");
        Assert.Equal(4, staging.ClipCount);

        int removed = staging.RemoveClipboardByText("  " + WandText + "  ");
        Assert.Equal(1, removed);
        Assert.Equal(3, staging.ClipCount);
        Assert.Equal(1, staging.ImageCount);

        IReadOnlyList<StagedItemInfo> clips = staging.ListItems().Clips;
        Assert.DoesNotContain(clips, clip => string.Equals(clip.Label, "Phoenix Bane", StringComparison.Ordinal));
        Assert.Contains(clips, clip => string.Equals(clip.Label, "unrelated loot one", StringComparison.Ordinal));
        Assert.Contains(clips, clip => string.Equals(clip.Label, "Storm Coil", StringComparison.Ordinal));
        Assert.Contains(clips, clip => string.Equals(clip.Label, "unrelated loot two", StringComparison.Ordinal));

        Assert.Equal(0, staging.RemoveClipboardByText(""));
        Assert.Equal(0, staging.RemoveClipboardByText(null));
        Assert.Equal(0, staging.RemoveClipboardByText("not staged"));
        Assert.Equal(1, staging.RemoveClipboardByText("unrelated loot one"));
        Assert.Equal(2, staging.ClipCount);
    }

    [Fact]
    public async Task Orchestrator_remove_staged_clipboard_by_text_emits_updated_staging_state()
    {
        var sink = new FakeSink();
        var h = new OrchestratorHarness(eventSink: sink);
        try
        {
            h.Orch.StageClipboardText("unrelated loot one");
            h.Orch.StageClipboardText(WandText);
            h.Orch.StageClipboardText("unrelated loot two");
            int emitsBefore = sink.Stagings.Count;

            int removed = h.Orch.RemoveStagedClipboardByText(
                WandText.Replace("\n", "\r\n", StringComparison.Ordinal) + "\n");

            Assert.Equal(1, removed);
            Assert.Equal(emitsBefore + 1, sink.Stagings.Count);
            StagingState emitted = sink.Stagings[^1];
            Assert.Equal(2, emitted.Clips.Count);
            Assert.DoesNotContain(
                emitted.Clips,
                clip => string.Equals(clip.Label, "Phoenix Bane", StringComparison.Ordinal));
            Assert.Contains(
                emitted.Clips,
                clip => string.Equals(clip.Label, "unrelated loot one", StringComparison.Ordinal));
            Assert.Contains(
                emitted.Clips,
                clip => string.Equals(clip.Label, "unrelated loot two", StringComparison.Ordinal));

            Assert.Equal(0, h.Orch.RemoveStagedClipboardByText("not staged"));
            Assert.Equal(emitsBefore + 1, sink.Stagings.Count);
        }
        finally
        {
            await h.Orch.CloseAsync();
        }
    }

    private static AppConfig StageConfig()
    {
        var cfg = new AppConfig
        {
            ActiveProfileKey = "poe2",
            Poe2 = new Poe2Config
            {
                Enabled = true,
                AutoStageCopiedItems = true,
            },
        };
        cfg.Profiles["poe2"] = new GameProfile
        {
            Key = "poe2",
            DisplayName = "PoE2",
            PromptFile = "profiles/poe2.md",
            GearFile = "profiles/poe2_gear.md",
            MemorySchema = "poe2",
        };
        return cfg;
    }

    private sealed class ManualClock : IClock
    {
        public double MonotonicSeconds { get; set; } = 1000.0;

        public double UnixSeconds { get; set; } = 5000.0;

        public DateTimeOffset UtcNow => DateTimeOffset.UnixEpoch.AddSeconds(UnixSeconds);

        public void Advance(double seconds)
        {
            MonotonicSeconds += seconds;
            UnixSeconds += seconds;
        }
    }

    private sealed class TestClipboard : IClipboard
    {
        public string? Value { get; set; }

        public int ReadCalls { get; private set; }

        public string? ReadText(int maxChars = 12000)
        {
            ReadCalls++;
            return Value;
        }

        public void WriteText(string text)
        {
            Value = text;
        }
    }

    private sealed class TestWatcher : IClipboardWatcher
    {
        public event Action<uint>? ClipboardUpdated;

        public bool IsRunning { get; private set; }

        public void Start() => IsRunning = true;

        public void Stop() => IsRunning = false;

        public void Raise(uint sequenceNumber) => ClipboardUpdated?.Invoke(sequenceNumber);

        public void Dispose()
        {
            IsRunning = false;
            ClipboardUpdated = null;
        }
    }

    private sealed class StagingOrchestrator : IOrchestrator
    {
        private readonly StagingManager _staging;

        public StagingOrchestrator(StagingManager staging)
        {
            _staging = staging;
        }

        public CopilotOrchestratorSnapshot Snapshot { get; } = new();

        public int AutoStageCalls { get; private set; }

        public Task StartAsync(CancellationToken ct) => Task.CompletedTask;

        public Task HandlePttAsync(PttEvent evt) => Task.CompletedTask;

        public Task HandleActionAsync(ActionEvent evt) => Task.CompletedTask;

        public int StageClipboardText(string text) => _staging.AddClipboard(text);

        public Task<int> AutoStageClipboardTextAsync(string text, CancellationToken ct = default)
        {
            AutoStageCalls++;
            if (ct.IsCancellationRequested)
            {
                return Task.FromResult(-1);
            }

            return Task.FromResult(_staging.AddClipboard(text));
        }

        public bool RemoveStagedItem(string itemId) => _staging.RemoveItem(itemId);

        public void ClearStaging() => _staging.Clear();

        public StagingState GetStagingState()
        {
            (IReadOnlyList<StagedItemInfo> images, IReadOnlyList<StagedItemInfo> clips) = _staging.ListItems();
            return new StagingState
            {
                Images = images,
                Clips = clips,
                TtlSeconds = 90.0,
            };
        }

        public IReadOnlyList<GearSlotInfo> GetGearSlots() => [];

        public Task<string> RequestCompactionAsync(CompactionReason reason, string when = "now") =>
            Task.FromResult(CompactOutcomes.Skipped);

        public Task<GameProfile> SwitchProfileToAsync(string key) =>
            Task.FromResult(new GameProfile(key, key));

        public Task ResetSessionAsync() => Task.CompletedTask;

        public Task StopSpeakingAsync() => Task.CompletedTask;

        public Task CancelCurrentTurnAsync() => Task.CompletedTask;

        public Task ReloadProfilePromptAsync(string key, string content) => Task.CompletedTask;

        public void HandleBackendRecycle(string reason)
        {
        }

        public Task CloseAsync() => Task.CompletedTask;

        public ValueTask DisposeAsync() => ValueTask.CompletedTask;
    }
}
