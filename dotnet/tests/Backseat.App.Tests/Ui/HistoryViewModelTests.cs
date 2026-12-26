using Backseat.App.Infrastructure;
using Backseat.App.ViewModels;
using Backseat.Core.Contracts;
using Xunit;

namespace Backseat.App.Tests.Ui;

public sealed class HistoryViewModelTests
{
    [Fact]
    public void Open_loads_last_20_entries_with_icons_origins_and_undo_state()
    {
        using var harness = new HistoryHarness();
        harness.Memory.HistoryEntries =
        [
            TestData.HistoryEntry(15, MemoryOrigin.Agent, "Updated Weapon -> Brimstone Weaver", [ChangeKind.Gear]),
            TestData.HistoryEntry(14, MemoryOrigin.Ui, "Added note", [ChangeKind.Notes], undone: true),
            TestData.HistoryEntry(13, MemoryOrigin.Compaction, "Saved session handoff", [ChangeKind.Handoff], undoable: false),
        ];

        harness.Vm.OpenAsync();

        Assert.True(harness.Vm.IsOpen);
        Assert.Equal(new[] { ("poe2", 20) }, harness.Memory.HistoryCalls);
        Assert.False(harness.Vm.IsLoading);
        Assert.False(harness.Vm.HasError);
        Assert.False(harness.Vm.IsEmpty);
        Assert.True(harness.Vm.ShowEntries);
        Assert.Equal("Last 3 changes", harness.Vm.MetaText);
        Assert.Equal(3, harness.Vm.Entries.Count);

        HistoryEntryViewModel gear = harness.Vm.Entries[0];
        Assert.Equal(15, gear.Rev);
        Assert.Equal("Updated Weapon -> Brimstone Weaver", gear.Summary);
        Assert.Equal("IconShield", gear.KindIcon);
        Assert.Equal("Backseat in chat", gear.OriginLabel);
        Assert.Equal("Backseat in chat", gear.MetaText);
        Assert.Equal("Backseat in chat · Revision 15", gear.RevisionTooltip);
        Assert.DoesNotContain("rev ", gear.MetaText, StringComparison.OrdinalIgnoreCase);
        Assert.True(gear.CanUndo);
        Assert.True(gear.ShowUndoButton);
        Assert.False(gear.ShowUndoneLabel);
        Assert.Equal("Undo: Updated Weapon -> Brimstone Weaver", gear.UndoAutomationName);
        Assert.True(gear.UndoCommand.CanExecute(null));

        HistoryEntryViewModel note = harness.Vm.Entries[1];
        Assert.Equal("IconFile", note.KindIcon);
        Assert.Equal("You, Character view", note.OriginLabel);
        Assert.True(note.Undone);
        Assert.False(note.CanUndo);
        Assert.False(note.ShowUndoButton);
        Assert.True(note.ShowUndoneLabel);
        Assert.False(note.UndoCommand.CanExecute(null));

        HistoryEntryViewModel handoff = harness.Vm.Entries[2];
        Assert.Equal("IconFold", handoff.KindIcon);
        Assert.Equal("Compaction", handoff.OriginLabel);
        Assert.False(handoff.CanUndo);
        Assert.False(handoff.ShowUndoButton);
        Assert.False(handoff.ShowUndoneLabel);
    }

    [Fact]
    public void Entry_icons_and_origin_labels_cover_every_kind_and_origin()
    {
        Assert.Equal("IconGem", HistoryEntryViewModel.KindIconFor([ChangeKind.Skills]));
        Assert.Equal("IconNodes", HistoryEntryViewModel.KindIconFor([ChangeKind.Passives]));
        Assert.Equal("IconUser", HistoryEntryViewModel.KindIconFor([ChangeKind.Character]));
        Assert.Equal("IconLayers", HistoryEntryViewModel.KindIconFor([ChangeKind.Loadout]));
        Assert.Equal("IconFold", HistoryEntryViewModel.KindIconFor([ChangeKind.Handoff]));
        Assert.Equal("IconPin", HistoryEntryViewModel.KindIconFor([ChangeKind.Goals]));
        Assert.Equal("IconFile", HistoryEntryViewModel.KindIconFor([ChangeKind.Notes]));
        Assert.Equal("IconUser", HistoryEntryViewModel.KindIconFor([ChangeKind.PlayerProfile]));
        Assert.Equal("IconBook", HistoryEntryViewModel.KindIconFor([ChangeKind.Memory]));
        Assert.Equal("IconFile", HistoryEntryViewModel.KindIconFor([ChangeKind.MemoryTopic]));
        Assert.Equal("IconClock", HistoryEntryViewModel.KindIconFor([ChangeKind.MemoryJournal]));
        Assert.Equal("IconFile", HistoryEntryViewModel.KindIconFor([]));

        Assert.Equal("Backseat in chat", HistoryEntryViewModel.OriginLabelFor(MemoryOrigin.Agent));
        Assert.Equal("You, Character view", HistoryEntryViewModel.OriginLabelFor(MemoryOrigin.Ui));
        Assert.Equal("Ctrl+Shift+G", HistoryEntryViewModel.OriginLabelFor(MemoryOrigin.Hotkey));
        Assert.Equal("Command line", HistoryEntryViewModel.OriginLabelFor(MemoryOrigin.Cli));
        Assert.Equal("Undo", HistoryEntryViewModel.OriginLabelFor(MemoryOrigin.Undo));
        Assert.Equal("Compaction", HistoryEntryViewModel.OriginLabelFor(MemoryOrigin.Compaction));
        Assert.Equal("New chat", HistoryEntryViewModel.OriginLabelFor(MemoryOrigin.Reset));
        Assert.Equal("Restored from history", HistoryEntryViewModel.OriginLabelFor(MemoryOrigin.Recovered));
    }

    [Fact]
    public void HumanizeSummary_rewrites_core_memory_ops_and_preserves_other_entries()
    {
        using var harness = new HistoryHarness();
        harness.Memory.HistoryEntries =
        [
            TestData.HistoryEntry(20, MemoryOrigin.Agent, "Saved topic -> boss-notes", [ChangeKind.MemoryTopic]),
            TestData.HistoryEntry(19, MemoryOrigin.Cli, "Removed topic -> boss-notes", [ChangeKind.MemoryTopic]),
            TestData.HistoryEntry(18, MemoryOrigin.Agent, "Saved memory -> Prefers cold spells", [ChangeKind.Memory]),
            TestData.HistoryEntry(17, MemoryOrigin.Agent, "Updated memory -> Prefers fire spells", [ChangeKind.Memory]),
            TestData.HistoryEntry(16, MemoryOrigin.Agent, "Forgot memory", [ChangeKind.Memory]),
            TestData.HistoryEntry(15, MemoryOrigin.Agent, "Logged milestone -> Cleared Act 1", [ChangeKind.MemoryJournal]),
            TestData.HistoryEntry(14, MemoryOrigin.Agent, "Updated Weapon -> Brimstone Weaver", [ChangeKind.Gear]),
        ];

        harness.Vm.OpenAsync();

        Assert.Equal("Saved note: Boss Notes", harness.Vm.Entries[0].Summary);
        Assert.Equal("Removed note: Boss Notes", harness.Vm.Entries[1].Summary);
        Assert.Equal("Command line", harness.Vm.Entries[1].OriginLabel);
        Assert.Equal("Command line", harness.Vm.Entries[1].MetaText);
        Assert.Equal("Saved note: Prefers cold spells", harness.Vm.Entries[2].Summary);
        Assert.Equal("Updated note: Prefers fire spells", harness.Vm.Entries[3].Summary);
        Assert.Equal("Removed note", harness.Vm.Entries[4].Summary);
        Assert.Equal("Logged milestone: Cleared Act 1", harness.Vm.Entries[5].Summary);
        Assert.Equal("Updated Weapon -> Brimstone Weaver", harness.Vm.Entries[6].Summary);
        Assert.All(harness.Vm.Entries, entry =>
            Assert.DoesNotContain("rev ", entry.MetaText, StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public void Empty_history_shows_empty_state()
    {
        using var harness = new HistoryHarness();
        harness.Vm.OpenAsync();

        Assert.True(harness.Vm.IsOpen);
        Assert.True(harness.Vm.IsEmpty);
        Assert.False(harness.Vm.ShowEntries);
        Assert.False(harness.Vm.HasError);
        Assert.Equal("", harness.Vm.MetaText);
        Assert.Empty(harness.Vm.Entries);
    }

    [Fact]
    public void Error_state_offers_retry_recovery()
    {
        using var harness = new HistoryHarness();
        harness.Memory.HistoryError = new InvalidOperationException("history directory unreadable");
        harness.Vm.OpenAsync();

        Assert.True(harness.Vm.HasError);
        Assert.Equal("history directory unreadable", harness.Vm.Error);
        Assert.False(harness.Vm.ShowEntries);
        Assert.False(harness.Vm.IsEmpty);
        Assert.False(harness.Vm.IsLoading);
        Assert.True(harness.Vm.RetryCommand.CanExecute(null));

        harness.Memory.HistoryError = null;
        harness.Memory.HistoryEntries = [TestData.HistoryEntry(9, MemoryOrigin.Cli, "Added goal", [ChangeKind.Goals])];
        harness.Vm.RetryCommand.Execute(null);

        Assert.False(harness.Vm.HasError);
        Assert.Null(harness.Vm.Error);
        Assert.Single(harness.Vm.Entries);
        Assert.Equal(2, harness.Memory.HistoryCalls.Count);
    }

    [Fact]
    public void Undo_calls_service_reloads_history_and_toasts_summary()
    {
        using var harness = new HistoryHarness();
        harness.Memory.HistoryEntries = [TestData.HistoryEntry(15, MemoryOrigin.Agent, "Updated Weapon")];
        harness.Vm.OpenAsync();
        Assert.Single(harness.Vm.Entries);

        harness.Memory.NextUndoResult = new ApplyResult { Rev = 16, Summary = "Undid revision 15" };
        harness.Memory.HistoryEntries =
        [
            TestData.HistoryEntry(16, MemoryOrigin.Ui, "Undid revision 15", [ChangeKind.Gear], undoable: true),
            TestData.HistoryEntry(15, MemoryOrigin.Agent, "Updated Weapon", [ChangeKind.Gear], undone: true),
        ];
        harness.Vm.Entries[0].UndoCommand.Execute(null);

        Assert.Equal("poe2", harness.Memory.UndoCalls[^1].ProfileKey);
        Assert.Equal(15, harness.Memory.UndoCalls[^1].Rev);
        Assert.Equal(MemoryOrigin.Ui, harness.Memory.UndoCalls[^1].Origin);
        Assert.Equal("Undid revision 15", harness.LastToastMessage);
        Assert.Equal(ToastKind.Success, harness.LastToastKind);
        Assert.Equal(2, harness.Memory.HistoryCalls.Count);
        Assert.Equal(2, harness.Vm.Entries.Count);
        Assert.Equal("Undid revision 15", harness.Vm.Entries[0].Summary);

        harness.Memory.NextUndoResult = new ApplyResult { Rev = 17, Summary = "" };
        harness.Memory.UndoCalls.Clear();
        harness.Memory.HistoryEntries = [TestData.HistoryEntry(12)];
        harness.Vm.OpenAsync();
        harness.Vm.Entries[0].UndoCommand.Execute(null);
        Assert.Equal("Undid revision 12", harness.LastToastMessage);
    }

    [Fact]
    public void Undo_failure_toasts_error_and_does_not_reload()
    {
        using var harness = new HistoryHarness();
        harness.Memory.HistoryEntries = [TestData.HistoryEntry(15)];
        harness.Vm.OpenAsync();
        int historyCalls = harness.Memory.HistoryCalls.Count;

        harness.Memory.UndoError = new MemoryOpError(MemoryErrorCodes.HistoryConflict, "newer revision exists");
        harness.Vm.Entries[0].UndoCommand.Execute(null);

        Assert.Equal("Could not undo change: newer revision exists", harness.LastToastMessage);
        Assert.Equal(ToastKind.Error, harness.LastToastKind);
        Assert.Equal(historyCalls, harness.Memory.HistoryCalls.Count);
    }

    [Fact]
    public void Undo_pending_guard_prevents_reentrant_undo()
    {
        using var harness = new HistoryHarness();
        harness.Memory.HistoryEntries = [TestData.HistoryEntry(15)];
        harness.Vm.OpenAsync();
        harness.Memory.OnUndo = () => harness.Vm.UndoRevisionAsync(15);
        harness.Memory.NextUndoResult = new ApplyResult { Rev = 16, Summary = "Undid revision 15" };

        harness.Vm.UndoRevisionAsync(15);

        Assert.Single(harness.Memory.UndoCalls);
    }

    [Fact]
    public void HandleEscape_closes_only_when_open_and_raises_closed()
    {
        using var harness = new HistoryHarness();
        int closedCount = 0;
        harness.Vm.Closed += () => closedCount++;

        Assert.False(harness.Vm.HandleEscape());
        Assert.Equal(0, closedCount);

        harness.Vm.OpenAsync();
        Assert.True(harness.Vm.IsOpen);
        Assert.True(harness.Vm.HandleEscape());
        Assert.False(harness.Vm.IsOpen);
        Assert.Equal(1, closedCount);
        Assert.False(harness.Vm.HandleEscape());
        Assert.Equal(1, closedCount);

        harness.Vm.OpenAsync();
        harness.Vm.CloseCommand.Execute(null);
        Assert.False(harness.Vm.IsOpen);
        Assert.Equal(2, closedCount);
    }

    [Fact]
    public void Memory_null_shows_unavailable_error()
    {
        var dispatcher = new ImmediateUiDispatcher();
        using var toasts = new ToastService(dispatcher, timerFactory: (_, _) => new NoopDisposable());
        var vm = new HistoryViewModel(dispatcher, toasts, null, () => "poe2");

        vm.OpenAsync();

        Assert.True(vm.IsOpen);
        Assert.True(vm.HasError);
        Assert.Equal("History is unavailable", vm.Error);
        Assert.False(vm.ShowEntries);
        Assert.False(vm.IsEmpty);
    }

    [Fact]
    public void Profile_change_reloads_entries_for_new_profile()
    {
        using var harness = new HistoryHarness();
        harness.Memory.HistoryEntries = [TestData.HistoryEntry(15)];
        harness.Vm.OpenAsync();
        Assert.Equal("poe2", harness.Vm.LoadedProfile);

        harness.ProfileKey = "general";
        harness.Memory.HistoryEntries = [TestData.HistoryEntry(2, MemoryOrigin.Ui, "Saved loadout", [ChangeKind.Loadout])];
        harness.Vm.ReloadAsync();

        Assert.Equal(new[] { ("poe2", 20), ("general", 20) }, harness.Memory.HistoryCalls);
        Assert.Equal("general", harness.Vm.LoadedProfile);
        Assert.Single(harness.Vm.Entries);
        Assert.Equal("Saved loadout", harness.Vm.Entries[0].Summary);

        harness.Memory.HistoryCalls.Clear();
        harness.Vm.ReloadIfOpenAsync();
        Assert.Single(harness.Memory.HistoryCalls);
        harness.Vm.Close();
        harness.Memory.HistoryCalls.Clear();
        harness.Vm.ReloadIfOpenAsync();
        Assert.Empty(harness.Memory.HistoryCalls);
    }

    [Fact]
    public void Close_during_load_discards_late_response()
    {
        using var harness = new HistoryHarness();
        harness.Memory.HistoryEntries = [TestData.HistoryEntry(15)];
        harness.Memory.OnHistory = () => harness.Vm.Close();

        harness.Vm.OpenAsync();

        Assert.False(harness.Vm.IsOpen);
        Assert.False(harness.Vm.IsLoading);
        Assert.Empty(harness.Vm.Entries);
    }

    private sealed class HistoryHarness : IDisposable
    {
        public HistoryHarness()
        {
            var dispatcher = new ImmediateUiDispatcher();
            Toasts = new ToastService(dispatcher, timerFactory: (_, _) => new NoopDisposable());
            Memory = new FakeMemoryService();
            Vm = new HistoryViewModel(dispatcher, Toasts, Memory, () => ProfileKey);
        }

        public string ProfileKey { get; set; } = "poe2";

        public ToastService Toasts { get; }

        public FakeMemoryService Memory { get; }

        public HistoryViewModel Vm { get; }

        public string LastToastMessage => Toasts.Toasts.LastOrDefault()?.Message ?? "";

        public ToastKind LastToastKind => Toasts.Toasts.LastOrDefault()?.Kind ?? ToastKind.Info;

        public void Dispose()
        {
            Toasts.Dispose();
        }
    }
}
