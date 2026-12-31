using System.Text.Json.Nodes;
using System.Reflection;
using Backseat.App.Infrastructure;
using Backseat.App.Tests.Services;
using Backseat.App.ViewModels;
using Backseat.Core.Contracts;
using Backseat.Core.Events;
using Backseat.Core.Memory;
using Backseat.Core.Poe2;
using Xunit;

namespace Backseat.App.Tests.Ui;

public sealed class CharacterViewModelTests
{
    [Fact]
    public void Poe2_tabs_are_derived_from_schema_with_counts()
    {
        MemoryView memory = TestData.Poe2Memory() with
        {
            Skills = [TestData.Skill("Essence Drain")],
            Passives = new PassivesView
            {
                Keystones = [new PassiveNodeView { Name = "Whispers of Doom" }],
                Notables = [new PassiveNodeView { Name = "Wither Away", WeaponSet = 1 }],
                Ascendancy = [],
            },
        };
        using var harness = new CharacterHarness(TestData.Snapshot(memory: memory, gearSlots: TestData.GearSlots()));

        string[] ids = harness.Vm.Tabs.Select(tab => tab.Id).ToArray();
        Assert.Equal(["gear", "mybuild", "guides"], ids);
        Assert.Equal(
            ["Gear", "My Build", "Build Guide"],
            harness.Vm.Tabs.Select(tab => tab.Label).ToArray());
        Assert.Equal(0, harness.Vm.Tabs[0].Count);
        Assert.Equal(3, harness.Vm.Tabs[1].Count);
        Assert.Equal("3", harness.Vm.Tabs[1].CountText);
        Assert.True(harness.Vm.Tabs[1].HasCount);
        Assert.Equal(0, harness.Vm.Tabs[2].Count);
        Assert.True(harness.Vm.Tabs[0].IsSelected);
        Assert.Equal("gear", harness.Vm.ActiveTabId);
        Assert.True(harness.Vm.IsGearTabActive);
        Assert.False(harness.Vm.IsMyBuildTabActive);
        Assert.False(harness.Vm.IsSkillsTabActive);
        Assert.Equal("Path of Exile 2 · Witch, Lich · Lv 42", harness.Vm.HeaderSummary);
    }

    [Fact]
    public void Generic_tabs_fall_back_when_active_tab_disappears()
    {
        using var harness = new CharacterHarness(
            TestData.Snapshot(memory: TestData.Poe2Memory(), gearSlots: TestData.GearSlots()));
        Assert.True(harness.Vm.SelectTab("guides"));
        Assert.Equal("guides", harness.Vm.ActiveTabId);
        Assert.False(harness.Vm.SelectTab("notes"));

        MemoryView general = TestData.GenericMemory();
        harness.Vm.Update(TestData.Snapshot(
            memory: general,
            activeProfile: "general",
            gearSlots: TestData.GearSlots()));

        Assert.Equal(["loadout"], harness.Vm.Tabs.Select(tab => tab.Id).ToArray());
        Assert.Equal(["Loadout"], harness.Vm.Tabs.Select(tab => tab.Label).ToArray());
        Assert.Equal("loadout", harness.Vm.ActiveTabId);
        Assert.Equal("General Gaming · Level 30 stealth archer", harness.Vm.HeaderSummary);

        var fresh = new CharacterHarness(TestData.Snapshot(
            memory: TestData.GenericMemory(),
            activeProfile: "general",
            gearSlots: TestData.GearSlots()));
        try
        {
            Assert.Equal(["loadout"], fresh.Vm.Tabs.Select(tab => tab.Id).ToArray());
            Assert.Equal(["Loadout"], fresh.Vm.Tabs.Select(tab => tab.Label).ToArray());
            Assert.Equal("loadout", fresh.Vm.ActiveTabId);
            Assert.True(fresh.Vm.IsLoadoutTabActive);
            Assert.False(fresh.Vm.IsGuidesTabActive);
            Assert.False(fresh.Vm.SelectTab("gear"));
            Assert.False(fresh.Vm.SelectTab("notes"));
        }
        finally
        {
            fresh.Dispose();
        }
    }

    [Fact]
    public void Memory_null_shows_loading_while_starting_and_gear_works_when_ready()
    {
        var orchestrator = new FakeOrchestrator { GearSlots = TestData.GearSlots() };
        using var starting = new CharacterHarness(
            TestData.Snapshot(state: UiState.Starting, memory: null, gearSlots: []),
            orchestrator: orchestrator);
        Assert.True(starting.Vm.IsLoading);
        Assert.False(starting.Vm.ShowContent);
        Assert.False(starting.Vm.HasTabs);

        var readyOrchestrator = new FakeOrchestrator { GearSlots = TestData.GearSlots() };
        using var ready = new CharacterHarness(
            TestData.Snapshot(state: UiState.Ready, memory: null, gearSlots: []),
            orchestrator: readyOrchestrator);
        Assert.False(ready.Vm.IsLoading);
        Assert.False(ready.Vm.HasMemory);
        Assert.Contains(ready.Vm.Tabs, tab => tab.Id == "gear");
        Assert.Contains(ready.Vm.Tabs, tab => tab.Id == "mybuild" && tab.Label == "My Build");
        Assert.Contains(ready.Vm.Tabs, tab => tab.Id == "guides" && tab.Label == "Build Guide");
        Assert.Equal(17, ready.Vm.Gear.TotalCount);
        Assert.True(ready.Vm.Gear.SelectSlot("Weapon Swap"));
        Assert.Equal("Brimstone Weaver", ready.Vm.Gear.DetailItemName);
    }

    [Fact]
    public void Pob2_build_card_is_parked_for_poe2_while_build_view_model_stays_available()
    {
        var pob2Vm = new Pob2BuildViewModel(profileKey: "poe2");
        pob2Vm.UpdateSummary(new Pob2BuildSummary
        {
            ProfileKey = "poe2",
            SourceLabel = "deadeye.xml",
            Level = 88,
            ClassName = "Ranger",
            AscendClassName = "Deadeye",
        });
        using var harness = new CharacterHarness(
            TestData.Snapshot(memory: TestData.Poe2Memory(), gearSlots: TestData.GearSlots()),
            pob2Build: pob2Vm);

        Assert.True(harness.Vm.IsPoe2);
        Assert.True(harness.Vm.ShowContent);
        Assert.Same(pob2Vm, harness.Vm.Pob2Build);
        Assert.True(pob2Vm.HasSummary);
        Assert.False(harness.Vm.ShowPob2BuildCard);

        harness.Events.Emit(new UiPob2BuildEvent(null));
        Assert.False(harness.Vm.ShowPob2BuildCard);

        pob2Vm.UpdateSummary(new Pob2BuildSummary
        {
            ProfileKey = "poe2",
            SourceLabel = "deadeye.xml",
            Level = 88,
        });
        harness.Vm.Update(TestData.Snapshot(
            memory: TestData.Poe2Memory(),
            gearSlots: TestData.GearSlots()) with
        {
            Pob2Build = pob2Vm.Summary,
        });

        Assert.False(harness.Vm.ShowPob2BuildCard);
        Assert.NotNull(harness.Vm.Pob2Build);
    }

    [Fact]
    public void SelectTab_and_SelectGearSlot_support_external_deep_links()
    {
        using var harness = new CharacterHarness(
            TestData.Snapshot(memory: TestData.Poe2Memory(), gearSlots: TestData.GearSlots()));

        Assert.True(harness.Vm.SelectTab("skills"));
        Assert.Equal("mybuild", harness.Vm.ActiveTabId);
        Assert.True(harness.Vm.IsMyBuildTabActive);
        Assert.True(harness.Vm.SelectTab("passives"));
        Assert.Equal("mybuild", harness.Vm.ActiveTabId);
        Assert.True(harness.Vm.IsMyBuildTabActive);

        Assert.True(harness.Vm.SelectTab("guides"));
        Assert.True(harness.Vm.IsGuidesTabActive);

        Assert.True(harness.Vm.SelectGearSlot("Weapon Swap"));
        Assert.Equal("gear", harness.Vm.ActiveTabId);
        Assert.Equal("Weapon Swap", harness.Vm.Gear.SelectedSlot);
        Assert.Equal("Brimstone Weaver", harness.Vm.Gear.DetailItemName);

        Assert.True(harness.Vm.SelectTab("Build Guide"));
        Assert.False(harness.Vm.SelectGearSlot("Missing Slot"));
        Assert.Equal("guides", harness.Vm.ActiveTabId);
        Assert.Equal("Weapon Swap", harness.Vm.Gear.SelectedSlot);
        Assert.False(harness.Vm.SelectTab("not-a-tab"));
        Assert.Equal("guides", harness.Vm.ActiveTabId);
    }

    [Fact]
    public void Skills_add_edit_remove_and_validation_rules()
    {
        SkillView existing = TestData.Skill("Essence Drain", kind: "active", level: 14, supports: ["Swift Affliction II", "Chain II"]);
        MemoryView memory = TestData.Poe2Memory() with { Skills = [existing] };
        using var harness = new CharacterHarness(TestData.Snapshot(memory: memory, gearSlots: TestData.GearSlots()));
        CharacterViewModel vm = harness.Vm;
        harness.Memory.SetNextApplySummary("");
        var focus = new List<string>();
        vm.FocusRequested += focus.Add;

        SkillItemViewModel item = vm.Skills.Single();
        Assert.Equal("Active · L14", item.KindMeta);
        Assert.Equal("Swift Affliction II · Chain II", item.SupportsText);
        Assert.Equal("From screenshot", item.SourceText);
        Assert.Equal("IconGem", item.IconName);
        Assert.Equal("1 saved", vm.SkillsMeta);
        Assert.False(vm.ShowSkillsEmpty);

        vm.SkillForm.OpenAddCommand.Execute(null);
        Assert.True(vm.SkillForm.IsOpen);
        Assert.False(vm.ShowSkillsEmpty);
        vm.SkillForm.Name = "";
        vm.SkillForm.SubmitCommand.Execute(null);
        Assert.Equal("Give the skill a name.", harness.LastToastMessage);
        Assert.Equal(ToastKind.Error, harness.LastToastKind);
        Assert.Equal("skill-name", focus[^1]);
        Assert.Empty(harness.Memory.Applied);

        vm.SkillForm.Name = "  Withering   Presence ";
        vm.SkillForm.SelectedKindIndex = 1;
        vm.SkillForm.LevelText = "12";
        vm.SkillForm.SupportsText = "Persistence II,  Clarity ,";
        vm.SkillForm.SubmitCommand.Execute(null);

        AppliedCall call = harness.Memory.Applied[^1];
        Assert.Equal("poe2", call.ProfileKey);
        Assert.Equal(MemoryOrigin.Ui, call.Origin);
        JsonObject upsert = call.Request.Ops[0];
        Assert.Equal("skills.upsert", upsert["op"]!.GetValue<string>());
        JsonObject skill = upsert["skills"]![0]!.AsObject();
        Assert.Equal("Withering Presence", skill["name"]!.GetValue<string>());
        Assert.Equal("spirit", skill["kind"]!.GetValue<string>());
        Assert.Equal(12, skill["level"]!.GetValue<int>());
        Assert.Equal(
            ["Persistence II", "Clarity"],
            skill["supports"]!.AsArray().Select(node => node!.GetValue<string>()).ToArray());
        Assert.Equal("Added Withering Presence", harness.LastToastMessage);
        Assert.Equal(ToastKind.Success, harness.LastToastKind);
        Assert.False(vm.SkillForm.IsOpen);

        vm.SkillForm.OpenAddCommand.Execute(null);
        vm.SkillForm.Name = "Bad Level";
        vm.SkillForm.LevelText = "101";
        vm.SkillForm.SubmitCommand.Execute(null);
        Assert.Equal("Gem level must be between 1 and 100.", harness.LastToastMessage);
        Assert.Equal("skill-level", focus[^1]);

        vm.SkillForm.LevelText = "";
        vm.SkillForm.SupportsText = "A, B, C, D, E, F, G";
        vm.SkillForm.SubmitCommand.Execute(null);
        Assert.Equal("Up to 6 supports per skill.", harness.LastToastMessage);
        Assert.Equal("skill-supports", focus[^1]);
        Assert.Single(harness.Memory.Applied);

        vm.SkillForm.Close();
        vm.Skills[0].EditCommand.Execute(null);
        Assert.True(vm.SkillForm.IsEditing);
        Assert.Equal("Essence Drain", vm.SkillForm.Name);
        Assert.Equal("14", vm.SkillForm.LevelText);
        vm.SkillForm.Name = "Soul Drain";
        vm.SkillForm.SubmitCommand.Execute(null);

        AppliedCall renameCall = harness.Memory.Applied[^1];
        Assert.Equal(2, renameCall.Request.Ops.Count);
        Assert.Equal("skills.upsert", renameCall.Request.Ops[0]["op"]!.GetValue<string>());
        Assert.Equal("Soul Drain", renameCall.Request.Ops[0]["skills"]![0]!["name"]!.GetValue<string>());
        Assert.Equal("skills.remove", renameCall.Request.Ops[1]["op"]!.GetValue<string>());
        Assert.Equal("Essence Drain", renameCall.Request.Ops[1]["names"]![0]!.GetValue<string>());
        Assert.Equal("Saved Soul Drain", harness.LastToastMessage);
        Assert.False(vm.SkillForm.IsOpen);

        vm.Skills[0].RemoveCommand.Execute(null);
        Assert.Equal("skills.remove", harness.Memory.Applied[^1].Request.Ops[0]["op"]!.GetValue<string>());
        Assert.Equal("Essence Drain", harness.Memory.Applied[^1].Request.Ops[0]["names"]![0]!.GetValue<string>());
        Assert.Equal("Removed Essence Drain", harness.LastToastMessage);
    }

    [Fact]
    public void Skill_rows_report_source_and_meta_icon_fallbacks()
    {
        MemoryView memory = TestData.Poe2Memory() with
        {
            Skills =
            [
                TestData.Skill("Aura", kind: "meta", level: null, supports: [], source: "ui", updatedAt: ""),
                TestData.Skill("Bolt", kind: "spirit", level: null, supports: [], source: "voice", updatedAt: "")
                    with { WeaponSet = 2 },
            ],
        };
        using var harness = new CharacterHarness(TestData.Snapshot(memory: memory, gearSlots: TestData.GearSlots()));
        SkillItemViewModel aura = harness.Vm.Skills[0];
        Assert.Equal("Meta", aura.KindMeta);
        Assert.Equal("No supports saved", aura.SupportsText);
        Assert.Equal("Added by you", aura.SourceText);
        Assert.Equal("IconLayers", aura.IconName);

        SkillItemViewModel bolt = harness.Vm.Skills[1];
        Assert.Equal("Spirit · Weapon Set 2", bolt.KindMeta);
        Assert.Equal(2, bolt.WeaponSet);
        Assert.Equal("From voice", bolt.SourceText);
        Assert.Equal("IconGem", bolt.IconName);
    }

    [Fact]
    public void Skill_source_labels_map_pob2_chat_manual_and_fallback_to_saved()
    {
        MemoryView memory = TestData.Poe2Memory() with
        {
            Skills =
            [
                TestData.Skill("PoB Skill", kind: "active", level: 20, supports: [], source: "pob2", updatedAt: ""),
                TestData.Skill("Chat Skill", kind: "active", level: 10, supports: [], source: "chat", updatedAt: ""),
                TestData.Skill("Manual Skill", kind: "active", level: 5, supports: [], source: "manual", updatedAt: ""),
                TestData.Skill("Unknown Skill", kind: "active", level: 1, supports: [], source: "internal-token", updatedAt: ""),
            ],
        };
        using var harness = new CharacterHarness(TestData.Snapshot(memory: memory, gearSlots: TestData.GearSlots()));

        Assert.Equal("From PoB2", harness.Vm.Skills[0].SourceText);
        Assert.Equal("From PoB2", harness.Vm.Skills[0].ConfidenceLabel);
        Assert.Equal("From chat", harness.Vm.Skills[1].SourceText);
        Assert.Equal("Added by you", harness.Vm.Skills[2].SourceText);
        Assert.Equal("Saved", harness.Vm.Skills[3].SourceText);
        Assert.NotEqual("pob2", harness.Vm.Skills[0].SourceText);
        Assert.NotEqual("chat", harness.Vm.Skills[1].SourceText);
        Assert.NotEqual("manual", harness.Vm.Skills[2].SourceText);
        Assert.DoesNotContain("internal-token", harness.Vm.Skills[3].SourceText, StringComparison.OrdinalIgnoreCase);
        Assert.Equal("Added by you", SkillItemViewModel.SourceLabelFor("manual"));
        Assert.Equal("Saved", SkillItemViewModel.SourceLabelFor("fresh-token"));
    }

    [Fact]
    public void Passives_add_remove_and_notable_grouping()
    {
        PassivesView passives = new()
        {
            Keystones = [new PassiveNodeView { Name = "Whispers of Doom" }],
            Notables =
            [
                new PassiveNodeView { Name = "General Notable", WeaponSet = null },
                new PassiveNodeView { Name = "Set One Notable", WeaponSet = 1 },
                new PassiveNodeView { Name = "Set Two Notable", WeaponSet = 2 },
            ],
            Ascendancy = [new PassiveNodeView { Name = "Lich Node" }],
        };
        MemoryView memory = TestData.Poe2Memory() with { Passives = passives };
        using var harness = new CharacterHarness(TestData.Snapshot(memory: memory, gearSlots: TestData.GearSlots()));
        CharacterViewModel vm = harness.Vm;
        harness.Memory.SetNextApplySummary("");
        var focus = new List<string>();
        vm.FocusRequested += focus.Add;

        Assert.Equal(5, vm.TotalPassiveCount);
        Assert.False(vm.ShowPassivesIntro);
        Assert.Equal(["General", "Weapon Set 1", "Weapon Set 2"], vm.NotableGroups.Select(group => group.Label).ToArray());
        Assert.Equal("General Notable", vm.NotableGroups[0].Nodes[0].Name);
        Assert.Equal("Set One Notable", vm.NotableGroups[1].Nodes[0].Name);
        Assert.Equal("Set Two Notable", vm.NotableGroups[2].Nodes[0].Name);
        Assert.Equal("1", vm.KeystonesMeta);

        vm.KeystoneForm.Name = "  Blood   Magic ";
        vm.KeystoneForm.AddCommand.Execute(null);
        JsonObject addKeystone = harness.Memory.Applied[^1].Request.Ops[0];
        Assert.Equal("passives.add", addKeystone["op"]!.GetValue<string>());
        Assert.Equal("Blood Magic", addKeystone["keystones"]![0]!.GetValue<string>());
        Assert.Equal("Added Blood Magic", harness.LastToastMessage);
        Assert.Equal("", vm.KeystoneForm.Name);

        vm.NotableForm.Name = "Wither Away";
        vm.NotableForm.SelectedWeaponSetIndex = 2;
        vm.NotableForm.AddCommand.Execute(null);
        JsonObject addNotable = harness.Memory.Applied[^1].Request.Ops[0];
        Assert.Equal("passives.add", addNotable["op"]!.GetValue<string>());
        JsonObject notable = addNotable["notables"]![0]!.AsObject();
        Assert.Equal("Wither Away", notable["name"]!.GetValue<string>());
        Assert.Equal(2, notable["weapon_set"]!.GetValue<int>());

        int applyCount = harness.Memory.Applied.Count;
        vm.AscendancyForm.Name = "";
        vm.AscendancyForm.AddCommand.Execute(null);
        Assert.Equal("ascendancy-name", focus[^1]);
        Assert.Equal(applyCount, harness.Memory.Applied.Count);

        vm.AscendancyForm.Name = "Unholy Endurance";
        vm.AscendancyForm.AddCommand.Execute(null);
        JsonObject addAscendancy = harness.Memory.Applied[^1].Request.Ops[0];
        Assert.Equal("Unholy Endurance", addAscendancy["ascendancy"]![0]!.GetValue<string>());

        vm.KeystoneNodes[0].RemoveCommand.Execute(null);
        JsonObject remove = harness.Memory.Applied[^1].Request.Ops[0];
        Assert.Equal("passives.remove", remove["op"]!.GetValue<string>());
        Assert.Equal("Whispers of Doom", remove["keystones"]![0]!.GetValue<string>());
        Assert.Equal("Removed Whispers of Doom", harness.LastToastMessage);
    }

    [Fact]
    public void Passives_empty_state_and_general_notable_null_weapon_set()
    {
        MemoryView memory = TestData.Poe2Memory() with { Passives = new PassivesView() };
        using var harness = new CharacterHarness(TestData.Snapshot(memory: memory, gearSlots: TestData.GearSlots()));
        Assert.True(harness.Vm.ShowPassivesIntro);
        Assert.Equal(0, harness.Vm.TotalPassiveCount);

        harness.Vm.NotableForm.Name = "General Notable";
        harness.Vm.NotableForm.AddCommand.Execute(null);
        JsonObject notable = harness.Memory.Applied[^1].Request.Ops[0]["notables"]![0]!.AsObject();
        Assert.True(notable.ContainsKey("weapon_set"));
        Assert.Null(notable["weapon_set"]);
    }

    [Fact]
    public void Loadout_add_remove_and_inline_validation()
    {
        MemoryView memory = TestData.GenericMemory() with
        {
            Loadout = [new LoadoutEntryView { Label = "Bow", Value = "Glass Longbow" }],
        };
        using var harness = new CharacterHarness(TestData.Snapshot(
            memory: memory,
            activeProfile: "general",
            gearSlots: []));
        CharacterViewModel vm = harness.Vm;
        harness.Memory.SetNextApplySummary("");
        var focus = new List<string>();
        vm.FocusRequested += focus.Add;

        Assert.Equal("1", vm.LoadoutMeta);
        Assert.False(vm.ShowLoadoutEmpty);
        Assert.Equal("Bow", vm.LoadoutEntries[0].Label);
        Assert.Equal("Glass Longbow", vm.LoadoutEntries[0].Value);

        vm.NewLoadoutValue = "Ebony arrows";
        vm.AddLoadoutCommand.Execute(null);
        Assert.Equal("Add both a label and what you use", vm.LoadoutError);
        Assert.True(vm.HasLoadoutError);
        Assert.Equal("loadout-label", focus[^1]);
        Assert.Empty(harness.Memory.Applied);

        vm.NewLoadoutLabel = "Arrows";
        vm.AddLoadoutCommand.Execute(null);
        Assert.False(vm.HasLoadoutError);
        JsonObject upsert = harness.Memory.Applied[^1].Request.Ops[0];
        Assert.Equal("loadout.upsert", upsert["op"]!.GetValue<string>());
        JsonObject entry = upsert["entries"]![0]!.AsObject();
        Assert.Equal("Arrows", entry["label"]!.GetValue<string>());
        Assert.Equal("Ebony arrows", entry["value"]!.GetValue<string>());
        Assert.Equal("Saved Arrows", harness.LastToastMessage);
        Assert.Equal("", vm.NewLoadoutLabel);
        Assert.Equal("", vm.NewLoadoutValue);

        vm.LoadoutEntries[0].RemoveCommand.Execute(null);
        JsonObject remove = harness.Memory.Applied[^1].Request.Ops[0];
        Assert.Equal("loadout.remove", remove["op"]!.GetValue<string>());
        Assert.Equal("Bow", remove["labels"]![0]!.GetValue<string>());
        Assert.Equal("Removed Bow", harness.LastToastMessage);
    }

    [Fact]
    public void Goals_notes_mutations_and_validation()
    {
        MemoryView memory = TestData.Poe2Memory() with
        {
            Goals =
            [
                new GoalView { Id = "g-1", Text = "Reach level 45", Done = false },
                new GoalView { Id = "g-2", Text = "Cap chaos resistance", Done = true },
            ],
            Notes = [new NoteView { Id = "n-1", Text = "Swap to the staff for bosses" }],
        };
        using var harness = new CharacterHarness(TestData.Snapshot(memory: memory, gearSlots: TestData.GearSlots()));
        CharacterViewModel vm = harness.Vm;
        harness.Memory.SetNextApplySummary("");
        var focus = new List<string>();
        vm.FocusRequested += focus.Add;

        Assert.Equal("1 open of 2", vm.GoalsMeta);
        Assert.False(vm.ShowGoalsEmpty);

        GoalItemViewModel open = vm.Goals[0];
        GoalItemViewModel done = vm.Goals[1];
        open.IsChecked = true;
        JsonObject doneOp = harness.Memory.Applied[^1].Request.Ops[0];
        Assert.Equal("goals.done", doneOp["op"]!.GetValue<string>());
        Assert.Equal("g-1", doneOp["id"]!.GetValue<string>());
        Assert.Equal("Completed goal", harness.LastToastMessage);
        Assert.False(open.IsChecked);

        int applyCount = harness.Memory.Applied.Count;
        done.IsChecked = false;
        Assert.True(done.IsChecked);
        Assert.Equal(applyCount, harness.Memory.Applied.Count);

        vm.NewGoalText = "   ";
        vm.AddGoalCommand.Execute(null);
        Assert.Equal("goal-text", focus[^1]);
        Assert.Equal(applyCount, harness.Memory.Applied.Count);

        vm.NewGoalText = "Buy a second mana flask";
        vm.AddGoalCommand.Execute(null);
        JsonObject addGoal = harness.Memory.Applied[^1].Request.Ops[0];
        Assert.Equal("goals.add", addGoal["op"]!.GetValue<string>());
        Assert.Equal("Buy a second mana flask", addGoal["text"]!.GetValue<string>());
        Assert.Equal("Added goal", harness.LastToastMessage);
        Assert.Equal("", vm.NewGoalText);

        vm.Goals[0].RemoveCommand.Execute(null);
        JsonObject removeGoal = harness.Memory.Applied[^1].Request.Ops[0];
        Assert.Equal("goals.remove", removeGoal["op"]!.GetValue<string>());
        Assert.Equal("g-1", removeGoal["id"]!.GetValue<string>());
        Assert.Equal("Removed goal: Reach level 45", harness.LastToastMessage);

        Assert.Equal("1", vm.NotesMeta);
        Assert.False(vm.ShowNotesEmpty);
        vm.NewNoteText = "";
        vm.AddNoteCommand.Execute(null);
        Assert.Equal("note-text", focus[^1]);

        vm.NewNoteText = "Keep the staff swap";
        vm.AddNoteCommand.Execute(null);
        JsonObject addNote = harness.Memory.Applied[^1].Request.Ops[0];
        Assert.Equal("notes.add", addNote["op"]!.GetValue<string>());
        Assert.Equal("Keep the staff swap", addNote["text"]!.GetValue<string>());
        Assert.Equal("Added note", harness.LastToastMessage);
        Assert.Equal("", vm.NewNoteText);

        vm.Notes[0].RemoveCommand.Execute(null);
        JsonObject removeNote = harness.Memory.Applied[^1].Request.Ops[0];
        Assert.Equal("notes.remove", removeNote["op"]!.GetValue<string>());
        Assert.Equal("n-1", removeNote["id"]!.GetValue<string>());
        Assert.Equal("Removed note", harness.LastToastMessage);
    }

    [Fact]
    public void Handoff_card_formats_meta_states_sections_and_clear()
    {
        HandoffInfo handoff = TestData.Handoff() with
        {
            TurnsSummarized = 16,
            Reason = CompactionReason.TurnLimit,
            Stale = false,
            CurrentGoal = ["Finish Act 3 and reach level 45."],
            RecentDecisions = [],
            ActiveWarnings = ["Chaos resistance is negative."],
        };
        using var harness = new CharacterHarness(TestData.Snapshot(
            memory: TestData.Poe2Memory(),
            handoff: handoff,
            gearSlots: TestData.GearSlots()));
        CharacterViewModel vm = harness.Vm;

        Assert.True(vm.HasHandoff);
        Assert.False(vm.IsHandoffEmpty);
        Assert.False(vm.HandoffStale);
        Assert.Equal("Carries the live conversation into your next chat", vm.HandoffSubtitle);
        Assert.Equal("Created 2026-12-16 14:12 · after 16 turns · automatic", vm.HandoffMetaText);
        Assert.Equal(
            "Added to the start of your next chat so Backseat picks up where you left off.",
            vm.HandoffFooter);
        Assert.Equal(
            ["Current Goal", "Recent Decisions", "Open Questions", "Active Warnings"],
            vm.HandoffSections.Select(section => section.Label).ToArray());
        Assert.True(vm.HandoffSections[3].IsWarning);
        Assert.Equal(["Finish Act 3 and reach level 45."], vm.HandoffSections[0].Items);
        Assert.True(vm.HandoffSections[1].IsEmpty);

        vm.Update(TestData.Snapshot(
            memory: TestData.Poe2Memory(),
            handoff: handoff with
            {
                TurnsSummarized = 1,
                Reason = CompactionReason.Manual,
                Stale = true,
            },
            gearSlots: TestData.GearSlots()));
        Assert.True(vm.HandoffStale);
        Assert.Equal("Created 2026-12-16 14:12 · after 1 turn · from the Compact button", vm.HandoffMetaText);
        Assert.Equal(
            "Older than the handoff limit, so new chats start without it. Compact again to refresh it.",
            vm.HandoffFooter);

        vm.Update(TestData.Snapshot(
            memory: TestData.Poe2Memory(),
            handoff: handoff with { TurnsSummarized = 0, Reason = CompactionReason.Idle },
            gearSlots: TestData.GearSlots()));
        Assert.Equal("Created 2026-12-16 14:12 · after idle time", vm.HandoffMetaText);

        vm.Update(TestData.Snapshot(
            memory: TestData.Poe2Memory(),
            handoff: handoff with { Reason = CompactionReason.Voice },
            gearSlots: TestData.GearSlots()));
        Assert.Contains("by voice", vm.HandoffMetaText);

        harness.Memory.SetNextClearHandoffResult(new ApplyResult { Rev = 7, Summary = "Cleared session handoff" });
        vm.ClearHandoffCommand.Execute(null);
        Assert.Equal(("poe2", MemoryOrigin.Ui), harness.Memory.ClearHandoffCalls[^1]);
        Assert.Equal("Cleared session handoff", harness.LastToastMessage);
        Assert.Equal(ToastKind.Success, harness.LastToastKind);

        harness.Memory.ClearHandoffError = new InvalidOperationException("disk full");
        vm.ClearHandoffCommand.Execute(null);
        Assert.Equal("Could not clear handoff: disk full", harness.LastToastMessage);
        Assert.Equal(ToastKind.Error, harness.LastToastKind);

        vm.Update(TestData.Snapshot(
            memory: TestData.Poe2Memory(),
            handoff: null,
            gearSlots: TestData.GearSlots()));
        Assert.True(vm.IsHandoffEmpty);
        Assert.False(vm.HasHandoff);
        Assert.Equal("No handoff yet. Compact the chat to create one.", vm.HandoffEmptyText);
    }

    [Fact]
    public void Corrupt_memory_card_restores_and_surfaces_mutations_errors()
    {
        UiErrorInfo loadError = new()
        {
            Code = "corrupt_character",
            Title = "",
            Message = "Character memory file was corrupt and was set aside.",
            Hint = "Restore the last saved version or start fresh.",
        };
        MemoryView corrupt = TestData.Poe2Memory() with { LoadError = loadError };
        using var harness = new CharacterHarness(TestData.Snapshot(memory: corrupt, gearSlots: TestData.GearSlots()));
        CharacterViewModel vm = harness.Vm;

        Assert.True(vm.HasLoadError);
        Assert.Equal("Character memory could not be read", vm.LoadErrorTitle);
        Assert.Equal("Character memory file was corrupt and was set aside.", vm.LoadErrorMessage);
        Assert.Equal("Restore the last saved version or start fresh.", vm.LoadErrorHint);
        Assert.Equal(CharacterViewModel.RestoreActionText, "Restore last saved version");

        harness.Memory.SetNextUndoResult(new ApplyResult { Rev = 8, Summary = "Restored last saved version" });
        vm.RestoreLastSavedVersionCommand.Execute(null);
        Assert.Equal("poe2", harness.Memory.UndoCalls[^1].ProfileKey);
        Assert.Null(harness.Memory.UndoCalls[^1].Rev);
        Assert.Equal(MemoryOrigin.Ui, harness.Memory.UndoCalls[^1].Origin);
        Assert.Equal("Restored last saved version", harness.LastToastMessage);
        Assert.Equal(ToastKind.Success, harness.LastToastKind);
        Assert.True(vm.HasLoadError);

        harness.Memory.UndoError = new MemoryOpError(MemoryErrorCodes.HistoryConflict, "history_conflict: newer revision");
        vm.RestoreLastSavedVersionCommand.Execute(null);
        Assert.Equal("Could not restore character memory: history_conflict: newer revision", harness.LastToastMessage);
        Assert.True(vm.HasLoadError);

        harness.Memory.ApplyError = new MemoryOpError(MemoryErrorCodes.HistoryConflict, "Restore the corrupt file first");
        vm.NewNoteText = "Remember this";
        vm.AddNoteCommand.Execute(null);
        Assert.Equal("Could not update character memory: Restore the corrupt file first", harness.LastToastMessage);
        Assert.True(vm.HasLoadError);

        vm.Update(TestData.Snapshot(
            memory: corrupt with { LoadError = null },
            gearSlots: TestData.GearSlots()));
        Assert.False(vm.HasLoadError);
    }

    [Fact]
    public void Memory_events_update_gear_memory_handoff_and_profile_state()
    {
        var orchestrator = new FakeOrchestrator();
        using var harness = new CharacterHarness(
            TestData.Snapshot(state: UiState.Ready, memory: null, gearSlots: []),
            orchestrator: orchestrator);
        CharacterViewModel vm = harness.Vm;

        harness.Events.Emit(new UiGearUpdatedEvent(TestData.GearSlots(), "Weapon Swap"));
        Assert.Equal(17, vm.Gear.Slots.Count);
        Assert.Contains(vm.Tabs, tab => tab.Id == "gear");

        HandoffInfo handoff = TestData.Handoff();
        MemoryView memory = TestData.Poe2Memory();
        harness.Events.Emit(new UiMemoryUpdatedEvent(memory, [], null, HandoffProvided: true, Handoff: handoff));
        Assert.True(vm.HasMemory);
        Assert.Equal(["gear", "mybuild", "guides"], vm.Tabs.Select(tab => tab.Id).ToArray());
        Assert.True(vm.HasHandoff);
        Assert.Equal("poe2", vm.ProfileKey);

        harness.Events.Emit(new UiProfileChangedEvent("general", TestData.Profiles(), 0, 20));
        Assert.Equal("general", vm.ProfileKey);
        Assert.False(vm.HasMemory);
        Assert.False(vm.HasHandoff);
        Assert.Equal(["guides"], vm.Tabs.Select(tab => tab.Id).ToArray());

        harness.Events.Emit(new UiCompactionEvent(new CompactionState(), handoff, null, null, null));
        Assert.True(vm.HasHandoff);
    }

    [Fact]
    public void Memory_mutations_unavailable_without_memory_show_error()
    {
        using var harness = new CharacterHarness(
            TestData.Snapshot(memory: TestData.Poe2Memory(), gearSlots: TestData.GearSlots()),
            nullMemory: true);
        harness.Vm.NewNoteText = "Keep me";
        harness.Vm.AddNoteCommand.Execute(null);
        Assert.Equal("Character memory updates are unavailable", harness.LastToastMessage);
        Assert.Equal(ToastKind.Error, harness.LastToastKind);
    }

    [Fact]
    public void Escape_closes_open_history_drawer_via_character_view_model()
    {
        using var harness = new CharacterHarness(TestData.Snapshot(
            memory: TestData.Poe2Memory(),
            gearSlots: TestData.GearSlots()));
        CharacterViewModel vm = harness.Vm;
        harness.Memory.HistoryEntries = [TestData.HistoryEntry(rev: 3)];

        Assert.False(vm.HandleEscape());
        vm.ToggleHistoryCommand.Execute(null);
        Assert.True(vm.IsHistoryOpen);
        Assert.True(vm.HandleEscape());
        Assert.False(vm.IsHistoryOpen);
        Assert.False(vm.HandleEscape());
    }

    [Fact]
    public void Player_profile_bullets_add_remove_refresh_and_undo()
    {
        MemoryView memory = TestData.Poe2Memory() with
        {
            PlayerProfile = ["New to PoE2", "Avoid boss spoilers"],
        };
        using var harness = new CharacterHarness(TestData.Snapshot(
            memory: memory,
            gearSlots: TestData.GearSlots()));
        CharacterViewModel vm = harness.Vm;

        Assert.Equal(["New to PoE2", "Avoid boss spoilers"], vm.PlayerProfileBullets.Select(b => b.Text));
        Assert.True(vm.HasPlayerProfileBullets);
        Assert.False(vm.ShowPlayerProfileEmpty);
        Assert.Equal("Re-run interview", vm.PlayerProfileActionLabel);
        Assert.Equal("2 / 12 \u00b7 30 / 1200 chars", vm.PlayerProfileCounterText);
        Assert.False(vm.ShowPlayerProfileUndo);

        vm.NewPlayerProfileBulletText = "Keeps combat callouts short";
        vm.AddPlayerProfileBulletCommand.Execute(null);

        (string Profile, IReadOnlyList<string> Bullets, MemoryOrigin Origin) call =
            harness.Memory.PlayerProfileCalls[^1];
        Assert.Equal("poe2", call.Profile);
        Assert.Equal(MemoryOrigin.Ui, call.Origin);
        Assert.Equal(
            ["New to PoE2", "Avoid boss spoilers", "Keeps combat callouts short"],
            call.Bullets);
        Assert.Equal(string.Empty, vm.NewPlayerProfileBulletText);
        Assert.Equal(3, vm.PlayerProfileBullets.Count);
        Assert.True(vm.ShowPlayerProfileUndo);
        Assert.True(vm.UndoLastPlayerProfileCommand.CanExecute(null));
        Assert.Equal("Saved player profile", harness.LastToastMessage);

        vm.UndoLastPlayerProfileCommand.Execute(null);
        UndoCall undoCall = harness.Memory.UndoCalls[^1];
        Assert.Equal("poe2", undoCall.ProfileKey);
        Assert.Equal(5, undoCall.Rev);
        Assert.Equal(MemoryOrigin.Ui, undoCall.Origin);
        Assert.False(vm.ShowPlayerProfileUndo);
        Assert.False(vm.UndoLastPlayerProfileCommand.CanExecute(null));

        vm.PlayerProfileBullets[0].RemoveCommand.Execute(null);
        Assert.Equal(
            ["Avoid boss spoilers", "Keeps combat callouts short"],
            harness.Memory.PlayerProfileCalls[^1].Bullets);
        Assert.Equal(2, vm.PlayerProfileBullets.Count);

        harness.Events.Emit(new UiMemoryUpdatedEvent(
            memory with { PlayerProfile = ["Only one bullet"] },
            [],
            null,
            HandoffProvided: false,
            Handoff: null));
        Assert.Equal(["Only one bullet"], vm.PlayerProfileBullets.Select(b => b.Text));
        Assert.Equal("1 / 12 \u00b7 15 / 1200 chars", vm.PlayerProfileCounterText);

        harness.Events.Emit(new UiMemoryUpdatedEvent(
            memory with { PlayerProfile = [] },
            [],
            null,
            HandoffProvided: false,
            Handoff: null));
        Assert.True(vm.ShowPlayerProfileEmpty);
        Assert.Equal("Personalize profile", vm.PlayerProfileActionLabel);

        harness.Events.Emit(new UiProfileChangedEvent("general", TestData.Profiles(), 0, 20));
        Assert.Empty(vm.PlayerProfileBullets);
        Assert.Equal("Personalize profile", vm.PlayerProfileActionLabel);
    }

    [Fact]
    public void Player_profile_validation_errors_stay_inline_and_keep_draft()
    {
        List<string> twelve = Enumerable.Range(1, 12).Select(index => $"Preference {index}").ToList();
        MemoryView memory = TestData.Poe2Memory() with { PlayerProfile = twelve };
        using var harness = new CharacterHarness(TestData.Snapshot(
            memory: memory,
            gearSlots: TestData.GearSlots()));
        CharacterViewModel vm = harness.Vm;

        vm.NewPlayerProfileBulletText = "One more preference";
        vm.AddPlayerProfileBulletCommand.Execute(null);

        Assert.True(vm.HasPlayerProfileError);
        Assert.Equal("Player profile must have at most 12 bullets.", vm.PlayerProfileError);
        Assert.Equal("One more preference", vm.NewPlayerProfileBulletText);
        Assert.Empty(harness.Memory.PlayerProfileCalls);

        MemoryView empty = TestData.Poe2Memory();
        var fresh = new CharacterHarness(TestData.Snapshot(
            memory: empty,
            gearSlots: TestData.GearSlots()));
        try
        {
            fresh.Vm.NewPlayerProfileBulletText = "Use Spark \u2014 always";
            fresh.Vm.AddPlayerProfileBulletCommand.Execute(null);
            Assert.Equal("Player profile bullet must not contain em dashes.", fresh.Vm.PlayerProfileError);
            Assert.Empty(fresh.Memory.PlayerProfileCalls);

            fresh.Vm.NewPlayerProfileBulletText = "Uses `Spark` for clear";
            Assert.False(fresh.Vm.HasPlayerProfileError);
            fresh.Vm.AddPlayerProfileBulletCommand.Execute(null);
            Assert.Equal("Player profile bullet must not contain backticks.", fresh.Vm.PlayerProfileError);
            Assert.Equal("Uses `Spark` for clear", fresh.Vm.NewPlayerProfileBulletText);

            fresh.Vm.NewPlayerProfileBulletText = "Uses Spark for clear";
            fresh.Vm.AddPlayerProfileBulletCommand.Execute(null);
            Assert.False(fresh.Vm.HasPlayerProfileError);
            Assert.Equal(string.Empty, fresh.Vm.NewPlayerProfileBulletText);
            Assert.Single(fresh.Vm.PlayerProfileBullets);
        }
        finally
        {
            fresh.Dispose();
        }
    }

    [Fact]
    public void Player_profile_service_failure_reports_toast_and_keeps_draft()
    {
        using var harness = new CharacterHarness(TestData.Snapshot(
            memory: TestData.Poe2Memory(),
            gearSlots: TestData.GearSlots()));
        CharacterViewModel vm = harness.Vm;
        harness.Memory.PlayerProfileError = new InvalidOperationException("disk full");

        vm.NewPlayerProfileBulletText = "Avoid spoilers";
        vm.AddPlayerProfileBulletCommand.Execute(null);

        Assert.Equal("Could not update player profile: disk full", harness.LastToastMessage);
        Assert.Equal(ToastKind.Error, harness.LastToastKind);
        Assert.Equal("Avoid spoilers", vm.NewPlayerProfileBulletText);
        Assert.Empty(vm.PlayerProfileBullets);
    }

    [Fact]
    public void Player_profile_interview_command_raises_event_and_disables_while_starting()
    {
        using var harness = new CharacterHarness(TestData.Snapshot(
            memory: TestData.Poe2Memory(),
            gearSlots: TestData.GearSlots()));
        CharacterViewModel vm = harness.Vm;
        int requested = 0;
        vm.InterviewRequested += () => requested++;

        Assert.True(vm.StartInterviewCommand.CanExecute(null));
        vm.StartInterviewCommand.Execute(null);
        Assert.Equal(1, requested);

        vm.Update(TestData.Snapshot(
            state: UiState.Starting,
            memory: null,
            gearSlots: []));
        Assert.False(vm.StartInterviewCommand.CanExecute(null));
        vm.StartInterviewCommand.Execute(null);
        Assert.Equal(1, requested);
    }

    [Fact]
    public void Character_update_marshals_when_dispatcher_reports_no_access()
    {
        var dispatcher = new DeferredUiDispatcher();
        using var harness = new CharacterHarness(
            TestData.Snapshot(memory: TestData.Poe2Memory(), gearSlots: TestData.GearSlots()),
            dispatcher: dispatcher);
        Assert.True(dispatcher.PendingCount > 0);
        Assert.Empty(harness.Vm.HandoffSections);

        dispatcher.Drain();
        Assert.Equal(4, harness.Vm.HandoffSections.Count);
        Assert.True(harness.Vm.HandoffSections[0].IsEmpty);

        harness.Vm.Update(TestData.Snapshot(
            memory: TestData.Poe2Memory(),
            handoff: TestData.Handoff(),
            gearSlots: TestData.GearSlots()));
        Assert.True(dispatcher.PendingCount > 0);
        Assert.True(harness.Vm.HandoffSections[0].IsEmpty);

        dispatcher.Drain();
        Assert.Equal(
            ["Finish Act 3 and reach level 45."],
            harness.Vm.HandoffSections[0].Items);
    }

    [Fact]
    public async Task Character_event_bus_update_from_background_worker_waits_for_explicit_drain()
    {
        var dispatcher = new DrainingUiDispatcher();
        UiSnapshot initial = TestData.Snapshot(
            memory: TestData.Poe2Memory(),
            handoff: null,
            gearSlots: TestData.GearSlots());
        var bus = new UiEventBus(initial);
        using var harness = new CharacterHarness(initial, dispatcher: dispatcher, eventSource: bus);
        dispatcher.Drain();
        Assert.True(harness.Vm.HandoffSections[0].IsEmpty);
        var queued = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        dispatcher.WorkEnqueued += () => queued.TrySetResult();

        bus.EmitMemoryUpdated(
            TestData.Poe2Memory(),
            [],
            handoffProvided: true,
            handoff: TestData.Handoff());

        await queued.Task.WaitAsync(TimeSpan.FromSeconds(2));

        Assert.True(
            dispatcher.PendingCount > 0,
            "Background event-bus updates must be queued for UI-thread draining.");
        Assert.True(harness.Vm.HandoffSections[0].IsEmpty);
        dispatcher.Drain();
        Assert.Equal(
            ["Finish Act 3 and reach level 45."],
            harness.Vm.HandoffSections[0].Items);
    }

    [Fact]
    public void Queued_update_is_noop_after_dispose()
    {
        var dispatcher = new DeferredUiDispatcher();
        using var harness = new CharacterHarness(
            TestData.Snapshot(memory: TestData.Poe2Memory(), gearSlots: TestData.GearSlots()),
            dispatcher: dispatcher);
        dispatcher.Drain();
        Assert.True(harness.Vm.HandoffSections[0].IsEmpty);
        int notifications = 0;
        harness.Vm.PropertyChanged += (_, _) => Interlocked.Increment(ref notifications);

        harness.Vm.Update(TestData.Snapshot(
            memory: TestData.Poe2Memory(),
            handoff: TestData.Handoff(),
            gearSlots: TestData.GearSlots()));
        Assert.True(dispatcher.PendingCount > 0);

        harness.Vm.Dispose();
        int notificationsAfterDispose = Volatile.Read(ref notifications);
        dispatcher.Drain();

        Assert.Equal(notificationsAfterDispose, Volatile.Read(ref notifications));
        Assert.True(harness.Vm.HandoffSections[0].IsEmpty);
    }

    [Fact]
    public void Queued_refresh_from_memory_is_noop_after_dispose()
    {
        var dispatcher = new DeferredUiDispatcher();
        using var harness = new CharacterHarness(
            TestData.Snapshot(memory: TestData.Poe2Memory(), gearSlots: TestData.GearSlots()),
            dispatcher: dispatcher);
        dispatcher.Drain();
        harness.Memory.ViewResult = TestData.Poe2Memory();
        MethodInfo refresh = typeof(CharacterViewModel).GetMethod(
            "RefreshFromMemoryAfterExternalMutation",
            BindingFlags.Instance | BindingFlags.NonPublic)!;
        Assert.NotNull(refresh);
        int notifications = 0;
        harness.Vm.PropertyChanged += (_, _) => Interlocked.Increment(ref notifications);

        refresh.Invoke(harness.Vm, null);
        Assert.True(dispatcher.PendingCount > 0);

        harness.Vm.Dispose();
        int notificationsAfterDispose = Volatile.Read(ref notifications);
        dispatcher.Drain();

        Assert.Equal(notificationsAfterDispose, Volatile.Read(ref notifications));
        Assert.True(harness.Vm.HandoffSections[0].IsEmpty);
    }

    [Fact]
    public void Stale_queued_update_does_not_overwrite_newer_synchronous_update()
    {
        var dispatcher = new DeferredUiDispatcher();
        using var harness = new CharacterHarness(
            TestData.Snapshot(memory: TestData.Poe2Memory(), gearSlots: TestData.GearSlots()),
            dispatcher: dispatcher);
        dispatcher.Drain();

        HandoffInfo stale = TestData.Handoff() with { CurrentGoal = ["Stale goal"] };
        HandoffInfo fresh = TestData.Handoff() with { CurrentGoal = ["Fresh goal"] };
        dispatcher.AllowAccess = false;
        harness.Vm.Update(TestData.Snapshot(
            memory: TestData.Poe2Memory(),
            handoff: stale,
            gearSlots: TestData.GearSlots()));
        Assert.True(dispatcher.PendingCount > 0);

        dispatcher.AllowAccess = true;
        harness.Vm.Update(TestData.Snapshot(
            memory: TestData.Poe2Memory(),
            handoff: fresh,
            gearSlots: TestData.GearSlots()));
        Assert.Equal(["Fresh goal"], harness.Vm.HandoffSections[0].Items);

        dispatcher.AllowAccess = false;
        dispatcher.Drain();
        Assert.Equal(["Fresh goal"], harness.Vm.HandoffSections[0].Items);
    }
}

internal static class TestData
{
    public static IReadOnlyList<ProfileSummary> Profiles() =>
    [
        new ProfileSummary { Key = "poe2", DisplayName = "Path of Exile 2" },
        new ProfileSummary { Key = "general", DisplayName = "General Gaming" },
    ];

    public static UiSnapshot Snapshot(
        MemoryView? memory = null,
        HandoffInfo? handoff = null,
        UiState state = UiState.Ready,
        string activeProfile = "poe2",
        IReadOnlyList<GearSlotInfo>? gearSlots = null)
    {
        return new UiSnapshot
        {
            State = state,
            ActiveProfile = activeProfile,
            Profiles = Profiles(),
            Memory = memory,
            Handoff = handoff,
            GearSlots = gearSlots ?? [],
        };
    }

    public static MemoryView Poe2Memory() => new()
    {
        Profile = "poe2",
        SchemaKey = "poe2",
        Rev = 4,
        Sections = ["gear", "skills", "passives", "character", "goals", "notes"],
        Character = new CharacterInfoView
        {
            Name = "Herrocem",
            CharClass = "Witch",
            Ascendancy = "Lich",
            Level = 42,
            League = "Standard",
        },
        Passives = new PassivesView(),
        UpdatedAt = "",
    };

    public static MemoryView GenericMemory() => new()
    {
        Profile = "general",
        SchemaKey = "generic",
        Rev = 2,
        Sections = ["character", "loadout", "goals", "notes"],
        Character = new CharacterInfoView { Summary = "Level 30 stealth archer" },
        Passives = null,
        UpdatedAt = "",
    };

    public static SkillView Skill(
        string name,
        string kind = "active",
        int? level = 14,
        IReadOnlyList<string>? supports = null,
        string source = "screenshot",
        string updatedAt = "") => new()
    {
        Name = name,
        Kind = kind,
        Level = level,
        Supports = supports ?? [],
        Source = source,
        UpdatedAt = updatedAt,
    };

    public static HandoffInfo Handoff() => new()
    {
        Profile = "poe2",
        CreatedAt = "2026-12-16T14:12:00Z",
        TurnsSummarized = 16,
        Reason = CompactionReason.TurnLimit,
        CurrentGoal = ["Finish Act 3 and reach level 45."],
        RecentDecisions = ["Dark Effigy replaces Volcano."],
        OpenQuestions = ["Is the Chiming Staff swap worth it?"],
        ActiveWarnings = ["Chaos resistance is negative."],
        Stale = false,
    };

    public static MemoryHistoryEntry HistoryEntry(
        int rev,
        MemoryOrigin origin = MemoryOrigin.Agent,
        string summary = "Updated Weapon",
        IReadOnlyList<ChangeKind>? kinds = null,
        bool undone = false,
        bool undoable = true,
        string ts = "") => new()
    {
        Rev = rev,
        Ts = ts,
        Origin = origin,
        Summary = summary,
        Kinds = kinds ?? [ChangeKind.Gear],
        Undone = undone,
        Undoable = undoable,
    };

    public static IReadOnlyList<GearSlotInfo> GearSlots()
    {
        var slots = new List<GearSlotInfo>
        {
            Slot("Weapon", "equipment"),
            Slot("Weapon Swap", "equipment", new GearSlotInfo
            {
                Occupied = true,
                Name = "Brimstone Weaver",
                BaseType = "Withered Wand",
                ItemClass = "Wands",
                Rarity = "Rare",
                RawText = "Item Class: Wands\nRarity: Rare\nBrimstone Weaver\nWithered Wand",
                SummaryLines = ["+2 to Level of all Chaos Spell Skills"],
            }),
            Slot("Offhand", "equipment"),
            Slot("Offhand Swap", "equipment", new GearSlotInfo
            {
                Occupied = true,
                Name = "Dread Chime",
                BaseType = "Chiming Staff",
                ItemClass = "Staves",
                Rarity = "Rare",
                RawText = "Item Class: Staves\nRarity: Rare\nDread Chime\nChiming Staff",
                SummaryLines = [],
            }),
            Slot("Helm", "equipment"),
            Slot("Body Armour", "equipment"),
            Slot("Gloves", "equipment"),
            Slot("Boots", "equipment"),
            Slot("Amulet", "equipment"),
            Slot("Left Ring", "equipment"),
            Slot("Right Ring", "equipment"),
            Slot("Belt", "equipment"),
            Slot("Life Flask", "flasks_charms"),
            Slot("Mana Flask", "flasks_charms"),
            Slot("Charm 1", "flasks_charms"),
            Slot("Charm 2", "flasks_charms"),
            Slot("Charm 3", "flasks_charms"),
        };
        return slots;
    }

    public static GearSlotInfo Slot(string slot, string group, GearSlotInfo? overrides = null)
    {
        return new GearSlotInfo
        {
            Slot = slot,
            Group = group,
            Occupied = overrides?.Occupied ?? false,
            Name = overrides?.Name ?? "",
            BaseType = overrides?.BaseType ?? "",
            ItemClass = overrides?.ItemClass ?? "",
            Rarity = overrides?.Rarity ?? "",
            RawText = overrides?.RawText ?? "",
            SummaryLines = overrides?.SummaryLines ?? [],
        };
    }
}

internal sealed class NoopDisposable : IDisposable
{
    public void Dispose()
    {
    }
}

internal sealed class CharacterHarness : IDisposable
{
    public CharacterHarness(
        UiSnapshot snapshot,
        FakeMemoryService? memory = null,
        FakeOrchestrator? orchestrator = null,
        bool nullMemory = false,
        SoulStore? soulStore = null,
        Pob2BuildViewModel? pob2Build = null,
        GuidesViewModel? guidesViewModel = null,
        IUiDispatcher? dispatcher = null,
        IUiEventSource? eventSource = null)
    {
        Dispatcher = dispatcher ?? new ImmediateUiDispatcher();
        Toasts = new ToastService(Dispatcher, timerFactory: (_, _) => new NoopDisposable());
        Memory = memory ?? new FakeMemoryService();
        Orchestrator = orchestrator ?? new FakeOrchestrator();
        Clipboard = new FakeClipboard();
        Events = new FakeEventSource { Snapshot = snapshot };
        Vm = new CharacterViewModel(
            Dispatcher,
            Toasts,
            Orchestrator,
            nullMemory ? null : Memory,
            Clipboard,
            eventSource ?? Events,
            pob2Build: pob2Build,
            soulStore: soulStore,
            guidesViewModel: guidesViewModel);
    }

    public IUiDispatcher Dispatcher { get; }

    public ToastService Toasts { get; }

    public FakeMemoryService Memory { get; }

    public FakeOrchestrator Orchestrator { get; }

    public FakeClipboard Clipboard { get; }

    public FakeEventSource Events { get; }

    public CharacterViewModel Vm { get; }

    public string LastToastMessage => Toasts.Toasts.LastOrDefault()?.Message ?? "";

    public ToastKind LastToastKind => Toasts.Toasts.LastOrDefault()?.Kind ?? ToastKind.Info;

    public void Dispose()
    {
        Vm.Dispose();
        Toasts.Dispose();
    }
}

file sealed class DeferredUiDispatcher : IUiDispatcher
{
    private readonly Queue<Action> _pending = new();
    private bool _draining;

    public int PendingCount => _pending.Count;

    public bool AllowAccess { get; set; }

    public bool CheckAccess() => _draining || AllowAccess;

    public void BeginInvoke(Action action)
    {
        ArgumentNullException.ThrowIfNull(action);
        _pending.Enqueue(action);
    }

    public void Drain()
    {
        while (_pending.Count > 0)
        {
            Action action = _pending.Dequeue();
            _draining = true;
            try
            {
                action();
            }
            finally
            {
                _draining = false;
            }
        }
    }

    public Task InvokeAsync(Action action)
    {
        ArgumentNullException.ThrowIfNull(action);
        action();
        return Task.CompletedTask;
    }

    public Task InvokeAsync(Func<Task> action)
    {
        ArgumentNullException.ThrowIfNull(action);
        return action();
    }

    public Task<T> InvokeAsync<T>(Func<T> action)
    {
        ArgumentNullException.ThrowIfNull(action);
        return Task.FromResult(action());
    }

    public Task<T> InvokeAsync<T>(Func<Task<T>> action)
    {
        ArgumentNullException.ThrowIfNull(action);
        return action();
    }
}

internal sealed class FakeEventSource : IUiEventSource
{
    private readonly List<Action<UiEvent>> _subscribers = [];

    public UiSnapshot Snapshot { get; set; } = new();

    public IDisposable Subscribe(Action<UiEvent> onEvent, SynchronizationContext? context = null)
    {
        _subscribers.Add(onEvent);
        return new NoopDisposable();
    }

    public void Emit(UiEvent evt)
    {
        if (evt is UiSnapshotEvent snapshot)
        {
            Snapshot = snapshot.Snapshot;
        }

        foreach (Action<UiEvent> subscriber in _subscribers.ToArray())
        {
            subscriber(evt);
        }
    }
}

internal sealed class FakeClipboard : IClipboard
{
    public string? Text { get; set; }

    public Exception? ReadError { get; set; }

    public Exception? WriteError { get; set; }

    public int? LastReadThreadId { get; private set; }

    public int? LastWriteThreadId { get; private set; }

    public List<string> Writes { get; } = [];

    public string? ReadText(int maxChars = 12000)
    {
        LastReadThreadId = Environment.CurrentManagedThreadId;
        if (ReadError is not null)
        {
            throw ReadError;
        }

        return Text;
    }

    public void WriteText(string text)
    {
        LastWriteThreadId = Environment.CurrentManagedThreadId;
        if (WriteError is not null)
        {
            throw WriteError;
        }

        Writes.Add(text);
    }
}

internal sealed record AppliedCall(string ProfileKey, OpsRequest Request, MemoryOrigin Origin);

internal sealed record UndoCall(string ProfileKey, int? Rev, MemoryOrigin Origin);

internal class FakeMemoryService : IMemoryService
{
    public List<AppliedCall> Applied { get; } = [];

    public List<UndoCall> UndoCalls { get; } = [];

    public List<(string Profile, string? Skill, SkillSupportMutationKind Kind, string Support, string? Replacement, string? Reason, IntentOrigin? ReasonOrigin, MemoryOrigin Origin)> SkillSupportMutationCalls { get; } = [];

    public List<(string Profile, IReadOnlyList<string> Bullets, MemoryOrigin Origin)> PlayerProfileCalls { get; } = [];

    public List<(string Profile, string Fact, string? Date, MemoryOrigin Origin)> AddFactCalls { get; } = [];

    public List<(string Profile, string Match, MemoryOrigin Origin)> ForgetFactCalls { get; } = [];

    public List<(string Profile, string Match, string Fact, string? Date, MemoryOrigin Origin)> ReplaceFactCalls { get; } = [];

    public List<(string Profile, string Slug, string Content, MemoryOrigin Origin)> WriteTopicCalls { get; } = [];

    public List<(string Profile, string Slug, MemoryOrigin Origin)> RemoveTopicCalls { get; } = [];

    public List<(string Profile, string Entry, string? Date, MemoryOrigin Origin)> AppendJournalCalls { get; } = [];

    public List<(string Profile, string Query, int Limit)> SearchCalls { get; } = [];

    public List<(string Profile, string Query, MemorySearchFilter Filter)> SearchFilterCalls { get; } = [];

    public Dictionary<string, string> FileContents { get; } = new(StringComparer.OrdinalIgnoreCase);

    public IReadOnlyList<MemorySearchHit> SearchHits { get; set; } = [];

    public Exception? MemoryActionError { get; set; }

    public Exception? ReadFileError { get; set; }

    public Exception? SearchError { get; set; }

    public ApplyResult NextMemoryResult { get; set; } = new()
    {
        Rev = 8,
        Summary = "Saved memory",
    };

    public IReadOnlyList<string> PlayerProfileBullets { get; set; } = [];

    public Exception? PlayerProfileError { get; set; }

    public List<(string Profile, int Limit)> HistoryCalls { get; } = [];

    public List<(string Profile, MemoryOrigin Origin)> ClearHandoffCalls { get; } = [];

    public ApplyResult NextApplyResult { get; set; } = new()
    {
        Rev = 5,
        Summary = "Updated character memory",
    };

    public ApplyResult NextUndoResult { get; set; } = new()
    {
        Rev = 6,
        Summary = "Undid revision",
    };

    public ApplyResult? NextClearHandoffResult { get; set; } = new()
    {
        Rev = 7,
        Summary = "Cleared session handoff",
    };

    public IReadOnlyList<MemoryHistoryEntry> HistoryEntries { get; set; } = [];

    public Exception? ApplyError { get; set; }

    public Exception? UndoError { get; set; }

    public Exception? HistoryError { get; set; }

    public Exception? ClearHandoffError { get; set; }

    public Action? OnHistory { get; set; }

    public Action? OnUndo { get; set; }

    public MemoryView ViewResult { get; set; } = new();

    public IReadOnlyList<GearSlotInfo> GearSlotsResult { get; set; } = [];

    public void SetNextApplySummary(string summary)
    {
        NextApplyResult = NextApplyResult with { Summary = summary };
    }

    public void SetNextUndoResult(ApplyResult result)
    {
        NextUndoResult = result;
    }

    public void SetNextClearHandoffResult(ApplyResult? result)
    {
        NextClearHandoffResult = result;
    }

    public virtual MemoryView View(string profileKey) => ViewResult;

    public IReadOnlyList<GearSlotInfo> GearSlots(string profileKey) => GearSlotsResult;

    public virtual ApplyResult Apply(string profileKey, OpsRequest request, MemoryOrigin origin, string? sessionId = null)
    {
        Applied.Add(new AppliedCall(profileKey, request, origin));
        if (ApplyError is not null)
        {
            throw ApplyError;
        }

        return NextApplyResult;
    }

    public IReadOnlyList<string> GetPlayerProfile(string profileKey) => PlayerProfileBullets;

    public IReadOnlyList<MemoryFactLine> GetMemoryFacts(string profileKey) => [];

    public IReadOnlyList<MemoryFileEntry> ListMemoryFiles(string profileKey) => [];

    public string ReadMemoryFile(string profileKey, string target)
    {
        if (ReadFileError is not null)
        {
            throw ReadFileError;
        }

        return FileContents.TryGetValue(target, out string? content) ? content : string.Empty;
    }

    public IReadOnlyList<MemorySearchHit> SearchMemory(string profileKey, string query, int limit = 20)
    {
        SearchCalls.Add((profileKey, query, limit));
        if (SearchError is not null)
        {
            throw SearchError;
        }

        return SearchHits.Take(limit).ToArray();
    }

    public IReadOnlyList<MemorySearchHit> Search(
        string profileKey,
        string query,
        MemorySearchFilter filter)
    {
        MemorySearchFilter effective = filter ?? new MemorySearchFilter();
        SearchFilterCalls.Add((profileKey, query, effective));
        return SearchMemory(profileKey, query, effective.MaxResults);
    }

    public ApplyResult AddMemoryFact(
        string profileKey,
        string fact,
        string? date = null,
        MemoryOrigin origin = MemoryOrigin.Ui,
        string? sessionId = null)
    {
        AddFactCalls.Add((profileKey, fact, date, origin));
        if (MemoryActionError is not null)
        {
            throw MemoryActionError;
        }

        return NextMemoryResult;
    }

    public ApplyResult ForgetMemoryFact(
        string profileKey,
        string match,
        MemoryOrigin origin = MemoryOrigin.Ui,
        string? sessionId = null)
    {
        ForgetFactCalls.Add((profileKey, match, origin));
        if (MemoryActionError is not null)
        {
            throw MemoryActionError;
        }

        return NextMemoryResult;
    }

    public ApplyResult ReplaceMemoryFact(
        string profileKey,
        string match,
        string fact,
        string? date = null,
        MemoryOrigin origin = MemoryOrigin.Ui,
        string? sessionId = null)
    {
        ReplaceFactCalls.Add((profileKey, match, fact, date, origin));
        if (MemoryActionError is not null)
        {
            throw MemoryActionError;
        }

        return NextMemoryResult;
    }

    public ApplyResult WriteMemoryTopic(
        string profileKey,
        string slug,
        string content,
        MemoryOrigin origin = MemoryOrigin.Ui,
        string? sessionId = null)
    {
        WriteTopicCalls.Add((profileKey, slug, content, origin));
        if (MemoryActionError is not null)
        {
            throw MemoryActionError;
        }

        FileContents[slug + ".md"] = content;
        return NextMemoryResult;
    }

    public ApplyResult RemoveMemoryTopic(
        string profileKey,
        string slug,
        MemoryOrigin origin = MemoryOrigin.Ui,
        string? sessionId = null)
    {
        RemoveTopicCalls.Add((profileKey, slug, origin));
        if (MemoryActionError is not null)
        {
            throw MemoryActionError;
        }

        FileContents.Remove(slug + ".md");
        return NextMemoryResult;
    }

    public ApplyResult AppendJournalEntry(
        string profileKey,
        string entry,
        string? date = null,
        MemoryOrigin origin = MemoryOrigin.Ui,
        string? sessionId = null)
    {
        AppendJournalCalls.Add((profileKey, entry, date, origin));
        if (MemoryActionError is not null)
        {
            throw MemoryActionError;
        }

        if (!string.IsNullOrEmpty(date))
        {
            string key = $"journal/{date[..7]}.md";
            string existing = FileContents.TryGetValue(key, out string? current) ? current : "";
            string line = $"- {date} {entry}";
            bool duplicate = existing
                .Split('\n')
                .Select(item => item.TrimEnd('\r').Trim())
                .Any(item => string.Equals(item, line, StringComparison.Ordinal));
            if (!duplicate)
            {
                string prefix = existing.Length > 0 && existing[^1] != '\n'
                    ? existing + "\n"
                    : existing;
                FileContents[key] = prefix + line + "\n";
            }
        }

        return NextMemoryResult;
    }

    public ApplyResult SetPlayerProfile(
        string profileKey,
        IReadOnlyList<string> bullets,
        MemoryOrigin origin = MemoryOrigin.Ui,
        string? sessionId = null)
    {
        PlayerProfileCalls.Add((profileKey, bullets.ToArray(), origin));
        if (PlayerProfileError is not null)
        {
            throw PlayerProfileError;
        }

        PlayerProfileBullets = bullets.ToArray();
        int rev = NextApplyResult.Rev > 0 ? NextApplyResult.Rev : 5;
        string label = bullets.Count == 0 ? "Cleared player profile" : "Saved player profile";
        return NextApplyResult with
        {
            Rev = rev,
            Summary = label,
            Changes =
            [
                new ChangeSummary
                {
                    Kind = ChangeKind.PlayerProfile,
                    Label = label,
                    Rev = rev,
                    Origin = origin,
                    Undoable = true,
                },
            ],
        };
    }

    public virtual ApplyResult Undo(string profileKey, int? rev = null, MemoryOrigin origin = MemoryOrigin.Undo)
    {
        UndoCalls.Add(new UndoCall(profileKey, rev, origin));
        OnUndo?.Invoke();
        if (UndoError is not null)
        {
            throw UndoError;
        }

        return NextUndoResult;
    }

    public virtual SkillSupportMutationResult MutateSkillSupport(
        string profileKey,
        string? skillName,
        SkillSupportMutationKind kind,
        string supportGem,
        string? replacementGem = null,
        string? reason = null,
        FactConfidence confidence = FactConfidence.Confirmed,
        string source = "chat",
        IntentOrigin? reasonOrigin = null,
        MemoryOrigin origin = MemoryOrigin.Ui,
        string? sessionId = null,
        bool dryRun = false)
    {
        SkillSupportMutationCalls.Add((
            profileKey,
            skillName,
            kind,
            supportGem,
            replacementGem,
            reason,
            reasonOrigin,
            origin));
        return new SkillSupportMutationResult
        {
            Succeeded = false,
            Question = "Skill support mutations are not configured.",
        };
    }

    public IReadOnlyList<MemoryHistoryEntry> History(string profileKey, int limit = 20)
    {
        HistoryCalls.Add((profileKey, limit));
        OnHistory?.Invoke();
        if (HistoryError is not null)
        {
            throw HistoryError;
        }

        return HistoryEntries;
    }

    public HandoffInfo? GetHandoff(string profileKey) => null;

    public ApplyResult WriteHandoff(string profileKey, Handoff handoff, MemoryOrigin origin = MemoryOrigin.Compaction)
    {
        return NextApplyResult;
    }

    public ApplyResult? ClearHandoff(string profileKey, MemoryOrigin origin)
    {
        ClearHandoffCalls.Add((profileKey, origin));
        if (ClearHandoffError is not null)
        {
            throw ClearHandoffError;
        }

        return NextClearHandoffResult;
    }

    public IReadOnlyList<string> RenderPromptParts(string profileKey, string liveCharacter = "") => [];

    public string RenderUpdateContext(string profileKey, IReadOnlySet<ChangeKind> kinds) => "";

    public void BeginTurn(TurnContext ctx)
    {
    }

    public void EndTurn(string turnId)
    {
    }

    public void BindSession(string sessionId, string profileKey)
    {
    }

    public string? SessionProfile(string sessionId) => null;

    public MemoryEvent? Reconcile(string profileKey) => null;

    public void AddListener(Action<MemoryEvent> listener)
    {
    }

    public void Close()
    {
    }

    public void Dispose()
    {
    }
}

internal sealed class FakeOrchestrator : IOrchestrator
{
    public CopilotOrchestratorSnapshot Snapshot { get; } = new();

    public IReadOnlyList<GearSlotInfo> GearSlots { get; set; } = [];

    public List<string> StagedTexts { get; } = [];

    public Exception? StageError { get; set; }

    public GearSaveResult SaveGearResult { get; set; } = new()
    {
        Saved = true,
        Slot = "Weapon Swap",
        ItemName = "Brimstone Weaver",
    };

    public bool RemoveGearSlotResult { get; set; } = true;

    public int SaveGearCalls { get; private set; }

    public List<string> RemovedGearSlots { get; } = [];

    public Task StartAsync(CancellationToken ct) => Task.CompletedTask;

    public Task HandlePttAsync(PttEvent evt) => Task.CompletedTask;

    public Task HandleActionAsync(ActionEvent evt) => Task.CompletedTask;

    public int StageClipboardText(string text)
    {
        if (StageError is not null)
        {
            throw StageError;
        }

        StagedTexts.Add(text);
        return StagedTexts.Count;
    }

    public bool RemoveStagedItem(string itemId) => false;

    public void ClearStaging()
    {
    }

    public StagingState GetStagingState() => new();

    public IReadOnlyList<GearSlotInfo> GetGearSlots() => GearSlots;

    public Task<GearSaveResult> SaveGearFromClipboardAsync(CancellationToken ct = default)
    {
        SaveGearCalls++;
        return Task.FromResult(SaveGearResult);
    }

    public Task<bool> RemoveGearSlotAsync(string slot, CancellationToken ct = default)
    {
        RemovedGearSlots.Add(slot);
        return Task.FromResult(RemoveGearSlotResult);
    }

    public Task<string> RequestCompactionAsync(CompactionReason reason, string when = "now")
    {
        return Task.FromResult("done");
    }

    public Task<GameProfile> SwitchProfileToAsync(string key)
    {
        return Task.FromResult(new GameProfile(key, key));
    }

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
