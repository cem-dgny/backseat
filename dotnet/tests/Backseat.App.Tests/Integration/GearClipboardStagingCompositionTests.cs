using Backseat.App.Infrastructure;
using Backseat.App.Services;
using Backseat.App.Tests.Infrastructure;
using Backseat.App.Tests.Services;
using Backseat.App.ViewModels;
using Backseat.Core.Contracts;
using Backseat.Core.Poe2;
using Xunit;

namespace Backseat.App.Tests.Integration;

public sealed class GearClipboardStagingCompositionTests
{
    private const string ConfigText = """
[profiles]
active = "poe2"

[profiles.poe2]
display_name = "Path of Exile 2"
prompt_file = "profiles/poe2.md"
gear_file = "profiles/poe2_gear.md"
character_file = "profiles/poe2_character.json"
handoff_file = "profiles/poe2_handoff.md"
memory_schema = "poe2"

[profiles.general]
display_name = "General Gaming"
prompt_file = "profiles/general.md"
character_file = "profiles/general_character.json"
handoff_file = "profiles/general_handoff.md"
memory_schema = "generic"

[poe2]
enabled = true
auto_stage_copied_items = true
pob2_build_path = ""
""";

    private const string UnrelatedRingText =
        "Item Class: Rings\nRarity: Rare\nFirst Band\nSapphire Ring\n--------\n+30% to Cold Resistance";

    private const string UnrelatedHelmText =
        "Item Class: Helmets\nRarity: Rare\nGale Crown\nExpert Hood\n--------\n+40 to maximum Life";

    private const string EquippedWandText =
        "Item Class: Wands\nRarity: Rare\nPhoenix Bane\nWithered Wand\n--------\n+3 to Level of all Spell Skills";

    private const string SavedRingText =
        "Item Class: Rings\nRarity: Rare\nSaved Band\nGold Ring\n--------\n+40 to Maximum Life";

    private const string StagedAfterSwitchText =
        "Item Class: Helmets\nRarity: Rare\nSwitch Staged\nVaal Mask\n--------\n+60 to maximum Life";

    private const string EquippedBootsText =
        "Item Class: Boots\nRarity: Rare\nStorm Stride\nSlink Boots\n--------\n+30% to Movement Speed";

    private const string StagedAfterDisposeText =
        "Item Class: Rings\nRarity: Rare\nDispose Staged\nIron Ring\n--------\n+20 to Strength";

    [Fact]
    public async Task Auto_equip_suppresses_ctrl_c_staging_and_save_from_clipboard_removes_matching_chip()
    {
        using var temp = new TempDirectory();
        var dispatcher = new DedicatedThreadUiDispatcher();
        (AppHost host, NotifyingFakeClipboard clipboard, FakeWatcher watcher) = CreateHost(temp, dispatcher);
        try
        {
            await host.StartAsync();
            await SettleUiAsync(host, dispatcher);
            Assert.True(host.Config.Poe2.AutoStageCopiedItems);
            Assert.True(watcher.IsRunning);
            Assert.Empty(host.Orchestrator.GetStagingState().Clips);

            // Two unrelated items staged through normal Ctrl+C auto-staging.
            clipboard.Text = UnrelatedRingText;
            watcher.Raise(sequenceNumber: 1);
            clipboard.Text = UnrelatedHelmText;
            watcher.Raise(sequenceNumber: 2);
            Assert.Equal(2, host.Orchestrator.GetStagingState().Clips.Count);
            await WaitUntilAsync(dispatcher, () => host.Bus.Snapshot.Staging.Clips.Count == 2);
            await SettleUiAsync(host, dispatcher);

            // Toggle Auto-equip on Ctrl+C ON.
            GearViewModel gear = host.Shell.Character.Gear;
            await dispatcher.InvokeAsync(() => { gear.IsAutoCaptureEnabled = true; });
            Assert.True(await dispatcher.InvokeAsync(() => gear.IsAutoCaptureListening));
            Assert.True(watcher.IsRunning);

            // Ctrl+C while ON equips to Gear and must not stage a Live chat chip.
            clipboard.Text = EquippedWandText;
            watcher.Raise(sequenceNumber: 3);
            await WaitUntilAsync(dispatcher, () =>
                host.Memory!.GearSlots("poe2").Any(slot =>
                    slot.Slot == "Weapon" && slot.Occupied && slot.Name == "Phoenix Bane")
                && gear.IsAutoCaptureStatusUpdated
                && gear.CanUndoAutoCapture);
            await SettleUiAsync(host, dispatcher);
            Assert.Equal(2, host.Orchestrator.GetStagingState().Clips.Count);
            Assert.Equal(2, host.Bus.Snapshot.Staging.Clips.Count);
            Assert.DoesNotContain(
                host.Orchestrator.GetStagingState().Clips,
                clip => clip.ItemText.Contains("Phoenix Bane", StringComparison.Ordinal));

            // Toggle Auto-equip OFF -> normal Ctrl+C staging resumes immediately.
            await dispatcher.InvokeAsync(() => { gear.IsAutoCaptureEnabled = false; });
            Assert.False(await dispatcher.InvokeAsync(() => gear.IsAutoCaptureListening));
            clipboard.Text = SavedRingText;
            watcher.Raise(sequenceNumber: 4);
            await WaitUntilAsync(dispatcher, () =>
                host.Orchestrator.GetStagingState().Clips.Count == 3
                && host.Bus.Snapshot.Staging.Clips.Count == 3);
            await SettleUiAsync(host, dispatcher);
            StagedItemInfo stagedRing = host.Orchestrator.GetStagingState().Clips[^1];
            Assert.Contains("Saved Band", stagedRing.ItemText, StringComparison.Ordinal);

            // Save from clipboard saves the ring and removes only that matching chip.
            Assert.True(await dispatcher.InvokeAsync(() => gear.SelectSlot("Ring 1", scrollIntoView: false)));
            await ((AsyncRelayCommand)gear.SaveFromClipboardCommand).ExecuteAsync();
            Assert.Contains(
                host.Memory!.GearSlots("poe2"),
                slot => slot.Occupied && slot.Name == "Saved Band");
            await WaitUntilAsync(dispatcher, () =>
                host.Orchestrator.GetStagingState().Clips.Count == 2
                && host.Bus.Snapshot.Staging.Clips.Count == 2);
            await SettleUiAsync(host, dispatcher);
            IReadOnlyList<StagedItemInfo> remaining = host.Orchestrator.GetStagingState().Clips;
            Assert.DoesNotContain(
                remaining,
                clip => clip.ItemText.Contains("Saved Band", StringComparison.Ordinal));
            Assert.Contains(
                remaining,
                clip => clip.ItemText.Contains("First Band", StringComparison.Ordinal));
            Assert.Contains(
                remaining,
                clip => clip.ItemText.Contains("Gale Crown", StringComparison.Ordinal));

            // Failed Save from clipboard leaves Live chat staging untouched.
            clipboard.Text = "not a Path of Exile item";
            await ((AsyncRelayCommand)gear.SaveFromClipboardCommand).ExecuteAsync();
            clipboard.Text = "   ";
            await ((AsyncRelayCommand)gear.SaveFromClipboardCommand).ExecuteAsync();
            await SettleUiAsync(host, dispatcher);
            Assert.Equal(2, host.Orchestrator.GetStagingState().Clips.Count);
            Assert.Equal(2, host.Bus.Snapshot.Staging.Clips.Count);
        }
        finally
        {
            await host.ShutdownAsync();
            dispatcher.Dispose();
        }
    }

    [Fact]
    public async Task Profile_switch_and_gear_dispose_never_leave_auto_equip_staging_suppression_stuck()
    {
        using var temp = new TempDirectory();
        var dispatcher = new DedicatedThreadUiDispatcher();
        (AppHost host, NotifyingFakeClipboard clipboard, FakeWatcher watcher) = CreateHost(temp, dispatcher);
        try
        {
            await host.StartAsync();
            await SettleUiAsync(host, dispatcher);
            GearViewModel gear = host.Shell.Character.Gear;
            await dispatcher.InvokeAsync(() => { gear.IsAutoCaptureEnabled = true; });
            Assert.True(await dispatcher.InvokeAsync(() => gear.IsAutoCaptureListening));
            clipboard.Text = EquippedWandText;
            watcher.Raise(sequenceNumber: 1);
            await WaitUntilAsync(dispatcher, () =>
                host.Memory!.GearSlots("poe2").Any(slot =>
                    slot.Slot == "Weapon" && slot.Occupied && slot.Name == "Phoenix Bane")
                && gear.IsAutoCaptureStatusUpdated
                && gear.CanUndoAutoCapture);
            await SettleUiAsync(host, dispatcher);
            Assert.Empty(host.Orchestrator.GetStagingState().Clips);

            // Switching profiles disables Auto-equip and clears staging suppression.
            await host.Profiles.ActivateProfileAsync("general");
            await WaitUntilAsync(dispatcher, () =>
                host.Config.ActiveProfileKey == "general"
                && !gear.IsAutoCaptureEnabled
                && !gear.IsAutoCaptureListening);
            await SettleUiAsync(host, dispatcher);
            await host.Profiles.ActivateProfileAsync("poe2");
            await WaitUntilAsync(dispatcher, () =>
                host.Config.ActiveProfileKey == "poe2"
                && string.Equals(gear.ProfileKey, "poe2", StringComparison.Ordinal)
                && gear.Slots.Count == GearViewModel.FallbackSlotCount
                && gear.HasSlot("Boots")
                && gear.HasSlot("Charm 3"));
            await SettleUiAsync(host, dispatcher);
            Assert.False(await dispatcher.InvokeAsync(() => gear.IsAutoCaptureEnabled));

            clipboard.Text = StagedAfterSwitchText;
            watcher.Raise(sequenceNumber: 2);
            await WaitUntilAsync(dispatcher, () =>
                host.Orchestrator.GetStagingState().Clips.Any(clip =>
                    clip.ItemText.Contains("Switch Staged", StringComparison.Ordinal)));
            await SettleUiAsync(host, dispatcher);
            Assert.Single(
                host.Orchestrator.GetStagingState().Clips,
                clip => clip.ItemText.Contains("Switch Staged", StringComparison.Ordinal));

            // Re-enable, confirm suppression, then dispose Gear: staging resumes.
            await dispatcher.InvokeAsync(() => { gear.IsAutoCaptureEnabled = true; });
            Assert.True(await dispatcher.InvokeAsync(() => gear.IsAutoCaptureListening));
            clipboard.Text = EquippedBootsText;
            watcher.Raise(sequenceNumber: 3);
            await WaitUntilAsync(dispatcher, () =>
                host.Memory!.GearSlots("poe2").Any(slot =>
                    slot.Slot == "Boots" && slot.Occupied && slot.Name == "Storm Stride")
                && gear.IsAutoCaptureStatusUpdated
                && gear.AutoCaptureStatusText.Contains("Storm Stride", StringComparison.Ordinal));
            await SettleUiAsync(host, dispatcher);
            Assert.Single(host.Orchestrator.GetStagingState().Clips);

            await dispatcher.InvokeAsync(() => gear.Dispose());
            Assert.False(await dispatcher.InvokeAsync(() => gear.IsAutoCaptureEnabled));
            Assert.False(await dispatcher.InvokeAsync(() => gear.IsAutoCaptureListening));

            clipboard.Text = StagedAfterDisposeText;
            watcher.Raise(sequenceNumber: 4);
            await WaitUntilAsync(dispatcher, () =>
                host.Orchestrator.GetStagingState().Clips.Any(clip =>
                    clip.ItemText.Contains("Dispose Staged", StringComparison.Ordinal)));
            Assert.Equal(2, host.Orchestrator.GetStagingState().Clips.Count);
            Assert.Equal(2, host.Bus.Snapshot.Staging.Clips.Count);
        }
        finally
        {
            await host.ShutdownAsync();
            dispatcher.Dispose();
        }
    }

    [Fact]
    public async Task Save_from_clipboard_without_memory_removes_matching_staged_clip()
    {
        using var temp = new TempDirectory();
        var dispatcher = new DedicatedThreadUiDispatcher();
        (AppHost host, NotifyingFakeClipboard clipboard, FakeWatcher watcher) = CreateHost(
            temp,
            dispatcher,
            memoryEnabled: false);
        try
        {
            await host.StartAsync();
            await SettleUiAsync(host, dispatcher);
            Assert.Null(host.Memory);
            clipboard.Text = UnrelatedRingText;
            watcher.Raise(sequenceNumber: 1);
            clipboard.Text = SavedRingText;
            watcher.Raise(sequenceNumber: 2);
            Assert.Equal(2, host.Orchestrator.GetStagingState().Clips.Count);
            await SettleUiAsync(host, dispatcher);

            await ((AsyncRelayCommand)host.Shell.Character.Gear.SaveFromClipboardCommand).ExecuteAsync();
            await SettleUiAsync(host, dispatcher);

            Assert.Contains(
                host.Orchestrator.GetGearSlots(),
                slot => slot.Occupied && slot.Name == "Saved Band");
            Assert.Single(host.Orchestrator.GetStagingState().Clips);
            StagedItemInfo remaining = Assert.Single(host.Orchestrator.GetStagingState().Clips);
            Assert.Contains("First Band", remaining.ItemText, StringComparison.Ordinal);

            clipboard.Text = "not a Path of Exile item";
            await ((AsyncRelayCommand)host.Shell.Character.Gear.SaveFromClipboardCommand).ExecuteAsync();
            await SettleUiAsync(host, dispatcher);
            Assert.Single(host.Orchestrator.GetStagingState().Clips);
        }
        finally
        {
            await host.ShutdownAsync();
            dispatcher.Dispose();
        }
    }

    private static (AppHost Host, NotifyingFakeClipboard Clipboard, FakeWatcher Watcher) CreateHost(
        TempDirectory temp,
        DedicatedThreadUiDispatcher dispatcher,
        bool memoryEnabled = true)
    {
        string configText = memoryEnabled
            ? ConfigText
            : "[memory]\nenabled = false\n\n" + ConfigText;
        string configPath = temp.WriteFile("config.toml", configText);
        temp.WriteFile("profiles/poe2.md", "# PoE2\n");
        temp.WriteFile("profiles/general.md", "# General\n");
        var clipboard = new NotifyingFakeClipboard();
        var watcher = new FakeWatcher();
        var host = new AppHost(
            new StartupOptions
            {
                RepositoryRoot = temp.Root,
                ConfigPath = configPath,
                LogDirectory = temp.Combine("logs"),
                SessionWorkdir = temp.Combine("session"),
            },
            new AppHostDependencies
            {
                Dispatcher = dispatcher,
                Clipboard = clipboard,
                ClipboardWatcher = watcher,
                LlmBackend = new AppTestLlmBackend(),
                DisableChimes = true,
                DisableClientLog = true,
                PrepareCuda = _ => Task.CompletedTask,
            });
        return (host, clipboard, watcher);
    }

    private static async Task WaitUntilAsync(
        DedicatedThreadUiDispatcher dispatcher,
        Func<bool> condition,
        string message = "Timed out waiting for expected gear and staging state.",
        int timeoutMs = 5000)
    {
        DateTime deadline = DateTime.UtcNow.AddMilliseconds(timeoutMs);
        while (!await dispatcher.InvokeAsync(condition).ConfigureAwait(false))
        {
            if (DateTime.UtcNow >= deadline)
            {
                break;
            }

            await Task.Delay(10).ConfigureAwait(false);
        }

        Assert.True(await dispatcher.InvokeAsync(condition).ConfigureAwait(false), message);
    }

    private static async Task SettleUiAsync(AppHost host, DedicatedThreadUiDispatcher dispatcher)
    {
        const string marker = "__backseat_ui_settled__";
        IReadOnlyList<GearSlotInfo> realSlots = host.Orchestrator.GetGearSlots();
        var markerSlots = new List<GearSlotInfo>();
        foreach (string slot in ItemParser.SlotOrder)
        {
            bool flaskOrCharm = slot is "Life Flask" or "Mana Flask" or "Charm 1" or "Charm 2" or "Charm 3";
            markerSlots.Add(new GearSlotInfo
            {
                Slot = slot,
                Group = flaskOrCharm ? "flasks_charms" : "equipment",
                Occupied = false,
                Name = string.Equals(slot, "Charm 3", StringComparison.Ordinal) ? marker : string.Empty,
            });
        }

        GearViewModel gear = host.Shell.Character.Gear;
        host.Bus.EmitGearUpdated(markerSlots);
        await WaitUntilAsync(
            dispatcher,
            () => gear.Slots.Any(slot => string.Equals(slot.Name, marker, StringComparison.Ordinal)),
            "Timed out waiting for the UI event settlement marker.");
        host.Bus.EmitGearUpdated(realSlots);
        await WaitUntilAsync(
            dispatcher,
            () => gear.Slots.Count == realSlots.Count
                && gear.Slots.All(slot => !string.Equals(slot.Name, marker, StringComparison.Ordinal)),
            "Timed out waiting for restored gear slots after UI settlement.");
    }

    private sealed class FakeWatcher : IClipboardWatcher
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

    private sealed class NotifyingFakeClipboard : IClipboard, IClipboardWriteNotifier
    {
        public event Action<ClipboardWriteRecord>? TextWritten;

        public string? Text { get; set; }

        public string? ReadText(int maxChars = 12000) => Text;

        public void WriteText(string text)
        {
            Text = text;
            TextWritten?.Invoke(new ClipboardWriteRecord(0, text, 0));
        }
    }
}
