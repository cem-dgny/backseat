using System.Globalization;
using System.IO;
using System.Text;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Threading;
using Backseat.App.Controls.Common;
using Backseat.App.Controls.Settings;
using Backseat.App.Infrastructure;
using Backseat.App.Tests.Infrastructure;
using Backseat.App.Tests.Services;
using Backseat.App.ViewModels;
using Backseat.App.Views;
using Backseat.Core.Contracts;
using Backseat.Core.Memory;
using Xunit;

namespace Backseat.App.Tests.Ui;

public sealed class ProfileManagerPanelStaTests
{
    [Theory]
    [InlineData(ThemeCatalog.CarbonCobalt, 760, 800)]
    [InlineData(ThemeCatalog.CarbonCobalt, 1280, 820)]
    [InlineData(ThemeCatalog.ObsidianAzure, 760, 800)]
    [InlineData(ThemeCatalog.ObsidianAzure, 1280, 820)]
    public void Profile_draft_survives_back_and_actions_stay_pinned(string theme, int width, int height)
    {
        StaTestApplication.RunOnSta(() =>
        {
            using var harness = new PanelHarness();
            var view = harness.View;
            var profiles = harness.Vm.Profiles;
            void Render() => VisualFixture.RenderPng(view, width, height);
            try
            {
                Themes.ThemePaletteService.ApplyTheme(theme);
                Render();
                Assert.Equal("Use Save for profile edits", harness.Vm.SaveStatusText);
                foreach (bool save in new[] { false, true })
                {
                    profiles.Profiles[0].EditCommand.Execute(null);
                    WaitForCompleted(profiles.PendingOperation);
                    Render();
                    Assert.False(profiles.HasUnsavedChanges);
                    FindVisibleByAutomationName<TextBox>(view, "Edit profile display name").Text = "Draft name";
                    Assert.True(profiles.HasUnsavedChanges);
                    harness.Vm.BackToOverviewCommand.Execute(null);
                    Render();
                    harness.Vm.OpenSection(SettingsSection.GamesAndProfiles);
                    Render();
                    Assert.Equal("Draft name", profiles.EditDisplayName);
                    Assert.Equal("Path of Exile 2", profiles.Profiles[0].DisplayName);
                    var scroll = (ScrollViewer)view.FindName("ContentScroll");
                    scroll.ScrollToEnd();
                    Render();
                    Assert.Contains(FindVisualChildren<TextBlock>(view),
                        block => block.Text == "Unsaved" && IsEffectivelyVisible(block, view));
                    Button action = FindVisibleByAutomationName<Button>(view, save ? "Save profile" : "Revert profile edit");
                    Assert.InRange(action.TranslatePoint(new Point(), view).Y, 0, scroll.TranslatePoint(new Point(), view).Y);
                    action.Command.Execute(null);
                    WaitForCompleted(profiles.PendingOperation);
                    Render();
                    Assert.False(profiles.HasUnsavedChanges);
                    Assert.Equal(save ? "Draft name" : "Path of Exile 2", profiles.Profiles[0].DisplayName);
                }
            }
            finally
            {
                Themes.ThemePaletteService.ApplyTheme(ThemeCatalog.DefaultTheme);
            }
        });
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void Unsaved_draft_blocks_switching_to_another_row_and_recovers_after_save_or_revert(bool saveAfterBlock)
    {
        StaTestApplication.RunOnSta(() =>
        {
            SettingsViewStaTests.RunWithBindingTrace(() =>
            {
                using var harness = new PanelHarness();
                SettingsView view = harness.View;
                ProfileManagerViewModel profiles = harness.Vm.Profiles;
                void Render() => VisualFixture.RenderPng(view, 1280, 800);
                Render();
                ProfileManagerPanelControl panel = Assert.Single(
                    FindVisualChildren<ProfileManagerPanelControl>(view));

                // Edit PoE2 to "Draft name" and save it.
                Button poe2Edit = FindButtonsByAutomationName(panel, "Edit profile")[0];
                Assert.True(poe2Edit.IsEnabled);
                poe2Edit.Command.Execute(null);
                WaitForCompleted(profiles.PendingOperation);
                Render();
                TextBox display = FindVisibleByAutomationName<TextBox>(view, "Edit profile display name");
                display.Text = "Draft name";
                view.UpdateLayout();
                Assert.Equal("Draft name", profiles.EditDisplayName);
                Button saveButton = FindVisibleByAutomationName<Button>(view, "Save profile");
                saveButton.Command.Execute(null);
                WaitForCompleted(profiles.PendingOperation);
                Render();
                Assert.False(profiles.HasEditingProfile);
                Assert.Equal("Draft name", harness.Manager.Records.Single(row => row.Key == "poe2").DisplayName);

                // Edit PoE2 again to "Lost name" and leave it unsaved.
                poe2Edit = FindButtonsByAutomationName(panel, "Edit profile")[0];
                Assert.True(poe2Edit.IsEnabled);
                poe2Edit.Command.Execute(null);
                WaitForCompleted(profiles.PendingOperation);
                Render();
                display = FindVisibleByAutomationName<TextBox>(view, "Edit profile display name");
                display.Text = "Lost name";
                view.UpdateLayout();
                Render();
                Assert.True(profiles.HasUnsavedChanges);
                Assert.Equal("Lost name", profiles.EditDisplayName);
                List<Button> editButtons = FindButtonsByAutomationName(panel, "Edit profile");
                Assert.Equal(2, editButtons.Count);
                Assert.All(editButtons, button => Assert.False(button.IsEnabled));
                Assert.Equal(ProfileManagerViewModel.UnsavedSwitchBlockedMessage, editButtons[1].ToolTip);

                // Attempting to Edit General Gaming must not discard the PoE2 draft.
                ProfileRowViewModel generalRow = profiles.Profiles.Single(row => row.Key == "general");
                int readsBefore = harness.Manager.ReadPromptCalls.Count;
                generalRow.EditCommand.Execute(null);
                WaitForCompleted(profiles.PendingOperation);
                Render();
                Assert.Equal("poe2", profiles.EditingKey);
                Assert.True(profiles.HasEditingProfile);
                Assert.True(profiles.HasUnsavedChanges);
                Assert.Equal("Lost name", profiles.EditDisplayName);
                Assert.Equal("## Act 1", profiles.EditPromptContent);
                Assert.True(profiles.Profiles.Single(row => row.Key == "poe2").IsEditing);
                Assert.False(profiles.Profiles.Single(row => row.Key == "general").IsEditing);
                Assert.Equal(readsBefore, harness.Manager.ReadPromptCalls.Count);
                Assert.Equal("Draft name", harness.Manager.Records.Single(row => row.Key == "poe2").DisplayName);
                Assert.Single(harness.Manager.UpdateRequests);
                Assert.True(profiles.HasEditGuardHint);
                var pinnedGuardHint = Assert.IsType<TextBlock>(view.FindName("PinnedProfileEditGuardHint"));
                Assert.True(IsEffectivelyVisible(pinnedGuardHint, view));
                Assert.Equal(ProfileManagerViewModel.UnsavedSwitchBlockedMessage, pinnedGuardHint.Text);
                Assert.Contains(
                    FindVisualChildren<TextBlock>(view),
                    block => IsEffectivelyVisible(block, view) && block.Text == "Unsaved");
                Assert.All(
                    FindButtonsByAutomationName(panel, "Edit profile"),
                    button => Assert.False(button.IsEnabled));

                // Save or Revert releases the guard, then switching succeeds cleanly.
                if (saveAfterBlock)
                {
                    Button pinnedSave = FindVisibleByAutomationName<Button>(view, "Save profile");
                    pinnedSave.Command.Execute(null);
                    WaitForCompleted(profiles.PendingOperation);
                }
                else
                {
                    Button pinnedRevert = FindVisibleByAutomationName<Button>(view, "Revert profile edit");
                    pinnedRevert.Command.Execute(null);
                    WaitForCompleted(profiles.PendingOperation);
                }

                Render();
                string expectedStoredPoe2 = saveAfterBlock ? "Lost name" : "Draft name";
                Assert.Equal(
                    expectedStoredPoe2,
                    harness.Manager.Records.Single(row => row.Key == "poe2").DisplayName);
                Assert.False(profiles.HasEditingProfile);
                Assert.False(profiles.HasUnsavedChanges);
                Assert.False(profiles.HasEditGuardHint);
                List<Button> enabledEditButtons = FindButtonsByAutomationName(panel, "Edit profile");
                Assert.Equal(2, enabledEditButtons.Count);
                Assert.All(enabledEditButtons, button => Assert.True(button.IsEnabled));
                enabledEditButtons[1].Command.Execute(null);
                WaitForCompleted(profiles.PendingOperation);
                Render();
                Assert.Equal("general", profiles.EditingKey);
                Assert.True(profiles.Profiles.Single(row => row.Key == "general").IsEditing);
                Assert.False(profiles.Profiles.Single(row => row.Key == "poe2").IsEditing);
                Assert.Equal("General Gaming", profiles.EditDisplayName);
                Assert.Equal("## Voice & Response Style", profiles.EditPromptContent);
                Assert.Equal(
                    expectedStoredPoe2,
                    harness.Manager.Records.Single(row => row.Key == "poe2").DisplayName);
            });
        });
    }

    [Theory]
    [InlineData(1280, 820)]
    [InlineData(760, 800)]
    public void Oversized_trusted_resource_link_save_surfaces_validation_error_without_scrolling(
        int width,
        int height)
    {
        StaTestApplication.RunOnSta(() =>
        {
            SettingsViewStaTests.RunWithBindingTrace(() =>
            {
                using var temp = new TempDirectory();
                var store = new TrustedResourceLinksStore(temp.Root);
                using var harness = new PanelHarness(resourceLinksStore: store);
                SettingsView view = harness.View;
                ProfileManagerViewModel profiles = harness.Vm.Profiles;
                VisualFixture.RenderPng(view, width, height);
                ProfileRowViewModel poe2Row = profiles.Profiles.Single(row => row.Key == "poe2");
                poe2Row.EditCommand.Execute(null);
                WaitForCompleted(profiles.PendingOperation);
                VisualFixture.RenderPng(view, width, height);

                string longLink =
                    "- https://poe2.example/" + new string('a', TrustedResourceLinksStore.MaxBytes) + "\n";
                Assert.True(
                    Encoding.UTF8.GetByteCount(longLink) > TrustedResourceLinksStore.MaxBytes);
                TextBox linksBox = FindVisibleByAutomationName<TextBox>(view, "Edit trusted resource links");
                linksBox.Text = longLink;
                view.UpdateLayout();
                Assert.True(profiles.HasUnsavedChanges);
                Assert.True(
                    Encoding.UTF8.GetByteCount(profiles.EditResourceLinksContent)
                        > TrustedResourceLinksStore.MaxBytes);

                Button save = FindVisibleByAutomationName<Button>(view, "Save profile");
                save.Command.Execute(null);
                WaitForCompleted(profiles.PendingOperation);
                view.UpdateLayout();
                VisualFixture.RenderPng(view, width, height);

                Assert.True(profiles.HasEditingProfile);
                Assert.True(profiles.HasUnsavedChanges);
                Assert.True(profiles.HasEditError);
                Assert.Contains("Trusted resource links", profiles.EditError, StringComparison.Ordinal);
                Assert.Contains(
                    TrustedResourceLinksStore.MaxBytes.ToString(CultureInfo.InvariantCulture),
                    profiles.EditError,
                    StringComparison.Ordinal);
                Assert.False(store.Read("poe2", "Path of Exile 2").Exists);
                Assert.False(File.Exists(store.GetPath("poe2")));
                Assert.Empty(harness.Manager.UpdateRequests);

                var pinnedError = Assert.IsType<TextBlock>(view.FindName("PinnedProfileEditError"));
                Assert.True(IsEffectivelyVisible(pinnedError, view));
                Assert.Equal(profiles.EditError, pinnedError.Text);
                var scroll = Assert.IsType<ScrollViewer>(view.FindName("ContentScroll"));
                scroll.ScrollToEnd();
                view.UpdateLayout();
                VisualFixture.RenderPng(view, width, height);
                Assert.True(IsEffectivelyVisible(pinnedError, view));
                Button pinnedSave = FindVisibleByAutomationName<Button>(view, "Save profile");
                Point saveTop = pinnedSave.TranslatePoint(new Point(), view);
                double saveBottom = saveTop.Y + pinnedSave.ActualHeight;
                Point errorTop = pinnedError.TranslatePoint(new Point(), view);
                Point scrollTop = scroll.TranslatePoint(new Point(), view);
                Assert.InRange(errorTop.Y, saveTop.Y, saveBottom + 24);
                Assert.True(errorTop.Y + pinnedError.ActualHeight <= scrollTop.Y + 1);
                AssertNoHorizontalOverflow(view, width);
                AssertScrollHasNoHorizontalOverflow(view, width);
            });
        });
    }

    [Fact]
    public void Panel_renders_profiles_create_edit_and_delete_states_without_binding_errors()
    {
        StaTestApplication.RunOnSta(() =>
        {
            SettingsViewStaTests.RunWithBindingTrace(() =>
            {
                using var harness = new PanelHarness();
                SettingsView view = harness.View;
                VisualFixture.RenderPng(view, 1280, 800);
                ProfileManagerPanelControl panel = Assert.Single(
                    FindVisualChildren<ProfileManagerPanelControl>(view));

                Assert.DoesNotContain(FindVisualChildren<TextBlock>(panel), block => block.Text == "Game Profiles");
                Assert.Contains(
                    FindVisualChildren<TextBlock>(view),
                    block => IsEffectivelyVisible(block, view) && block.Text == "Games & Profiles");
                Assert.Empty(FindVisualChildren<KeycapBadge>(panel));
                Assert.DoesNotContain(
                    FindVisualChildren<TextBlock>(panel),
                    block => block.Text.Contains("config.toml", StringComparison.OrdinalIgnoreCase));
                var newButton = Assert.IsType<Button>(panel.FindName("NewProfileButton"));
                Assert.Equal("+ New profile", newButton.Content);
                Assert.Equal("New profile", AutomationProperties.GetName(newButton));
                Assert.Same(harness.Vm.Profiles.ToggleNewProfileCommand, newButton.Command);

                foreach ((int width, int height) in new[] { (1280, 800), (560, 800) })
                {
                    byte[] png = VisualFixture.RenderPng(view, width, height);
                    Assert.NotEmpty(png);
                    AssertNoHorizontalOverflow(view, width);
                    AssertScrollHasNoHorizontalOverflow(view, width);
                }

                Assert.Contains(FindVisualChildren<TextBlock>(panel), block => block.Text == "Path of Exile 2");
                Assert.Contains(FindVisualChildren<TextBlock>(panel), block => block.Text == "General Gaming");
                Assert.Contains(FindVisualChildren<TextBlock>(panel), block => block.Text == "PoE2");
                Assert.Contains(FindVisualChildren<TextBlock>(panel), block => block.Text == "Generic");
                Assert.Contains(FindVisualChildren<TextBlock>(panel), block => block.Text == "Active");

                List<Button> editButtons = FindButtonsByAutomationName(panel, "Edit profile");
                Assert.Equal(2, editButtons.Count);
                Assert.All(editButtons, button => Assert.Equal("Edit", button.Content));
                List<Button> duplicateButtons = FindButtonsByAutomationName(panel, "Duplicate profile");
                Assert.Equal(2, duplicateButtons.Count);
                Assert.All(duplicateButtons, button =>
                {
                    Assert.Equal("IconCopy", Assert.IsType<IconView>(button.Content).Icon);
                    Assert.Equal("Duplicate profile", button.ToolTip);
                    Assert.Equal(24, button.Width);
                });
                List<Button> deleteButtons = FindButtonsByAutomationName(panel, "Delete profile");
                Assert.Equal(2, deleteButtons.Count);
                Assert.All(deleteButtons, button => Assert.Equal("Delete?", button.Content));
                Assert.All(deleteButtons, button => Assert.Equal("Delete this profile", button.ToolTip));

                TextBlock poe2Name = FindVisualChildren<TextBlock>(panel)
                    .Single(block => IsEffectivelyVisible(block, panel) && block.Text == "Path of Exile 2");
                Assert.Equal("Key: poe2", poe2Name.ToolTip);
                Assert.DoesNotContain(
                    FindVisualChildren<TextBlock>(panel),
                    block => IsEffectivelyVisible(block, panel)
                        && (block.Text == "poe2" || block.Text == "general"));

                newButton.Command.Execute(null);
                VisualFixture.RenderPng(view, 1280, 800);

                var newPanel = Assert.IsType<StackPanel>(panel.FindName("NewProfilePanel"));
                Assert.Equal(Visibility.Visible, newPanel.Visibility);

                TextBox displayBox = FindVisibleByAutomationName<TextBox>(panel, "Profile display name");
                ComboBox templateCombo = FindVisibleByAutomationName<ComboBox>(panel, "Profile template");
                CheckBox activateBox = FindVisibleByAutomationName<CheckBox>(panel, "Activate after creating");
                TextBox promptBox = FindVisibleByAutomationName<TextBox>(panel, "Profile prompt");
                Assert.Null(panel.FindName("NewKeyBox"));
                Assert.DoesNotContain(
                    FindVisualChildren<TextBox>(panel),
                    box => IsEffectivelyVisible(box, panel)
                        && AutomationProperties.GetName(box) == "Profile key");
                Assert.DoesNotContain(
                    FindVisualChildren<ComboBox>(panel),
                    combo => IsEffectivelyVisible(combo, panel)
                        && AutomationProperties.GetName(combo) == "Memory schema");
                Assert.False(harness.Vm.Profiles.IsAdvancedExpanded);

                Assert.Equal("general", templateCombo.SelectedValue);
                Assert.Equal("generic", harness.Vm.Profiles.NewMemorySchema);
                Assert.True(activateBox.IsChecked);
                Button advancedButton = FindVisibleByAutomationName<Button>(panel, "Advanced profile options");
                Assert.Equal("Advanced", advancedButton.Content);
                Assert.NotEmpty(templateCombo.Items.Cast<ProfileTemplate>());
                Assert.All(
                    templateCombo.Items.Cast<ProfileTemplate>(),
                    template => Assert.Equal(template.Label, template.ToString()));
                Assert.Equal("Segoe UI Variable Text, Segoe UI", promptBox.FontFamily.Source);
                Assert.Contains(
                    FindVisualChildren<TextBlock>(panel),
                    block => IsEffectivelyVisible(block, panel) && block.Text == "Game coaching notes");
                Assert.DoesNotContain(
                    FindVisualChildren<TextBlock>(panel),
                    block => IsEffectivelyVisible(block, panel) && block.Text == "Prompt (Markdown)");
                Assert.Equal(
                    ((SolidColorBrush)Application.Current!.FindResource("BgInsetBrush")).Color,
                    ((SolidColorBrush)promptBox.Background).Color);

                displayBox.Text = "Souls Run";
                Assert.Equal("Souls Run", harness.Vm.Profiles.NewDisplayName);
                Assert.Equal("souls-run", harness.Vm.Profiles.NewKey);

                harness.Vm.Profiles.SelectedTemplateId = "souls";
                view.UpdateLayout();
                Assert.Equal("souls", templateCombo.SelectedValue);
                Assert.Equal("generic", harness.Vm.Profiles.NewMemorySchema);
                Assert.Equal("Souls Run", displayBox.Text);

                advancedButton.Command.Execute(null);
                view.UpdateLayout();
                Assert.True(harness.Vm.Profiles.IsAdvancedExpanded);
                Assert.Equal("Hide advanced", advancedButton.Content);
                ComboBox schemaCombo = FindVisibleByAutomationName<ComboBox>(panel, "Memory schema");
                Assert.Equal("generic", schemaCombo.SelectedValue);
                schemaCombo.SelectedValue = "poe2";
                view.UpdateLayout();
                Assert.Equal("poe2", harness.Vm.Profiles.NewMemorySchema);
                schemaCombo.SelectedValue = "generic";
                view.UpdateLayout();
                Assert.Equal("generic", harness.Vm.Profiles.NewMemorySchema);

                byte[] createPng = VisualFixture.RenderPng(view, 560, 800);
                Assert.NotEmpty(createPng);
                AssertNoHorizontalOverflow(view, 560);

                Button createButton = FindVisibleByAutomationName<Button>(panel, "Create profile");
                Assert.True(createButton.IsEnabled);
                Assert.Equal("Create this profile", createButton.ToolTip);
                Button cancelNewButton = FindVisibleByAutomationName<Button>(panel, "Cancel new profile");
                Assert.Equal("Cancel creating a new profile", cancelNewButton.ToolTip);
                createButton.Command.Execute(null);
                WaitForCompleted(harness.Vm.Profiles.PendingOperation);
                view.UpdateLayout();

                ProfileCreateRequest request = Assert.Single(harness.Manager.CreateRequests);
                Assert.Equal("Souls Run", request.DisplayName);
                Assert.Equal("souls-run", request.Key);
                Assert.Equal("souls", request.TemplateId);
                Assert.True(request.Activate);
                Assert.False(harness.Vm.Profiles.IsCreatingProfile);
                TextBlock createdName = FindVisualChildren<TextBlock>(panel)
                    .Single(block => IsEffectivelyVisible(block, panel) && block.Text == "Souls Run");
                Assert.Equal("Key: souls-run", createdName.ToolTip);
                Assert.DoesNotContain(
                    FindVisualChildren<TextBlock>(panel),
                    block => IsEffectivelyVisible(block, panel) && block.Text == "souls-run");

                Button firstEdit = FindButtonsByAutomationName(panel, "Edit profile")[0];
                firstEdit.Command.Execute(null);
                WaitForCompleted(harness.Vm.Profiles.PendingOperation);
                VisualFixture.RenderPng(view, 1280, 800);

                TextBox editDisplay = FindVisibleByAutomationName<TextBox>(panel, "Edit profile display name");
                TextBox editPrompt = FindVisibleByAutomationName<TextBox>(panel, "Edit profile prompt");
                Assert.Equal("Path of Exile 2", editDisplay.Text);
                Assert.Equal("Segoe UI Variable Text, Segoe UI", editPrompt.FontFamily.Source);
                Assert.Contains(
                    FindVisualChildren<TextBlock>(panel),
                    block => IsEffectivelyVisible(block, panel) && block.Text == "Game coaching notes");
                Assert.DoesNotContain(
                    FindVisualChildren<TextBlock>(panel),
                    block => IsEffectivelyVisible(block, panel) && block.Text == "Prompt (Markdown)");
                Assert.Equal(
                    ((SolidColorBrush)Application.Current!.FindResource("BgInsetBrush")).Color,
                    ((SolidColorBrush)editPrompt.Background).Color);

                Button saveButton = FindVisibleByAutomationName<Button>(view, "Save profile");
                Button revertButton = FindVisibleByAutomationName<Button>(view, "Revert profile edit");
                Assert.Equal("Save", saveButton.Content);
                Assert.Equal("Revert", revertButton.Content);
                Assert.Equal("Save profile changes", saveButton.ToolTip);
                Assert.Equal("Discard unsaved changes", revertButton.ToolTip);
                byte[] editPng = VisualFixture.RenderPng(view, 560, 800);
                Assert.NotEmpty(editPng);
                AssertNoHorizontalOverflow(view, 560);
                Assert.Equal(Visibility.Collapsed, newPanel.Visibility);

                revertButton.Command.Execute(null);
                WaitForCompleted(harness.Vm.Profiles.PendingOperation);
                view.UpdateLayout();
                Assert.False(harness.Vm.Profiles.HasEditingProfile);
                Assert.False(harness.Vm.Profiles.HasUnsavedChanges);

                Button firstDelete = FindButtonsByAutomationName(panel, "Delete profile")
                    .First(button => button.Visibility == Visibility.Visible);
                firstDelete.Command.Execute(null);
                VisualFixture.RenderPng(view, 1280, 800);

                Assert.True(harness.Vm.Profiles.Profiles[0].IsConfirmingDelete);
                Button confirmDelete = FindVisibleByAutomationName<Button>(panel, "Confirm delete profile");
                Button cancelDelete = FindVisibleByAutomationName<Button>(panel, "Cancel delete profile");
                Assert.Equal("Confirm delete", confirmDelete.Content);
                Assert.Equal("Cancel", cancelDelete.Content);
                Assert.True(confirmDelete.IsEnabled);
                Assert.Equal("Delete this profile permanently", confirmDelete.ToolTip);
                Assert.Equal("Keep this profile", cancelDelete.ToolTip);
                Assert.Empty(harness.Manager.DeleteRequests);

                byte[] confirmPng = VisualFixture.RenderPng(view, 560, 800);
                Assert.NotEmpty(confirmPng);
                AssertNoHorizontalOverflow(view, 560);

                cancelDelete.Command.Execute(null);
                view.UpdateLayout();
                Assert.False(harness.Vm.Profiles.Profiles[0].IsConfirmingDelete);
                Assert.Empty(harness.Manager.DeleteRequests);
            });
        });
    }

    [Fact]
    public void Delete_button_is_disabled_with_tooltip_when_only_one_profile_remains()
    {
        StaTestApplication.RunOnSta(() =>
        {
            SettingsViewStaTests.RunWithBindingTrace(() =>
            {
                using var harness = new PanelHarness(configure: manager =>
                {
                    manager.Records =
                    [
                        new ProfileRecord
                        {
                            Key = "poe2",
                            DisplayName = "Path of Exile 2",
                            MemorySchema = "poe2",
                            PromptFile = "profiles/poe2.md",
                            IsActive = true,
                        },
                    ];
                });
                SettingsView view = harness.View;
                VisualFixture.RenderPng(view, 1280, 800);
                ProfileManagerPanelControl panel = Assert.Single(
                    FindVisualChildren<ProfileManagerPanelControl>(view));

                Button delete = Assert.Single(FindButtonsByAutomationName(panel, "Delete profile"));
                Assert.Equal("Delete?", delete.Content);
                Assert.False(delete.IsEnabled);
                Assert.Equal("At least one profile is required", delete.ToolTip);
                Button duplicate = Assert.Single(FindButtonsByAutomationName(panel, "Duplicate profile"));
                Assert.Equal("IconCopy", Assert.IsType<IconView>(duplicate.Content).Icon);
                Assert.Equal("Duplicate profile", duplicate.ToolTip);
            });
        });
    }

    [Fact]
    public void Profile_section_hides_when_manager_unavailable()
    {
        StaTestApplication.RunOnSta(() =>
        {
            SettingsViewStaTests.RunWithBindingTrace(() =>
            {
                using var harness = new PanelHarness(available: false);
                SettingsView view = harness.View;
                VisualFixture.RenderPng(view, 1280, 800);

                var section = Assert.IsType<ProfileManagerPanelControl>(view.FindName("ProfilesSection"));
                Assert.Equal(Visibility.Collapsed, section.Visibility);
                Assert.Equal(0, section.ActualHeight);
                Assert.False(harness.Vm.Profiles.IsAvailable);
                Assert.Empty(harness.Vm.Profiles.Profiles);

                int requests = 0;
                harness.Vm.ProfilesSectionRequested += (_, _) => requests++;
                harness.Vm.RequestProfilesSection();
                Assert.Equal(1, requests);
                Assert.Equal(Visibility.Collapsed, section.Visibility);
            });
        });
    }

    [Fact]
    public void RequestProfilesSection_raises_event_and_opens_games_and_profiles_subpage()
    {
        StaTestApplication.RunOnSta(() =>
        {
            SettingsViewStaTests.RunWithBindingTrace(() =>
            {
                using var harness = new PanelHarness(openGamesSection: false);
                SettingsView view = harness.View;
                var window = new Window
                {
                    Content = view,
                    Width = 1280,
                    Height = 800,
                };
                TestWindowPlacement.PositionOnSecondaryMonitor(window);
                try
                {
                    window.Show();
                    window.UpdateLayout();
                    harness.Vm.Update(SettingsHarness.CreateSnapshot());
                    window.UpdateLayout();

                    var scroll = Assert.IsType<ScrollViewer>(view.FindName("ContentScroll"));
                    var section = Assert.IsType<ProfileManagerPanelControl>(view.FindName("ProfilesSection"));
                    Assert.Equal(SettingsSection.Overview, harness.Vm.ActiveSection);
                    Assert.False(IsEffectivelyVisible(section, view));

                    int requests = 0;
                    harness.Vm.ProfilesSectionRequested += (_, _) => requests++;

                    harness.Vm.RequestProfilesSection();
                    window.Dispatcher.Invoke(() => { }, DispatcherPriority.Loaded);
                    window.UpdateLayout();
                    window.Dispatcher.Invoke(() => { }, DispatcherPriority.ContextIdle);
                    window.UpdateLayout();

                    Assert.Equal(1, requests);
                    Assert.Equal(SettingsSection.GamesAndProfiles, harness.Vm.ActiveSection);
                    Assert.True(IsEffectivelyVisible(section, view));
                    Assert.True(section.ActualHeight > 0);
                    Rect bounds = section.TransformToAncestor(scroll).TransformBounds(
                        new Rect(0, 0, section.ActualWidth, section.ActualHeight));
                    Assert.True(bounds.Top >= -1.0, $"Profiles section top {bounds.Top} is above the viewport.");
                    Assert.True(
                        bounds.Top <= scroll.ViewportHeight,
                        $"Profiles section top {bounds.Top} is below viewport height {scroll.ViewportHeight}.");
                }
                finally
                {
                    view.DataContext = null;
                    window.Close();
                }
            });
        });
    }

    [Fact]
    public void RequestProfilesSection_before_view_creation_opens_subpage_on_first_settings_load()
    {
        StaTestApplication.RunOnSta(() =>
        {
            SettingsViewStaTests.RunWithBindingTrace(() =>
            {
                using ToastService toasts = SettingsHarness.CreateToasts();
                var manager = new AppTestProfileManager();
                var configService = new FakeConfigService(SettingsHarness.CreateConfig());
                var deviceService = new FakeAudioDeviceService(SettingsHarness.CreateDevices());
                var vm = new SettingsViewModel(
                    new ImmediateUiDispatcher(),
                    toasts,
                    configService,
                    deviceService,
                    profileManager: manager);
                vm.Update(SettingsHarness.CreateSnapshot());
                vm.RequestProfilesSection();
                Assert.True(vm.HasPendingProfilesScroll);
                Assert.Equal(SettingsSection.GamesAndProfiles, vm.ActiveSection);

                var view = new SettingsView { DataContext = vm };
                var window = new Window
                {
                    Content = view,
                    Width = 1280,
                    Height = 800,
                };
                TestWindowPlacement.PositionOnSecondaryMonitor(window);
                try
                {
                    window.Show();
                    vm.EnsureLoadedAsync().GetAwaiter().GetResult();
                    window.UpdateLayout();
                    window.Dispatcher.Invoke(() => { }, DispatcherPriority.Loaded);
                    window.UpdateLayout();
                    window.Dispatcher.Invoke(() => { }, DispatcherPriority.ContextIdle);
                    window.UpdateLayout();

                    var scroll = Assert.IsType<ScrollViewer>(view.FindName("ContentScroll"));
                    var section = Assert.IsType<ProfileManagerPanelControl>(view.FindName("ProfilesSection"));
                    Assert.Equal(SettingsSection.GamesAndProfiles, vm.ActiveSection);
                    Assert.True(IsEffectivelyVisible(section, view));
                    Assert.True(section.ActualHeight > 0);
                    Assert.False(vm.HasPendingProfilesScroll);
                    Rect bounds = section.TransformToAncestor(scroll).TransformBounds(
                        new Rect(0, 0, section.ActualWidth, section.ActualHeight));
                    Assert.True(bounds.Top >= -1.0, $"Profiles section top {bounds.Top} is above the viewport.");
                    Assert.True(
                        bounds.Top <= scroll.ViewportHeight,
                        $"Profiles section top {bounds.Top} is below viewport height {scroll.ViewportHeight}.");
                }
                finally
                {
                    view.DataContext = null;
                    window.Close();
                }
            });
        });
    }

    [Fact]
    public void Post_create_inline_personalization_bar_renders_without_modals_at_wide_and_compact()
    {
        StaTestApplication.RunOnSta(() =>
        {
            SettingsViewStaTests.RunWithBindingTrace(() =>
            {
                using var harness = new PanelHarness();
                SettingsView view = harness.View;
                VisualFixture.RenderPng(view, 1280, 800);
                ProfileManagerPanelControl panel = Assert.Single(
                    FindVisualChildren<ProfileManagerPanelControl>(view));

                var bar = Assert.IsType<Border>(panel.FindName("PostCreatePromptBar"));
                Assert.Equal(Visibility.Collapsed, bar.Visibility);
                int windowsBefore = Application.Current?.Windows.Count ?? 0;

                int personalized = 0;
                harness.Vm.Profiles.PersonalizeNewProfileRequested += (_, _) => personalized++;
                harness.Vm.Profiles.ToggleNewProfileCommand.Execute(null);
                harness.Vm.Profiles.NewDisplayName = "Souls Run";
                harness.Vm.Profiles.CreateProfileCommand.Execute(null);
                WaitForCompleted(harness.Vm.Profiles.PendingOperation);
                VisualFixture.RenderPng(view, 1280, 800);

                Assert.Equal(Visibility.Visible, bar.Visibility);
                Assert.Equal(windowsBefore, Application.Current?.Windows.Count ?? 0);
                Assert.Contains(
                    FindVisualChildren<TextBlock>(panel),
                    block => IsEffectivelyVisible(block, panel)
                        && block.Text == "Created Souls Run. Want to personalize it with a 3 to 4 question interview?");
                Button personalize = FindVisibleByAutomationName<Button>(panel, "Personalize new profile");
                Button skip = FindVisibleByAutomationName<Button>(panel, "Skip personalizing new profile");
                Assert.Equal("Personalize now", personalize.Content);
                Assert.Equal("Skip", skip.Content);
                Assert.Equal("Start a short player profile interview", personalize.ToolTip);
                Assert.Equal("Skip player profile setup", skip.ToolTip);
                Assert.Equal("Personalize new profile", AutomationProperties.GetName(personalize));
                Assert.Equal("Skip personalizing new profile", AutomationProperties.GetName(skip));

                foreach ((int width, int height) in new[] { (1280, 800), (560, 800) })
                {
                    byte[] png = VisualFixture.RenderPng(view, width, height);
                    Assert.NotEmpty(png);
                    AssertNoHorizontalOverflow(view, width);
                    AssertScrollHasNoHorizontalOverflow(view, width);
                }

                personalize.Command.Execute(null);
                view.UpdateLayout();
                Assert.Equal(Visibility.Collapsed, bar.Visibility);
                Assert.Equal(1, personalized);
                Assert.Equal(windowsBefore, Application.Current?.Windows.Count ?? 0);

                harness.Vm.Profiles.ToggleNewProfileCommand.Execute(null);
                harness.Vm.Profiles.NewDisplayName = "Souls Run 2";
                harness.Vm.Profiles.CreateProfileCommand.Execute(null);
                WaitForCompleted(harness.Vm.Profiles.PendingOperation);
                VisualFixture.RenderPng(view, 560, 800);
                Assert.Equal(Visibility.Visible, bar.Visibility);
                AssertNoHorizontalOverflow(view, 560);
                Button skipAgain = FindVisibleByAutomationName<Button>(panel, "Skip personalizing new profile");
                skipAgain.Command.Execute(null);
                view.UpdateLayout();
                Assert.Equal(Visibility.Collapsed, bar.Visibility);
                Assert.Equal(windowsBefore, Application.Current?.Windows.Count ?? 0);
            });
        });
    }

    private sealed class PanelHarness : IDisposable
    {
        public PanelHarness(
            bool available = true,
            Action<AppTestProfileManager>? configure = null,
            bool openGamesSection = true,
            TrustedResourceLinksStore? resourceLinksStore = null)
        {
            Manager = new AppTestProfileManager();
            configure?.Invoke(Manager);
            Toasts = SettingsHarness.CreateToasts();
            ConfigService = new FakeConfigService(SettingsHarness.CreateConfig());
            DeviceService = new FakeAudioDeviceService(SettingsHarness.CreateDevices());
            Vm = new SettingsViewModel(
                new ImmediateUiDispatcher(),
                Toasts,
                ConfigService,
                DeviceService,
                profileManager: available ? Manager : null,
                resourceLinksStore: resourceLinksStore);
            Vm.EnsureLoadedAsync().GetAwaiter().GetResult();
            Vm.Update(SettingsHarness.CreateSnapshot());
            if (openGamesSection)
            {
                Vm.OpenSection(SettingsSection.GamesAndProfiles);
            }

            View = new SettingsView { DataContext = Vm };
        }

        public AppTestProfileManager Manager { get; }

        public ToastService Toasts { get; }

        public FakeConfigService ConfigService { get; }

        public FakeAudioDeviceService DeviceService { get; }

        public SettingsViewModel Vm { get; }

        public SettingsView View { get; }

        public void Dispose()
        {
            View.DataContext = null;
            Toasts.Dispose();
        }
    }

    private static void WaitForCompleted(Task task)
    {
        task.GetAwaiter().GetResult();
    }

    private static List<Button> FindButtonsByAutomationName(DependencyObject root, string name)
    {
        return FindVisualChildren<Button>(root)
            .Where(button => string.Equals(AutomationProperties.GetName(button), name, StringComparison.Ordinal))
            .ToList();
    }

    private static T FindVisibleByAutomationName<T>(DependencyObject root, string name)
        where T : FrameworkElement
    {
        return FindVisualChildren<T>(root)
            .First(item => IsEffectivelyVisible(item, root)
                && item.ActualWidth > 0
                && string.Equals(AutomationProperties.GetName(item), name, StringComparison.Ordinal));
    }

    private static bool IsEffectivelyVisible(DependencyObject element, DependencyObject root)
    {
        DependencyObject? current = element;
        while (current is not null)
        {
            if (current is UIElement ui && ui.Visibility != Visibility.Visible)
            {
                return false;
            }

            if (ReferenceEquals(current, root))
            {
                return true;
            }

            current = VisualTreeHelper.GetParent(current);
        }

        return true;
    }

    private static void AssertScrollHasNoHorizontalOverflow(FrameworkElement view, int width)
    {
        var scroll = Assert.IsType<ScrollViewer>(view.FindName("ContentScroll"));
        Assert.True(
            scroll.ExtentWidth <= scroll.ViewportWidth + 0.5,
            $"Width {width}: extent {scroll.ExtentWidth} exceeded viewport {scroll.ViewportWidth}.");
    }

    private static void AssertNoHorizontalOverflow(FrameworkElement root, int width)
    {
        foreach (FrameworkElement element in FindVisualChildren<FrameworkElement>(root))
        {
            if (!IsEffectivelyVisible(element, root)
                || element.ActualWidth <= 0
                || element.ActualHeight <= 0)
            {
                continue;
            }

            Rect bounds;
            try
            {
                bounds = element.TransformToAncestor(root).TransformBounds(
                    new Rect(0, 0, element.ActualWidth, element.ActualHeight));
            }
            catch (InvalidOperationException)
            {
                continue;
            }

            string detail = element is TextBlock textBlock ? $" text='{textBlock.Text}'" : string.Empty;
            Assert.True(
                bounds.Right <= width + 1.0,
                $"{element.GetType().Name}{detail} overflowed at width {width}: right {bounds.Right}.");
            Assert.True(
                bounds.Left >= -1.0,
                $"{element.GetType().Name} underflowed at width {width}: left {bounds.Left}.");
        }
    }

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
}
