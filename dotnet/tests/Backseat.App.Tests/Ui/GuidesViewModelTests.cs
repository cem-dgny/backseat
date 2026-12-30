using System.IO;
using Backseat.App.Infrastructure;
using Backseat.App.ViewModels;
using Backseat.Core.Contracts;
using Backseat.Core.Guides;
using Xunit;

namespace Backseat.App.Tests.Ui;

public sealed class GuidesViewModelTests
{
    private const string Poe2Markdown = """
# Path of Exile 2 Copilot Profile

## Act 1
### Gear
- **Weapon**: Rare wand with +1 spells
- **Boots**: 25% movement speed

### Notes
Pick Essence Drain early.

## Act 2
### Skills
- **Bonestorm**: Use on bosses
""";

    private const string GeneralMarkdown = """
# General Gaming Copilot Profile

## Act 1
### Notes
Keep it simple.
""";

    [Fact]
    public async Task EnsureLoaded_loads_document_and_guides_once_and_selects_first_stage()
    {
        using var harness = new Harness();
        GuideSummary g1 = MakeGuide("g1", "Act 1 Starter", active: true, source: "profiles/poe2.md", size: 512);
        GuideSummary g2 = MakeGuide("g2", "Endgame");
        harness.Guides.ListResult = [g1, g2];

        harness.Vm.SetActiveProfile("poe2");
        Assert.Empty(harness.Profiles.GetCalls);
        Assert.Empty(harness.Guides.ListCalls);
        Assert.Equal("poe2", harness.Vm.ActiveProfileKey);
        Assert.False(harness.Vm.IsLoaded);

        await harness.Vm.EnsureLoadedAsync();
        await harness.Vm.EnsureLoadedAsync();

        Assert.Single(harness.Profiles.GetCalls);
        Assert.Equal("poe2", harness.Profiles.GetCalls[0]);
        Assert.Single(harness.Guides.ListCalls);
        Assert.True(harness.Vm.IsLoaded);
        Assert.False(harness.Vm.IsLoading);
        Assert.False(harness.Vm.HasLoadError);
        Assert.Equal("Path of Exile 2", harness.Vm.HeaderMeta);
        Assert.Equal("profiles/poe2.md", harness.Vm.ProfilePath);
        Assert.Equal("Act 1 Starter \u00b7 Saved", harness.Vm.EditorStatus);
        Assert.Equal("Build guide text for Path of Exile 2", harness.Vm.EditorAutomationName);
        Assert.DoesNotContain("build.md", GuidesViewModel.BuildGuidePromptText, StringComparison.OrdinalIgnoreCase);

        Assert.Equal(2, harness.Vm.Guides.Count);
        Assert.Equal("g1", harness.Vm.ActiveGuideId);
        Assert.Equal("Act 1 Starter", harness.Vm.ActiveGuide?.Name);
        Assert.True(harness.Vm.Guides[0].IsActive);
        Assert.False(harness.Vm.Guides[1].IsActive);
        Assert.Equal("Act 1 Starter (Saved in this profile, 512 bytes)", harness.Vm.Guides[0].Tooltip);
        Assert.Equal("Endgame (Build guide)", harness.Vm.Guides[1].Tooltip);
        Assert.True(harness.Vm.ShowGuideStrip);
        Assert.True(harness.Vm.ShowStagePreview);
        Assert.True(harness.Vm.GuidesSupported);

        Assert.Equal(["Act 1", "Act 2"], harness.Vm.Stages.Select(stage => stage.Title).ToArray());
        Assert.Equal("Act 1", harness.Vm.SelectedStage?.Title);
        Assert.True(harness.Vm.SelectedStageSections.Count > 0);
        Assert.False(harness.Vm.IsCurrentStageEmpty);
        Assert.Contains(
            harness.Vm.SelectedStageSections,
            section => section.Title == "Gear" && section.Bullets.Count == 2);
        Assert.Contains(
            harness.Vm.SelectedStageSections,
            section => section.Paragraphs.Contains("Pick Essence Drain early."));

        harness.Vm.SelectedStage = harness.Vm.Stages[1];
        Assert.Equal("Act 2", harness.Vm.SelectedStage?.Title);
        Assert.Contains(
            harness.Vm.SelectedStageSections,
            section => section.Bullets.Any(bullet => bullet.Label == "Bonestorm" && bullet.Detail == "Use on bosses"));
        Assert.False(harness.Vm.IsCurrentStageEmpty);
        Assert.True(harness.Vm.CanActivateGuide(harness.Vm.Guides[1]));
        Assert.False(harness.Vm.CanActivateGuide(harness.Vm.Guides[0]));
    }

    [Fact]
    public async Task Guide_tooltips_scrub_paths_md_filenames_and_map_friendly_sources()
    {
        using var harness = new Harness();
        harness.Guides.ListResult =
        [
            MakeGuide("g-path", "Spark Guide", active: true, source: @"C:\Users\player\Desktop\Spark Guide.md", size: 256),
            MakeGuide("g-file", "File Guide", source: "Spark Guide.md"),
            MakeGuide("g-profile", "Profile Guide", source: "profiles/poe2.md", size: 512),
            MakeGuide("g-pobb", "Pobb Guide", source: "https://pobb.in/abc123"),
            MakeGuide("g-blank", "Blank Guide"),
        ];

        harness.Vm.SetActiveProfile("poe2");
        await harness.Vm.EnsureLoadedAsync();

        Assert.Equal("Spark Guide (Imported file, 256 bytes)", harness.Vm.Guides[0].Tooltip);
        Assert.Equal("File Guide (Imported file)", harness.Vm.Guides[1].Tooltip);
        Assert.Equal("Profile Guide (Saved in this profile, 512 bytes)", harness.Vm.Guides[2].Tooltip);
        Assert.Equal("Pobb Guide (Imported from pobb.in)", harness.Vm.Guides[3].Tooltip);
        Assert.Equal("Blank Guide (Build guide)", harness.Vm.Guides[4].Tooltip);
        Assert.Equal("Imported file", harness.Vm.Guides[0].Source);
        Assert.Equal("Saved in this profile", harness.Vm.Guides[2].Source);
        Assert.Equal("Imported from pobb.in", harness.Vm.Guides[3].Source);
        Assert.Equal("Build guide", harness.Vm.Guides[4].Source);

        foreach (GuidePillViewModel pill in harness.Vm.Guides)
        {
            Assert.DoesNotContain(".md", pill.Tooltip, StringComparison.OrdinalIgnoreCase);
            Assert.DoesNotContain(@"C:\", pill.Tooltip, StringComparison.OrdinalIgnoreCase);
            Assert.DoesNotContain("Users", pill.Tooltip, StringComparison.OrdinalIgnoreCase);
            Assert.DoesNotContain("profiles/", pill.Tooltip, StringComparison.OrdinalIgnoreCase);
        }
    }

    [Fact]
    public async Task Profile_switch_discards_stale_load_and_resets_view_state()
    {
        using var harness = new Harness();
        var pendingPoe2 = new TaskCompletionSource<ProfileDocument>(TaskCreationOptions.RunContinuationsAsynchronously);
        harness.Profiles.GetHandler = key => key == "poe2"
            ? pendingPoe2.Task
            : Task.FromResult(MakeDocument(key, "General Gaming", GeneralMarkdown));
        harness.Guides.ListHandler = key => key == "poe2"
            ? [MakeGuide("g1", "Starter", active: true)]
            : [MakeGuide("g-general", "General Notes", active: true)];

        harness.Vm.SetActiveProfile("poe2");
        Task firstLoad = harness.Vm.EnsureLoadedAsync();
        Assert.True(harness.Vm.IsLoading);

        harness.Vm.SetActiveProfile("general");
        Task secondLoad = harness.Vm.EnsureLoadedAsync();
        await secondLoad;

        Assert.Equal("general", harness.Vm.ActiveProfileKey);
        Assert.Equal("General Gaming", harness.Vm.HeaderMeta);
        Assert.Equal("General Notes", harness.Vm.ActiveGuide?.Name);

        pendingPoe2.SetResult(MakeDocument("poe2", "Path of Exile 2", Poe2Markdown));
        await firstLoad;

        Assert.Equal("general", harness.Vm.ActiveProfileKey);
        Assert.Equal("General Gaming", harness.Vm.HeaderMeta);
        Assert.Equal("General Notes", harness.Vm.ActiveGuide?.Name);
        Assert.Equal(["Act 1"], harness.Vm.Stages.Select(stage => stage.Title).ToArray());
        Assert.Equal("profiles/general.md", harness.Vm.ProfilePath);
    }

    [Fact]
    public async Task Profile_switch_after_load_reloads_and_clears_dirty_editor_and_panel()
    {
        using var harness = new Harness();
        harness.Guides.ListHandler = key => [MakeGuide($"g-{key}", $"{key} guide", active: true)];

        harness.Vm.SetActiveProfile("poe2");
        await harness.Vm.EnsureLoadedAsync();
        harness.Vm.ToggleMode();
        harness.Vm.Draft = "dirty draft";
        harness.Vm.ToggleMode();
        harness.Vm.RequestRemoveCommand.Execute(null);
        Assert.True(harness.Vm.IsDirty);
        Assert.True(harness.Vm.IsRemoveConfirming);

        harness.Vm.SetActiveProfile("general");
        Assert.Equal("profiles/general.md", harness.Vm.ProfilePath);
        Assert.False(harness.Vm.IsDirty);
        Assert.False(harness.Vm.IsEditMode);
        Assert.False(harness.Vm.IsGuidePanelOpen);
        Assert.False(harness.Vm.IsRemoveConfirming);
        Assert.Equal("", harness.Vm.GuidePanelNotes);
        await harness.Vm.EnsureLoadedAsync();

        Assert.Equal("General Gaming", harness.Vm.HeaderMeta);
        Assert.Equal("general guide", harness.Vm.ActiveGuide?.Name);
        Assert.Equal("profiles/general.md", harness.Vm.ProfilePath);
        Assert.Equal(["poe2", "general"], harness.Profiles.GetCalls);
    }

    [Fact]
    public void Guide_add_panel_copy_switches_live_between_poe2_and_chess_profiles()
    {
        using var harness = new Harness();
        var changed = new List<string?>();
        harness.Vm.PropertyChanged += (_, args) => changed.Add(args.PropertyName);

        harness.Vm.SetActiveProfile("poe2", "Path of Exile 2");
        Assert.True(harness.Vm.IsPoe2Profile);
        Assert.Equal("Add build guide", harness.Vm.GuidePanelTitle);
        Assert.Equal("Add a build guide from a link, guide file, or pasted build notes for Path of Exile 2.", harness.Vm.NoGuidesMessage);
        Assert.Equal("Or paste your build notes", harness.Vm.GuidePanelNotesLabel);
        Assert.Equal("Paste skills, gear priorities, or leveling tips here...", harness.Vm.GuidePanelNotesPlaceholder);
        Assert.Equal("Save this build guide and set it as active for this profile.", harness.Vm.GuidePanelSaveTooltip);
        Assert.Equal("Bring in any online build guide in a few seconds.", harness.Vm.GuideHintTitle);
        Assert.Contains("Mobalytics", harness.Vm.GuideHintStepOne, StringComparison.Ordinal);
        Assert.Equal("Upload the saved text file above, or paste the formatted guide straight into the box below.", harness.Vm.GuideHintStepTwo);
        Assert.Equal("Select a build stage to inspect its gear, skill, and leveling notes.", harness.Vm.StageListTooltip);
        Assert.Equal("Active build guide", harness.Vm.ActiveGuideLabel);
        Assert.Equal(GuidesViewModel.BuildGuidePromptText, harness.Vm.EffectiveBuildGuidePromptText);
        Assert.Equal(GuidesViewModel.BuildGuidePromptText, harness.Vm.BuildGuidePromptPreview);

        changed.Clear();
        harness.Vm.SetActiveProfile("chess", "Chess");
        Assert.False(harness.Vm.IsPoe2Profile);
        Assert.Equal("Add strategy notes", harness.Vm.GuidePanelTitle);
        Assert.Contains("strategy notes", harness.Vm.NoGuidesMessage, StringComparison.Ordinal);
        Assert.Equal("Or paste your strategy notes", harness.Vm.GuidePanelNotesLabel);
        Assert.Equal("Paste a plan, strategy notes, or tips here...", harness.Vm.GuidePanelNotesPlaceholder);
        Assert.Equal("Save these strategy notes and set them as active for this profile.", harness.Vm.GuidePanelSaveTooltip);
        Assert.Equal("Bring in notes from a website in a few seconds.", harness.Vm.GuideHintTitle);
        Assert.DoesNotContain("Mobalytics", harness.Vm.GuideHintStepOne, StringComparison.Ordinal);
        Assert.Contains("strategy notes", harness.Vm.GuideHintStepOne, StringComparison.Ordinal);
        Assert.Equal("Upload the saved text file above, or paste the formatted notes straight into the box below.", harness.Vm.GuideHintStepTwo);
        Assert.Equal("Select a stage to inspect its plan, tactics, and notes.", harness.Vm.StageListTooltip);
        Assert.Equal("Active strategy notes", harness.Vm.ActiveGuideLabel);
        Assert.Equal(GuidesViewModel.GenericBuildGuidePromptText, harness.Vm.EffectiveBuildGuidePromptText);
        Assert.Equal(GuidesViewModel.GenericBuildGuidePromptText, harness.Vm.BuildGuidePromptPreview);
        Assert.DoesNotContain("Class/Ascendancy", harness.Vm.EffectiveBuildGuidePromptText, StringComparison.Ordinal);
        Assert.Contains("Goals, Priorities, Tactics, and Setup Notes", harness.Vm.EffectiveBuildGuidePromptText, StringComparison.Ordinal);

        Assert.Contains(nameof(GuidesViewModel.IsPoe2Profile), changed);
        Assert.Contains(nameof(GuidesViewModel.GuidePanelTitle), changed);
        Assert.Contains(nameof(GuidesViewModel.GuidePanelNotesLabel), changed);
        Assert.Contains(nameof(GuidesViewModel.GuidePanelNotesPlaceholder), changed);
        Assert.Contains(nameof(GuidesViewModel.GuideHintTitle), changed);
        Assert.Contains(nameof(GuidesViewModel.GuideHintStepOne), changed);
        Assert.Contains(nameof(GuidesViewModel.GuideHintStepTwo), changed);
        Assert.Contains(nameof(GuidesViewModel.StageListTooltip), changed);
        Assert.Contains(nameof(GuidesViewModel.ActiveGuideLabel), changed);
        Assert.Contains(nameof(GuidesViewModel.BuildGuidePromptPreview), changed);

        foreach (string text in new[]
                 {
                     harness.Vm.GuidePanelTitle,
                     harness.Vm.NoGuidesMessage,
                     harness.Vm.GuidePanelNotesLabel,
                     harness.Vm.GuidePanelNotesPlaceholder,
                     harness.Vm.GuidePanelSaveTooltip,
                     harness.Vm.GuideHintTitle,
                     harness.Vm.GuideHintStepOne,
                     harness.Vm.GuideHintStepTwo,
                     harness.Vm.StageListTooltip,
                     harness.Vm.ActiveGuideLabel,
                     harness.Vm.EffectiveBuildGuidePromptText,
                 })
        {
            Assert.DoesNotContain(".md", text, StringComparison.OrdinalIgnoreCase);
            Assert.DoesNotContain("markdown", text, StringComparison.OrdinalIgnoreCase);
            Assert.DoesNotContain("gem", text, StringComparison.OrdinalIgnoreCase);
            Assert.DoesNotContain("passive", text, StringComparison.OrdinalIgnoreCase);
            Assert.DoesNotContain("gear", text, StringComparison.OrdinalIgnoreCase);
            Assert.DoesNotContain("poe2db.tw", text, StringComparison.OrdinalIgnoreCase);
            Assert.DoesNotContain('\u2014', text);
        }

        changed.Clear();
        harness.Vm.SetActiveProfile("poe2", "Path of Exile 2");
        Assert.True(harness.Vm.IsPoe2Profile);
        Assert.Equal("Paste skills, gear priorities, or leveling tips here...", harness.Vm.GuidePanelNotesPlaceholder);
        Assert.Equal(GuidesViewModel.BuildGuidePromptText, harness.Vm.EffectiveBuildGuidePromptText);
        Assert.Contains(nameof(GuidesViewModel.GuidePanelNotesPlaceholder), changed);
    }

    [Fact]
    public async Task Activating_an_inactive_guide_pill_reloads_stages_and_toasts()
    {
        using var harness = new Harness();
        harness.Guides.ListResult =
        [
            MakeGuide("g1", "Act 1 Starter", active: true),
            MakeGuide("g2", "Endgame"),
        ];

        harness.Vm.SetActiveProfile("poe2");
        await harness.Vm.EnsureLoadedAsync();

        GuideMutation mutation = MakeMutation(
            [MakeGuide("g1", "Act 1 Starter"), MakeGuide("g2", "Endgame", active: true)],
            "g2",
            "## Endgame\n### Gear\n- **Belt**: Ingenuity\n");
        harness.Guides.ActivateHandler = (key, guideId) =>
        {
            Assert.Equal("poe2", key);
            Assert.Equal("g2", guideId);
            return Task.FromResult(mutation);
        };

        GuidePillViewModel activePill = harness.Vm.Guides[0];
        await harness.Vm.ActivateGuideAsync(activePill);
        Assert.Empty(harness.Guides.ActivateCalls);

        GuidePillViewModel target = harness.Vm.Guides[1];
        await harness.Vm.ActivateGuideAsync(target);

        Assert.Single(harness.Guides.ActivateCalls);
        Assert.Equal(("poe2", "g2"), harness.Guides.ActivateCalls[0]);
        Assert.Equal("g2", harness.Vm.ActiveGuideId);
        Assert.True(harness.Vm.Guides[1].IsActive);
        Assert.False(harness.Vm.Guides[0].IsActive);
        Assert.Equal(["Endgame"], harness.Vm.Stages.Select(stage => stage.Title).ToArray());
        Assert.Equal("Endgame", harness.Vm.SelectedStage?.Title);
        Assert.False(harness.Vm.IsGuideBusy);
        Assert.Equal(ToastKind.Success, harness.Toast?.Kind);
        Assert.Equal("Activated Endgame", harness.Toast?.Message);
    }

    [Fact]
    public async Task Activating_a_guide_failure_toasts_error_and_clears_busy_state()
    {
        using var harness = new Harness();
        harness.Guides.ListResult =
        [
            MakeGuide("g1", "Act 1 Starter", active: true),
            MakeGuide("g2", "Endgame"),
        ];
        harness.Vm.SetActiveProfile("poe2");
        await harness.Vm.EnsureLoadedAsync();

        harness.Guides.ActivateHandler = (_, _) => Task.FromException<GuideMutation>(new InvalidOperationException("disk full"));

        await harness.Vm.ActivateGuideAsync(harness.Vm.Guides[1]);

        Assert.False(harness.Vm.IsGuideBusy);
        Assert.Equal("g1", harness.Vm.ActiveGuideId);
        Assert.Equal(ToastKind.Error, harness.Toast?.Kind);
        Assert.Equal("Could not activate guide: disk full", harness.Toast?.Message);
    }

    [Fact]
    public async Task Profile_switch_discards_stale_guide_mutation_and_skips_toast()
    {
        using var harness = new Harness();
        harness.Guides.ListResult =
        [
            MakeGuide("g1", "Act 1 Starter", active: true),
            MakeGuide("g2", "Endgame"),
        ];
        harness.Vm.SetActiveProfile("poe2");
        await harness.Vm.EnsureLoadedAsync();

        var pending = new TaskCompletionSource<GuideMutation>(TaskCreationOptions.RunContinuationsAsynchronously);
        harness.Guides.ActivateHandler = (_, _) => pending.Task;
        Task activation = harness.Vm.ActivateGuideAsync(harness.Vm.Guides[1]);
        Assert.True(harness.Vm.IsGuideBusy);

        harness.Vm.SetActiveProfile("general");
        await harness.Vm.EnsureLoadedAsync();
        Assert.False(harness.Vm.IsGuideBusy);

        pending.SetResult(MakeMutation([MakeGuide("g1", "Stale", active: true)], "g1", "## Stale\n- Should be ignored"));
        await activation;

        Assert.Equal("general", harness.Vm.ActiveProfileKey);
        Assert.Equal("General Gaming", harness.Vm.HeaderMeta);
        Assert.Equal(["Act 1"], harness.Vm.Stages.Select(stage => stage.Title).ToArray());
        Assert.Null(harness.Toast);
    }

    [Fact]
    public async Task Submit_shows_saving_label_and_disables_commands_while_busy()
    {
        using var harness = new Harness();
        harness.Guides.ListResult = [];
        harness.Vm.SetActiveProfile("poe2");
        await harness.Vm.EnsureLoadedAsync();
        harness.Vm.OpenAddGuide();
        harness.Vm.GuidePanelNotes = "## Storm Weaver\n- Arcane Surge";

        var pending = new TaskCompletionSource<GuideMutation>(TaskCreationOptions.RunContinuationsAsynchronously);
        harness.Guides.CreateHandler = (_, _) => pending.Task;

        Task submit = harness.Vm.SubmitGuideCommand.ExecuteAsync();
        Assert.True(harness.Vm.IsGuideBusy);
        Assert.Equal("Saving...", harness.Vm.GuideSubmitLabel);
        Assert.False(harness.Vm.CancelGuidePanelCommand.CanExecute(null));
        Assert.False(harness.Vm.PickGuideFilesCommand.CanExecute(null));
        Assert.False(harness.Vm.OpenAddGuideCommand.CanExecute(null));

        GuideSummary created = MakeGuide("storm-weaver", "Storm Weaver", active: true);
        pending.SetResult(MakeMutation([created], created.Id, "## Storm Weaver\n- Arcane Surge"));
        await submit;

        Assert.False(harness.Vm.IsGuideBusy);
        Assert.Equal("Save & Activate", harness.Vm.GuideSubmitLabel);
        Assert.Equal("Storm Weaver", harness.Vm.ActiveGuide?.Name);
        Assert.Equal("Build guide saved", harness.Toast?.Message);
    }

    [Fact]
    public async Task Add_guide_with_fake_file_picker_chips_and_pasted_notes_submits_payload()
    {
        using var harness = new Harness();
        harness.Guides.ListResult = [];
        harness.Vm.SetActiveProfile("poe2");
        await harness.Vm.EnsureLoadedAsync();
        Assert.True(harness.Vm.ShowEmptyNoGuides);
        Assert.Equal(
            "Add a build guide from a link, guide file, or pasted build notes for Path of Exile 2.",
            harness.Vm.NoGuidesMessage);
        Assert.Equal("Path of Exile 2 \u00b7 Saved", harness.Vm.EditorStatus);

        harness.Vm.OpenAddGuideCommand.Execute(null);
        Assert.True(harness.Vm.IsAddPanel);
        Assert.Equal("Add build guide", harness.Vm.GuidePanelTitle);
        Assert.Equal("Save & Activate", harness.Vm.GuideSubmitLabel);

        harness.PickedFiles =
        [
            new GuideFileAttachment("storm-weaver.build", "## Storm Weaver\n- Arcane Surge"),
            new GuideFileAttachment("notes.md", "# Notes\n- Keep mana"),
        ];
        await harness.Vm.PickGuideFilesCommand.ExecuteAsync();
        Assert.Equal(1, harness.PickerCalls);
        Assert.Equal(["storm-weaver.build", "notes.md"], harness.Vm.GuideFiles.Select(file => file.Name).ToArray());
        Assert.True(harness.Vm.HasGuideFiles);
        Assert.False(harness.Vm.HasNoGuideFiles);
        Assert.Equal("Remove storm-weaver.build", harness.Vm.GuideFiles[0].RemoveAutomationName);

        harness.Vm.GuideFiles[1].RemoveCommand.Execute(null);
        Assert.Equal(["storm-weaver.build"], harness.Vm.GuideFiles.Select(file => file.Name).ToArray());

        harness.Vm.GuidePanelName = "  Storm Weaver  ";
        harness.Vm.GuidePanelNotes = "## Storm Weaver\n- Arcane Surge";

        GuideWritePayload? captured = null;
        GuideSummary created = MakeGuide("storm-weaver", "Storm Weaver", active: true, source: "storm-weaver.build");
        harness.Guides.CreateHandler = (key, payload) =>
        {
            Assert.Equal("poe2", key);
            captured = payload;
            return Task.FromResult(MakeMutation([created], created.Id, "## Storm Weaver\n- Arcane Surge\n"));
        };

        await harness.Vm.SubmitGuideCommand.ExecuteAsync();

        Assert.NotNull(captured);
        Assert.Equal("Storm Weaver", captured!.Name);
        Assert.Equal("## Storm Weaver\n- Arcane Surge", captured.Content);
        Assert.True(captured.Activate);
        Assert.Single(captured.Files!);
        Assert.Equal("storm-weaver.build", captured.Files![0].Name);
        Assert.Equal("## Storm Weaver\n- Arcane Surge", captured.Files[0].Content);

        Assert.False(harness.Vm.IsGuidePanelOpen);
        Assert.False(harness.Vm.IsGuideBusy);
        Assert.Equal(["storm-weaver"], harness.Vm.Guides.Select(guide => guide.Id).ToArray());
        Assert.Equal("Storm Weaver", harness.Vm.ActiveGuide?.Name);
        Assert.Equal(["Storm Weaver"], harness.Vm.Stages.Select(stage => stage.Title).ToArray());
        Assert.Equal(ToastKind.Success, harness.Toast?.Kind);
        Assert.Equal("Build guide saved", harness.Toast?.Message);
        Assert.Equal("", harness.Vm.GuidePanelName);
        Assert.Equal("", harness.Vm.GuidePanelNotes);
        Assert.Empty(harness.Vm.GuideFiles);
    }

    [Fact]
    public async Task Add_guide_empty_submission_surfaces_service_validation_inline_and_toast()
    {
        using var harness = new Harness();
        harness.Guides.ListResult = [];
        harness.Vm.SetActiveProfile("poe2");
        await harness.Vm.EnsureLoadedAsync();
        harness.Vm.OpenAddGuide();

        GuideWritePayload? captured = null;
        harness.Guides.CreateHandler = (_, payload) =>
        {
            captured = payload;
            throw new GuideValidationException("Guide content or files must not be empty");
        };

        harness.Vm.GuidePanelName = "   ";
        harness.Vm.GuidePanelNotes = "   ";
        await harness.Vm.SubmitGuideCommand.ExecuteAsync();

        Assert.NotNull(captured);
        Assert.Null(captured!.Name);
        Assert.Null(captured.Content);
        Assert.Null(captured.Files);
        Assert.True(captured.Activate);
        Assert.True(harness.Vm.IsGuidePanelOpen);
        Assert.False(harness.Vm.IsGuideBusy);
        Assert.Equal("Guide content or files must not be empty", harness.Vm.GuidePanelError);
        Assert.True(harness.Vm.HasGuidePanelError);
        Assert.Equal(ToastKind.Error, harness.Toast?.Kind);
        Assert.Equal("Could not save build guide: Guide content or files must not be empty", harness.Toast?.Message);
    }

    [Fact]
    public async Task File_picker_error_shows_inline_panel_error_and_keeps_panel_open()
    {
        using var harness = new Harness();
        harness.Guides.ListResult = [];
        harness.Vm.SetActiveProfile("poe2");
        await harness.Vm.EnsureLoadedAsync();
        harness.Vm.OpenAddGuide();

        harness.PickerException = new InvalidOperationException("Could not read broken.md: access denied");
        await harness.Vm.PickGuideFilesCommand.ExecuteAsync();

        Assert.True(harness.Vm.IsGuidePanelOpen);
        Assert.Equal("Could not read broken.md: access denied", harness.Vm.GuidePanelError);
        Assert.Empty(harness.Vm.GuideFiles);
        Assert.Null(harness.Toast);
    }

    [Fact]
    public async Task Replace_guide_prefills_name_uses_UpdateAsync_and_toasts_saved()
    {
        using var harness = new Harness();
        GuideSummary existing = MakeGuide("g1", "Act 1 Starter", active: true);
        harness.Guides.ListResult = [existing];
        harness.Vm.SetActiveProfile("poe2");
        await harness.Vm.EnsureLoadedAsync();

        harness.Vm.OpenReplaceGuideCommand.Execute(null);
        Assert.True(harness.Vm.IsReplacePanel);
        Assert.Equal("Replace Act 1 Starter", harness.Vm.GuidePanelTitle);
        Assert.Equal("Current guide: Act 1 Starter", harness.Vm.GuidePanelCurrentLabel);
        Assert.True(harness.Vm.ShowGuidePanelCurrent);
        Assert.Equal("Act 1 Starter", harness.Vm.GuidePanelName);
        Assert.Equal("Replace Guide", harness.Vm.GuideSubmitLabel);

        harness.Vm.GuidePanelNotes = "## Updated\n- Swap to Fireball";

        GuideWritePayload? captured = null;
        harness.Guides.UpdateHandler = (key, guideId, payload) =>
        {
            Assert.Equal("poe2", key);
            Assert.Equal("g1", guideId);
            captured = payload;
            return Task.FromResult(MakeMutation([existing], "g1", "## Updated\n- Swap to Fireball\n"));
        };

        await harness.Vm.SubmitGuideCommand.ExecuteAsync();

        Assert.NotNull(captured);
        Assert.Equal("Act 1 Starter", captured!.Name);
        Assert.Equal("## Updated\n- Swap to Fireball", captured.Content);
        Assert.True(captured.Activate);
        Assert.Empty(harness.Guides.CreateCalls);
        Assert.False(harness.Vm.IsGuidePanelOpen);
        Assert.Equal("Updated", harness.Vm.Stages.Single().Title);
        Assert.Equal(ToastKind.Success, harness.Toast?.Kind);
        Assert.Equal("Build guide saved", harness.Toast?.Message);
    }

    [Fact]
    public async Task Remove_guide_requires_two_step_confirm_and_cancel_resets_state()
    {
        using var harness = new Harness();
        GuideSummary existing = MakeGuide("g1", "Act 1 Starter", active: true);
        harness.Guides.ListResult = [existing];
        harness.Vm.SetActiveProfile("poe2");
        await harness.Vm.EnsureLoadedAsync();

        harness.Vm.RequestRemoveCommand.Execute(null);
        Assert.True(harness.Vm.IsRemoveConfirming);
        Assert.False(harness.Vm.ShowReplaceHeader);
        Assert.False(harness.Vm.ShowRemoveHeader);
        Assert.True(harness.Vm.ShowConfirmRemoveHeader);
        Assert.True(harness.Vm.ShowCancelRemoveHeader);
        Assert.Empty(harness.Guides.DeleteCalls);

        harness.Vm.CancelRemoveCommand.Execute(null);
        Assert.False(harness.Vm.IsRemoveConfirming);
        Assert.True(harness.Vm.ShowRemoveHeader);
        Assert.False(harness.Vm.ShowConfirmRemoveHeader);
        Assert.Empty(harness.Guides.DeleteCalls);

        harness.Vm.RequestRemoveCommand.Execute(null);
        harness.Guides.DeleteHandler = (key, guideId) =>
        {
            Assert.Equal("poe2", key);
            Assert.Equal("g1", guideId);
            return Task.FromResult(MakeMutation([], null, "# Path of Exile 2 Copilot Profile\n"));
        };

        await harness.Vm.ConfirmRemoveCommand.ExecuteAsync();

        Assert.Single(harness.Guides.DeleteCalls);
        Assert.False(harness.Vm.IsRemoveConfirming);
        Assert.False(harness.Vm.IsGuideBusy);
        Assert.Empty(harness.Vm.Guides);
        Assert.Null(harness.Vm.ActiveGuideId);
        Assert.True(harness.Vm.ShowEmptyNoGuides);
        Assert.False(harness.Vm.ShowReplaceHeader);
        Assert.False(harness.Vm.ShowRemoveHeader);
        Assert.Equal(ToastKind.Success, harness.Toast?.Kind);
        Assert.Equal("Removed Act 1 Starter", harness.Toast?.Message);
    }

    [Fact]
    public async Task Remove_guide_failure_shows_banner_and_toast_and_keeps_active_guide()
    {
        using var harness = new Harness();
        harness.Guides.ListResult = [MakeGuide("g1", "Act 1 Starter", active: true)];
        harness.Vm.SetActiveProfile("poe2");
        await harness.Vm.EnsureLoadedAsync();
        harness.Vm.RequestRemoveCommand.Execute(null);
        harness.Guides.DeleteHandler = (_, _) => Task.FromException<GuideMutation>(new InvalidOperationException("locked"));

        await harness.Vm.ConfirmRemoveCommand.ExecuteAsync();

        Assert.False(harness.Vm.IsGuideBusy);
        Assert.Equal("g1", harness.Vm.ActiveGuideId);
        Assert.Equal("Could not remove guide: locked", harness.Vm.GuideActionError);
        Assert.True(harness.Vm.ShowGuideActionError);
        Assert.Equal(ToastKind.Error, harness.Toast?.Kind);
        Assert.Equal("Could not remove guide: locked", harness.Toast?.Message);
    }

    [Fact]
    public async Task Editor_tracks_dirty_state_preserves_draft_across_preview_and_reverts()
    {
        using var harness = new Harness();
        harness.Guides.ListResult = [MakeGuide("g1", "Act 1 Starter", active: true)];
        harness.Vm.SetActiveProfile("poe2");
        await harness.Vm.EnsureLoadedAsync();

        Assert.True(harness.Vm.ToggleModeCommand.CanExecute(null));
        harness.Vm.ToggleModeCommand.Execute(null);
        Assert.True(harness.Vm.IsEditMode);
        Assert.False(harness.Vm.IsDirty);
        Assert.Equal(Poe2Markdown, harness.Vm.Draft);
        Assert.Equal("Act 1 Starter \u00b7 Saved", harness.Vm.EditorStatus);
        Assert.False(harness.Vm.SaveCommand.CanExecute(null));
        Assert.False(harness.Vm.RevertCommand.CanExecute(null));

        string updated = Poe2Markdown + "\n## Act 3\n- Extra note";
        harness.Vm.Draft = updated;
        Assert.True(harness.Vm.IsDirty);
        Assert.Equal("Act 1 Starter \u00b7 Unsaved changes", harness.Vm.EditorStatus);
        Assert.True(harness.Vm.ShowRevertSaveHeader);
        Assert.True(harness.Vm.SaveCommand.CanExecute(null));
        Assert.True(harness.Vm.RevertCommand.CanExecute(null));

        harness.Vm.ToggleModeCommand.Execute(null);
        Assert.True(harness.Vm.IsPreviewMode);
        Assert.True(harness.Vm.IsDirty);
        Assert.Equal(["Act 1", "Act 2"], harness.Vm.Stages.Select(stage => stage.Title).ToArray());

        harness.Vm.ToggleModeCommand.Execute(null);
        Assert.True(harness.Vm.IsEditMode);
        Assert.Equal(updated, harness.Vm.Draft);
        Assert.True(harness.Vm.IsDirty);

        harness.Vm.RevertCommand.Execute(null);
        Assert.False(harness.Vm.IsDirty);
        Assert.Equal(Poe2Markdown, harness.Vm.Draft);
        Assert.Equal("Act 1 Starter \u00b7 Saved", harness.Vm.EditorStatus);
    }

    [Fact]
    public async Task Save_updates_saved_content_stages_and_toasts()
    {
        using var harness = new Harness();
        harness.Guides.ListResult = [MakeGuide("g1", "Act 1 Starter", active: true)];
        harness.Vm.SetActiveProfile("poe2");
        await harness.Vm.EnsureLoadedAsync();
        harness.Vm.ToggleMode();

        string updated = Poe2Markdown + "\n## Act 3\n### Notes\n- Extra note";
        harness.Vm.Draft = updated;
        await harness.Vm.SaveCommand.ExecuteAsync();

        Assert.Single(harness.Profiles.SaveCalls);
        Assert.Equal(("poe2", updated), harness.Profiles.SaveCalls[0]);
        Assert.False(harness.Vm.IsSaving);
        Assert.False(harness.Vm.IsDirty);
        Assert.Equal(updated, harness.Vm.SavedContent);
        Assert.Equal(updated, harness.Vm.Draft);
        Assert.Equal(["Act 1", "Act 2", "Act 3"], harness.Vm.Stages.Select(stage => stage.Title).ToArray());
        Assert.Equal(ToastKind.Success, harness.Toast?.Kind);
        Assert.Equal("Build guide saved", harness.Toast?.Message);
    }

    [Fact]
    public async Task Save_failure_keeps_draft_shows_editor_banner_and_toasts_error()
    {
        using var harness = new Harness();
        harness.Guides.ListResult = [MakeGuide("g1", "Act 1 Starter", active: true)];
        harness.Vm.SetActiveProfile("poe2");
        await harness.Vm.EnsureLoadedAsync();
        harness.Vm.ToggleMode();

        string updated = Poe2Markdown + "\n## Act 3\n- Extra note";
        harness.Vm.Draft = updated;
        harness.Profiles.SaveHandler = (_, _) => Task.FromException(new IOException("readonly"));

        await harness.Vm.SaveCommand.ExecuteAsync();

        Assert.False(harness.Vm.IsSaving);
        Assert.True(harness.Vm.IsDirty);
        Assert.Equal(updated, harness.Vm.Draft);
        Assert.Equal(Poe2Markdown, harness.Vm.SavedContent);
        Assert.Equal("Could not save build guide: readonly", harness.Vm.EditorError);
        Assert.True(harness.Vm.HasEditorError);
        Assert.Equal(ToastKind.Error, harness.Toast?.Kind);
        Assert.Equal("Could not save build guide: readonly", harness.Toast?.Message);
        Assert.True(harness.Vm.SaveCommand.CanExecute(null));
    }

    [Fact]
    public async Task RevertDraft_clears_editor_error_and_notifies_editor_error_bindings()
    {
        using var harness = new Harness();
        harness.Guides.ListResult = [MakeGuide("g1", "Act 1 Starter", active: true)];
        harness.Vm.SetActiveProfile("poe2");
        await harness.Vm.EnsureLoadedAsync();
        harness.Vm.ToggleMode();
        harness.Vm.Draft = Poe2Markdown + "\n## Act 3\n- Extra note";
        harness.Profiles.SaveHandler = (_, _) => Task.FromException(new IOException("readonly"));

        await harness.Vm.SaveCommand.ExecuteAsync();
        Assert.True(harness.Vm.HasEditorError);
        Assert.Equal("Could not save build guide: readonly", harness.Vm.EditorError);

        var changed = new List<string>();
        harness.Vm.PropertyChanged += (_, args) =>
        {
            if (!string.IsNullOrEmpty(args.PropertyName))
            {
                changed.Add(args.PropertyName);
            }
        };

        harness.Vm.RevertCommand.Execute(null);

        Assert.False(harness.Vm.HasEditorError);
        Assert.Equal(string.Empty, harness.Vm.EditorError);
        Assert.False(harness.Vm.IsDirty);
        Assert.Contains(nameof(GuidesViewModel.EditorError), changed);
        Assert.Contains(nameof(GuidesViewModel.HasEditorError), changed);
    }

    [Fact]
    public async Task Guide_list_failure_disables_guide_ui_but_keeps_legacy_preview_and_editor()
    {
        using var harness = new Harness();
        harness.Guides.ListHandler = _ => throw new IOException("index corrupt");
        harness.Vm.SetActiveProfile("poe2");
        await harness.Vm.EnsureLoadedAsync();

        Assert.True(harness.Vm.IsLoaded);
        Assert.False(harness.Vm.GuidesSupported);
        Assert.False(harness.Vm.ShowAddGuideHeader);
        Assert.False(harness.Vm.ShowGuideStrip);
        Assert.True(harness.Vm.ShowGuideLoadError);
        Assert.Equal("Could not load saved build guides: index corrupt", harness.Vm.GuideLoadError);
        Assert.True(harness.Vm.ShowLegacyPreview);
        Assert.False(harness.Vm.ShowLegacyEmpty);
        Assert.True(harness.Vm.ShowStagePreview);
        Assert.True(harness.Vm.ShowEditMarkdownHeader);
        Assert.False(harness.Vm.OpenAddGuideCommand.CanExecute(null));

        harness.Vm.ToggleModeCommand.Execute(null);
        Assert.True(harness.Vm.IsEditMode);
        harness.Vm.Draft = "# Changed\n";
        await harness.Vm.SaveCommand.ExecuteAsync();
        Assert.Single(harness.Profiles.SaveCalls);
    }

    [Fact]
    public async Task Guide_list_failure_with_empty_prompt_shows_legacy_empty_state()
    {
        using var harness = new Harness();
        harness.Profiles.GetHandler = key => Task.FromResult(MakeDocument(key, "Path of Exile 2", ""));
        harness.Guides.ListHandler = _ => throw new IOException("index corrupt");
        harness.Vm.SetActiveProfile("poe2");
        await harness.Vm.EnsureLoadedAsync();

        Assert.True(harness.Vm.ShowLegacyPreview);
        Assert.True(harness.Vm.ShowLegacyEmpty);
        Assert.False(harness.Vm.ShowStagePreview);
        Assert.True(harness.Vm.ToggleModeCommand.CanExecute(null));
    }

    [Fact]
    public async Task Document_load_failure_shows_error_and_retry_recovers()
    {
        using var harness = new Harness();
        bool fail = true;
        harness.Profiles.GetHandler = key => fail
            ? Task.FromException<ProfileDocument>(new IOException("Profile file missing"))
            : Task.FromResult(MakeDocument(key, "Path of Exile 2", Poe2Markdown));
        harness.Guides.ListResult = [MakeGuide("g1", "Act 1 Starter", active: true)];

        harness.Vm.SetActiveProfile("poe2");
        await harness.Vm.EnsureLoadedAsync();

        Assert.False(harness.Vm.IsLoaded);
        Assert.True(harness.Vm.HasLoadError);
        Assert.Equal("Profile file missing", harness.Vm.LoadError);
        Assert.False(harness.Vm.IsLoading);
        Assert.True(harness.Vm.RetryCommand.CanExecute(null));

        fail = false;
        await harness.Vm.RetryCommand.ExecuteAsync();

        Assert.True(harness.Vm.IsLoaded);
        Assert.False(harness.Vm.HasLoadError);
        Assert.Equal("", harness.Vm.LoadError);
        Assert.Equal("Act 1 Starter", harness.Vm.ActiveGuide?.Name);
        Assert.Equal(2, harness.Profiles.GetCalls.Count);
    }

    [Fact]
    public async Task Guides_without_an_active_guide_show_no_active_empty_state()
    {
        using var harness = new Harness();
        harness.Guides.ListResult = [MakeGuide("g1", "Starter"), MakeGuide("g2", "Endgame")];
        harness.Vm.SetActiveProfile("poe2");
        await harness.Vm.EnsureLoadedAsync();

        Assert.Null(harness.Vm.ActiveGuideId);
        Assert.True(harness.Vm.ShowGuideStrip);
        Assert.True(harness.Vm.ShowEmptyNoActive);
        Assert.False(harness.Vm.ShowEmptyNoGuides);
        Assert.False(harness.Vm.ShowEmptyNoStages);
        Assert.False(harness.Vm.ShowStagePreview);
    }

    [Fact]
    public async Task Active_guide_without_stage_notes_shows_no_stage_notes_empty_state()
    {
        using var harness = new Harness();
        harness.Profiles.GetHandler = key => Task.FromResult(MakeDocument(key, "Path of Exile 2", ""));
        harness.Guides.ListResult = [MakeGuide("g1", "Empty Guide", active: true)];
        harness.Vm.SetActiveProfile("poe2");
        await harness.Vm.EnsureLoadedAsync();

        Assert.True(harness.Vm.ShowEmptyNoStages);
        Assert.True(harness.Vm.ShowGuideStrip);
        Assert.False(harness.Vm.ShowStagePreview);
        Assert.False(harness.Vm.ShowEmptyNoGuides);
    }

    [Fact]
    public async Task Selected_stage_without_sections_reports_empty_stage()
    {
        using var harness = new Harness();
        const string markdown = """
# Profile

## Act 1
### Notes
Some notes.

## Act 2
""";
        harness.Profiles.GetHandler = key => Task.FromResult(MakeDocument(key, "Path of Exile 2", markdown));
        harness.Guides.ListResult = [MakeGuide("g1", "Guide", active: true)];
        harness.Vm.SetActiveProfile("poe2");
        await harness.Vm.EnsureLoadedAsync();

        Assert.Equal(["Act 1", "Act 2"], harness.Vm.Stages.Select(stage => stage.Title).ToArray());
        Assert.False(harness.Vm.IsCurrentStageEmpty);

        harness.Vm.SelectedStage = harness.Vm.Stages[1];
        Assert.True(harness.Vm.IsCurrentStageEmpty);
        Assert.Empty(harness.Vm.SelectedStageSections);
    }

    private static ProfileDocument MakeDocument(string key, string displayName, string content)
    {
        return new ProfileDocument
        {
            Key = key,
            DisplayName = displayName,
            PromptFile = $"C:\\repo\\profiles\\{key}.md",
            Content = content,
        };
    }

    private static GuideSummary MakeGuide(
        string id,
        string name,
        bool active = false,
        string source = "",
        int size = 0)
    {
        return new GuideSummary
        {
            Id = id,
            Name = name,
            Source = source,
            SizeBytes = size,
            IsActive = active,
        };
    }

    private static GuideMutation MakeMutation(
        IReadOnlyList<GuideSummary> guides,
        string? activeGuideId,
        string content)
    {
        return new GuideMutation
        {
            Guides = guides,
            ActiveGuideId = activeGuideId,
            Content = content,
            PromptChanged = true,
        };
    }

    private sealed class Harness : IDisposable
    {
        private readonly List<GuideFileAttachment> _pickedFiles = [];

        public Harness()
        {
            Profiles.GetHandler = key => Task.FromResult(MakeDocument(
                key,
                key == "general" ? "General Gaming" : "Path of Exile 2",
                key == "general" ? GeneralMarkdown : Poe2Markdown));
            Toasts = new ToastService(
                new ImmediateUiDispatcher(),
                timerFactory: (_, _) => new NoopTimer());
            Vm = new GuidesViewModel(
                new ImmediateUiDispatcher(),
                Toasts,
                Profiles,
                Guides,
                PickFiles);
        }

        public FakeProfileDocumentService Profiles { get; } = new();

        public FakeGuideService Guides { get; } = new();

        public ToastService Toasts { get; }

        public GuidesViewModel Vm { get; }

        public ToastItem? Toast => Toasts.Toasts.LastOrDefault();

        public IReadOnlyList<GuideFileAttachment> PickedFiles
        {
            get => _pickedFiles;
            set
            {
                _pickedFiles.Clear();
                _pickedFiles.AddRange(value);
            }
        }

        public Exception? PickerException { get; set; }

        public int PickerCalls { get; private set; }

        public void Dispose()
        {
            Toasts.Dispose();
        }

        private IReadOnlyList<GuideFileAttachment> PickFiles()
        {
            PickerCalls++;
            if (PickerException is not null)
            {
                throw PickerException;
            }

            return _pickedFiles.ToList();
        }
    }

    private sealed class FakeProfileDocumentService : IProfileDocumentService
    {
        public Func<string, Task<ProfileDocument>> GetHandler { get; set; } =
            _ => Task.FromException<ProfileDocument>(new InvalidOperationException("No handler configured."));

        public Func<string, string, Task> SaveHandler { get; set; } = (_, _) => Task.CompletedTask;

        public List<string> GetCalls { get; } = [];

        public List<(string Key, string Content)> SaveCalls { get; } = [];

        public Task<ProfileDocument> GetAsync(string profileKey)
        {
            GetCalls.Add(profileKey);
            return GetHandler(profileKey);
        }

        public Task SaveAsync(string profileKey, string content)
        {
            SaveCalls.Add((profileKey, content));
            return SaveHandler(profileKey, content);
        }

        public Task ActivateProfileAsync(string profileKey) => Task.CompletedTask;
    }

    private sealed class FakeGuideService : IGuideService
    {
        public IReadOnlyList<GuideSummary> ListResult { get; set; } = [];

        public Func<string, IReadOnlyList<GuideSummary>>? ListHandler { get; set; }

        public Func<string, GuideWritePayload, Task<GuideMutation>> CreateHandler { get; set; } =
            (_, _) => Task.FromException<GuideMutation>(new InvalidOperationException("Create not configured."));

        public Func<string, string, GuideWritePayload, Task<GuideMutation>> UpdateHandler { get; set; } =
            (_, _, _) => Task.FromException<GuideMutation>(new InvalidOperationException("Update not configured."));

        public Func<string, string, Task<GuideMutation>> ActivateHandler { get; set; } =
            (_, _) => Task.FromException<GuideMutation>(new InvalidOperationException("Activate not configured."));

        public Func<string, string, Task<GuideMutation>> DeleteHandler { get; set; } =
            (_, _) => Task.FromException<GuideMutation>(new InvalidOperationException("Delete not configured."));

        public List<string> ListCalls { get; } = [];

        public List<(string Key, GuideWritePayload Payload)> CreateCalls { get; } = [];

        public List<(string Key, string GuideId, GuideWritePayload Payload)> UpdateCalls { get; } = [];

        public List<(string Key, string GuideId)> ActivateCalls { get; } = [];

        public List<(string Key, string GuideId)> DeleteCalls { get; } = [];

        public IReadOnlyList<GuideSummary> List(string profileKey)
        {
            ListCalls.Add(profileKey);
            return ListHandler is not null ? ListHandler(profileKey) : ListResult;
        }

        public Task<GuideMutation> CreateAsync(string profileKey, GuideWritePayload payload)
        {
            CreateCalls.Add((profileKey, payload));
            return CreateHandler(profileKey, payload);
        }

        public Task<GuideMutation> UpdateAsync(string profileKey, string guideId, GuideWritePayload payload)
        {
            UpdateCalls.Add((profileKey, guideId, payload));
            return UpdateHandler(profileKey, guideId, payload);
        }

        public Task<GuideMutation> ActivateAsync(string profileKey, string guideId)
        {
            ActivateCalls.Add((profileKey, guideId));
            return ActivateHandler(profileKey, guideId);
        }

        public Task<GuideMutation> DeleteAsync(string profileKey, string guideId)
        {
            DeleteCalls.Add((profileKey, guideId));
            return DeleteHandler(profileKey, guideId);
        }
    }

    private sealed class NoopTimer : IDisposable
    {
        public void Dispose()
        {
        }
    }
}
