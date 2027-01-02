using System.Diagnostics;
using System.IO;
using System.Text;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using Backseat.App.Controls.Character;
using Backseat.App.Infrastructure;
using Backseat.App.Services;
using Backseat.App.Tests.Infrastructure;
using Backseat.App.Tests.Services;
using Backseat.App.ViewModels;
using Backseat.App.Views;
using Backseat.Core.Config;
using Backseat.Core.Contracts;
using Backseat.Core.Events;
using Backseat.Core.Memory;
using Backseat.Core.Poe2;
using Xunit;

namespace Backseat.App.Tests.Ui;

public sealed class GearAutoCaptureTests
{
    private const string OldWandText =
        "Item Class: Wands\n" +
        "Rarity: Rare\n" +
        "Dread Twig\n" +
        "Withered Wand\n" +
        "--------\n" +
        "+1 to Level of all Chaos Spell Skills";

    private const string NewWandText =
        "Item Class: Wands\n" +
        "Rarity: Rare\n" +
        "Phoenix Bane\n" +
        "Withered Wand\n" +
        "--------\n" +
        "+3 to Level of all Spell Skills\n" +
        "42% increased Cast Speed";

    private const string RingOneText =
        "Item Class: Rings\n" +
        "Rarity: Rare\n" +
        "First Band\n" +
        "Sapphire Ring\n" +
        "--------\n" +
        "+30% to Cold Resistance";

    private const string RingTwoText =
        "Item Class: Rings\n" +
        "Rarity: Rare\n" +
        "Second Loop\n" +
        "Ruby Ring\n" +
        "--------\n" +
        "+32% to Fire Resistance";

    private const string ReplacementRingText =
        "Item Class: Rings\n" +
        "Rarity: Unique\n" +
        "Vortex Coil\n" +
        "Gold Ring\n" +
        "--------\n" +
        "+25% to all Elemental Resistances";

    private const string CurrencyText =
        "Item Class: Stackable Currency\n" +
        "Rarity: Currency\n" +
        "Orb of Alchemy\n" +
        "--------\n" +
        "Stack Size: 12/20\n" +
        "Upgrades a Normal item to a Rare item";

    private const string WaystoneText =
        "Item Class: Waystones\n" +
        "Rarity: Normal\n" +
        "Waystone (Tier 15)\n" +
        "--------\n" +
        "Map Tier: 15";

    private const string SkillGemText =
        "Item Class: Skill Gems\n" +
        "Rarity: Gem\n" +
        "Essence Drain\n" +
        "--------\n" +
        "Level: 18";

    [Fact]
    public void Watcher_lifecycle_coordinates_auto_stage_and_gear_auto_capture_demand()
    {
        var config = CreatePoe2Config(autoStageCopiedItems: false);
        var clipboard = new NotifyingFakeClipboard();
        var watcher = new FakeWatcher();
        var orchestrator = new FakeOrchestrator();
        bool gearDemand = false;

        using var controller = new ClipboardAutoStageController(
            config,
            clipboard,
            orchestrator,
            watcher,
            clipboard,
            new ManualTestClock(),
            extraWatcherDemand: () => gearDemand);

        controller.Start();
        Assert.False(watcher.IsRunning);
        Assert.Equal(0, watcher.StartCalls);

        // Gear capture ON while auto_stage_copied_items is OFF -> watcher starts.
        gearDemand = true;
        controller.NotifyConfigChanged();
        Assert.True(watcher.IsRunning);
        Assert.Equal(1, watcher.StartCalls);

        // Gear capture OFF while auto_stage_copied_items is OFF -> watcher stops.
        gearDemand = false;
        controller.NotifyConfigChanged();
        Assert.False(watcher.IsRunning);
        Assert.Equal(1, watcher.StopCalls);

        // Both ON, then Gear capture OFF -> watcher stays running for auto-stage.
        config.Poe2.AutoStageCopiedItems = true;
        gearDemand = true;
        controller.NotifyConfigChanged();
        Assert.True(watcher.IsRunning);

        gearDemand = false;
        controller.NotifyConfigChanged();
        Assert.True(watcher.IsRunning);

        // Auto-stage OFF while Gear capture is still OFF -> watcher stops.
        config.Poe2.AutoStageCopiedItems = false;
        controller.NotifyConfigChanged();
        Assert.False(watcher.IsRunning);
    }

    [Fact]
    public async Task Auto_capture_updates_matching_slot_highlights_and_undoes_with_real_memory()
    {
        using var temp = new TempDir();
        using MemoryService memory = CreateMemoryService(temp, out AppConfig config);
        var dispatcher = new ImmediateUiDispatcher();
        using var toasts = new ToastService(dispatcher, timerFactory: (_, _) => new NoopDisposable());
        var clipboard = new NotifyingFakeClipboard();
        var watcher = new FakeWatcher();
        var clock = new ManualTestClock();
        Action? expireHighlight = null;

        memory.Apply(
            "poe2",
            new OpsRequest
            {
                Ops =
                [
                    new System.Text.Json.Nodes.JsonObject
                    {
                        ["op"] = "gear.set",
                        ["item_text"] = OldWandText,
                    },
                ],
            },
            MemoryOrigin.Ui);

        using var vm = new GearViewModel(
            dispatcher,
            toasts,
            new FakeOrchestrator(),
            memory,
            clipboard,
            clipboardWatcher: watcher,
            writeNotifier: clipboard,
            clock: clock,
            highlightTimerFactory: (_, cb) =>
            {
                expireHighlight = cb;
                return new NoopDisposable();
            });

        vm.ProfileKey = "poe2";
        vm.UpdateSlots(memory.GearSlots("poe2"));
        Assert.False(vm.IsAutoCaptureEnabled);
        Assert.False(vm.ShowAutoCaptureBar);
        Assert.False(watcher.IsRunning);

        // Enable live Ctrl+C capture.
        vm.IsAutoCaptureEnabled = true;
        Assert.True(vm.IsAutoCaptureListening);
        Assert.True(vm.ShowAutoCaptureBar);
        Assert.True(watcher.IsRunning);
        Assert.Equal("Listening for Ctrl+C", vm.ListeningLabel);

        // Simulate Ctrl+C on a new wand.
        clipboard.Text = NewWandText;
        bool updated = await vm.ProcessClipboardChangeAsync(sequenceNumber: 10);

        Assert.True(updated);
        Assert.Equal("Weapon", vm.SelectedSlot);
        Assert.Equal("Phoenix Bane", vm.DetailItemName);
        Assert.Equal("Weapon", vm.LastAutoUpdatedSlot);
        Assert.True(vm.Slots.Single(s => s.Slot == "Weapon").IsRecentlyUpdated);
        Assert.Equal("Updated Weapon: Phoenix Bane", vm.AutoCaptureStatusText);
        Assert.True(vm.IsAutoCaptureStatusUpdated);
        Assert.True(vm.CanUndoAutoCapture);

        // Rebuilding slots while highlight is active preserves highlight.
        vm.UpdateSlots(memory.GearSlots("poe2"));
        Assert.True(vm.Slots.Single(s => s.Slot == "Weapon").IsRecentlyUpdated);

        // Highlight timer clears the slot highlight.
        Assert.NotNull(expireHighlight);
        expireHighlight!();
        Assert.Null(vm.LastAutoUpdatedSlot);
        Assert.False(vm.Slots.Single(s => s.Slot == "Weapon").IsRecentlyUpdated);

        // One-click Undo restores the prior weapon.
        await vm.UndoAutoCaptureAsync();
        Assert.Equal("Dread Twig", vm.DetailItemName);
        Assert.False(vm.CanUndoAutoCapture);
        Assert.Equal("Undid update to Weapon", vm.AutoCaptureStatusText);
        Assert.True(vm.IsAutoCaptureStatusInfo);

        GearSlotInfo weaponAfterUndo = memory.GearSlots("poe2").Single(s => s.Slot == "Weapon");
        Assert.Equal("Dread Twig", weaponAfterUndo.Name);
        Assert.Contains("Dread Twig", weaponAfterUndo.RawText, StringComparison.Ordinal);
        _ = config;
    }

    [Fact]
    public async Task Ring_auto_capture_uses_selected_ring_slot_or_smart_resolution()
    {
        using var temp = new TempDir();
        using MemoryService memory = CreateMemoryService(temp, out _);
        var dispatcher = new ImmediateUiDispatcher();
        using var toasts = new ToastService(dispatcher, timerFactory: (_, _) => new NoopDisposable());
        var clipboard = new NotifyingFakeClipboard();

        memory.Apply(
            "poe2",
            new OpsRequest
            {
                Ops =
                [
                    new System.Text.Json.Nodes.JsonObject
                    {
                        ["op"] = "gear.set",
                        ["item_text"] = RingOneText,
                        ["slot"] = "Ring 1",
                    },
                    new System.Text.Json.Nodes.JsonObject
                    {
                        ["op"] = "gear.set",
                        ["item_text"] = RingTwoText,
                        ["slot"] = "Ring 2",
                    },
                ],
            },
            MemoryOrigin.Ui);

        using var vm = new GearViewModel(
            dispatcher,
            toasts,
            new FakeOrchestrator(),
            memory,
            clipboard,
            highlightTimerFactory: (_, _) => new NoopDisposable());

        vm.ProfileKey = "poe2";
        vm.UpdateSlots(memory.GearSlots("poe2"));
        vm.IsAutoCaptureEnabled = true;

        // Explicitly select Ring 2 -> copying a Ring must overwrite Ring 2, not Ring 1.
        Assert.True(vm.SelectSlot("Ring 2", scrollIntoView: false));
        clipboard.Text = ReplacementRingText;
        Assert.True(await vm.ProcessClipboardChangeAsync(sequenceNumber: 20));
        Assert.Equal("Ring 2", vm.SelectedSlot);
        Assert.Equal("Vortex Coil", memory.GearSlots("poe2").Single(s => s.Slot == "Ring 2").Name);
        Assert.Equal("First Band", memory.GearSlots("poe2").Single(s => s.Slot == "Ring 1").Name);

        // Select Weapon (incompatible slot) -> copying a Ring still succeeds via smart slot resolution.
        Assert.True(vm.SelectSlot("Weapon", scrollIntoView: false));
        clipboard.Text = "Item Class: Rings\nRarity: Rare\nStorm Coil\nGold Ring\n--------\n+40 to Maximum Life";
        Assert.True(await vm.ProcessClipboardChangeAsync(sequenceNumber: 21));
        Assert.True(vm.SelectedSlot is "Ring 1" or "Ring 2");
        Assert.Contains(memory.GearSlots("poe2"), s => s.Name == "Storm Coil");
    }

    [Fact]
    public async Task Non_poe2_text_and_non_equippable_items_never_overwrite_equipped_gear()
    {
        using var temp = new TempDir();
        using MemoryService memory = CreateMemoryService(temp, out _);
        var dispatcher = new ImmediateUiDispatcher();
        using var toasts = new ToastService(dispatcher, timerFactory: (_, _) => new NoopDisposable());
        var clipboard = new NotifyingFakeClipboard();

        memory.Apply(
            "poe2",
            new OpsRequest
            {
                Ops =
                [
                    new System.Text.Json.Nodes.JsonObject
                    {
                        ["op"] = "gear.set",
                        ["item_text"] = OldWandText,
                    },
                ],
            },
            MemoryOrigin.Ui);

        using var vm = new GearViewModel(
            dispatcher,
            toasts,
            new FakeOrchestrator(),
            memory,
            clipboard,
            highlightTimerFactory: (_, _) => new NoopDisposable());

        vm.ProfileKey = "poe2";
        vm.UpdateSlots(memory.GearSlots("poe2"));
        vm.IsAutoCaptureEnabled = true;

        // Plain non-PoE2 text is silently ignored.
        clipboard.Text = "https://example.com/build-guide";
        Assert.False(await vm.ProcessClipboardChangeAsync(sequenceNumber: 1));
        Assert.False(vm.HasAutoCaptureStatus);
        Assert.Equal("Dread Twig", memory.GearSlots("poe2").Single(s => s.Slot == "Weapon").Name);

        // Non-equippable PoE2 items show a muted hint and never overwrite gear.
        uint seq = 2;
        foreach (string nonGear in new[] { CurrencyText, WaystoneText, SkillGemText })
        {
            clipboard.Text = nonGear;
            Assert.False(await vm.ProcessClipboardChangeAsync(sequenceNumber: seq++));
            Assert.True(vm.IsAutoCaptureStatusIgnored);
            Assert.Equal(GearViewModel.IgnoredNonGearText, vm.AutoCaptureStatusText);
            Assert.False(vm.CanUndoAutoCapture);
            Assert.Equal("Dread Twig", memory.GearSlots("poe2").Single(s => s.Slot == "Weapon").Name);
        }
    }

    [Fact]
    public async Task Self_copy_suppression_blocks_auto_equip_by_sequence_and_hash_window()
    {
        using var temp = new TempDir();
        using MemoryService memory = CreateMemoryService(temp, out _);
        var dispatcher = new ImmediateUiDispatcher();
        using var toasts = new ToastService(dispatcher, timerFactory: (_, _) => new NoopDisposable());
        var clipboard = new NotifyingFakeClipboard();
        var clock = new ManualTestClock();

        using var vm = new GearViewModel(
            dispatcher,
            toasts,
            new FakeOrchestrator(),
            memory,
            clipboard,
            writeNotifier: clipboard,
            clock: clock,
            highlightTimerFactory: (_, _) => new NoopDisposable());

        vm.ProfileKey = "poe2";
        vm.UpdateSlots(memory.GearSlots("poe2"));
        vm.IsAutoCaptureEnabled = true;

        // Simulate Backseat writing item text to the clipboard at seq 50.
        clipboard.Text = NewWandText;
        clipboard.EmitTextWritten(new ClipboardWriteRecord(50, NewWandText, clock.MonotonicSeconds));

        // Same sequence number is suppressed.
        Assert.False(await vm.ProcessClipboardChangeAsync(sequenceNumber: 50));
        Assert.False(memory.GearSlots("poe2").Single(s => s.Slot == "Weapon").Occupied);

        // Different sequence number within 2s self-copy window with same hash is suppressed.
        clock.Advance(0.5);
        Assert.False(await vm.ProcessClipboardChangeAsync(sequenceNumber: 51));
        Assert.False(memory.GearSlots("poe2").Single(s => s.Slot == "Weapon").Occupied);

        // After the window expires, an explicit user copy works.
        clock.Advance(3.0);
        Assert.True(await vm.ProcessClipboardChangeAsync(sequenceNumber: 52));
        Assert.Equal("Phoenix Bane", memory.GearSlots("poe2").Single(s => s.Slot == "Weapon").Name);
    }

    [Fact]
    public async Task CopyRawAsync_suppresses_self_copy_even_without_write_notifier()
    {
        using var temp = new TempDir();
        using MemoryService memory = CreateMemoryService(temp, out _);
        var dispatcher = new ImmediateUiDispatcher();
        using var toasts = new ToastService(dispatcher, timerFactory: (_, _) => new NoopDisposable());
        var clipboard = new PlainFakeClipboard();
        var clock = new ManualTestClock();

        memory.Apply(
            "poe2",
            new OpsRequest
            {
                Ops =
                [
                    new System.Text.Json.Nodes.JsonObject
                    {
                        ["op"] = "gear.set",
                        ["item_text"] = OldWandText,
                    },
                ],
            },
            MemoryOrigin.Ui);

        using var vm = new GearViewModel(
            dispatcher,
            toasts,
            new FakeOrchestrator(),
            memory,
            clipboard,
            clock: clock,
            highlightTimerFactory: (_, _) => new NoopDisposable());

        vm.ProfileKey = "poe2";
        vm.UpdateSlots(memory.GearSlots("poe2"));
        Assert.True(vm.SelectSlot("Weapon", scrollIntoView: false));
        vm.IsAutoCaptureEnabled = true;

        await vm.CopyRawAsync();
        Assert.Equal(OldWandText, clipboard.Text);

        // Immediate clipboard update from Backseat's own CopyRawAsync is suppressed.
        Assert.False(await vm.ProcessClipboardChangeAsync(sequenceNumber: 90));
        Assert.False(vm.HasAutoCaptureStatus);
    }

    [Fact]
    public async Task Switching_away_from_poe2_disables_auto_capture_and_stops_watcher()
    {
        var watcher = new FakeWatcher();
        var clipboard = new NotifyingFakeClipboard();
        var dispatcher = new ImmediateUiDispatcher();
        using var toasts = new ToastService(dispatcher, timerFactory: (_, _) => new NoopDisposable());

        using var vm = new GearViewModel(
            dispatcher,
            toasts,
            new FakeOrchestrator(),
            new FakeMemoryService(),
            clipboard,
            clipboardWatcher: watcher,
            highlightTimerFactory: (_, _) => new NoopDisposable());

        vm.SetProfileContext("poe2", isPoe2: true);
        vm.IsAutoCaptureEnabled = true;
        Assert.True(vm.IsAutoCaptureEnabled);
        Assert.True(watcher.IsRunning);

        vm.SetProfileContext("general", isPoe2: false);
        Assert.False(vm.IsAutoCaptureEnabled);
        Assert.False(vm.IsAutoCaptureListening);
        Assert.False(watcher.IsRunning);

        // Enabling while on non-PoE2 is ignored.
        vm.IsAutoCaptureEnabled = true;
        Assert.False(vm.IsAutoCaptureEnabled);
        Assert.False(watcher.IsRunning);
        await Task.CompletedTask;
    }

    [Fact]
    public async Task AppHost_wires_gear_auto_capture_without_enabling_auto_stage()
    {
        using var temp = new TempDir();
        string repo = temp.Path;
        Directory.CreateDirectory(Path.Combine(repo, "profiles"));
        string configPath = Path.Combine(repo, "config.toml");
        File.WriteAllText(
            configPath,
            "[poe2]\nenabled = true\nauto_stage_copied_items = false\n\n[profiles]\nactive = \"poe2\"\n\n[profiles.poe2]\ndisplay_name = \"PoE2\"\nprompt_file = \"profiles/poe2.md\"\ngear_file = \"profiles/poe2_gear.md\"\nmemory_schema = \"poe2\"\n",
            new UTF8Encoding(false));
        File.WriteAllText(Path.Combine(repo, "profiles", "poe2.md"), "# PoE2\n", new UTF8Encoding(false));

        var clipboard = new NotifyingFakeClipboard();
        var watcher = new FakeWatcher();
        var dispatcher = new DedicatedThreadUiDispatcher();
        using var host = new AppHost(
            new StartupOptions
            {
                RepositoryRoot = repo,
                ConfigPath = configPath,
                LogDirectory = Path.Combine(repo, "logs"),
                SessionWorkdir = Path.Combine(repo, "session"),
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

        try
        {
            await host.StartAsync();
            await SettleUiAsync(host, dispatcher);
            Assert.False(host.Config.Poe2.AutoStageCopiedItems);
            Assert.False(watcher.IsRunning);

            // Toggle Gear Live Ctrl+C capture ON -> watcher starts even though auto_stage_copied_items is false.
            await dispatcher.InvokeAsync(() => { host.Shell.Character.Gear.IsAutoCaptureEnabled = true; });
            Assert.True(watcher.IsRunning);

            clipboard.Text = NewWandText;
            watcher.Raise(sequenceNumber: 101);
            await WaitUntilAsync(dispatcher, () =>
                host.Memory!.GearSlots("poe2").Any(slot =>
                    slot.Slot == "Weapon" && slot.Occupied && slot.Name == "Phoenix Bane")
                && host.Shell.Character.Gear.CanUndoAutoCapture);
            await SettleUiAsync(host, dispatcher);

            (string detailName, bool canUndo) = await dispatcher.InvokeAsync(() =>
                (host.Shell.Character.Gear.DetailItemName, host.Shell.Character.Gear.CanUndoAutoCapture));
            Assert.Equal("Phoenix Bane", detailName);
            Assert.True(canUndo);
            // Auto-stage did NOT stage the item because auto_stage_copied_items is false.
            Assert.Empty(host.Orchestrator.GetStagingState().Clips);

            // Undo reverts the gear update.
            await dispatcher.InvokeAsync(() => host.Shell.Character.Gear.UndoAutoCaptureAsync());
            await SettleUiAsync(host, dispatcher);
            Assert.False(host.Memory!.GearSlots("poe2").Single(s => s.Slot == "Weapon").Occupied);

            // Toggle OFF -> watcher stops because auto_stage_copied_items is false.
            await dispatcher.InvokeAsync(() => { host.Shell.Character.Gear.IsAutoCaptureEnabled = false; });
            Assert.False(watcher.IsRunning);
        }
        finally
        {
            await host.ShutdownAsync();
            dispatcher.Dispose();
        }
    }

    [Fact]
    public void Sta_layout_shows_listening_cue_slot_highlight_and_undo_at_wide_and_compact()
    {
        RunWithBindingTrace(() =>
        {
            using var temp = new TempDir();
            using MemoryService memory = CreateMemoryService(temp, out _);
            memory.Apply(
                "poe2",
                new OpsRequest
                {
                    Ops =
                    [
                        new System.Text.Json.Nodes.JsonObject
                        {
                            ["op"] = "gear.set",
                            ["item_text"] = OldWandText,
                        },
                    ],
                },
                MemoryOrigin.Ui);

            var staDispatcher = System.Windows.Threading.Dispatcher.CurrentDispatcher;
            var dispatcher = new WpfUiDispatcher(staDispatcher);
            using var toasts = new ToastService(dispatcher, timerFactory: (_, _) => new NoopDisposable());
            var clipboard = new NotifyingFakeClipboard();
            var events = new FakeEventSource
            {
                Snapshot = TestData.Snapshot(
                    memory: memory.View("poe2"),
                    gearSlots: memory.GearSlots("poe2")),
            };
            using var charVm = new CharacterViewModel(
                dispatcher,
                toasts,
                new FakeOrchestrator(),
                memory,
                clipboard,
                events);
            var view = new CharacterView { DataContext = charVm };
            try
            {
                // OFF state: banner is collapsed and takes zero height.
                RenderAndAssertNoOverflow(view, VisualFixture.WideWidth, VisualFixture.WideHeight);
                GearTabControl? gearControl = FindVisualChild<GearTabControl>(view);
                Assert.NotNull(gearControl);
                Border? banner = gearControl!.FindName("AutoCaptureBanner") as Border;
                Assert.NotNull(banner);
                Assert.Equal(Visibility.Collapsed, banner!.Visibility);
                Assert.Equal(0, banner.ActualHeight);

                // ON state: listening cue visible at both 1280x800 and 560x800.
                charVm.Gear.IsAutoCaptureEnabled = true;
                RenderAndAssertNoOverflow(view, VisualFixture.WideWidth, VisualFixture.WideHeight);
                Assert.Equal(Visibility.Visible, banner.Visibility);
                FrameworkElement? listeningCue = gearControl.FindName("ListeningCue") as FrameworkElement;
                Assert.NotNull(listeningCue);
                Assert.Equal(Visibility.Visible, listeningCue!.Visibility);
                List<string> onTexts = CollectVisibleText(gearControl);
                Assert.Contains("Listening for Ctrl+C", onTexts);
                Assert.Contains("Hover any equipped item in PoE2 and press Ctrl+C to update its slot", onTexts);
                Assert.DoesNotContain('\u2014', string.Join("\n", onTexts));

                RenderAndAssertNoOverflow(view, VisualFixture.CompactWidth, VisualFixture.CompactHeight);
                Assert.True(gearControl.IsCompactLayout);
                Assert.Equal(Visibility.Visible, banner.Visibility);

                // After auto-capture: confirmation, Undo button, and highlighted slot visible at both widths.
                clipboard.Text = NewWandText;
                Task<bool> updateTask = charVm.Gear.ProcessClipboardChangeAsync(sequenceNumber: 77);
                PumpUntilCompleted(staDispatcher, updateTask);
                Assert.True(updateTask.GetAwaiter().GetResult());
                RenderAndAssertNoOverflow(view, VisualFixture.WideWidth, VisualFixture.WideHeight);
                RenderAndAssertNoOverflow(view, VisualFixture.CompactWidth, VisualFixture.CompactHeight);

                Button? undoButton = gearControl.FindName("AutoCaptureUndoButton") as Button;
                Assert.NotNull(undoButton);
                Assert.Equal(Visibility.Visible, undoButton!.Visibility);
                Assert.Equal("Weapon", charVm.Gear.LastAutoUpdatedSlot);
                Assert.True(charVm.Gear.Slots.Single(s => s.Slot == "Weapon").IsRecentlyUpdated);
                List<string> updatedTexts = CollectVisibleText(gearControl);
                Assert.Contains("Updated Weapon: Phoenix Bane", updatedTexts);
                Assert.Contains("Undo", updatedTexts);
                Assert.DoesNotContain('\u2014', string.Join("\n", updatedTexts));
            }
            finally
            {
                view.DataContext = null;
            }
        });
    }

    private static AppConfig CreatePoe2Config(bool autoStageCopiedItems)
    {
        var config = new AppConfig
        {
            ActiveProfileKey = "poe2",
            Poe2 = new Poe2Config
            {
                Enabled = true,
                AutoStageCopiedItems = autoStageCopiedItems,
            },
        };
        config.Profiles["poe2"] = new GameProfile
        {
            Key = "poe2",
            DisplayName = "PoE2",
            PromptFile = "profiles/poe2.md",
            GearFile = "profiles/poe2_gear.md",
            MemorySchema = "poe2",
        };
        return config;
    }

    private static MemoryService CreateMemoryService(TempDir temp, out AppConfig config)
    {
        string profilesDir = Path.Combine(temp.Path, "profiles");
        Directory.CreateDirectory(profilesDir);
        string promptFile = Path.Combine(profilesDir, "poe2.md");
        string gearFile = Path.Combine(profilesDir, "poe2_gear.md");
        File.WriteAllText(promptFile, "# PoE2\n", new UTF8Encoding(false));

        config = new AppConfig
        {
            ActiveProfileKey = "poe2",
            Memory = new MemoryConfig
            {
                Enabled = true,
            },
            Poe2 = new Poe2Config
            {
                Enabled = true,
            },
        };
        config.Profiles["poe2"] = new GameProfile
        {
            Key = "poe2",
            DisplayName = "PoE2",
            PromptFile = promptFile,
            GearFile = gearFile,
            MemorySchema = "poe2",
        };
        return new MemoryService(config, acquireLock: false, workspaceRoot: temp.Path);
    }

    private static void PumpUntilCompleted(System.Windows.Threading.Dispatcher dispatcher, Task task, int timeoutMs = 5000)
    {
        var frame = new System.Windows.Threading.DispatcherFrame();
        var timer = new System.Windows.Threading.DispatcherTimer(
            TimeSpan.FromMilliseconds(timeoutMs),
            System.Windows.Threading.DispatcherPriority.Send,
            (_, _) => frame.Continue = false,
            dispatcher);
        task.ContinueWith(
            _ => dispatcher.BeginInvoke(() => frame.Continue = false),
            TaskScheduler.Default);
        timer.Start();
        try
        {
            System.Windows.Threading.Dispatcher.PushFrame(frame);
        }
        finally
        {
            timer.Stop();
        }

        Assert.True(task.IsCompleted, $"Task did not complete within {timeoutMs} ms.");
    }

    private static async Task WaitUntilAsync(Func<bool> predicate, int timeoutMs = 3000)
    {
        var sw = Stopwatch.StartNew();
        while (sw.ElapsedMilliseconds < timeoutMs)
        {
            if (predicate())
            {
                return;
            }

            await Task.Delay(15).ConfigureAwait(false);
        }

        Assert.True(predicate(), $"Condition did not become true within {timeoutMs} ms.");
    }

    private static async Task WaitUntilAsync(
        DedicatedThreadUiDispatcher dispatcher,
        Func<bool> predicate,
        int timeoutMs = 5000)
    {
        DateTime deadline = DateTime.UtcNow.AddMilliseconds(timeoutMs);
        while (!await dispatcher.InvokeAsync(predicate).ConfigureAwait(false))
        {
            if (DateTime.UtcNow >= deadline)
            {
                break;
            }

            await Task.Delay(15).ConfigureAwait(false);
        }

        Assert.True(
            await dispatcher.InvokeAsync(predicate).ConfigureAwait(false),
            $"Condition did not become true within {timeoutMs} ms.");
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
            () => gear.Slots.Any(slot => string.Equals(slot.Name, marker, StringComparison.Ordinal)));
        host.Bus.EmitGearUpdated(realSlots);
        await WaitUntilAsync(
            dispatcher,
            () => gear.Slots.Count == realSlots.Count
                && gear.Slots.All(slot => !string.Equals(slot.Name, marker, StringComparison.Ordinal)));
    }

    private static void RenderAndAssertNoOverflow(FrameworkElement view, int width, int height)
    {
        byte[] png = VisualFixture.RenderPng(view, width, height);
        Assert.True(png.Length > 8);
        view.UpdateLayout();
        Assert.InRange(view.ActualWidth, width - 0.5, width + 0.5);
        Assert.InRange(view.ActualHeight, height - 0.5, height + 0.5);

        foreach (ScrollViewer scrollViewer in FindVisualChildren<ScrollViewer>(view))
        {
            Assert.NotEqual(Visibility.Visible, scrollViewer.ComputedHorizontalScrollBarVisibility);
        }

        foreach (FrameworkElement element in FindVisualChildren<FrameworkElement>(view))
        {
            if (element is ScrollViewer || !IsEffectivelyVisible(element))
            {
                continue;
            }

            Assert.True(
                element.ActualWidth <= width + 1,
                $"{element.GetType().Name}#{element.Name} exceeded width {width}: {element.ActualWidth}");
        }
    }

    private static bool IsEffectivelyVisible(DependencyObject element)
    {
        DependencyObject? current = element;
        while (current is not null)
        {
            if (current is UIElement ui && ui.Visibility != Visibility.Visible)
            {
                return false;
            }

            current = VisualTreeHelper.GetParent(current);
        }

        return true;
    }

    private static List<string> CollectVisibleText(DependencyObject root)
    {
        var texts = new List<string>();
        foreach (FrameworkElement element in FindVisualChildren<FrameworkElement>(root))
        {
            if (!IsEffectivelyVisible(element))
            {
                continue;
            }

            if (element is TextBlock tb && !string.IsNullOrEmpty(tb.Text))
            {
                texts.Add(tb.Text);
            }
        }

        return texts;
    }

    private static T? FindVisualChild<T>(DependencyObject root)
        where T : DependencyObject => FindVisualChildren<T>(root).FirstOrDefault();

    private static IEnumerable<T> FindVisualChildren<T>(DependencyObject root)
        where T : DependencyObject
    {
        int count = VisualTreeHelper.GetChildrenCount(root);
        for (int index = 0; index < count; index++)
        {
            DependencyObject child = VisualTreeHelper.GetChild(root, index);
            if (child is T typed)
            {
                yield return typed;
            }

            foreach (T nested in FindVisualChildren<T>(child))
            {
                yield return nested;
            }
        }
    }

    private static void RunWithBindingTrace(Action action)
    {
        StaTestApplication.RunOnSta(() =>
        {
            PresentationTraceSources.Refresh();
            TraceSource dataBinding = PresentationTraceSources.DataBindingSource;
            SourceLevels previousLevel = dataBinding.Switch.Level;
            var listener = new BindingTraceListener();
            dataBinding.Listeners.Add(listener);
            dataBinding.Switch.Level = SourceLevels.Warning;
            try
            {
                action();
            }
            finally
            {
                dataBinding.Listeners.Remove(listener);
                dataBinding.Switch.Level = previousLevel;
            }

            Assert.True(
                listener.Messages.Count == 0,
                "WPF binding trace messages:\n" + string.Join("\n", listener.Messages));
        });
    }

    private sealed class BindingTraceListener : TraceListener
    {
        private readonly StringBuilder _buffer = new();

        public List<string> Messages { get; } = [];

        public override void Write(string? message)
        {
            if (!string.IsNullOrEmpty(message))
            {
                _buffer.Append(message);
            }
        }

        public override void WriteLine(string? message)
        {
            Write(message);
            string line = _buffer.ToString();
            _buffer.Clear();
            if (!string.IsNullOrWhiteSpace(line))
            {
                Messages.Add(line);
            }
        }

        public override void Fail(string? message)
        {
            if (!string.IsNullOrWhiteSpace(message))
            {
                Messages.Add(message);
            }
        }
    }

    private sealed class FakeWatcher : IClipboardWatcher
    {
        public event Action<uint>? ClipboardUpdated;

        public bool IsRunning { get; private set; }

        public int StartCalls { get; private set; }

        public int StopCalls { get; private set; }

        public void Start()
        {
            StartCalls++;
            IsRunning = true;
        }

        public void Stop()
        {
            StopCalls++;
            IsRunning = false;
        }

        public void Raise(uint sequenceNumber) => ClipboardUpdated?.Invoke(sequenceNumber);

        public void Dispose()
        {
            IsRunning = false;
            ClipboardUpdated = null;
        }
    }

    private sealed class NotifyingFakeClipboard : IClipboard, IClipboardWriteNotifier
    {
        public string? Text { get; set; }

        public event Action<ClipboardWriteRecord>? TextWritten;

        public string? ReadText(int maxChars = 12000) => Text;

        public void WriteText(string text)
        {
            Text = text;
            TextWritten?.Invoke(new ClipboardWriteRecord(0, text, 0));
        }

        public void EmitTextWritten(ClipboardWriteRecord record) => TextWritten?.Invoke(record);
    }

    private sealed class PlainFakeClipboard : IClipboard
    {
        public string? Text { get; set; }

        public string? ReadText(int maxChars = 12000) => Text;

        public void WriteText(string text) => Text = text;
    }

    private sealed class ManualTestClock : IClock
    {
        private double _mono = 100.0;

        public DateTimeOffset UtcNow { get; set; } = new(2026, 12, 21, 8, 0, 0, TimeSpan.Zero);

        public double MonotonicSeconds => _mono;

        public double UnixSeconds => UtcNow.ToUnixTimeMilliseconds() / 1000.0;

        public void Advance(double seconds)
        {
            _mono += seconds;
            UtcNow = UtcNow.AddSeconds(seconds);
        }
    }

    private sealed class TempDir : IDisposable
    {
        public TempDir()
        {
            Path = System.IO.Path.Combine(System.IO.Path.GetTempPath(), $"backseat-gear-auto-{Guid.NewGuid():N}");
            Directory.CreateDirectory(Path);
        }

        public string Path { get; }

        public void Dispose()
        {
            try
            {
                if (Directory.Exists(Path))
                {
                    Directory.Delete(Path, recursive: true);
                }
            }
            catch (IOException)
            {
            }
        }
    }
}
