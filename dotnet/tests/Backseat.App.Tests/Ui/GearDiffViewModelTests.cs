
using Backseat.App.Infrastructure;
using Backseat.App.ViewModels;
using Backseat.Core.Contracts;
using Backseat.Core.Poe2;
using Xunit;

namespace Backseat.App.Tests.Ui;

internal sealed class GearDiffTestOrchestrator : IOrchestrator
{
    public CopilotOrchestratorSnapshot Snapshot { get; } = new();

    public List<string> SavedTexts { get; } = [];

    public GearSaveResult SaveResult { get; set; } = new()
    {
        Saved = true,
        Slot = "Helm",
        ItemName = "Brimstone Crown",
    };

    public Func<string, CancellationToken, Task<GearSaveResult>>? OnSaveFromText { get; set; }

    public int SaveFromClipboardCalls { get; private set; }

    public Task StartAsync(CancellationToken ct) => Task.CompletedTask;

    public Task HandlePttAsync(PttEvent evt) => Task.CompletedTask;

    public Task HandleActionAsync(ActionEvent evt) => Task.CompletedTask;

    public int StageClipboardText(string text) => 0;

    public bool RemoveStagedItem(string itemId) => false;

    public void ClearStaging()
    {
    }

    public StagingState GetStagingState() => new();

    public IReadOnlyList<GearSlotInfo> GetGearSlots() => [];

    public Task<GearSaveResult> SaveGearFromClipboardAsync(CancellationToken ct = default)
    {
        SaveFromClipboardCalls++;
        return Task.FromResult(SaveResult);
    }

    public Task<GearSaveResult> SaveGearFromTextAsync(string itemText, CancellationToken ct = default)
    {
        SavedTexts.Add(itemText);
        return OnSaveFromText is not null
            ? OnSaveFromText(itemText, ct)
            : Task.FromResult(SaveResult);
    }

    public Task<string> RequestCompactionAsync(CompactionReason reason, string when = "now") =>
        Task.FromResult("started");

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

internal sealed class GearDiffTestCalculator : IGearDiffCalculator
{
    public GearComparisonResult? Result { get; set; }

    public Func<ParsedPoe2Item?, IReadOnlyList<GearSlotInfo>?, GearComparisonResult?>? OnCompare { get; set; }

    public List<(ParsedPoe2Item? Candidate, IReadOnlyList<GearSlotInfo>? Slots)> Calls { get; } = [];

    public GearComparisonResult? Compare(ParsedPoe2Item? candidate, IReadOnlyList<GearSlotInfo>? equippedSlots)
    {
        Calls.Add((candidate, equippedSlots));
        return OnCompare is not null ? OnCompare(candidate, equippedSlots) : Result;
    }
}

public sealed class GearDiffViewModelTests
{
    internal const string HelmItemText =
        "Item Class: Helmets\nRarity: Rare\nBrimstone Crown\nVaal Mask\n--------\n+80 to maximum Life";

    private static GearComparisonResult SampleResult(
        string slot = "Helm",
        string candidateName = "Brimstone Crown",
        string candidateRarity = "rare",
        string? equippedName = "Gale Crown",
        string? equippedRarity = "rare") => new()
    {
        Slot = slot,
        CandidateName = candidateName,
        CandidateBaseType = "Vaal Mask",
        CandidateRarity = candidateRarity,
        EquippedName = equippedName,
        EquippedRarity = equippedRarity,
        EquippedSlot = equippedName is null ? string.Empty : slot,
        EquippedBaseType = equippedName is null ? null : "Expert Hood",
        StatDeltas =
        [
            new GearStatDelta
            {
                Label = "Life",
                EquippedValue = 60,
                CandidateValue = 80,
                EquippedText = "60",
                CandidateText = "80",
                DeltaText = "+20",
                Direction = GearDiffDirection.Up,
            },
            new GearStatDelta
            {
                Label = "Fire Resistance",
                EquippedValue = 30,
                CandidateValue = 10,
                EquippedText = "30%",
                CandidateText = "10%",
                DeltaText = "-20%",
                Direction = GearDiffDirection.Down,
            },
            new GearStatDelta
            {
                Label = "Cold Resistance",
                EquippedValue = 10,
                CandidateValue = 10,
                EquippedText = "10%",
                CandidateText = "10%",
                DeltaText = "0%",
                Direction = GearDiffDirection.Neutral,
            },
        ],
        AddedMods = ["+80 to maximum Life", "+30% to Fire Resistance"],
        RemovedMods = ["+10% to Cold Resistance"],
    };

    private static StagingState StagingWith(params StagedItemInfo[] clips) => new()
    {
        TtlSeconds = 90,
        Clips = clips,
    };

    private static StagedItemInfo Clip(string id, string itemText, string kind = "clipboard") => new()
    {
        Id = id,
        Kind = kind,
        Label = "Brimstone Crown",
        Detail = "Rare Helm",
        TtlRemainingS = 60,
        ItemText = itemText,
    };

    private static (GearDiffViewModel Vm, GearDiffTestOrchestrator Orchestrator, GearDiffTestCalculator Calculator, ToastService Toasts) CreateHarness(
        bool withCalculator = true)
    {
        var dispatcher = new ImmediateUiDispatcher();
        var toasts = new ToastService(dispatcher, timerFactory: (_, _) => new NoopDisposable());
        var orchestrator = new GearDiffTestOrchestrator();
        var calculator = new GearDiffTestCalculator { Result = SampleResult() };
        var vm = new GearDiffViewModel(orchestrator, toasts, withCalculator ? calculator : null);
        return (vm, orchestrator, calculator, toasts);
    }

    [Fact]
    public void Update_without_usable_staged_item_hides_card_and_collections()
    {
        (GearDiffViewModel vm, _, GearDiffTestCalculator calculator, _) = CreateHarness();

        vm.Update(null, null);
        AssertHidden(vm);
        Assert.Empty(calculator.Calls);

        vm.Update(StagingWith(Clip("img", HelmItemText, kind: "image")), []);
        AssertHidden(vm);

        vm.Update(StagingWith(Clip("empty", string.Empty)), []);
        AssertHidden(vm);

        vm.Update(StagingWith(Clip("invalid", "hello world")), []);
        AssertHidden(vm);
        Assert.Empty(calculator.Calls);

        vm.Update(StagingWith(Clip("valid", HelmItemText)), []);
        Assert.True(vm.IsVisible);
        Assert.Single(calculator.Calls);

        calculator.Result = null;
        vm.Update(StagingWith(Clip("valid", HelmItemText)), []);
        AssertHidden(vm);

        (GearDiffViewModel noCalculator, _, _, _) = CreateHarness(withCalculator: false);
        noCalculator.Update(StagingWith(Clip("valid", HelmItemText)), []);
        AssertHidden(noCalculator);
    }

    [Fact]
    public void Update_maps_comparison_deltas_mods_and_header()
    {
        (GearDiffViewModel vm, _, _, _) = CreateHarness();
        vm.Update(StagingWith(Clip("clip1", HelmItemText)), []);

        Assert.True(vm.HasComparison);
        Assert.True(vm.IsVisible);
        Assert.Equal("Brimstone Crown", vm.CandidateName);
        Assert.Equal("rare", vm.CandidateRarity);
        Assert.Equal("Gale Crown", vm.EquippedTitle);
        Assert.Equal("rare", vm.EquippedRarity);
        Assert.Equal("Helm", vm.SlotLabel);
        Assert.Equal("Brimstone Crown vs Gale Crown", vm.HeaderText);
        Assert.Equal("Compare", vm.CompareButtonText);
        Assert.False(vm.IsExpanded);
        Assert.False(vm.ShowExpanded);

        Assert.Equal(3, vm.Deltas.Count);
        Assert.Equal("Life", vm.Deltas[0].Label);
        Assert.Equal("60 -> 80", vm.Deltas[0].DetailText);
        Assert.Equal("+20", vm.Deltas[0].DeltaText);
        Assert.Equal(GearDiffDirection.Up, vm.Deltas[0].Direction);
        Assert.Equal(GearDiffDirection.Down, vm.Deltas[1].Direction);
        Assert.Equal(GearDiffDirection.Neutral, vm.Deltas[2].Direction);
        Assert.Equal(["+80 to maximum Life", "+30% to Fire Resistance"], vm.AddedMods);
        Assert.Equal(["+10% to Cold Resistance"], vm.RemovedMods);
        Assert.True(vm.HasDeltas);
        Assert.True(vm.HasAddedMods);
        Assert.True(vm.HasRemovedMods);
        Assert.True(vm.ToggleCompareCommand.CanExecute(null));
        Assert.True(vm.DismissCommand.CanExecute(null));
        Assert.True(vm.SaveToGearCommand.CanExecute(null));
        Assert.Equal(vm.Deltas, vm.InlineDeltas);
        Assert.Equal(0, vm.HiddenDeltaCount);
        Assert.False(vm.ShowCompactOverflow);
        Assert.True(vm.ShowAddedMods);
        Assert.True(vm.ShowRemovedMods);
    }

    [Fact]
    public void Compact_mode_caps_inline_deltas_to_three_and_hides_raw_mods()
    {
        (GearDiffViewModel vm, _, GearDiffTestCalculator calculator, _) = CreateHarness();
        GearComparisonResult result = SampleResult() with
        {
            StatDeltas =
            [
                .. SampleResult().StatDeltas,
                new GearStatDelta
                {
                    Label = "Lightning Resistance",
                    EquippedText = "20%",
                    CandidateText = "40%",
                    DeltaText = "+20%",
                    Direction = GearDiffDirection.Up,
                },
                new GearStatDelta
                {
                    Label = "Spirit",
                    EquippedText = "10",
                    CandidateText = "30",
                    DeltaText = "+20",
                    Direction = GearDiffDirection.Up,
                },
            ],
        };
        calculator.Result = result;
        vm.Update(StagingWith(Clip("clip1", HelmItemText)), []);

        Assert.Equal(5, vm.Deltas.Count);
        Assert.Equal(5, vm.InlineDeltas.Count);
        Assert.Equal(2, vm.HiddenDeltaCount);
        Assert.False(vm.ShowCompactOverflow);
        Assert.Equal("+2 more in Character", vm.CompactOverflowText);
        Assert.True(vm.ShowAddedMods);
        Assert.True(vm.ShowRemovedMods);

        var changed = new List<string>();
        vm.PropertyChanged += (_, args) =>
        {
            if (args.PropertyName is not null)
            {
                changed.Add(args.PropertyName);
            }
        };
        vm.IsCompact = true;

        Assert.Equal(3, vm.InlineDeltas.Count);
        Assert.Equal(["Life", "Fire Resistance", "Cold Resistance"], vm.InlineDeltas.Select(row => row.Label));
        Assert.Equal(2, vm.HiddenDeltaCount);
        Assert.True(vm.ShowCompactOverflow);
        Assert.Equal("+2 more in Character", vm.CompactOverflowText);
        Assert.False(vm.ShowAddedMods);
        Assert.False(vm.ShowRemovedMods);
        Assert.Contains(nameof(GearDiffViewModel.IsCompact), changed);
        Assert.Contains(nameof(GearDiffViewModel.InlineDeltas), changed);
        Assert.Contains(nameof(GearDiffViewModel.HiddenDeltaCount), changed);
        Assert.Contains(nameof(GearDiffViewModel.ShowCompactOverflow), changed);
        Assert.Contains(nameof(GearDiffViewModel.ShowAddedMods), changed);
        Assert.Contains(nameof(GearDiffViewModel.ShowRemovedMods), changed);

        vm.IsCompact = false;
        Assert.Equal(5, vm.InlineDeltas.Count);
        Assert.False(vm.ShowCompactOverflow);
        Assert.True(vm.ShowAddedMods);
        Assert.True(vm.ShowRemovedMods);
    }

    [Fact]
    public void Update_empty_slot_shows_empty_slot_title()
    {
        (GearDiffViewModel vm, _, GearDiffTestCalculator calculator, _) = CreateHarness();
        calculator.Result = SampleResult(equippedName: null, equippedRarity: null);

        vm.Update(StagingWith(Clip("clip1", HelmItemText)), [new GearSlotInfo { Slot = "Helm", Occupied = false }]);

        Assert.True(vm.IsVisible);
        Assert.Equal("Empty slot", vm.EquippedTitle);
        Assert.Equal(string.Empty, vm.EquippedRarity);
        Assert.Equal("Brimstone Crown vs Empty slot", vm.HeaderText);
        Assert.Equal("Helm", vm.SlotLabel);
    }

    [Fact]
    public void Toggle_compare_flips_state_and_escape_only_collapses_expanded_card()
    {
        (GearDiffViewModel vm, _, _, _) = CreateHarness();
        Assert.False(vm.ToggleCompareCommand.CanExecute(null));
        Assert.False(vm.DismissCommand.CanExecute(null));
        Assert.False(vm.SaveToGearCommand.CanExecute(null));
        Assert.False(vm.HandleEscape());

        vm.Update(StagingWith(Clip("clip1", HelmItemText)), []);

        Assert.False(vm.HandleEscape());
        vm.ToggleCompareCommand.Execute(null);
        Assert.True(vm.IsExpanded);
        Assert.True(vm.ShowExpanded);
        Assert.Equal("Hide", vm.CompareButtonText);

        Assert.True(vm.HandleEscape());
        Assert.False(vm.IsExpanded);
        Assert.False(vm.ShowExpanded);
        Assert.Equal("Compare", vm.CompareButtonText);
        Assert.True(vm.IsVisible);
        Assert.True(vm.HasComparison);

        vm.ToggleCompareCommand.Execute(null);
        Assert.True(vm.IsExpanded);
        vm.ToggleCompareCommand.Execute(null);
        Assert.False(vm.IsExpanded);
        Assert.Equal("Compare", vm.CompareButtonText);
    }

    [Fact]
    public void Dismiss_hides_candidate_until_candidate_id_changes_or_staging_clears()
    {
        (GearDiffViewModel vm, _, GearDiffTestCalculator calculator, _) = CreateHarness();
        StagingState first = StagingWith(Clip("clip1", HelmItemText));
        vm.Update(first, []);
        vm.ToggleCompareCommand.Execute(null);
        Assert.True(vm.IsExpanded);

        vm.DismissCommand.Execute(null);
        AssertHidden(vm);
        Assert.False(vm.DismissCommand.CanExecute(null));

        vm.Update(first, []);
        AssertHidden(vm);

        calculator.Result = SampleResult(candidateName: "Second Crown");
        StagingState second = StagingWith(Clip("clip2", HelmItemText));
        vm.Update(second, []);
        Assert.True(vm.IsVisible);
        Assert.Equal("Second Crown", vm.CandidateName);
        Assert.False(vm.IsExpanded);

        vm.ToggleCompareCommand.Execute(null);
        Assert.True(vm.IsExpanded);
        calculator.Result = SampleResult(candidateName: "Third Crown");
        StagingState third = StagingWith(Clip("clip3", HelmItemText));
        vm.Update(third, []);
        Assert.True(vm.IsVisible);
        Assert.Equal("Third Crown", vm.CandidateName);
        Assert.False(vm.IsExpanded);

        vm.DismissCommand.Execute(null);
        AssertHidden(vm);
        vm.Update(new StagingState(), []);
        AssertHidden(vm);
        vm.Update(third, []);
        Assert.True(vm.IsVisible);
        Assert.False(vm.IsExpanded);
    }

    [Fact]
    public void Gear_slots_update_recomputes_comparison_and_skips_repeated_identical_results()
    {
        (GearDiffViewModel vm, _, GearDiffTestCalculator calculator, _) = CreateHarness();
        GearComparisonResult current = SampleResult();
        calculator.OnCompare = (_, slots) =>
        {
            GearSlotInfo? helm = slots?.FirstOrDefault(slot => slot.Slot == "Helm" && slot.Occupied);
            return SampleResult(equippedName: helm?.Name ?? "Empty slot");
        };
        StagingState staging = StagingWith(Clip("clip1", HelmItemText));
        vm.Update(staging, [new GearSlotInfo { Slot = "Helm", Occupied = true, Name = "First Helm" }]);
        Assert.Equal("First Helm", vm.EquippedTitle);

        vm.Update(staging, [new GearSlotInfo { Slot = "Helm", Occupied = true, Name = "Second Helm" }]);
        Assert.Equal("Second Helm", vm.EquippedTitle);
        Assert.Equal("Brimstone Crown vs Second Helm", vm.HeaderText);

        var changes = new List<string>();
        vm.PropertyChanged += (_, args) =>
        {
            if (args.PropertyName is not null)
            {
                changes.Add(args.PropertyName);
            }
        };
        calculator.OnCompare = null;
        calculator.Result = current;
        vm.Update(staging, []);
        changes.Clear();
        vm.Update(staging, []);
        Assert.DoesNotContain(nameof(GearDiffViewModel.Comparison), changes);
        Assert.DoesNotContain(nameof(GearDiffViewModel.IsVisible), changes);
        Assert.DoesNotContain(nameof(GearDiffViewModel.Deltas), changes);
    }

    [Fact]
    public async Task Save_success_saves_exact_staged_text_shows_toast_and_dismisses()
    {
        (GearDiffViewModel vm, GearDiffTestOrchestrator orchestrator, _, ToastService toasts) = CreateHarness();
        var gate = new TaskCompletionSource<GearSaveResult>(TaskCreationOptions.RunContinuationsAsynchronously);
        string? savedArg = null;
        orchestrator.OnSaveFromText = (text, _) =>
        {
            savedArg = text;
            return gate.Task;
        };
        string stagedText = "  " + HelmItemText + "\n";
        vm.Update(StagingWith(Clip("clip1", stagedText)), []);

        vm.SaveToGearCommand.Execute(null);
        Assert.True(vm.IsSaving);
        Assert.False(vm.SaveToGearCommand.CanExecute(null));

        gate.SetResult(new GearSaveResult { Saved = true, Slot = "Helm", ItemName = "Brimstone Crown" });
        await vm.CurrentSaveTask;

        Assert.Equal(stagedText, savedArg);
        Assert.Equal([stagedText], orchestrator.SavedTexts);
        Assert.Equal(0, orchestrator.SaveFromClipboardCalls);
        ToastItem toast = Assert.Single(toasts.Toasts);
        Assert.Equal("Saved item to Helm", toast.Message);
        Assert.Equal(ToastKind.Success, toast.Kind);
        Assert.False(vm.IsSaving);
        Assert.False(vm.IsVisible);
        Assert.False(vm.HasComparison);
        Assert.False(vm.SaveToGearCommand.CanExecute(null));
    }

    [Fact]
    public async Task Save_success_keeps_newer_candidate_staged_while_save_was_in_flight()
    {
        (GearDiffViewModel vm, GearDiffTestOrchestrator orchestrator, GearDiffTestCalculator calculator, ToastService toasts) = CreateHarness();
        var gate = new TaskCompletionSource<GearSaveResult>(TaskCreationOptions.RunContinuationsAsynchronously);
        orchestrator.OnSaveFromText = (_, _) => gate.Task;
        vm.Update(StagingWith(Clip("clip1", HelmItemText)), []);

        vm.SaveToGearCommand.Execute(null);
        Assert.True(vm.IsSaving);

        calculator.Result = SampleResult(candidateName: "Second Crown");
        vm.Update(StagingWith(Clip("clip2", HelmItemText)), []);
        Assert.True(vm.IsVisible);
        Assert.Equal("Second Crown", vm.CandidateName);

        gate.SetResult(new GearSaveResult { Saved = true, Slot = "Helm", ItemName = "Brimstone Crown" });
        await vm.CurrentSaveTask;

        ToastItem toast = Assert.Single(toasts.Toasts);
        Assert.Equal("Saved item to Helm", toast.Message);
        Assert.Equal(ToastKind.Success, toast.Kind);
        Assert.True(vm.IsVisible);
        Assert.True(vm.HasComparison);
        Assert.Equal("Second Crown", vm.CandidateName);
        Assert.False(vm.IsSaving);
    }

    [Fact]
    public async Task Save_success_without_slot_uses_gear_locker_toast()
    {
        (GearDiffViewModel vm, GearDiffTestOrchestrator orchestrator, _, ToastService toasts) = CreateHarness();
        orchestrator.SaveResult = new GearSaveResult { Saved = true, Slot = string.Empty };
        vm.Update(StagingWith(Clip("clip1", HelmItemText)), []);

        vm.SaveToGearCommand.Execute(null);
        await vm.CurrentSaveTask;

        ToastItem toast = Assert.Single(toasts.Toasts);
        Assert.Equal("Saved item to Gear Locker", toast.Message);
        Assert.Equal(ToastKind.Success, toast.Kind);
        Assert.False(vm.IsVisible);
    }

    [Fact]
    public async Task Save_failure_and_exception_keep_card_open_and_show_error_toast()
    {
        (GearDiffViewModel vm, GearDiffTestOrchestrator orchestrator, _, ToastService toasts) = CreateHarness();
        orchestrator.SaveResult = new GearSaveResult { Saved = false, Error = "No gear file" };
        vm.Update(StagingWith(Clip("clip1", HelmItemText)), []);

        vm.SaveToGearCommand.Execute(null);
        await vm.CurrentSaveTask;

        ToastItem error = Assert.Single(toasts.Toasts);
        Assert.Equal("Could not save this item: No gear file", error.Message);
        Assert.Equal(ToastKind.Error, error.Kind);
        Assert.True(vm.IsVisible);
        Assert.True(vm.HasComparison);
        Assert.False(vm.IsSaving);
        Assert.True(vm.SaveToGearCommand.CanExecute(null));

        toasts.Clear();
        orchestrator.SaveResult = new GearSaveResult { Saved = false, Error = string.Empty };
        vm.SaveToGearCommand.Execute(null);
        await vm.CurrentSaveTask;
        ToastItem emptyError = Assert.Single(toasts.Toasts);
        Assert.Equal("Could not save this item", emptyError.Message);
        Assert.True(vm.IsVisible);

        toasts.Clear();
        orchestrator.OnSaveFromText = (_, _) =>
            Task.FromException<GearSaveResult>(new InvalidOperationException("disk full"));
        vm.SaveToGearCommand.Execute(null);
        await vm.CurrentSaveTask;
        ToastItem exception = Assert.Single(toasts.Toasts);
        Assert.Equal("Could not save this item: disk full", exception.Message);
        Assert.Equal(ToastKind.Error, exception.Kind);
        Assert.True(vm.IsVisible);
        Assert.False(vm.IsSaving);
    }

    [Fact]
    public void LiveViewModel_handle_escape_collapses_expanded_diff()
    {
        var dispatcher = new ImmediateUiDispatcher();
        var toasts = new ToastService(dispatcher, timerFactory: (_, _) => new NoopDisposable());
        var calculator = new GearDiffTestCalculator { Result = SampleResult() };
        var vm = new LiveViewModel(
            dispatcher,
            toasts,
            new GearDiffTestOrchestrator(),
            null,
            new LiveFakeClipboard(),
            profileDocuments: new FakeProfileDocumentService(),
            gearDiffCalculator: calculator);

        vm.ApplySnapshot(LiveTestData.Ready() with
        {
            Staging = StagingWith(Clip("clip1", HelmItemText)),
            GearSlots = [new GearSlotInfo { Slot = "Helm", Occupied = true, Name = "Gale Crown", Rarity = "rare" }],
        });
        Assert.True(vm.GearDiff.IsVisible);
        vm.GearDiff.ToggleCompareCommand.Execute(null);
        Assert.True(vm.GearDiff.IsExpanded);

        Assert.True(vm.HandleEscape());
        Assert.False(vm.GearDiff.IsExpanded);
        Assert.True(vm.GearDiff.IsVisible);

        Assert.False(vm.HandleEscape());
        Assert.True(vm.GearDiff.IsVisible);
    }

    [Fact]
    public async Task LiveViewModel_applies_staging_and_gear_slot_events_to_gear_diff()
    {
        var dispatcher = new ImmediateUiDispatcher();
        var toasts = new ToastService(dispatcher, timerFactory: (_, _) => new NoopDisposable());
        var calculator = new GearDiffTestCalculator
        {
            OnCompare = (_, slots) =>
            {
                GearSlotInfo? helm = slots?.FirstOrDefault(slot => slot.Slot == "Helm" && slot.Occupied);
                return SampleResult(equippedName: helm?.Name);
            },
        };
        var vm = new LiveViewModel(
            dispatcher,
            toasts,
            new GearDiffTestOrchestrator(),
            null,
            new LiveFakeClipboard(),
            profileDocuments: new FakeProfileDocumentService(),
            gearDiffCalculator: calculator);

        vm.ApplySnapshot(LiveTestData.Ready());
        Assert.False(vm.GearDiff.IsVisible);

        vm.ApplyStaging(StagingWith(Clip("clip1", HelmItemText)));
        Assert.True(vm.GearDiff.IsVisible);
        Assert.Equal("Empty slot", vm.GearDiff.EquippedTitle);

        vm.ApplyGearSlots([new GearSlotInfo { Slot = "Helm", Occupied = true, Name = "Gale Crown", Rarity = "rare" }]);
        Assert.True(vm.GearDiff.IsVisible);
        Assert.Equal("Gale Crown", vm.GearDiff.EquippedTitle);

        vm.ApplySnapshot(LiveTestData.Ready() with
        {
            Staging = new StagingState(),
            GearSlots = [new GearSlotInfo { Slot = "Helm", Occupied = true, Name = "Gale Crown", Rarity = "rare" }],
        });
        Assert.False(vm.GearDiff.IsVisible);
    }

    private static void AssertHidden(GearDiffViewModel vm)
    {
        Assert.Null(vm.Comparison);
        Assert.False(vm.HasComparison);
        Assert.False(vm.IsVisible);
        Assert.False(vm.IsExpanded);
        Assert.False(vm.ShowExpanded);
        Assert.Equal(string.Empty, vm.CandidateName);
        Assert.Equal(string.Empty, vm.CandidateRarity);
        Assert.Equal(string.Empty, vm.EquippedTitle);
        Assert.Equal(string.Empty, vm.EquippedRarity);
        Assert.Equal(string.Empty, vm.SlotLabel);
        Assert.Equal(string.Empty, vm.HeaderText);
        Assert.Equal("Compare", vm.CompareButtonText);
        Assert.Equal("IconChevronDown", vm.ToggleCompareIcon);
        Assert.Empty(vm.Deltas);
        Assert.Empty(vm.InlineDeltas);
        Assert.Equal(0, vm.HiddenDeltaCount);
        Assert.False(vm.ShowCompactOverflow);
        Assert.Empty(vm.AddedMods);
        Assert.Empty(vm.RemovedMods);
        Assert.False(vm.HasDeltas);
        Assert.False(vm.HasAddedMods);
        Assert.False(vm.HasRemovedMods);
        Assert.False(vm.ShowAddedMods);
        Assert.False(vm.ShowRemovedMods);
        Assert.False(vm.ToggleCompareCommand.CanExecute(null));
        Assert.False(vm.DismissCommand.CanExecute(null));
        Assert.False(vm.SaveToGearCommand.CanExecute(null));
    }

    private sealed class NoopDisposable : IDisposable
    {
        public void Dispose()
        {
        }
    }
}
