using System.Text.Json.Nodes;
using System.Windows.Input;
using Backseat.App.Infrastructure;
using Backseat.App.Tests.Infrastructure;
using Backseat.App.ViewModels;
using Backseat.Core.Contracts;
using Xunit;

namespace Backseat.App.Tests.Ui;

public sealed class GearViewModelTests
{
    [Fact]
    public void UpdateSlots_exposes_groups_swap_slots_and_rarity_tinted_names()
    {
        using var harness = new GearHarness();
        GearViewModel vm = harness.Vm;
        vm.UpdateSlots(TestData.GearSlots());

        Assert.Equal(17, vm.Slots.Count);
        Assert.Equal(17, vm.TotalCount);
        Assert.Equal(2, vm.OccupiedCount);
        Assert.Equal("2 of 17 equipped", vm.GearMeta);
        Assert.True(vm.HasSlots);

        IReadOnlyList<GearGroupViewModel> groups = vm.Groups;
        Assert.Equal(["equipment", "flasks_charms"], groups.Select(group => group.Key).ToArray());
        Assert.Equal(["Equipment", "Flasks and charms"], groups.Select(group => group.Label).ToArray());
        Assert.Equal(12, groups[0].Count);
        Assert.Equal(5, groups[1].Count);
        Assert.Equal("2 of 12", groups[0].SummaryText);
        Assert.Equal("0 of 5", groups[1].SummaryText);

        GearSlotItemViewModel weaponSwap = vm.Slots.Single(slot => slot.Slot == "Weapon Swap");
        Assert.True(weaponSwap.Occupied);
        Assert.Equal("Brimstone Weaver", weaponSwap.DisplayName);
        Assert.Equal("Withered Wand", weaponSwap.BaseType);
        Assert.Equal("Wands", weaponSwap.ItemClass);
        Assert.Equal("Rare", weaponSwap.Rarity);
        Assert.True(weaponSwap.HasBaseType);
        Assert.True(weaponSwap.IsSwap);
        Assert.Equal("Slot: Weapon Swap, Brimstone Weaver", weaponSwap.AutomationName);
        Assert.False(weaponSwap.ShowGroupHeader);

        GearSlotItemViewModel weapon = vm.Slots.Single(slot => slot.Slot == "Weapon");
        Assert.False(weapon.Occupied);
        Assert.Equal("Empty", weapon.DisplayName);
        Assert.Equal("Slot: Weapon, Empty", weapon.AutomationName);
        Assert.False(weapon.IsSwap);
        Assert.True(weapon.ShowGroupHeader);
        

        GearSlotItemViewModel lifeFlask = vm.Slots.Single(slot => slot.Slot == "Life Flask");
        Assert.Equal("Flasks and charms", lifeFlask.GroupLabel);
        Assert.True(lifeFlask.ShowGroupHeader);
        Assert.Single(vm.Slots, slot => slot.Group == "flasks_charms" && slot.ShowGroupHeader);
    }

    [Fact]
    public void Selection_drives_onboarding_and_detail_with_split_name_and_base_type()
    {
        using var harness = new GearHarness();
        GearViewModel vm = harness.Vm;
        vm.UpdateSlots([]);

        Assert.Null(vm.SelectedSlot);
        Assert.True(vm.ShowOnboarding);
        Assert.False(vm.IsSelectedOccupied);
        Assert.Equal("No gear saved yet", vm.OnboardingHeading);
        Assert.Equal(
            "Save what you are wearing so Backseat can judge upgrades against it.",
            vm.OnboardingLead);
        Assert.False(vm.ShowSlotChip);
        Assert.False(vm.AskAboutItemCommand.CanExecute(null));
        Assert.False(vm.CopyRawCommand.CanExecute(null));
        Assert.False(vm.DeleteSlotCommand.CanExecute(null));

        vm.UpdateSlots(TestData.GearSlots());
        Assert.NotNull(vm.SelectedSlotItem);
        Assert.True(vm.SelectedSlotItem!.Occupied);
        Assert.True(vm.IsSelectedOccupied);
        Assert.False(vm.ShowOnboarding);

        var requested = new List<GearSlotItemViewModel>();
        vm.SlotSelectionRequested += requested.Add;
        Assert.True(vm.SelectSlot("Weapon Swap"));
        Assert.Single(requested);
        Assert.Equal("Weapon Swap", vm.SelectedSlot);
        Assert.Equal("Weapon Swap", vm.SelectedSlotItem!.Slot);
        Assert.False(vm.ShowOnboarding);
        Assert.True(vm.IsSelectedOccupied);
        Assert.Equal("Weapon Swap", vm.DetailSlotLabel);
        Assert.Equal("Brimstone Weaver", vm.DetailItemName);
        Assert.Equal("Rare", vm.DetailRarity);
        Assert.Equal("Withered Wand", vm.DetailSubtitle);
        Assert.Equal("Wands · Weapon Swap", vm.DetailMetaLine);
        Assert.True(vm.HasDetailMeta);
        Assert.Equal(["+2 to Level of all Chaos Spell Skills"], vm.DetailAffixes);
        Assert.True(vm.HasAffixes);
        Assert.False(vm.HasNoAffixes);
        Assert.Contains("Brimstone Weaver", vm.DetailRawText);
        Assert.True(vm.HasRawText);
        Assert.False(vm.IsRawExpanded);
        Assert.False(vm.ShowRawText);
        Assert.Equal("IconChevronRight", vm.RawChevronIcon);
        Assert.True(vm.AskAboutItemCommand.CanExecute(null));

        vm.ToggleRawCommand.Execute(null);
        Assert.True(vm.IsRawExpanded);
        Assert.True(vm.ShowRawText);
        Assert.Equal("IconChevronDown", vm.RawChevronIcon);

        Assert.True(vm.SelectSlot("Weapon", scrollIntoView: false));
        Assert.True(vm.ShowOnboarding);
        Assert.Equal("Nothing saved for Weapon yet", vm.OnboardingHeading);
        Assert.Equal(
            "Save what you are wearing in this slot so Backseat can judge upgrades against it.",
            vm.OnboardingLead);
        Assert.True(vm.ShowSlotChip);
        Assert.Equal("Weapon", vm.SlotChipText);

        Assert.False(vm.SelectSlot("Missing Slot"));
        Assert.Equal("Weapon", vm.SelectedSlot);
        Assert.False(vm.SelectSlot(""));
        Assert.False(vm.SelectSlot(null));

        IReadOnlyList<GearSlotInfo> unoccupiedSwap =
        [
            TestData.Slot("Weapon Swap", "equipment"),
        ];
        vm.UpdateSlots(unoccupiedSwap);
        Assert.Null(vm.SelectedSlot);
        Assert.True(vm.SelectSlot("Weapon Swap"));
        Assert.Equal("Nothing saved for Weapon Swap yet", vm.OnboardingHeading);
        Assert.Equal(
            "Save what you use on weapon set 2 so Backseat can compare swaps too.",
            vm.OnboardingLead);
    }

    [Fact]
    public void Detail_subtitle_falls_back_to_item_class_and_slot_and_meta_hides()
    {
        using var harness = new GearHarness();
        GearViewModel vm = harness.Vm;
        IReadOnlyList<GearSlotInfo> slots =
        [
            new GearSlotInfo
            {
                Slot = "Helm",
                Group = "equipment",
                Occupied = true,
                Name = "Crown",
                BaseType = "",
                ItemClass = "Helmets",
                Rarity = "Unique",
                RawText = "",
                SummaryLines = [],
            },
            new GearSlotInfo
            {
                Slot = "Offhand Swap",
                Group = "equipment",
                Occupied = false,
            },
        ];
        vm.UpdateSlots(slots);
        Assert.True(vm.SelectSlot("Helm"));
        Assert.Equal("Crown", vm.DetailItemName);
        Assert.Equal("Unique", vm.DetailRarity);
        Assert.Equal("Helmets · Helm", vm.DetailSubtitle);
        Assert.Equal("", vm.DetailMetaLine);
        Assert.False(vm.HasDetailMeta);
        Assert.False(vm.HasAffixes);
        Assert.True(vm.HasNoAffixes);
        Assert.False(vm.HasRawText);
        Assert.False(vm.ShowRawText);
    }

    [Fact]
    public void UpdateSlots_preserves_and_drops_selection_by_slot_name()
    {
        using var harness = new GearHarness();
        GearViewModel vm = harness.Vm;
        vm.UpdateSlots(TestData.GearSlots());
        Assert.True(vm.SelectSlot("Offhand Swap", scrollIntoView: false));

        vm.UpdateSlots(TestData.GearSlots());
        Assert.Equal("Offhand Swap", vm.SelectedSlot);
        Assert.Equal("Dread Chime", vm.DetailItemName);

        vm.UpdateSlots([TestData.Slot("Weapon", "equipment")]);
        Assert.Null(vm.SelectedSlot);
        Assert.Null(vm.SelectedDetail);
        Assert.True(vm.ShowOnboarding);
        Assert.Equal(1, vm.TotalCount);

        vm.UpdateSlots([]);
        Assert.Equal(17, vm.TotalCount);
        Assert.False(vm.HasSlots);
        Assert.Equal(0, vm.OccupiedCount);
    }

    [Fact]
    public async Task Ask_and_copy_actions_use_orchestrator_and_clipboard()
    {
        using var harness = new GearHarness();
        GearViewModel vm = harness.Vm;
        vm.UpdateSlots(TestData.GearSlots());
        Assert.True(vm.SelectSlot("Weapon Swap"));

        vm.AskAboutItemCommand.Execute(null);
        Assert.Single(harness.Orchestrator.StagedTexts);
        Assert.Contains("Brimstone Weaver", harness.Orchestrator.StagedTexts[0]);
        Assert.Equal(1, harness.NavigateLiveCount[0]);
        Assert.Equal("Staged Brimstone Weaver for your next question", harness.LastToastMessage);
        Assert.Equal(ToastKind.Success, harness.LastToastKind);

        harness.Orchestrator.StageError = new InvalidOperationException("busy");
        vm.AskAboutItemCommand.Execute(null);
        Assert.Equal("Could not stage this item", harness.LastToastMessage);
        Assert.Equal(ToastKind.Error, harness.LastToastKind);

        await ((AsyncRelayCommand)vm.CopyRawCommand).ExecuteAsync();
        Assert.Single(harness.Clipboard.Writes);
        Assert.Contains("Brimstone Weaver", harness.Clipboard.Writes[0]);
        Assert.Equal("Copied raw item text", harness.LastToastMessage);

        harness.Clipboard.WriteError = new InvalidOperationException("clipboard locked");
        await ((AsyncRelayCommand)vm.CopyRawCommand).ExecuteAsync();
        Assert.Equal("Could not copy item text", harness.LastToastMessage);
        Assert.Equal(ToastKind.Error, harness.LastToastKind);
    }

    [Fact]
    public async Task DeleteSlot_applies_gear_remove_and_toasts_fixed_messages()
    {
        using var harness = new GearHarness();
        GearViewModel vm = harness.Vm;
        vm.ProfileKey = "general";
        vm.UpdateSlots(TestData.GearSlots());
        Assert.True(vm.SelectSlot("Weapon Swap"));
        harness.Memory.SetNextApplySummary("");

        await ((AsyncRelayCommand)vm.DeleteSlotCommand).ExecuteAsync();
        AppliedCall call = harness.Memory.Applied[^1];
        Assert.Equal("general", call.ProfileKey);
        Assert.Equal(MemoryOrigin.Ui, call.Origin);
        Assert.Equal("gear.remove", call.Request.Ops[0]["op"]!.GetValue<string>());
        Assert.Equal("Weapon Swap", call.Request.Ops[0]["slot"]!.GetValue<string>());
        Assert.Equal("Removed Weapon Swap from Gear Locker", harness.LastToastMessage);
        Assert.Equal(ToastKind.Success, harness.LastToastKind);
        Assert.Equal(1, harness.MutationCount[0]);

        harness.Memory.ApplyError = new MemoryOpError(MemoryErrorCodes.HistoryConflict, "conflict");
        await ((AsyncRelayCommand)vm.DeleteSlotCommand).ExecuteAsync();
        Assert.Equal("Could not remove this item", harness.LastToastMessage);
        Assert.Equal(ToastKind.Error, harness.LastToastKind);

        using var noMemory = new GearHarness(nullMemory: true);
        IReadOnlyList<GearSlotInfo> slots = TestData.GearSlots();
        noMemory.Vm.UpdateSlots(slots);
        Assert.True(noMemory.Vm.SelectSlot("Weapon Swap"));
        noMemory.Orchestrator.GearSlots = slots
            .Where(slot => slot.Slot != "Weapon Swap")
            .ToList();
        await ((AsyncRelayCommand)noMemory.Vm.DeleteSlotCommand).ExecuteAsync();
        Assert.Equal(["Weapon Swap"], noMemory.Orchestrator.RemovedGearSlots);
        Assert.Equal("Removed Weapon Swap from Gear Locker", noMemory.LastToastMessage);
        Assert.Equal(ToastKind.Success, noMemory.LastToastKind);
        Assert.Equal(1, noMemory.MutationCount[0]);
        Assert.False(noMemory.Vm.HasSlot("Weapon Swap"));

        noMemory.Orchestrator.RemoveGearSlotResult = false;
        noMemory.Orchestrator.GearSlots = slots;
        noMemory.Vm.UpdateSlots(slots);
        Assert.True(noMemory.Vm.SelectSlot("Weapon Swap"));
        await ((AsyncRelayCommand)noMemory.Vm.DeleteSlotCommand).ExecuteAsync();
        Assert.Equal("Could not remove this item", noMemory.LastToastMessage);
        Assert.Equal(ToastKind.Error, noMemory.LastToastKind);
    }

    [Fact]
    public async Task SaveFromClipboard_applies_gear_set_with_selected_slot_optional()
    {
        using var harness = new GearHarness();
        GearViewModel vm = harness.Vm;
        vm.UpdateSlots([]);
        harness.Clipboard.Text = "Item Class: Wands\nRarity: Rare\nBrimstone Weaver\nWithered Wand";
        harness.Memory.SetNextApplySummary("");

        await ((AsyncRelayCommand)vm.SaveFromClipboardCommand).ExecuteAsync();
        JsonObject unselected = harness.Memory.Applied[^1].Request.Ops[0];
        Assert.Equal("gear.set", unselected["op"]!.GetValue<string>());
        Assert.Equal(harness.Clipboard.Text, unselected["item_text"]!.GetValue<string>());
        Assert.False(unselected.ContainsKey("slot"));
        Assert.Equal("Saved item to Gear Locker", harness.LastToastMessage);
        Assert.Equal(ToastKind.Success, harness.LastToastKind);

        vm.UpdateSlots(TestData.GearSlots());
        Assert.True(vm.SelectSlot("Weapon Swap"));
        await ((AsyncRelayCommand)vm.SaveFromClipboardCommand).ExecuteAsync();
        JsonObject selected = harness.Memory.Applied[^1].Request.Ops[0];
        Assert.Equal("Weapon Swap", selected["slot"]!.GetValue<string>());
        Assert.Equal("Saved item to Weapon Swap", harness.LastToastMessage);

        harness.Clipboard.Text = "   ";
        int appliedBefore = harness.Memory.Applied.Count;
        await ((AsyncRelayCommand)vm.SaveFromClipboardCommand).ExecuteAsync();
        Assert.Equal(appliedBefore, harness.Memory.Applied.Count);
        Assert.Equal("Clipboard is empty", harness.LastToastMessage);
        Assert.Equal(ToastKind.Error, harness.LastToastKind);

        harness.Clipboard.ReadError = new InvalidOperationException("locked");
        await ((AsyncRelayCommand)vm.SaveFromClipboardCommand).ExecuteAsync();
        Assert.Equal("Could not read the clipboard", harness.LastToastMessage);

        harness.Clipboard.ReadError = null;
        harness.Clipboard.Text = "Item Class: Wands";
        harness.Memory.ApplyError = new MemoryOpError(MemoryErrorCodes.ValidationError, "not equippable");
        await ((AsyncRelayCommand)vm.SaveFromClipboardCommand).ExecuteAsync();
        Assert.Equal("Could not save this item: not equippable", harness.LastToastMessage);

        using var noMemory = new GearHarness(nullMemory: true);
        noMemory.Orchestrator.GearSlots = TestData.GearSlots();
        await ((AsyncRelayCommand)noMemory.Vm.SaveFromClipboardCommand).ExecuteAsync();
        Assert.Equal(1, noMemory.Orchestrator.SaveGearCalls);
        Assert.Equal("Saved item to Weapon Swap", noMemory.LastToastMessage);
        Assert.Equal(ToastKind.Success, noMemory.LastToastKind);
        Assert.Equal(1, noMemory.MutationCount[0]);

        noMemory.Orchestrator.SaveGearResult = new GearSaveResult
        {
            Saved = false,
            Error = "Clipboard is not a Path of Exile 2 item",
        };
        await ((AsyncRelayCommand)noMemory.Vm.SaveFromClipboardCommand).ExecuteAsync();
        Assert.Equal("Could not save this item: Clipboard is not a Path of Exile 2 item", noMemory.LastToastMessage);
        Assert.Equal(ToastKind.Error, noMemory.LastToastKind);
        Assert.Empty(noMemory.Memory.Applied);
    }

    [Fact]
    public void UpdateSlots_preserves_transient_state_and_instances_when_identical()
    {
        using var harness = new GearHarness();
        GearViewModel vm = harness.Vm;
        vm.UpdateSlots(TestData.GearSlots());
        Assert.True(vm.SelectSlot("Weapon Swap", scrollIntoView: false));
        vm.ToggleRawCommand.Execute(null);
        vm.ClearAllCommand.Execute(null);
        Assert.True(vm.IsRawExpanded);
        Assert.True(vm.IsConfirmingClearAll);

        GearSlotItemViewModel[] before = vm.Slots.ToArray();
        int collectionChanges = 0;
        vm.Slots.CollectionChanged += (_, _) => collectionChanges++;

        vm.UpdateSlots(TestData.GearSlots());

        Assert.True(vm.IsRawExpanded);
        Assert.True(vm.IsConfirmingClearAll);
        Assert.Equal("Weapon Swap", vm.SelectedSlot);
        Assert.Equal(before.Length, vm.Slots.Count);
        for (int index = 0; index < before.Length; index++)
        {
            Assert.Same(before[index], vm.Slots[index]);
        }

        Assert.Equal(0, collectionChanges);
    }

    [Fact]
    public void UpdateSlots_preserves_raw_expansion_when_selected_slot_raw_text_is_unchanged()
    {
        using var harness = new GearHarness();
        GearViewModel vm = harness.Vm;
        IReadOnlyList<GearSlotInfo> slots = TestData.GearSlots();
        vm.UpdateSlots(slots);
        Assert.True(vm.SelectSlot("Weapon Swap", scrollIntoView: false));
        vm.ToggleRawCommand.Execute(null);
        Assert.True(vm.IsRawExpanded);

        IReadOnlyList<GearSlotInfo> changedOther = slots
            .Select(slot => slot.Slot == "Weapon"
                ? slot with
                {
                    Occupied = true,
                    Name = "New Wand",
                    BaseType = "Wand",
                    ItemClass = "Wands",
                    Rarity = "Rare",
                    RawText = "New Wand",
                }
                : slot)
            .ToList();
        vm.UpdateSlots(changedOther);
        Assert.Equal("Weapon Swap", vm.SelectedSlot);
        Assert.True(vm.IsRawExpanded);

        IReadOnlyList<GearSlotInfo> changedSelected = changedOther
            .Select(slot => slot.Slot == "Weapon Swap"
                ? slot with { RawText = slot.RawText + "\nUpdated line" }
                : slot)
            .ToList();
        vm.UpdateSlots(changedSelected);
        Assert.Equal("Weapon Swap", vm.SelectedSlot);
        Assert.False(vm.IsRawExpanded);
    }

    [Fact]
    public async Task Clipboard_reads_and_writes_run_off_the_ui_thread()
    {
        using var dispatcher = new DedicatedThreadUiDispatcher();
        using var toasts = new ToastService(dispatcher, timerFactory: (_, _) => new NoopDisposable());
        var orchestrator = new FakeOrchestrator();
        var memory = new FakeMemoryService();
        var clipboard = new FakeClipboard { Text = "Item Class: Wands" };
        var vm = new GearViewModel(dispatcher, toasts, orchestrator, memory, clipboard);
        vm.UpdateSlots(TestData.GearSlots());

        await dispatcher.InvokeAsync(() =>
        {
            Assert.True(vm.SelectSlot("Weapon Swap", scrollIntoView: false));
            return vm.CopyRawAsync();
        }).WaitAsync(TimeSpan.FromSeconds(5));
        Assert.NotNull(clipboard.LastWriteThreadId);
        Assert.NotEqual(dispatcher.ThreadId, clipboard.LastWriteThreadId);

        await dispatcher.InvokeAsync(() => vm.SaveFromClipboardAsync()).WaitAsync(TimeSpan.FromSeconds(5));
        Assert.NotNull(clipboard.LastReadThreadId);
        Assert.NotEqual(dispatcher.ThreadId, clipboard.LastReadThreadId);
        vm.Dispose();
    }

    [Fact]
    public void ClearAll_requires_confirmation_then_removes_every_occupied_slot()
    {
        using var harness = new GearHarness();
        GearViewModel vm = harness.Vm;
        vm.UpdateSlots(TestData.GearSlots());
        harness.Memory.SetNextApplySummary("");

        Assert.True(vm.CanClearAll);
        Assert.True(vm.ShowClearAllButton);
        Assert.False(vm.ShowClearConfirm);

        vm.ClearAllCommand.Execute(null);
        Assert.True(vm.IsConfirmingClearAll);
        Assert.False(vm.ShowClearAllButton);
        Assert.True(vm.ShowClearConfirm);
        Assert.Empty(harness.Memory.Applied);

        vm.CancelClearAllCommand.Execute(null);
        Assert.False(vm.IsConfirmingClearAll);
        Assert.Empty(harness.Memory.Applied);

        vm.ClearAllCommand.Execute(null);
        vm.ConfirmClearAllCommand.Execute(null);
        AppliedCall call = harness.Memory.Applied[^1];
        Assert.Equal(2, call.Request.Ops.Count);
        Assert.True(call.Request.Confirm);
        Assert.Equal(["Weapon Swap", "Offhand Swap"], call.Request.Ops
            .Select(op => op["slot"]!.GetValue<string>())
            .ToArray());
        Assert.All(call.Request.Ops, op => Assert.Equal("gear.remove", op["op"]!.GetValue<string>()));
        Assert.Equal("Cleared all saved gear", harness.LastToastMessage);
        Assert.Equal(ToastKind.Success, harness.LastToastKind);
        Assert.False(vm.IsConfirmingClearAll);
        Assert.Equal(1, harness.MutationCount[0]);

        vm.UpdateSlots([]);
        Assert.False(vm.CanClearAll);
        Assert.False(vm.ClearAllCommand.CanExecute(null));
    }

    [Fact]
    public async Task Dispose_after_command_bindings_does_not_raise_cross_thread_notifications()
    {
        var dispatcher = new OffThreadDispatcher();
        using var toasts = new ToastService(dispatcher, timerFactory: (_, _) => new NoopDisposable());
        var vm = new GearViewModel(
            dispatcher,
            toasts,
            new FakeOrchestrator(),
            new FakeMemoryService(),
            new FakeClipboard());
        int violations = 0;
        foreach (ICommand command in new[]
                 {
                     vm.AskAboutItemCommand,
                     vm.CopyRawCommand,
                     vm.DeleteSlotCommand,
                     vm.SaveFromClipboardCommand,
                     vm.ClearAllCommand,
                     vm.ConfirmClearAllCommand,
                     vm.CancelClearAllCommand,
                     vm.ToggleRawCommand,
                 })
        {
            command.CanExecuteChanged += (_, _) =>
            {
                if (!dispatcher.CheckAccess())
                {
                    Interlocked.Increment(ref violations);
                    throw new InvalidOperationException(
                        "The calling thread cannot access this object because a different thread owns it.");
                }
            };
        }

        await Task.Run(vm.Dispose);

        Assert.Equal(0, violations);
    }

    private sealed class OffThreadDispatcher : IUiDispatcher
    {
        public bool CheckAccess() => false;

        public void BeginInvoke(Action action) => throw new NotSupportedException();

        public Task InvokeAsync(Action action) => throw new NotSupportedException();

        public Task InvokeAsync(Func<Task> action) => throw new NotSupportedException();

        public Task<T> InvokeAsync<T>(Func<T> action) => throw new NotSupportedException();

        public Task<T> InvokeAsync<T>(Func<Task<T>> action) => throw new NotSupportedException();
    }

    private sealed class GearHarness : IDisposable
    {
        public GearHarness(bool nullMemory = false)
        {
            var dispatcher = new ImmediateUiDispatcher();
            Toasts = new ToastService(dispatcher, timerFactory: (_, _) => new NoopDisposable());
            Memory = new FakeMemoryService();
            Orchestrator = new FakeOrchestrator();
            Clipboard = new FakeClipboard();
            NavigateLiveCount = [0];
            MutationCount = [0];
            Vm = new GearViewModel(
                dispatcher,
                Toasts,
                Orchestrator,
                nullMemory ? null : Memory,
                Clipboard,
                () => NavigateLiveCount[0]++,
                () => MutationCount[0]++);
        }

        public ToastService Toasts { get; }

        public FakeMemoryService Memory { get; }

        public FakeOrchestrator Orchestrator { get; }

        public FakeClipboard Clipboard { get; }

        public List<int> NavigateLiveCount { get; }

        public List<int> MutationCount { get; }

        public GearViewModel Vm { get; }

        public string LastToastMessage => Toasts.Toasts.LastOrDefault()?.Message ?? "";

        public ToastKind LastToastKind => Toasts.Toasts.LastOrDefault()?.Kind ?? ToastKind.Info;

        public void Dispose()
        {
            Vm.Dispose();
            Toasts.Dispose();
        }
    }
}
