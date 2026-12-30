using System.Text.Json.Nodes;
using System.Windows.Input;
using Backseat.App.Infrastructure;
using Backseat.App.ViewModels;
using Backseat.Core.Contracts;
using Backseat.Core.Memory;
using Backseat.Core.Poe2;
using Xunit;

namespace Backseat.App.Tests.Ui;

public sealed class MyBuildViewModelTests
{
    [Fact]
    public void Removing_arcane_tempo_from_spark_is_scoped_undoable_and_persists_across_reload()
    {
        MemoryView memory = SparkAndWarpMemory(
            sparkSupports: ["Arcane Tempo", "Controlled Destruction"],
            warpSupports: ["Arcane Tempo", "Faster Casting"]);
        var service = new StatefulBuildMemoryService(memory);
        using var harness = new CharacterHarness(
            TestData.Snapshot(memory: memory, gearSlots: TestData.GearSlots()),
            memory: service);
        CharacterViewModel vm = harness.Vm;

        Assert.True(vm.SelectTab("skills"));
        Assert.Equal("mybuild", vm.ActiveTabId);
        Assert.True(vm.IsMyBuildTabActive);
        Assert.Equal(2, vm.Skills.Count);
        SkillItemViewModel spark = vm.Skills.Single(item => item.Name == "Spark");
        SkillItemViewModel warp = vm.Skills.Single(item => item.Name == "Lightning Warp");
        Assert.Equal("From PoB2", spark.ConfidenceLabel);
        Assert.Equal(["Arcane Tempo", "Controlled Destruction"], spark.SupportChips.Select(chip => chip.Name).ToArray());

        spark.ToggleEditLinksCommand.Execute(null);
        Assert.True(spark.IsEditingLinks);
        Assert.False(warp.IsEditingLinks);
        Assert.Equal("Done", spark.EditLinksLabel);

        spark.SupportChips.Single(chip => chip.Name == "Arcane Tempo").RemoveCommand.Execute(null);

        (string Profile, string? Skill, SkillSupportMutationKind Kind, string Support, string? Replacement, string? Reason, IntentOrigin? ReasonOrigin, MemoryOrigin Origin) call =
            service.SkillSupportMutationCalls[^1];
        Assert.Equal("poe2", call.Profile);
        Assert.Equal("Spark", call.Skill);
        Assert.Equal(SkillSupportMutationKind.Remove, call.Kind);
        Assert.Equal("Arcane Tempo", call.Support);
        Assert.Equal(MemoryOrigin.Ui, call.Origin);
        Assert.Null(call.Replacement);

        spark = vm.Skills.Single(item => item.Name == "Spark");
        warp = vm.Skills.Single(item => item.Name == "Lightning Warp");
        Assert.Equal(["Controlled Destruction"], spark.SupportChips.Select(chip => chip.Name).ToArray());
        Assert.Equal(["Arcane Tempo", "Faster Casting"], warp.SupportChips.Select(chip => chip.Name).ToArray());
        Assert.True(spark.IsEditingLinks);
        Assert.Equal("Confirmed", spark.ConfidenceLabel);

        Assert.True(vm.MyBuild.ShowUndo);
        Assert.Equal("Removed Arcane Tempo from Spark (Lightning Warp unchanged)", vm.MyBuild.UndoText);
        int editRev = vm.MyBuild.UndoRev!.Value;
        Assert.Equal(service.State.Rev, editRev);
        Assert.Equal(editRev, vm.MyBuild.UndoRev);
        Assert.True(vm.MyBuild.UndoCommand.CanExecute(null));

        using var reloaded = new CharacterHarness(
            TestData.Snapshot(memory: service.View("poe2"), gearSlots: TestData.GearSlots()),
            memory: service);
        Assert.Equal(
            ["Controlled Destruction"],
            reloaded.Vm.Skills.Single(item => item.Name == "Spark").SupportChips.Select(chip => chip.Name).ToArray());
        Assert.Equal(
            ["Arcane Tempo", "Faster Casting"],
            reloaded.Vm.Skills.Single(item => item.Name == "Lightning Warp").SupportChips.Select(chip => chip.Name).ToArray());

        vm.SelectTab("gear");
        vm.SelectTab("skills");
        vm.MyBuild.UndoCommand.Execute(null);

        Assert.Equal(editRev, service.UndoCalls[^1].Rev);
        Assert.Equal(MemoryOrigin.Ui, service.UndoCalls[^1].Origin);
        Assert.False(vm.MyBuild.ShowUndo);
        Assert.Equal(
            ["Arcane Tempo", "Controlled Destruction"],
            vm.Skills.Single(item => item.Name == "Spark").SupportChips.Select(chip => chip.Name).ToArray());
        Assert.Equal(
            ["Arcane Tempo", "Faster Casting"],
            vm.Skills.Single(item => item.Name == "Lightning Warp").SupportChips.Select(chip => chip.Name).ToArray());
    }

    [Fact]
    public void Add_and_swap_support_record_player_stated_intent_and_second_edit_invalidates_prior_undo()
    {
        MemoryView memory = SparkAndWarpMemory(
            sparkSupports: ["Arcane Tempo"],
            warpSupports: ["Arcane Tempo"]);
        var service = new StatefulBuildMemoryService(memory);
        using var harness = new CharacterHarness(
            TestData.Snapshot(memory: memory, gearSlots: TestData.GearSlots()),
            memory: service);
        CharacterViewModel vm = harness.Vm;
        Assert.True(vm.SelectTab("skills"));

        SkillItemViewModel spark = vm.Skills.Single(item => item.Name == "Spark");
        spark.ToggleEditLinksCommand.Execute(null);
        spark.NewSupportText = "   ";
        spark.AddSupportCommand.Execute(null);
        Assert.Equal("Enter a support gem name.", harness.LastToastMessage);
        Assert.Empty(service.SkillSupportMutationCalls);

        spark = vm.Skills.Single(item => item.Name == "Spark");
        Assert.True(spark.IsEditingLinks);
        spark.NewSupportText = "Controlled Destruction";
        spark.NewSupportReason = "For clear speed";
        spark.AddSupportCommand.Execute(null);

        (string Profile, string? Skill, SkillSupportMutationKind Kind, string Support, string? Replacement, string? Reason, IntentOrigin? ReasonOrigin, MemoryOrigin Origin) addCall =
            service.SkillSupportMutationCalls[^1];
        Assert.Equal(SkillSupportMutationKind.Add, addCall.Kind);
        Assert.Equal("Controlled Destruction", addCall.Support);
        Assert.Equal("For clear speed", addCall.Reason);
        Assert.Equal(IntentOrigin.ExplicitPlayer, addCall.ReasonOrigin);
        Assert.Contains(
            service.State.Skills.Single(item => item.Name == "Spark").Supports,
            support => support == "Controlled Destruction");
        Assert.True(vm.MyBuild.ShowUndo);
        int firstRev = vm.MyBuild.UndoRev!.Value;
        Assert.Contains("Added Controlled Destruction", vm.MyBuild.UndoText);

        spark = vm.Skills.Single(item => item.Name == "Spark");
        Assert.True(spark.IsEditingLinks);
        spark.SelectedSwapSource = "Arcane Tempo";
        spark.SwapReplacementText = "Pierce";
        spark.SwapSupportCommand.Execute(null);

        (string Profile, string? Skill, SkillSupportMutationKind Kind, string Support, string? Replacement, string? Reason, IntentOrigin? ReasonOrigin, MemoryOrigin Origin) swapCall =
            service.SkillSupportMutationCalls[^1];
        Assert.Equal(SkillSupportMutationKind.Swap, swapCall.Kind);
        Assert.Equal("Arcane Tempo", swapCall.Support);
        Assert.Equal("Pierce", swapCall.Replacement);
        SkillView updatedSpark = service.State.Skills.Single(item => item.Name == "Spark");
        Assert.Contains("Pierce", updatedSpark.Supports);
        Assert.DoesNotContain("Arcane Tempo", updatedSpark.Supports);
        Assert.Contains(
            service.State.Skills.Single(item => item.Name == "Lightning Warp").Supports,
            support => support == "Arcane Tempo");

        int secondRev = vm.MyBuild.UndoRev!.Value;
        Assert.NotEqual(firstRev, secondRev);
        Assert.Contains("Swapped Arcane Tempo to Pierce", vm.MyBuild.UndoText);
        Assert.DoesNotContain("Added Controlled Destruction", vm.MyBuild.UndoText);

        MemoryView advanced = service.State with { Rev = service.State.Rev + 1 };
        harness.Events.Emit(new UiMemoryUpdatedEvent(advanced, [], null, HandoffProvided: false, Handoff: null));
        Assert.False(vm.MyBuild.ShowUndo);
        Assert.Equal("", vm.MyBuild.UndoText);
        Assert.False(vm.MyBuild.UndoCommand.CanExecute(null));
    }

    [Fact]
    public async Task Conflict_choice_keeps_my_edit_or_uses_pob2_through_memory_service()
    {
        MemoryView memory = SparkAndWarpMemory(
            sparkSupports: ["Arcane Tempo"],
            warpSupports: ["Arcane Tempo"]);
        var service = new StatefulBuildMemoryService(memory);
        var conflict = new BuildSyncConflict
        {
            Kind = "skill_supports",
            Target = "Spark",
            Field = "supports",
            ConfirmedValue = "Arcane Tempo",
            ObservedValue = "Arcane Tempo, Pierce",
            Message = "PoB2 snapshot has different supports for Spark; your Confirmed setup was kept.",
            SnapshotTimestampUtc = new DateTimeOffset(2026, 12, 16, 14, 12, 0, TimeSpan.Zero),
        };
        var snapshot = SparkSnapshot();
        var pob2Service = new TestPob2BuildService
        {
            Snapshot = snapshot,
            Reconciliation = new Pob2SnapshotSyncResult
            {
                Changed = false,
                Conflicts = [conflict],
                Summary = "PoB2 snapshot checked: preserved 1 Confirmed conflict(s)",
            },
        };
        var pob2Vm = new Pob2BuildViewModel(
            pob2Service,
            "poe2",
            pickXmlFile: () => @"C:\Builds\spark.xml",
            clock: new SystemClock(),
            memory: service);
        using var harness = new CharacterHarness(
            TestData.Snapshot(memory: memory, gearSlots: TestData.GearSlots()),
            memory: service,
            pob2Build: pob2Vm);

        await pob2Vm.ImportXmlCommand.ExecuteAsync();
        Assert.True(pob2Vm.HasConflicts);
        Assert.Single(pob2Vm.Conflicts);
        Assert.True(harness.Vm.MyBuild.HasPob2Conflicts);
        BuildSyncConflictViewModel item = pob2Vm.Conflicts[0];
        Assert.Equal("Spark", item.Target);
        Assert.Equal("Supports", item.KindLabel);
        Assert.Contains("Your edit: Arcane Tempo", item.ComparisonText);
        Assert.Contains("PoB2: Arcane Tempo, Pierce", item.ComparisonText);
        Assert.True(item.KeepMyEditCommand.CanExecute(null));
        Assert.True(item.UsePob2Command.CanExecute(null));

        item.KeepMyEditCommand.Execute(null);
        Assert.False(pob2Vm.HasConflicts);
        Assert.Single(service.Applied);
        JsonObject keepOp = service.Applied[^1].Request.Ops[0];
        Assert.Equal("skills.upsert", keepOp["op"]!.GetValue<string>());
        JsonObject keepSkill = keepOp["skills"]![0]!.AsObject();
        Assert.Equal("Spark", keepSkill["name"]!.GetValue<string>());
        Assert.Equal("confirmed", keepSkill["confidence"]!.GetValue<string>());
        Assert.Equal("Arcane Tempo", keepSkill["supports"]![0]!.GetValue<string>());
        Assert.Equal(MemoryOrigin.Ui, service.Applied[^1].Origin);

        pob2Vm.ApplyConflicts([conflict]);
        Assert.True(pob2Vm.HasConflicts);
        pob2Vm.Conflicts[0].UsePob2Command.Execute(null);
        Assert.False(pob2Vm.HasConflicts);
        Assert.Equal(2, service.Applied.Count);
        JsonObject useOp = service.Applied[^1].Request.Ops[0];
        JsonObject useSkill = useOp["skills"]![0]!.AsObject();
        Assert.Equal(
            ["Arcane Tempo", "Pierce"],
            useSkill["supports"]!.AsArray().Select(node => node!.GetValue<string>()).ToArray());
        Assert.Equal("confirmed", useSkill["confidence"]!.GetValue<string>());
        Assert.Contains(
            service.State.Skills.Single(skill => skill.Name == "Spark").Supports,
            support => support == "Pierce");
    }

    [Fact]
    public void Deviations_distinguish_origins_and_remove_in_one_click_without_guide_writeback()
    {
        SkillView spark = TestData.Skill("Spark", supports: ["Controlled Destruction"], source: "pob2")
            with
            {
                Confidence = FactConfidence.Confirmed,
                DeviationReason = "Dropped Arcane Tempo on Spark",
                IntentOrigin = IntentOrigin.ExplicitPlayer,
            };
        SkillView warp = TestData.Skill(
            "Lightning Warp",
            supports: ["Arcane Tempo", "Faster Casting"],
            source: "pob2");
        MemoryView memory = TestData.Poe2Memory() with
        {
            Skills = [spark, warp],
            Passives = new PassivesView
            {
                Keystones = [new PassiveNodeView { Name = "Mind Over Matter" }],
            },
            Notes =
            [
                new NoteView
                {
                    Id = "n-1",
                    Text = "Not using flasks",
                    Kind = "preference",
                    DeviationReason = "Skipping flasks",
                    IntentOrigin = IntentOrigin.Inferred,
                    Confidence = FactConfidence.Observed,
                },
            ],
            Deviations =
            [
                new BuildDeviationView
                {
                    Target = "Spark",
                    TargetKind = "skill",
                    Reason = "Dropped Arcane Tempo on Spark",
                    IntentOrigin = IntentOrigin.ExplicitPlayer,
                    Confidence = FactConfidence.Confirmed,
                },
                new BuildDeviationView
                {
                    Target = "Not using flasks",
                    TargetKind = "preference",
                    Reason = "Skipping flasks",
                    IntentOrigin = IntentOrigin.Inferred,
                    Confidence = FactConfidence.Observed,
                },
            ],
        };
        var service = new StatefulBuildMemoryService(memory);
        GuidesViewModel guidesVm = CreateLoadedGuides(ComparisonGuideMarkdown);
        using var harness = new CharacterHarness(
            TestData.Snapshot(memory: memory, gearSlots: TestData.GearSlots()),
            memory: service,
            guidesViewModel: guidesVm);

        Assert.Equal(2, harness.Vm.MyBuild.Deviations.Count);
        BuildDeviationViewModel playerStated = harness.Vm.MyBuild.Deviations[0];
        Assert.Equal("Intentional deviation: Dropped Arcane Tempo on Spark", playerStated.Label);
        Assert.Equal("Player stated", playerStated.OriginLabel);
        Assert.Equal("Spark", playerStated.Detail);
        Assert.True(playerStated.IsPlayerStated);
        BuildDeviationViewModel inferred = harness.Vm.MyBuild.Deviations[1];
        Assert.Equal("Inferred", inferred.OriginLabel);
        Assert.Equal("Not using flasks", inferred.Detail);
        Assert.True(inferred.IsInferred);

        // Read-only guide comparison: shows matches, missing nodes, and recorded deviations.
        BuildGuideComparisonViewModel comparison = Assert.IsType<BuildGuideComparisonViewModel>(harness.Vm.BuildComparison);
        Assert.True(comparison.HasComparison);
        Assert.Equal("Read-only check of Act 1 Starter against My Build.", comparison.Subtitle);
        Assert.Contains("3 matching", comparison.SummaryText);
        Assert.Contains("1 missing", comparison.SummaryText);
        Assert.Contains("2 intentional deviations", comparison.SummaryText);
        BuildComparisonRowViewModel sparkRow = Assert.Single(comparison.Rows, row => row.Title == "Spark");
        Assert.True(sparkRow.IsMatch);
        Assert.Contains("Controlled Destruction matched", sparkRow.Detail);
        Assert.Contains("intentional deviation for Arcane Tempo", sparkRow.Detail);
        Assert.Contains(comparison.Rows, row => row.Title == "Lightning Warp" && row.IsMatch);
        Assert.Contains(comparison.Rows, row => row.Title == "Mind Over Matter" && row.IsMatch);
        Assert.Contains(comparison.Rows, row => row.Title == "Pure Power" && row.IsMissing);
        Assert.Contains(
            comparison.Rows,
            row => row.IsDeviation && row.Title == "Intentional deviation: Dropped Arcane Tempo on Spark");
        BuildComparisonRowViewModel deviationRow = Assert.Single(
            comparison.Rows,
            row => row.IsDeviation && row.Title == "Intentional deviation: Dropped Arcane Tempo on Spark");
        Assert.Equal("Player stated \u00b7 Spark", deviationRow.Detail);
        Assert.DoesNotContain(
            typeof(BuildGuideComparisonViewModel).GetProperties(),
            property => typeof(ICommand).IsAssignableFrom(property.PropertyType));
        Assert.DoesNotContain(
            typeof(BuildComparisonRowViewModel).GetProperties(),
            property => typeof(ICommand).IsAssignableFrom(property.PropertyType));

        int appliedBeforeRefresh = service.Applied.Count;
        int mutationsBeforeRefresh = service.SkillSupportMutationCalls.Count;
        int revBeforeRefresh = service.State.Rev;
        guidesVm.RefreshBuildComparison();
        Assert.Equal(appliedBeforeRefresh, service.Applied.Count);
        Assert.Equal(mutationsBeforeRefresh, service.SkillSupportMutationCalls.Count);
        Assert.Equal(revBeforeRefresh, service.State.Rev);

        playerStated.RemoveCommand.Execute(null);
        Assert.Equal("skills.upsert", service.Applied[^1].Request.Ops[0]["op"]!.GetValue<string>());
        JsonObject cleared = service.Applied[^1].Request.Ops[0]["skills"]![0]!.AsObject();
        Assert.True(cleared.ContainsKey("deviation_reason"));
        Assert.Null(cleared["deviation_reason"]);
        Assert.Equal("unspecified", cleared["intent_origin"]!.GetValue<string>());
        Assert.Single(harness.Vm.MyBuild.Deviations);
        Assert.Equal("Intentional deviation: Skipping flasks", harness.Vm.MyBuild.Deviations[0].Label);

        harness.Vm.MyBuild.Deviations[0].RemoveCommand.Execute(null);
        Assert.Equal("notes.remove", service.Applied[^1].Request.Ops[0]["op"]!.GetValue<string>());
        Assert.Equal("n-1", service.Applied[^1].Request.Ops[0]["id"]!.GetValue<string>());
        Assert.Empty(harness.Vm.MyBuild.Deviations);
    }

    [Fact]
    public void Removing_passive_section_deviation_preserves_node_deviations_and_provenance()
    {
        MemoryView memory = PassiveProvenanceMemory();
        var service = new StatefulBuildMemoryService(memory);
        using var harness = new CharacterHarness(
            TestData.Snapshot(memory: memory, gearSlots: TestData.GearSlots()),
            memory: service);
        Assert.Equal(2, harness.Vm.MyBuild.Deviations.Count);
        BuildDeviationViewModel sectionDeviation = harness.Vm.MyBuild.Deviations.Single(
            deviation => deviation.Source.TargetKind == "passive_section");

        sectionDeviation.RemoveCommand.Execute(null);

        JsonObject op = service.Applied[^1].Request.Ops[0];
        Assert.Equal("passives.set", op["op"]!.GetValue<string>());
        Assert.True(op.ContainsKey("deviation_reason"));
        Assert.Null(op["deviation_reason"]);
        Assert.Equal("unspecified", op["intent_origin"]!.GetValue<string>());
        Assert.Equal("confirmed", op["confidence"]!.GetValue<string>());
        Assert.Equal("chat", op["source"]!.GetValue<string>());
        Assert.Equal("2026-12-01T10:00:00.000Z", op["updated_at_utc"]!.GetValue<string>());
        Assert.Equal("Section note", op["note"]!.GetValue<string>());

        JsonObject mom = FindPassiveNode(op["keystones"], "Mind Over Matter");
        Assert.Equal("confirmed", mom["confidence"]!.GetValue<string>());
        Assert.Equal("manual", mom["source"]!.GetValue<string>());
        Assert.Equal("2026-12-02T11:30:00.000Z", mom["updated_at_utc"]!.GetValue<string>());
        Assert.Equal("Kept for defense", mom["deviation_reason"]!.GetValue<string>());
        Assert.Equal("explicit_player", mom["intent_origin"]!.GetValue<string>());
        Assert.Equal("Defensive keystone", mom["note"]!.GetValue<string>());

        JsonObject purePower = FindPassiveNode(op["keystones"], "Pure Power");
        Assert.Equal("observed", purePower["confidence"]!.GetValue<string>());
        Assert.Equal("pob2", purePower["source"]!.GetValue<string>());
        Assert.Equal("2026-12-03T12:45:00.000Z", purePower["updated_at_utc"]!.GetValue<string>());
        Assert.Equal("Damaging notable", purePower["note"]!.GetValue<string>());
        Assert.False(purePower.ContainsKey("deviation_reason"));
        Assert.False(purePower.ContainsKey("intent_origin"));

        JsonObject notable = FindPassiveNode(op["notables"], "Heartstopper");
        Assert.Equal(1, notable["weapon_set"]!.GetValue<int>());
        Assert.Equal("unsure", notable["confidence"]!.GetValue<string>());
        Assert.Equal("import", notable["source"]!.GetValue<string>());
        Assert.Equal("2026-12-03T12:45:00.000Z", notable["updated_at_utc"]!.GetValue<string>());
        Assert.Equal("Weapon set notable", notable["note"]!.GetValue<string>());

        BuildDeviationViewModel remaining = Assert.Single(harness.Vm.MyBuild.Deviations);
        Assert.Equal("Intentional deviation: Kept for defense", remaining.Label);
        Assert.Equal("chat", service.State.Passives!.Source);
        Assert.Equal("Kept for defense", service.State.Passives.Keystones
            .Single(node => node.Name == "Mind Over Matter").DeviationReason);
        Assert.Equal("Damaging notable", service.State.Passives.Keystones
            .Single(node => node.Name == "Pure Power").Note);
    }

    [Fact]
    public void Removing_one_passive_node_deviation_preserves_section_and_sibling_provenance()
    {
        MemoryView memory = PassiveProvenanceMemory();
        var service = new StatefulBuildMemoryService(memory);
        using var harness = new CharacterHarness(
            TestData.Snapshot(memory: memory, gearSlots: TestData.GearSlots()),
            memory: service);
        BuildDeviationViewModel nodeDeviation = harness.Vm.MyBuild.Deviations.Single(
            deviation => deviation.Source.TargetKind == "passive" && deviation.Target == "Mind Over Matter");

        nodeDeviation.RemoveCommand.Execute(null);

        JsonObject op = service.Applied[^1].Request.Ops[0];
        Assert.Equal("passives.set", op["op"]!.GetValue<string>());
        Assert.Equal("Skipping full tree", op["deviation_reason"]!.GetValue<string>());
        Assert.Equal("explicit_player", op["intent_origin"]!.GetValue<string>());
        Assert.Equal("confirmed", op["confidence"]!.GetValue<string>());
        Assert.Equal("chat", op["source"]!.GetValue<string>());
        Assert.Equal("2026-12-01T10:00:00.000Z", op["updated_at_utc"]!.GetValue<string>());
        Assert.Equal("Section note", op["note"]!.GetValue<string>());

        JsonObject mom = FindPassiveNode(op["keystones"], "Mind Over Matter");
        Assert.Equal("confirmed", mom["confidence"]!.GetValue<string>());
        Assert.Equal("manual", mom["source"]!.GetValue<string>());
        Assert.Equal("2026-12-02T11:30:00.000Z", mom["updated_at_utc"]!.GetValue<string>());
        Assert.Equal("Defensive keystone", mom["note"]!.GetValue<string>());
        Assert.False(mom.ContainsKey("deviation_reason"));
        Assert.False(mom.ContainsKey("intent_origin"));

        JsonObject purePower = FindPassiveNode(op["keystones"], "Pure Power");
        Assert.Equal("observed", purePower["confidence"]!.GetValue<string>());
        Assert.Equal("pob2", purePower["source"]!.GetValue<string>());
        Assert.Equal("2026-12-03T12:45:00.000Z", purePower["updated_at_utc"]!.GetValue<string>());
        Assert.Equal("Damaging notable", purePower["note"]!.GetValue<string>());

        JsonObject notable = FindPassiveNode(op["notables"], "Heartstopper");
        Assert.Equal("unsure", notable["confidence"]!.GetValue<string>());
        Assert.Equal("import", notable["source"]!.GetValue<string>());
        Assert.Equal("Weapon set notable", notable["note"]!.GetValue<string>());

        BuildDeviationViewModel remaining = Assert.Single(harness.Vm.MyBuild.Deviations);
        Assert.Equal("passive_section", remaining.Source.TargetKind);
        Assert.Equal("Intentional deviation: Skipping full tree", remaining.Label);
        Assert.Equal("Skipping full tree", service.State.Passives!.DeviationReason);
        Assert.Equal("", service.State.Passives.Keystones
            .Single(node => node.Name == "Mind Over Matter").DeviationReason);
        Assert.Equal("Damaging notable", service.State.Passives.Keystones
            .Single(node => node.Name == "Pure Power").Note);
    }

    [Fact]
    public void Guide_comparison_scopes_intentional_deviation_to_its_own_skill()
    {
        SkillView spark = TestData.Skill("Spark", supports: ["Controlled Destruction"], source: "pob2")
            with
            {
                Confidence = FactConfidence.Confirmed,
                DeviationReason = "Dropped Arcane Tempo on Spark",
                IntentOrigin = IntentOrigin.ExplicitPlayer,
            };
        SkillView warp = TestData.Skill("Lightning Warp", supports: ["Faster Casting"], source: "pob2");
        MemoryView memory = TestData.Poe2Memory() with
        {
            Skills = [spark, warp],
            Passives = new PassivesView(),
            Deviations =
            [
                new BuildDeviationView
                {
                    Target = "Spark",
                    TargetKind = "skill",
                    Reason = "Dropped Arcane Tempo on Spark",
                    IntentOrigin = IntentOrigin.ExplicitPlayer,
                    Confidence = FactConfidence.Confirmed,
                },
            ],
        };
        var service = new StatefulBuildMemoryService(memory);
        GuidesViewModel guidesVm = CreateLoadedGuides(ComparisonGuideMarkdown);
        using var harness = new CharacterHarness(
            TestData.Snapshot(memory: memory, gearSlots: TestData.GearSlots()),
            memory: service,
            guidesViewModel: guidesVm);

        BuildGuideComparisonViewModel comparison = Assert.IsType<BuildGuideComparisonViewModel>(harness.Vm.BuildComparison);
        BuildComparisonRowViewModel sparkRow = Assert.Single(comparison.Rows, row => row.Title == "Spark");
        Assert.True(sparkRow.IsMatch);
        Assert.Contains("intentional deviation for Arcane Tempo", sparkRow.Detail);
        BuildComparisonRowViewModel warpRow = Assert.Single(comparison.Rows, row => row.Title == "Lightning Warp");
        Assert.True(warpRow.IsMissing);
        Assert.Contains("Arcane Tempo", warpRow.Detail);
        Assert.DoesNotContain("intentional deviation", warpRow.Detail, StringComparison.OrdinalIgnoreCase);
        Assert.Contains(
            comparison.Rows,
            row => row.IsDeviation && row.Title == "Intentional deviation: Dropped Arcane Tempo on Spark");
    }

    internal const string ComparisonGuideMarkdown = """
# Path of Exile 2 Build

## Act 1 Starter
### Main Skills & Links
- **Spark**: Arcane Tempo, Controlled Destruction
- **Lightning Warp**: Arcane Tempo, Faster Casting
### Key Passives
- **Mind Over Matter**
- **Pure Power**
""";

    internal static MemoryView SparkAndWarpMemory(
        IReadOnlyList<string> sparkSupports,
        IReadOnlyList<string> warpSupports)
    {
        return TestData.Poe2Memory() with
        {
            Skills =
            [
                TestData.Skill("Spark", supports: sparkSupports, source: "pob2"),
                TestData.Skill("Lightning Warp", supports: warpSupports, source: "pob2"),
            ],
            Passives = new PassivesView
            {
                Keystones = [new PassiveNodeView { Name = "Mind Over Matter" }],
            },
        };
    }

    internal static Pob2BuildSnapshot SparkSnapshot()
    {
        return new Pob2BuildSnapshot
        {
            ProfileKey = "poe2",
            SourceKind = "xml_file",
            SourceLabel = "spark.xml",
            SyncedAtUtc = new DateTimeOffset(2026, 12, 16, 14, 12, 0, TimeSpan.Zero),
            Build = new Pob2BuildInfo { Level = 78, ClassName = "Sorceress", AscendClassName = "Stormweaver" },
            Skills = new Pob2SkillsSection
            {
                Groups =
                [
                    new Pob2SkillGroup
                    {
                        Index = 1,
                        Label = "Spark",
                        ActiveGems = [new Pob2GemInfo { Name = "Spark", Level = 20 }],
                        SupportGems =
                        [
                            new Pob2GemInfo { Name = "Arcane Tempo", IsSupport = true },
                            new Pob2GemInfo { Name = "Pierce", IsSupport = true },
                        ],
                    },
                ],
            },
        };
    }

    internal static GuidesViewModel CreateLoadedGuides(string markdown)
    {
        var toasts = new ToastService(new ImmediateUiDispatcher(), timerFactory: (_, _) => new NoopDisposable());
        var profiles = new StaticProfileService(key => new ProfileDocument
        {
            Key = key,
            DisplayName = "Path of Exile 2",
            PromptFile = $"profiles/{key}.md",
            Content = markdown,
        });
        var guides = new StaticGuideService(
        [
            new GuideSummary
            {
                Id = "g1",
                Name = "Act 1 Starter",
                Source = "profiles/poe2.md",
                SizeBytes = markdown.Length,
                IsActive = true,
            },
        ]);
        var viewModel = new GuidesViewModel(
            new ImmediateUiDispatcher(),
            toasts,
            profiles,
            guides);
        viewModel.SetActiveProfile("poe2", "Path of Exile 2");
        viewModel.EnsureLoadedAsync().GetAwaiter().GetResult();
        return viewModel;
    }

    private static MemoryView PassiveProvenanceMemory()
    {
        return TestData.Poe2Memory() with
        {
            Passives = new PassivesView
            {
                UpdatedAtUtc = new DateTimeOffset(2026, 12, 1, 10, 0, 0, TimeSpan.Zero),
                Confidence = FactConfidence.Confirmed,
                Source = "chat",
                DeviationReason = "Skipping full tree",
                IntentOrigin = IntentOrigin.ExplicitPlayer,
                Note = "Section note",
                Keystones =
                [
                    new PassiveNodeView
                    {
                        Name = "Mind Over Matter",
                        Confidence = FactConfidence.Confirmed,
                        Source = "manual",
                        UpdatedAtUtc = new DateTimeOffset(2026, 12, 2, 11, 30, 0, TimeSpan.Zero),
                        DeviationReason = "Kept for defense",
                        IntentOrigin = IntentOrigin.ExplicitPlayer,
                        Note = "Defensive keystone",
                    },
                    new PassiveNodeView
                    {
                        Name = "Pure Power",
                        Confidence = FactConfidence.Observed,
                        Source = "pob2",
                        UpdatedAtUtc = new DateTimeOffset(2026, 12, 3, 12, 45, 0, TimeSpan.Zero),
                        Note = "Damaging notable",
                    },
                ],
                Notables =
                [
                    new PassiveNodeView
                    {
                        Name = "Heartstopper",
                        WeaponSet = 1,
                        Confidence = FactConfidence.Unsure,
                        Source = "import",
                        UpdatedAtUtc = new DateTimeOffset(2026, 12, 3, 12, 45, 0, TimeSpan.Zero),
                        Note = "Weapon set notable",
                    },
                ],
            },
            Deviations =
            [
                new BuildDeviationView
                {
                    Target = "Passives",
                    TargetKind = "passive_section",
                    Reason = "Skipping full tree",
                    IntentOrigin = IntentOrigin.ExplicitPlayer,
                    Confidence = FactConfidence.Confirmed,
                },
                new BuildDeviationView
                {
                    Target = "Mind Over Matter",
                    TargetKind = "passive",
                    Reason = "Kept for defense",
                    IntentOrigin = IntentOrigin.ExplicitPlayer,
                    Confidence = FactConfidence.Confirmed,
                },
            ],
        };
    }

    private static JsonObject FindPassiveNode(JsonNode? array, string name)
    {
        Assert.NotNull(array);
        return Assert.IsType<JsonObject>(
            array!.AsArray()
                .OfType<JsonObject>()
                .Single(node => string.Equals(node["name"]?.GetValue<string>(), name, StringComparison.Ordinal)));
    }

    private sealed class StaticProfileService : IProfileDocumentService
    {
        private readonly Func<string, ProfileDocument> _load;

        public StaticProfileService(Func<string, ProfileDocument> load)
        {
            _load = load;
        }

        public Task<ProfileDocument> GetAsync(string profileKey) => Task.FromResult(_load(profileKey));

        public Task SaveAsync(string profileKey, string content) => Task.CompletedTask;

        public Task ActivateProfileAsync(string profileKey) => Task.CompletedTask;
    }

    private sealed class StaticGuideService : IGuideService
    {
        private readonly IReadOnlyList<GuideSummary> _guides;

        public StaticGuideService(IReadOnlyList<GuideSummary> guides)
        {
            _guides = guides;
        }

        public IReadOnlyList<GuideSummary> List(string profileKey) => _guides;

        public Task<GuideMutation> CreateAsync(string profileKey, GuideWritePayload payload)
            => Task.FromResult(new GuideMutation { Guides = _guides, ActiveGuideId = _guides.FirstOrDefault()?.Id, Content = payload.Content ?? "" });

        public Task<GuideMutation> UpdateAsync(string profileKey, string guideId, GuideWritePayload payload)
            => Task.FromResult(new GuideMutation { Guides = _guides, ActiveGuideId = guideId, Content = payload.Content ?? "" });

        public Task<GuideMutation> ActivateAsync(string profileKey, string guideId)
            => Task.FromResult(new GuideMutation { Guides = _guides, ActiveGuideId = guideId, Content = "" });

        public Task<GuideMutation> DeleteAsync(string profileKey, string guideId)
            => Task.FromResult(new GuideMutation { Guides = _guides, ActiveGuideId = null, Content = "", DeletedId = guideId });
    }
}

internal sealed class TestPob2BuildService : IPob2BuildService
{
    public Pob2BuildSnapshot? Snapshot { get; set; }

    public Pob2SnapshotSyncResult? Reconciliation { get; set; }

    public Pob2BuildSummary? SummaryOverride { get; set; }

    public event Action<string, Pob2BuildSnapshot?>? SnapshotChanged
    {
        add { }
        remove { }
    }

    public Pob2BuildSnapshot? GetSnapshot(string profileKey) => Snapshot;

    public Pob2BuildSummary? GetSummary(string profileKey) => SummaryOverride ?? Snapshot?.ToSummary();

    public Task<Pob2SyncResult> ImportXmlFileAsync(
        string profileKey,
        string filePath,
        CancellationToken ct = default)
    {
        return Task.FromResult(new Pob2SyncResult
        {
            Succeeded = true,
            Snapshot = Snapshot,
            Reconciliation = Reconciliation,
        });
    }

    public Task<Pob2SyncResult> ImportShareCodeAsync(
        string profileKey,
        string shareCode,
        CancellationToken ct = default)
    {
        return Task.FromResult(new Pob2SyncResult
        {
            Succeeded = false,
            ErrorMessage = "Share code import is not configured.",
        });
    }

    public Task<Pob2SyncResult> SyncFromConfiguredPathAsync(string profileKey, CancellationToken ct = default)
    {
        return Task.FromResult(new Pob2SyncResult
        {
            Succeeded = false,
            ErrorMessage = "Sync is not configured.",
        });
    }

    public Task ClearAsync(string profileKey, CancellationToken ct = default) => Task.CompletedTask;

    public string RenderPromptBlock(string profileKey, DateTimeOffset? nowUtc = null) => "";

    public void WatchConfiguredPath(string profileKey, string? filePath)
    {
    }

    public void Dispose()
    {
    }
}

internal sealed class StatefulBuildMemoryService : FakeMemoryService
{
    private readonly Dictionary<int, MemoryView> _snapshotsByRev = [];
    private int _rev;

    public StatefulBuildMemoryService(MemoryView initial)
    {
        State = initial;
        _rev = initial.Rev;
        ViewResult = initial;
    }

    public MemoryView State { get; private set; }

    public override MemoryView View(string profileKey) => State;

    public override SkillSupportMutationResult MutateSkillSupport(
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
        var skills = State.Skills.ToList();
        int index = skills.FindIndex(
            item => string.Equals(item.Name, skillName, StringComparison.OrdinalIgnoreCase));
        if (index < 0)
        {
            return new SkillSupportMutationResult
            {
                Succeeded = false,
                Question = $"Skill '{skillName}' was not found.",
            };
        }

        SkillView skill = skills[index];
        var supports = skill.Supports.ToList();
        string summary;
        switch (kind)
        {
            case SkillSupportMutationKind.Add:
                if (supports.Any(item => string.Equals(item, supportGem, StringComparison.OrdinalIgnoreCase)))
                {
                    return new SkillSupportMutationResult
                    {
                        Succeeded = true,
                        SkillName = skill.Name,
                        Kind = kind,
                        SupportGem = supportGem,
                        Apply = new ApplyResult { Rev = _rev, NoOp = true },
                    };
                }

                supports.Add(supportGem);
                summary = $"Added {supportGem} to {skill.Name}";
                break;
            case SkillSupportMutationKind.Swap:
                int swapIndex = supports.FindIndex(
                    item => string.Equals(item, supportGem, StringComparison.OrdinalIgnoreCase));
                if (swapIndex < 0 || string.IsNullOrWhiteSpace(replacementGem))
                {
                    return new SkillSupportMutationResult
                    {
                        Succeeded = false,
                        Question = "Could not swap that support.",
                    };
                }

                supports[swapIndex] = replacementGem!;
                summary = $"Swapped {supportGem} to {replacementGem} on {skill.Name}";
                break;
            default:
                int removeIndex = supports.FindIndex(
                    item => string.Equals(item, supportGem, StringComparison.OrdinalIgnoreCase));
                if (removeIndex < 0)
                {
                    return new SkillSupportMutationResult
                    {
                        Succeeded = true,
                        SkillName = skill.Name,
                        Kind = kind,
                        SupportGem = supportGem,
                        Apply = new ApplyResult { Rev = _rev, NoOp = true },
                    };
                }

                supports.RemoveAt(removeIndex);
                var others = skills
                    .Where(item => !ReferenceEquals(item, skill))
                    .Where(item => item.Supports.Any(
                        support => string.Equals(support, supportGem, StringComparison.OrdinalIgnoreCase)))
                    .Select(item => item.Name)
                    .ToList();
                string suffix = others.Count > 0 ? $" ({string.Join(", ", others)} unchanged)" : "";
                summary = $"Removed {supportGem} from {skill.Name}{suffix}";
                break;
        }

        string trimmedReason = (reason ?? "").Trim();
        string deviationReason = skill.DeviationReason;
        IntentOrigin intentOrigin = skill.IntentOrigin;
        if (trimmedReason.Length > 0)
        {
            deviationReason = trimmedReason;
            intentOrigin = reasonOrigin ?? IntentOrigin.Inferred;
        }
        else if (kind == SkillSupportMutationKind.Add)
        {
            deviationReason = "";
            intentOrigin = IntentOrigin.Unspecified;
        }

        SkillView updated = skill with
        {
            Supports = supports.ToArray(),
            Source = "ui",
            Confidence = confidence,
            UpdatedAtUtc = DateTimeOffset.UtcNow,
            DeviationReason = deviationReason,
            IntentOrigin = intentOrigin,
        };
        skills[index] = updated;
        int newRev = _rev + 1;
        _snapshotsByRev[newRev] = State;
        _rev = newRev;
        State = State with
        {
            Rev = newRev,
            Skills = skills,
            Deviations = RebuildDeviations(skills, State.Notes, State.Passives, State.Deviations),
        };
        ViewResult = State;
        var apply = new ApplyResult
        {
            Rev = newRev,
            Summary = summary,
            NoOp = false,
            Changes =
            [
                new ChangeSummary
                {
                    Kind = ChangeKind.Skills,
                    Label = summary,
                    Rev = newRev,
                    Origin = origin,
                    Undoable = true,
                },
            ],
        };
        return new SkillSupportMutationResult
        {
            Succeeded = true,
            NoOp = false,
            SkillName = skill.Name,
            Kind = kind,
            SupportGem = supportGem,
            ReplacementGem = replacementGem ?? "",
            DeviationReason = trimmedReason,
            Confidence = confidence,
            Source = source,
            IntentOrigin = intentOrigin,
            Summary = summary,
            Apply = apply,
        };
    }

    public override ApplyResult Apply(
        string profileKey,
        OpsRequest request,
        MemoryOrigin origin,
        string? sessionId = null)
    {
        Applied.Add(new AppliedCall(profileKey, request, origin));
        if (ApplyError is not null)
        {
            throw ApplyError;
        }

        var skills = State.Skills.ToList();
        var notes = State.Notes.ToList();
        PassivesView? passives = State.Passives;
        foreach (JsonObject op in request.Ops)
        {
            string opName = op["op"]?.GetValue<string>() ?? "";
            if (opName == "skills.upsert" && op["skills"] is JsonArray incoming)
            {
                foreach (JsonObject entry in incoming.OfType<JsonObject>())
                {
                    string name = entry["name"]?.GetValue<string>() ?? "";
                    int index = skills.FindIndex(
                        item => string.Equals(item.Name, name, StringComparison.OrdinalIgnoreCase));
                    if (index < 0)
                    {
                        continue;
                    }

                    SkillView existing = skills[index];
                    IReadOnlyList<string> supports = entry["supports"] is JsonArray supportsArray
                        ? supportsArray.Select(node => node!.GetValue<string>()).ToArray()
                        : existing.Supports;
                    bool hasReason = entry.ContainsKey("deviation_reason");
                    string reason = hasReason
                        ? entry["deviation_reason"]?.GetValue<string>() ?? ""
                        : existing.DeviationReason;
                    IntentOrigin intent = entry["intent_origin"] is JsonValue intentValue
                        ? BuildProvenance.ParseIntentOrigin(intentValue.GetValue<string>())
                        : existing.IntentOrigin;
                    FactConfidence confidence = entry["confidence"] is JsonValue confidenceValue
                        ? BuildProvenance.ParseConfidence(confidenceValue.GetValue<string>())
                        : existing.Confidence;
                    string source = entry["source"]?.GetValue<string>() ?? existing.Source;
                    skills[index] = existing with
                    {
                        Supports = supports,
                        Source = source,
                        Confidence = confidence,
                        DeviationReason = reason,
                        IntentOrigin = intent,
                        UpdatedAtUtc = DateTimeOffset.UtcNow,
                    };
                }
            }
            else if (opName == "notes.remove")
            {
                string id = op["id"]?.GetValue<string>() ?? "";
                notes.RemoveAll(note => string.Equals(note.Id, id, StringComparison.Ordinal));
            }
            else if (opName == "passives.set" && passives is not null)
            {
                FactConfidence sectionConfidence = op["confidence"] is JsonValue confidenceValue
                    ? BuildProvenance.ParseConfidence(confidenceValue.GetValue<string>())
                    : passives.Confidence;
                string sectionSource = op["source"] is JsonValue sourceValue
                    ? sourceValue.GetValue<string>()
                    : passives.Source;
                DateTimeOffset? sectionUpdatedAt = op["updated_at_utc"] is JsonValue updatedValue
                    && BuildProvenance.ParseTimestamp(updatedValue.GetValue<string>()) is DateTimeOffset parsedUpdatedAt
                    ? parsedUpdatedAt
                    : passives.UpdatedAtUtc;
                string sectionNote = op.ContainsKey("note")
                    ? op["note"]?.GetValue<string>() ?? ""
                    : passives.Note;
                bool hasSectionDeviation = op.ContainsKey("deviation_reason");
                string sectionDeviation = hasSectionDeviation
                    ? op["deviation_reason"]?.GetValue<string>() ?? ""
                    : passives.DeviationReason;
                IntentOrigin sectionIntent = op["intent_origin"] is JsonValue intentValue
                    ? BuildProvenance.ParseIntentOrigin(intentValue.GetValue<string>())
                    : hasSectionDeviation
                        ? IntentOrigin.Unspecified
                        : passives.IntentOrigin;
                passives = passives with
                {
                    Keystones = ParsePassives(op["keystones"], passives.Keystones),
                    Notables = ParsePassives(op["notables"], passives.Notables),
                    Ascendancy = ParsePassives(op["ascendancy"], passives.Ascendancy),
                    Confidence = sectionConfidence,
                    Source = sectionSource,
                    UpdatedAtUtc = sectionUpdatedAt,
                    Note = sectionNote,
                    DeviationReason = sectionDeviation,
                    IntentOrigin = sectionIntent,
                };
            }
        }

        int newRev = _rev + 1;
        _snapshotsByRev[newRev] = State;
        _rev = newRev;
        State = State with
        {
            Rev = newRev,
            Skills = skills,
            Notes = notes,
            Passives = passives,
            Deviations = RebuildDeviations(skills, notes, passives, State.Deviations),
        };
        ViewResult = State;
        return new ApplyResult
        {
            Rev = newRev,
            Summary = NextApplyResult.Summary,
            Changes =
            [
                new ChangeSummary
                {
                    Kind = ChangeKind.Skills,
                    Label = NextApplyResult.Summary,
                    Rev = newRev,
                    Origin = origin,
                    Undoable = true,
                },
            ],
        };
    }

    public override ApplyResult Undo(string profileKey, int? rev = null, MemoryOrigin origin = MemoryOrigin.Undo)
    {
        UndoCalls.Add(new UndoCall(profileKey, rev, origin));
        if (UndoError is not null)
        {
            throw UndoError;
        }

        if (rev is int target && _snapshotsByRev.TryGetValue(target, out MemoryView? snapshot))
        {
            _rev++;
            State = snapshot with { Rev = _rev };
            ViewResult = State;
            return new ApplyResult
            {
                Rev = _rev,
                Summary = "Undid build edit",
            };
        }

        _rev++;
        State = State with { Rev = _rev };
        ViewResult = State;
        return new ApplyResult
        {
            Rev = _rev,
            Summary = "Undid build edit",
        };
    }

    private static IReadOnlyList<BuildDeviationView> RebuildDeviations(
        IReadOnlyList<SkillView> skills,
        IReadOnlyList<NoteView> notes,
        PassivesView? passives,
        IReadOnlyList<BuildDeviationView> existing)
    {
        var result = new List<BuildDeviationView>();
        foreach (SkillView skill in skills)
        {
            if (skill.DeviationReason.Length == 0)
            {
                continue;
            }

            result.Add(new BuildDeviationView
            {
                Target = skill.Name,
                TargetKind = "skill",
                Reason = skill.DeviationReason,
                IntentOrigin = skill.IntentOrigin,
                Confidence = skill.Confidence,
                UpdatedAtUtc = skill.UpdatedAtUtc,
            });
        }

        if (passives is not null)
        {
            if (passives.DeviationReason.Length > 0)
            {
                result.Add(new BuildDeviationView
                {
                    Target = "Passives",
                    TargetKind = "passive_section",
                    Reason = passives.DeviationReason,
                    IntentOrigin = passives.IntentOrigin,
                    Confidence = passives.Confidence,
                    UpdatedAtUtc = passives.UpdatedAtUtc,
                });
            }

            foreach (PassiveNodeView node in passives.Keystones
                         .Concat(passives.Notables)
                         .Concat(passives.Ascendancy))
            {
                if (node.DeviationReason.Length == 0)
                {
                    continue;
                }

                result.Add(new BuildDeviationView
                {
                    Target = node.Name,
                    TargetKind = "passive",
                    Reason = node.DeviationReason,
                    IntentOrigin = node.IntentOrigin,
                    Confidence = node.Confidence,
                    UpdatedAtUtc = node.UpdatedAtUtc,
                });
            }
        }

        foreach (NoteView note in notes)
        {
            bool isDeviation = note.DeviationReason.Length > 0
                || string.Equals(note.Kind, "deviation", StringComparison.OrdinalIgnoreCase);
            if (!isDeviation)
            {
                continue;
            }

            result.Add(new BuildDeviationView
            {
                Target = note.Text,
                TargetKind = note.Kind,
                Reason = note.DeviationReason.Length > 0 ? note.DeviationReason : note.Text,
                IntentOrigin = note.IntentOrigin,
                Confidence = note.Confidence,
                UpdatedAtUtc = note.UpdatedAtUtc,
            });
        }

        _ = existing;
        return result;
    }

    private static IReadOnlyList<PassiveNodeView> ParsePassives(
        JsonNode? node,
        IReadOnlyList<PassiveNodeView> fallback)
    {
        if (node is not JsonArray array)
        {
            return fallback;
        }

        var result = new List<PassiveNodeView>();
        foreach (JsonObject entry in array.OfType<JsonObject>())
        {
            string name = entry["name"]?.GetValue<string>() ?? "";
            int? weaponSet = entry["weapon_set"] is JsonValue weaponValue
                && weaponValue.TryGetValue<int>(out int parsed)
                ? parsed
                : null;
            string reason = entry["deviation_reason"]?.GetValue<string>() ?? "";
            IntentOrigin intent = entry["intent_origin"] is JsonValue intentValue
                ? BuildProvenance.ParseIntentOrigin(intentValue.GetValue<string>())
                : IntentOrigin.Unspecified;
            FactConfidence confidence = entry["confidence"] is JsonValue confidenceValue
                ? BuildProvenance.ParseConfidence(confidenceValue.GetValue<string>())
                : FactConfidence.Observed;
            string source = entry["source"]?.GetValue<string>() ?? "";
            DateTimeOffset? updatedAt = entry["updated_at_utc"] is JsonValue updatedValue
                && BuildProvenance.ParseTimestamp(updatedValue.GetValue<string>()) is DateTimeOffset parsedUpdatedAt
                ? parsedUpdatedAt
                : null;
            string note = entry["note"]?.GetValue<string>() ?? "";

            result.Add(new PassiveNodeView
            {
                Name = name,
                WeaponSet = weaponSet,
                Confidence = confidence,
                Source = source,
                UpdatedAtUtc = updatedAt,
                DeviationReason = reason,
                IntentOrigin = intent,
                Note = note,
            });
        }

        return result;
    }
}
