using System.Diagnostics;
using System.IO;
using System.Text;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using Backseat.App.Controls.Common;
using Backseat.App.Controls.Guides;
using Backseat.App.Infrastructure;
using Backseat.App.Tests.Infrastructure;
using Backseat.App.Themes;
using Backseat.App.ViewModels;
using Backseat.App.Views;
using Backseat.Core.Contracts;
using Backseat.Core.Guides;
using Backseat.Core.Memory;
using Xunit;

namespace Backseat.App.Tests.Ui;

public sealed class GuidesViewStaTests
{
    private const string PreviewMarkdown = """
# Path of Exile 2 Copilot Profile

## Act 1
### Gear
- **Weapon**: Rare wand with +1 to all Spell Skill Gems and high cast speed
- **Boots**: 25% movement speed, high energy shield, and resistances

A long paragraph that should wrap cleanly inside the stage card at compact widths without causing horizontal overflow.
""";

    private const string SecondActMarkdown = """
## Act 2
### Skills
- **Bonestorm**: Use on bosses for single target damage
""";

    [Theory]
    [InlineData(1280, 800, "preview")]
    [InlineData(560, 800, "preview")]
    [InlineData(1280, 800, "empty")]
    [InlineData(560, 800, "empty")]
    [InlineData(1280, 800, "add")]
    [InlineData(560, 800, "add")]
    [InlineData(1280, 800, "editor")]
    [InlineData(560, 800, "editor")]
    public void GuidesView_renders_modes_without_binding_errors_or_horizontal_overflow(
        int width,
        int height,
        string mode)
    {
        RunOnStaWithBindingTrace(() =>
        {
            using var toasts = CreateToastService();
            GuidesViewModel viewModel = CreateViewModel(mode, toasts);
            var view = new GuidesView { DataContext = viewModel };

            byte[] png = VisualFixture.RenderPng(view, width, height);
            Assert.NotEmpty(png);

            string? exportDir = Environment.GetEnvironmentVariable("BACKSEAT_EXPORT_GUIDES_PNGS");
            if (!string.IsNullOrWhiteSpace(exportDir))
            {
                Directory.CreateDirectory(exportDir);
                File.WriteAllBytes(Path.Combine(exportDir, $"guides_{mode}_{width}x{height}.png"), png);
            }

            FrameworkElement? header = FindByName<FrameworkElement>(view, "HeaderBorder");
            Assert.NotNull(header);
            Assert.Equal(52, header!.ActualHeight, 1);

            AssertNoHorizontalOverflow(view, width);
            AssertNoLegacyMarkdownJargon(view, $"{mode}@{width}");

            switch (mode)
            {
                case "preview":
                    Assert.True(IsEffectivelyVisible(GetRequired(view, "StagePreview")));
                    var stageControl = (GuideStagePreviewControl)GetRequired(view, "StagePreview");
                    var stageList = (ListBox)GetRequired(stageControl, "StageList");
                    Assert.Equal(2, stageList.Items.Count);
                    Assert.True(HasVisibleText(view, "Act 1 Starter"));
                    Assert.True(HasVisibleText(view, "Weapon"));
                    Assert.True(HasVisibleText(view, "Edit text"));
                    break;
                case "empty":
                    Assert.True(HasVisibleText(view, "No build guide active"));
                    Assert.True(HasVisibleText(view, "Add build guide"));
                    break;
                case "add":
                    Assert.True(IsEffectivelyVisible(GetRequired(view, "GuideImportPanel")));
                    Assert.True(HasVisibleText(view, "Add build guide"));
                    Assert.True(HasVisibleText(view, "Upload a guide file"));
                    Assert.True(HasVisibleText(view, "Choose guide file"));
                    Assert.True(HasVisibleText(view, "Or paste your build notes"));
                    Assert.True(HasVisibleText(view, "storm-weaver.build"));
                    Assert.True(HasVisibleText(view, "Save & Activate"));
                    break;
                case "editor":
                    Assert.True(IsEffectivelyVisible(GetRequired(view, "EditorControl")));
                    var editor = (GuideMarkdownEditorControl)GetRequired(view, "EditorControl");
                    var textBox = (TextBox)GetRequired(editor, "EditorTextBox");
                    var uiFont = (FontFamily)Application.Current!.FindResource("FontUi");
                    Assert.Equal(uiFont.Source, textBox.FontFamily.Source);
                    Assert.Equal(viewModel.Draft, textBox.Text);
                    Assert.True(HasVisibleText(view, "Act 1 Starter \u00b7 Unsaved changes"));
                    Assert.True(HasVisibleText(view, "Changes apply on the next new chat."));
                    Assert.True(HasVisibleText(view, "Save"));
                    Assert.True(HasVisibleText(view, "Revert"));
                    break;
            }
        });
    }

    [Fact]
    public void GuidesView_generic_profile_add_panel_copy_switches_live_and_renders_cleanly_across_themes_and_widths()
    {
        RunOnStaWithBindingTrace(() =>
        {
            using var toasts = CreateToastService();
            var profiles = new StaticProfileService(key => new ProfileDocument
            {
                Key = key,
                DisplayName = key == "chess" ? "Chess" : "Path of Exile 2",
                PromptFile = $"profiles/{key}.md",
                Content = string.Empty,
            });
            var guides = new StaticGuideService([]);
            var viewModel = new GuidesViewModel(
                new ImmediateUiDispatcher(),
                toasts,
                profiles,
                guides);
            viewModel.SetActiveProfile("poe2", "Path of Exile 2");
            viewModel.EnsureLoadedAsync().GetAwaiter().GetResult();
            viewModel.OpenAddGuideCommand.Execute(null);
            var view = new GuidesView { DataContext = viewModel };

            byte[] poe2Png = VisualFixture.RenderPng(view, 1280, 800);
            Assert.NotEmpty(poe2Png);
            Assert.True(HasVisibleText(view, "Add build guide"));
            Assert.True(HasVisibleText(view, "Or paste your build notes"));
            Assert.True(HasVisibleText(view, "Paste skills, gear priorities, or leveling tips here..."));

            viewModel.SetActiveProfile("chess", "Chess");
            viewModel.EnsureLoadedAsync().GetAwaiter().GetResult();
            viewModel.OpenAddGuideCommand.Execute(null);
            Assert.NotNull(GetRequired(view, "GuideImportPanel"));
            var placeholder = (TextBlock)GetRequired(view, "GuideNotesPlaceholderText");
            Assert.Equal("Paste a plan, strategy notes, or tips here...", placeholder.Text);

            string? captureDir = Environment.GetEnvironmentVariable("BACKSEAT_QA_LIVE_COPY_DIR");
            string previousTheme = Backseat.App.Themes.ThemePaletteService.CurrentThemeKey;
            try
            {
                foreach (string theme in new[]
                         {
                             ThemeCatalog.CarbonCobalt,
                             ThemeCatalog.ObsidianAzure,
                         })
                {
                    Backseat.App.Themes.ThemePaletteService.ApplyTheme(theme);
                    foreach (int width in new[] { 1280, 760, 560 })
                    {
                        byte[] png = VisualFixture.RenderPng(view, width, 800);
                        Assert.NotEmpty(png);
                        if (!string.IsNullOrWhiteSpace(captureDir))
                        {
                            Directory.CreateDirectory(captureDir);
                            File.WriteAllBytes(
                                Path.Combine(captureDir, $"guides-add-chess-{theme}-{width}.png"),
                                png);
                        }

                        AssertNoHorizontalOverflow(view, width);
                        AssertNoLegacyMarkdownJargon(view, $"chess-add@{width}");
                        Assert.True(HasVisibleText(view, "Add strategy notes"));
                        Assert.True(HasVisibleText(view, "Or paste your strategy notes"));
                        Assert.True(HasVisibleText(view, "Paste a plan, strategy notes, or tips here..."));
                        string visibleText = CollectVisibleText(view);
                        Assert.DoesNotContain("gem", visibleText, StringComparison.OrdinalIgnoreCase);
                        Assert.DoesNotContain("passive", visibleText, StringComparison.OrdinalIgnoreCase);
                        Assert.DoesNotContain("gear", visibleText, StringComparison.OrdinalIgnoreCase);
                        Assert.DoesNotContain("poe2db.tw", visibleText, StringComparison.OrdinalIgnoreCase);
                        Assert.DoesNotContain("Mobalytics", visibleText, StringComparison.OrdinalIgnoreCase);
                        Assert.DoesNotContain('\u2014', visibleText);
                    }
                }
            }
            finally
            {
                Backseat.App.Themes.ThemePaletteService.ApplyTheme(previousTheme);
            }

            viewModel.SetActiveProfile("poe2", "Path of Exile 2");
            viewModel.EnsureLoadedAsync().GetAwaiter().GetResult();
            viewModel.OpenAddGuideCommand.Execute(null);
            VisualFixture.RenderPng(view, 560, 800);
            Assert.True(HasVisibleText(view, "Paste skills, gear priorities, or leveling tips here..."));
        });
    }

    [Fact]
    public void GuidesView_build_comparison_emphasizes_missing_and_quiets_matches_with_a_bright_active_guide_pill()
    {
        RunOnStaWithBindingTrace(() =>
        {
            const string markdown = MyBuildViewModelTests.ComparisonGuideMarkdown;
            using var toasts = CreateToastService();
            var profiles = new StaticProfileService(key => new ProfileDocument
            {
                Key = key,
                DisplayName = "Path of Exile 2",
                PromptFile = $"profiles/{key}.md",
                Content = markdown,
            });
            var guides = new StaticGuideService(
            [
                MakeGuide("g1", "Act 1 Starter", active: true, source: "profiles/poe2.md", size: markdown.Length),
                MakeGuide("g2", "Endgame", active: false),
            ]);
            var viewModel = new GuidesViewModel(
                new ImmediateUiDispatcher(),
                toasts,
                profiles,
                guides);
            viewModel.SetActiveProfile("poe2", "Path of Exile 2");
            viewModel.BuildComparisonInputProvider = () => new BuildComparisonInput
            {
                Skills =
                [
                    TestData.Skill("Spark", supports: ["Arcane Tempo", "Controlled Destruction"], source: "pob2"),
                    TestData.Skill("Lightning Warp", supports: ["Faster Casting"], source: "pob2"),
                ],
                Keystones = [new PassiveNodeView { Name = "Mind Over Matter" }],
                Deviations =
                [
                    new BuildDeviationView
                    {
                        Target = "Skipping flasks",
                        TargetKind = "preference",
                        Reason = "Skipping flasks",
                        IntentOrigin = IntentOrigin.Inferred,
                        Confidence = FactConfidence.Observed,
                    },
                ],
            };
            viewModel.EnsureLoadedAsync().GetAwaiter().GetResult();
            viewModel.RefreshBuildComparison();
            Assert.True(viewModel.BuildComparison.HasComparison);

            var view = new GuidesView { DataContext = viewModel };
            string? previousTheme = ThemePaletteService.CurrentThemeKey;
            string? exportDir = Environment.GetEnvironmentVariable("BACKSEAT_EXPORT_BACK60_PNGS");
            Application app = Application.Current
                ?? throw new InvalidOperationException("Application not initialised.");
            try
            {
                foreach (string theme in new[] { ThemeCatalog.CarbonCobalt, ThemeCatalog.ObsidianAzure })
                {
                    ThemePaletteService.ApplyTheme(theme, app.Resources);
                    IReadOnlyDictionary<string, Color> palette = ThemePaletteService.GetPaletteColors(theme);
                    byte[] png = VisualFixture.RenderPng(view, 560, 560);
                    Assert.True(png.Length > 200);
                    if (!string.IsNullOrWhiteSpace(exportDir))
                    {
                        Directory.CreateDirectory(exportDir);
                        File.WriteAllBytes(
                            Path.Combine(exportDir, $"guides-comparison-{theme}-560x560.png"),
                            png);
                    }

                    AssertNoHorizontalOverflow(view, 560);
                    AssertNoLegacyMarkdownJargon(view, $"comparison@{theme}");
                    Assert.True(HasVisibleText(view, "Build guide comparison"));
                    Assert.True(HasVisibleText(view, "Read-only"));

                    Border comparisonCard = Assert.IsType<Border>(GetRequired(view, "BuildComparisonCard"));
                    Assert.True(IsEffectivelyVisible(comparisonCard));

                    TextBlock missingStatus = Descendants(comparisonCard)
                        .OfType<TextBlock>()
                        .First(block => IsEffectivelyVisible(block)
                            && string.Equals(block.Text, "Missing", StringComparison.Ordinal));
                    TextBlock matchesStatus = Descendants(comparisonCard)
                        .OfType<TextBlock>()
                        .First(block => IsEffectivelyVisible(block)
                            && string.Equals(block.Text, "Matches", StringComparison.Ordinal));

                    Assert.Equal(palette["StateThinking"], Assert.IsType<SolidColorBrush>(missingStatus.Foreground).Color);
                    Assert.Equal(FontWeights.SemiBold, missingStatus.FontWeight);
                    Assert.Equal(palette["TextSecondary"], Assert.IsType<SolidColorBrush>(matchesStatus.Foreground).Color);
                    Assert.NotEqual(FontWeights.SemiBold, matchesStatus.FontWeight);

                    Border missingBadge = Assert.IsType<Border>(FindFirstAncestor<Border>(missingStatus));
                    Assert.Equal(palette["AscendancyTint"], Assert.IsType<SolidColorBrush>(missingBadge.Background).Color);
                    IconView missingMarker = Descendants(missingBadge)
                        .OfType<IconView>()
                        .Single(icon => IsEffectivelyVisible(icon));
                    Assert.Equal("IconWarning", missingMarker.Icon);
                    Assert.Equal(
                        palette["StateThinking"],
                        Assert.IsType<SolidColorBrush>(missingMarker.Foreground).Color);

                    Border matchesBadge = Assert.IsType<Border>(FindFirstAncestor<Border>(matchesStatus));
                    Assert.Equal(palette["FillKey"], Assert.IsType<SolidColorBrush>(matchesBadge.Background).Color);

                    Button[] guidePills = Descendants(view)
                        .OfType<Button>()
                        .Where(button => button.DataContext is GuidePillViewModel && IsEffectivelyVisible(button))
                        .ToArray();
                    Assert.Equal(2, guidePills.Length);
                    Button activePill = guidePills.Single(button => ((GuidePillViewModel)button.DataContext).IsActive);
                    Button inactivePill = guidePills.Single(button => !((GuidePillViewModel)button.DataContext).IsActive);
                    Assert.True(activePill.IsEnabled);
                    Assert.Equal(1.0, activePill.Opacity);
                    Assert.True(activePill.Command!.CanExecute(null));
                    activePill.Command.Execute(null);
                    Assert.True(((GuidePillViewModel)activePill.DataContext).IsActive);
                    Assert.Empty(guides.ActivateCalls);
                    Assert.Equal(
                        palette["TextPrimary"],
                        Assert.IsType<SolidColorBrush>(activePill.Foreground).Color);
                    Assert.Equal(
                        palette["AccentBorder"],
                        Assert.IsType<SolidColorBrush>(activePill.BorderBrush).Color);
                    Assert.Equal(FontWeights.SemiBold, activePill.FontWeight);
                    Assert.Equal(
                        palette["TextSecondary"],
                        Assert.IsType<SolidColorBrush>(inactivePill.Foreground).Color);
                    TextBlock activeName = Descendants(activePill)
                        .OfType<TextBlock>()
                        .Single(block => string.Equals(block.Text, "Act 1 Starter", StringComparison.Ordinal));
                    TextBlock inactiveName = Descendants(inactivePill)
                        .OfType<TextBlock>()
                        .Single(block => string.Equals(block.Text, "Endgame", StringComparison.Ordinal));
                    Color activeNameColor = Assert.IsType<SolidColorBrush>(activeName.Foreground).Color;
                    Color inactiveNameColor = Assert.IsType<SolidColorBrush>(inactiveName.Foreground).Color;
                    Assert.Equal(palette["TextPrimary"], activeNameColor);
                    Assert.Equal(palette["TextSecondary"], inactiveNameColor);
                    Assert.True(
                        RelativeLuminance(activeNameColor) > RelativeLuminance(inactiveNameColor),
                        $"Active guide name luminance {RelativeLuminance(activeNameColor):F3} was not brighter than inactive {RelativeLuminance(inactiveNameColor):F3}.");
                    IconView activeCheck = Descendants(activePill)
                        .OfType<IconView>()
                        .Single(icon => IsEffectivelyVisible(icon));
                    Assert.Equal("IconCheck", activeCheck.Icon);
                    Assert.Equal(
                        palette["AccentInk"],
                        Assert.IsType<SolidColorBrush>(activeCheck.Foreground).Color);
                }
            }
            finally
            {
                ThemePaletteService.ApplyTheme(previousTheme, app.Resources);
            }
        });
    }

    [Theory]
    [InlineData(1280, 800)]
    [InlineData(560, 800)]
    public void GuidesView_embedded_without_header_hides_page_title_and_avoids_overflow(int width, int height)
    {
        RunOnStaWithBindingTrace(() =>
        {
            using var toasts = CreateToastService();
            GuidesViewModel viewModel = CreateViewModel("preview", toasts);
            var view = new GuidesView { DataContext = viewModel, ShowHeader = false };

            byte[] png = VisualFixture.RenderPng(view, width, height);
            Assert.NotEmpty(png);

            FrameworkElement? title = FindByName<FrameworkElement>(view, "HeaderTitle");
            Assert.NotNull(title);
            Assert.Equal(Visibility.Collapsed, title!.Visibility);
            FrameworkElement? icon = FindByName<FrameworkElement>(view, "HeaderIcon");
            Assert.NotNull(icon);
            Assert.Equal(Visibility.Collapsed, icon!.Visibility);
            FrameworkElement? meta = FindByName<FrameworkElement>(view, "HeaderMetaText");
            Assert.NotNull(meta);
            Assert.Equal(Visibility.Collapsed, meta!.Visibility);
            FrameworkElement? header = FindByName<FrameworkElement>(view, "HeaderBorder");
            Assert.NotNull(header);
            Assert.True(header!.ActualHeight < 52);
            Assert.False(HasVisibleText(view, "profiles/poe2.md"));
            Assert.True(HasVisibleText(view, "Active build guide"));
            AssertNoHorizontalOverflow(view, width);
        });
    }

    [Fact]
    public void Remove_confirmation_header_fits_at_compact_width_without_overflow()
    {
        RunOnStaWithBindingTrace(() =>
        {
            using var toasts = CreateToastService();
            GuidesViewModel viewModel = CreateViewModel("preview", toasts);
            viewModel.RequestRemoveCommand.Execute(null);
            Assert.True(viewModel.IsRemoveConfirming);

            var view = new GuidesView { DataContext = viewModel };
            VisualFixture.RenderPng(view, 560, 800);

            Assert.True(HasVisibleText(view, "Confirm remove"));
            Assert.True(HasVisibleText(view, "Cancel"));
            AssertNoHorizontalOverflow(view, 560);
        });
    }

    [Fact]
    public void Guides_without_active_guide_render_activation_empty_state_at_compact_width()
    {
        RunOnStaWithBindingTrace(() =>
        {
            using var toasts = CreateToastService();
            var profiles = new StaticProfileService(key => MakeDocument(key, PreviewMarkdown));
            var guides = new StaticGuideService([MakeGuide("g1", "Starter"), MakeGuide("g2", "Endgame")]);
            var viewModel = new GuidesViewModel(new ImmediateUiDispatcher(), toasts, profiles, guides);
            viewModel.SetActiveProfile("poe2");
            viewModel.EnsureLoadedAsync().GetAwaiter().GetResult();

            var view = new GuidesView { DataContext = viewModel };
            VisualFixture.RenderPng(view, 560, 800);

            Assert.True(HasVisibleText(view, "No build guide active"));
            Assert.True(HasVisibleText(view, "Choose a saved build guide above to activate it."));
            AssertNoHorizontalOverflow(view, 560);
        });
    }

    [Fact]
    public void Guide_list_failure_renders_banner_and_legacy_preview_at_compact_width()
    {
        RunOnStaWithBindingTrace(() =>
        {
            using var toasts = CreateToastService();
            var profiles = new StaticProfileService(key => MakeDocument(key, PreviewMarkdown));
            var guides = new StaticGuideService([]);
            guides.ListException = new IOException("index corrupt");
            var viewModel = new GuidesViewModel(new ImmediateUiDispatcher(), toasts, profiles, guides);
            viewModel.SetActiveProfile("poe2");
            viewModel.EnsureLoadedAsync().GetAwaiter().GetResult();

            var view = new GuidesView { DataContext = viewModel };
            VisualFixture.RenderPng(view, 560, 800);

            Assert.True(HasVisibleText(view, "Could not load saved build guides: index corrupt"));
            Assert.True(IsEffectivelyVisible(GetRequired(view, "StagePreview")));
            AssertNoHorizontalOverflow(view, 560);
        });
    }

    [Fact]
    public void Document_load_failure_renders_error_state_with_retry_at_compact_width()
    {
        RunOnStaWithBindingTrace(() =>
        {
            using var toasts = CreateToastService();
            var profiles = new StaticProfileService(_ => throw new IOException("Profile file missing"));
            var guides = new StaticGuideService([]);
            var viewModel = new GuidesViewModel(new ImmediateUiDispatcher(), toasts, profiles, guides);
            viewModel.SetActiveProfile("poe2");
            viewModel.EnsureLoadedAsync().GetAwaiter().GetResult();

            var view = new GuidesView { DataContext = viewModel };
            VisualFixture.RenderPng(view, 560, 800);

            Assert.True(HasVisibleText(view, "Could not load build guide"));
            Assert.True(HasVisibleText(view, "Profile file missing"));
            Assert.True(HasVisibleText(view, "Retry"));
            AssertNoHorizontalOverflow(view, 560);
        });
    }

    [Fact]
    public void Stage_pills_support_keyboard_left_right_home_end_navigation()
    {
        RunOnStaWithBindingTrace(() =>
        {
            using var toasts = CreateToastService();
            string markdown = PreviewMarkdown + "\n" + SecondActMarkdown + "\n## Act 3\n### Notes\n- Final notes\n";
            var profiles = new StaticProfileService(key => MakeDocument(key, markdown));
            var guides = new StaticGuideService([MakeGuide("g1", "Act 1 Starter", active: true)]);
            var viewModel = new GuidesViewModel(new ImmediateUiDispatcher(), toasts, profiles, guides);
            viewModel.SetActiveProfile("poe2");
            viewModel.EnsureLoadedAsync().GetAwaiter().GetResult();

            var view = new GuidesView { DataContext = viewModel };
            VisualFixture.RenderPng(view, 1280, 800);

            var stageControl = (GuideStagePreviewControl)GetRequired(view, "StagePreview");
            var stageList = (ListBox)GetRequired(stageControl, "StageList");
            Assert.Equal(["Act 1", "Act 2", "Act 3"], viewModel.Stages.Select(stage => stage.Title).ToArray());
            Assert.Equal(0, stageList.SelectedIndex);

            Assert.True(stageControl.HandleStageKey(Key.Right));
            Assert.Equal(1, stageList.SelectedIndex);
            Assert.Equal("Act 2", viewModel.SelectedStage?.Title);

            Assert.True(stageControl.HandleStageKey(Key.Right));
            Assert.Equal(2, stageList.SelectedIndex);
            Assert.Equal("Act 3", viewModel.SelectedStage?.Title);

            Assert.True(stageControl.HandleStageKey(Key.Right));
            Assert.Equal(0, stageList.SelectedIndex);
            Assert.Equal("Act 1", viewModel.SelectedStage?.Title);

            Assert.True(stageControl.HandleStageKey(Key.End));
            Assert.Equal(2, stageList.SelectedIndex);
            Assert.Equal("Act 3", viewModel.SelectedStage?.Title);

            Assert.True(stageControl.HandleStageKey(Key.Home));
            Assert.Equal(0, stageList.SelectedIndex);
            Assert.Equal("Act 1", viewModel.SelectedStage?.Title);

            Assert.True(stageControl.HandleStageKey(Key.Left));
            Assert.Equal(2, stageList.SelectedIndex);
            Assert.Equal("Act 3", viewModel.SelectedStage?.Title);

            Assert.False(stageControl.HandleStageKey(Key.A));
        });
    }

    [Fact]
    public void Guides_header_actions_have_descriptive_tooltips()
    {
        RunOnStaWithBindingTrace(() =>
        {
            using var toasts = CreateToastService();
            GuidesViewModel viewModel = CreateViewModel("preview", toasts);
            var view = new GuidesView { DataContext = viewModel };
            VisualFixture.RenderPng(view, 1280, 800);

            foreach (string name in new[]
                     {
                         "AddGuideHeaderButton",
                         "ReplaceGuideHeaderButton",
                         "RemoveGuideHeaderButton",
                         "EditMarkdownHeaderButton",
                         "PreviewHeaderButton",
                         "RevertHeaderButton",
                         "SaveHeaderButton",
                     })
            {
                var button = (Button)GetRequired(view, name);
                var tip = button.ToolTip as string;
                Assert.False(string.IsNullOrWhiteSpace(tip), $"{name} should have a non-empty ToolTip.");
                Assert.True(tip!.Length >= 20, $"{name} ToolTip is too terse: '{tip}'");
                Assert.DoesNotContain('\u2014', tip);
            }
        });
    }

    [Fact]
    public void GuidesView_centers_header_preview_and_editor_within_page_and_lane_bounds_on_wide_displays()
    {
        RunOnStaWithBindingTrace(() =>
        {
            double pageMaxWidth = (double)Application.Current!.FindResource("PageMaxWidth");
            double laneMaxWidth = (double)Application.Current!.FindResource("LaneMaxWidth");
            Assert.Equal(1080, pageMaxWidth);
            Assert.Equal(780, laneMaxWidth);

            foreach ((int width, int height) in new[] { (2560, 1440), (1600, 900), (1280, 800), (560, 800) })
            {
                using var toasts = CreateToastService();
                GuidesViewModel previewVm = CreateViewModel("preview", toasts);
                var previewView = new GuidesView { DataContext = previewVm };
                VisualFixture.RenderPng(previewView, width, height);

                var headerBorder = (Border)GetRequired(previewView, "HeaderBorder");
                var headerContent = (Border)GetRequired(previewView, "HeaderContent");
                var actionsPanel = (StackPanel)GetRequired(previewView, "HeaderActionsPanel");
                var previewLane = (Grid)GetRequired(previewView, "PreviewLaneHost");

                Assert.Equal(width, headerBorder.ActualWidth, 1.0);
                Assert.Equal(52, headerBorder.ActualHeight, 1.0);

                Rect headerContentBounds = GetBounds(headerContent, previewView);
                Rect actionsBounds = GetBounds(actionsPanel, previewView);
                Rect laneBounds = GetBounds(previewLane, previewView);

                Assert.True(headerContentBounds.Width <= pageMaxWidth + 1.0, $"Preview@{width}: HeaderContent width {headerContentBounds.Width:F1} > {pageMaxWidth}.");
                AssertCentered(headerContentBounds, width, 2.0, $"Preview@{width}: HeaderContent");
                Assert.InRange(actionsBounds.Right, headerContentBounds.Left, headerContentBounds.Right + 1.0);
                if (width > pageMaxWidth)
                {
                    double expectedSideMargin = (width - pageMaxWidth) / 2.0;
                    Assert.True(
                        width - actionsBounds.Right >= expectedSideMargin - 1.0,
                        $"Preview@{width}: Header actions stranded near right edge (right={actionsBounds.Right:F1}).");
                }

                Assert.True(laneBounds.Width <= laneMaxWidth + 1.0, $"Preview@{width}: PreviewLaneHost width {laneBounds.Width:F1} > {laneMaxWidth}.");
                AssertCentered(laneBounds, width, 12.0, $"Preview@{width}: PreviewLaneHost");
                AssertNoHorizontalOverflow(previewView, width);

                // Add guide mode (GuideImportPanel inside PreviewLaneHost).
                GuidesViewModel addVm = CreateViewModel("add", toasts);
                var addView = new GuidesView { DataContext = addVm };
                VisualFixture.RenderPng(addView, width, height);
                var importPanel = GetRequired(addView, "GuideImportPanel");
                var addLane = (Grid)GetRequired(addView, "PreviewLaneHost");
                Rect importBounds = GetBounds(importPanel, addView);
                Rect addLaneBounds = GetBounds(addLane, addView);
                Assert.True(importBounds.Width <= laneMaxWidth + 1.0, $"Add@{width}: GuideImportPanel width {importBounds.Width:F1} > {laneMaxWidth}.");
                Assert.InRange(importBounds.Right, addLaneBounds.Left, addLaneBounds.Right + 1.0);
                AssertNoHorizontalOverflow(addView, width);

                // Editor mode (EditorHost bounded at PageMaxWidth and aligned with Save/Revert).
                GuidesViewModel editorVm = CreateViewModel("editor", toasts);
                var editorView = new GuidesView { DataContext = editorVm };
                VisualFixture.RenderPng(editorView, width, height);
                var editorHeaderContent = (Border)GetRequired(editorView, "HeaderContent");
                var editorHost = (Grid)GetRequired(editorView, "EditorHost");
                var saveButton = (Button)GetRequired(editorView, "SaveHeaderButton");
                Rect editorHeaderBounds = GetBounds(editorHeaderContent, editorView);
                Rect editorHostBounds = GetBounds(editorHost, editorView);
                Rect saveBounds = GetBounds(saveButton, editorView);
                Assert.True(editorHostBounds.Width <= pageMaxWidth + 1.0, $"Editor@{width}: EditorHost width {editorHostBounds.Width:F1} > {pageMaxWidth}.");
                AssertCentered(editorHostBounds, width, 2.0, $"Editor@{width}: EditorHost");
                Assert.InRange(saveBounds.Right, editorHeaderBounds.Left, editorHeaderBounds.Right + 1.0);
                if (width > pageMaxWidth)
                {
                    Assert.True(
                        width - saveBounds.Right >= (width - pageMaxWidth) / 2.0 - 1.0,
                        $"Editor@{width}: SaveHeaderButton stranded near right edge (right={saveBounds.Right:F1}).");
                }

                if (width > pageMaxWidth)
                {
                    Assert.True(
                        Math.Abs(editorHeaderBounds.Right - editorHostBounds.Right) <= 4.0,
                        $"Editor@{width}: Header right ({editorHeaderBounds.Right:F1}) did not align with EditorHost right ({editorHostBounds.Right:F1}).");
                }
                else
                {
                    Assert.InRange(editorHeaderBounds.Right, editorHostBounds.Left, editorHostBounds.Right + 1.0);
                }
                AssertNoHorizontalOverflow(editorView, width);
            }
        });
    }

    private static Rect GetBounds(FrameworkElement element, Visual root)
    {
        return element.TransformToAncestor(root)
            .TransformBounds(new Rect(0, 0, element.ActualWidth, element.ActualHeight));
    }

    private static void AssertCentered(Rect bounds, double containerWidth, double tolerance, string label)
    {
        double center = bounds.Left + (bounds.Width / 2.0);
        double expectedCenter = containerWidth / 2.0;
        Assert.True(
            Math.Abs(center - expectedCenter) <= tolerance,
            $"{label} not centered (left={bounds.Left:F1}, right={bounds.Right:F1}, center={center:F1}, expected={expectedCenter:F1}).");
    }

    private static GuidesViewModel CreateViewModel(string mode, ToastService toasts)
    {
        var profiles = new StaticProfileService(key => MakeDocument(
            key,
            mode == "empty" ? "" : PreviewMarkdown + "\n" + SecondActMarkdown));
        List<GuideSummary> guideList = mode == "empty"
            ? []
            : [MakeGuide("g1", "Act 1 Starter", active: true, source: "profiles/poe2.md", size: 1024), MakeGuide("g2", "Endgame")];
        var guides = new StaticGuideService(guideList);
        if (mode == "legacy")
        {
            guides.ListException = new IOException("index corrupt");
        }

        var pickerFiles = new List<GuideFileAttachment>
        {
            new("storm-weaver.build", "## Storm Weaver\n- Arcane Surge"),
            new("notes.md", "# Notes\n- Keep mana"),
        };
        var viewModel = new GuidesViewModel(
            new ImmediateUiDispatcher(),
            toasts,
            profiles,
            guides,
            () => pickerFiles);
        viewModel.SetActiveProfile("poe2");
        viewModel.EnsureLoadedAsync().GetAwaiter().GetResult();

        switch (mode)
        {
            case "add":
                viewModel.OpenAddGuideCommand.Execute(null);
                viewModel.PickGuideFilesCommand.ExecuteAsync().GetAwaiter().GetResult();
                viewModel.GuidePanelName = "Storm Weaver";
                viewModel.GuidePanelNotes = "## Storm Weaver\n- Arcane Surge";
                break;
            case "editor":
                viewModel.ToggleModeCommand.Execute(null);
                viewModel.Draft = PreviewMarkdown + "\n## Act 3\n- Extra note\n";
                break;
        }

        return viewModel;
    }

    private static ProfileDocument MakeDocument(string key, string content)
    {
        return new ProfileDocument
        {
            Key = key,
            DisplayName = "Path of Exile 2",
            PromptFile = $"profiles/{key}.md",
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

    private static ToastService CreateToastService()
    {
        return new ToastService(new ImmediateUiDispatcher(), timerFactory: (_, _) => new NoopTimer());
    }

    private static FrameworkElement GetRequired(DependencyObject root, string name)
    {
        FrameworkElement? element = FindByName<FrameworkElement>(root, name);
        Assert.NotNull(element);
        return element!;
    }

    private static T? FindByName<T>(DependencyObject root, string name)
        where T : FrameworkElement
    {
        foreach (DependencyObject child in Descendants(root))
        {
            if (child is T typed && typed.Name == name)
            {
                return typed;
            }
        }

        return null;
    }

    private static void AssertNoLegacyMarkdownJargon(DependencyObject root, string label)
    {
        string[] forbidden = ["build.md", "profiles/poe2.md", "Edit Markdown", ".md / .build"];
        foreach (DependencyObject child in Descendants(root))
        {
            if (child is TextBlock block && IsEffectivelyVisible(block))
            {
                if (!string.IsNullOrEmpty(block.Text))
                {
                    foreach (string term in forbidden)
                    {
                        Assert.DoesNotContain(term, block.Text, StringComparison.OrdinalIgnoreCase);
                    }
                }

                foreach (System.Windows.Documents.Inline inline in block.Inlines)
                {
                    if (inline is System.Windows.Documents.Run run && !string.IsNullOrEmpty(run.Text))
                    {
                        foreach (string term in forbidden)
                        {
                            Assert.DoesNotContain(term, run.Text, StringComparison.OrdinalIgnoreCase);
                        }
                    }
                }
            }
            else if (child is Button button && IsEffectivelyVisible(button))
            {
                if (button.Content is string text)
                {
                    foreach (string term in forbidden)
                    {
                        Assert.DoesNotContain(term, text, StringComparison.OrdinalIgnoreCase);
                    }
                }

                if (button.ToolTip is string tip && button.DataContext is not GuidePillViewModel)
                {
                    foreach (string term in forbidden)
                    {
                        Assert.False(
                            tip.Contains(term, StringComparison.OrdinalIgnoreCase),
                            $"{label}: Button '{button.Name}' ToolTip leaked '{term}': '{tip}'");
                    }
                }
            }
        }
    }

    private static bool HasVisibleText(DependencyObject root, string text)
    {
        foreach (DependencyObject child in Descendants(root))
        {
            if (child is TextBlock block
                && string.Equals(block.Text, text, StringComparison.Ordinal)
                && IsEffectivelyVisible(block))
            {
                return true;
            }
        }

        return false;
    }

    private static T? FindFirstAncestor<T>(DependencyObject? node)
        where T : DependencyObject
    {
        DependencyObject? current = node;
        while (current is not null)
        {
            if (current is T match)
            {
                return match;
            }

            current = VisualTreeHelper.GetParent(current);
        }

        return null;
    }

    private static double RelativeLuminance(Color color)
    {
        static double Linearize(byte channel)
        {
            double srgb = channel / 255.0;
            return srgb <= 0.03928
                ? srgb / 12.92
                : Math.Pow((srgb + 0.055) / 1.055, 2.4);
        }

        return (0.2126 * Linearize(color.R))
            + (0.7152 * Linearize(color.G))
            + (0.0722 * Linearize(color.B));
    }

    private static string CollectVisibleText(DependencyObject root)
    {
        var sb = new StringBuilder();
        foreach (DependencyObject child in Descendants(root))
        {
            if (child is TextBlock block && IsEffectivelyVisible(block))
            {
                if (!string.IsNullOrEmpty(block.Text))
                {
                    sb.AppendLine(block.Text);
                }

                foreach (System.Windows.Documents.Inline inline in block.Inlines)
                {
                    if (inline is System.Windows.Documents.Run run && !string.IsNullOrEmpty(run.Text))
                    {
                        sb.Append(run.Text);
                    }
                }
            }
        }

        return sb.ToString();
    }

    private static bool IsEffectivelyVisible(DependencyObject element)
    {
        DependencyObject? current = element;
        while (current is not null)
        {
            if (current is FrameworkElement framework && framework.Visibility != Visibility.Visible)
            {
                return false;
            }

            current = VisualTreeHelper.GetParent(current) ?? LogicalTreeHelper.GetParent(current);
        }

        return true;
    }

    private static void AssertNoHorizontalOverflow(FrameworkElement root, double width)
    {
        ScrollViewer? scroll = FindByName<ScrollViewer>(root, "PreviewScrollViewer");
        if (scroll is not null && IsEffectivelyVisible(scroll))
        {
            Assert.True(
                scroll.ScrollableWidth <= 0.5,
                $"PreviewScrollViewer overflowed horizontally: scrollable={scroll.ScrollableWidth:0.##}, extent={scroll.ExtentWidth:0.##}, viewport={scroll.ViewportWidth:0.##}.");
        }

        var violations = new List<string>();
        foreach (DependencyObject child in Descendants(root))
        {
            if (child is not FrameworkElement element
                || !IsEffectivelyVisible(element)
                || element.ActualWidth <= 0
                || element.ActualHeight <= 0)
            {
                continue;
            }

            Rect bounds;
            try
            {
                bounds = element.TransformToAncestor(root)
                    .TransformBounds(new Rect(0, 0, element.ActualWidth, element.ActualHeight));
            }
            catch (InvalidOperationException)
            {
                continue;
            }

            if (bounds.Left < -0.5 || bounds.Right > width + 0.5)
            {
                violations.Add(
                    $"{element.GetType().Name} '{element.Name}' bounds=({bounds.Left:0.##}..{bounds.Right:0.##}) width={width}");
            }
        }

        Assert.True(
            violations.Count == 0,
            "Horizontal overflow detected:\n" + string.Join("\n", violations.Take(12)));
    }

    private static IEnumerable<DependencyObject> Descendants(DependencyObject root)
    {
        yield return root;
        int count = VisualTreeHelper.GetChildrenCount(root);
        for (int index = 0; index < count; index++)
        {
            DependencyObject child = VisualTreeHelper.GetChild(root, index);
            foreach (DependencyObject nested in Descendants(child))
            {
                yield return nested;
            }
        }
    }

    private static void RunOnStaWithBindingTrace(Action action)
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

    private sealed class NoopTimer : IDisposable
    {
        public void Dispose()
        {
        }
    }

    private sealed class StaticProfileService : IProfileDocumentService
    {
        private readonly Func<string, ProfileDocument> _load;

        public StaticProfileService(Func<string, ProfileDocument> load)
        {
            _load = load;
        }

        public Task<ProfileDocument> GetAsync(string profileKey)
        {
            try
            {
                return Task.FromResult(_load(profileKey));
            }
            catch (Exception ex)
            {
                return Task.FromException<ProfileDocument>(ex);
            }
        }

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

        public Exception? ListException { get; set; }

        public List<(string ProfileKey, string GuideId)> ActivateCalls { get; } = [];

        public IReadOnlyList<GuideSummary> List(string profileKey)
        {
            if (ListException is not null)
            {
                throw ListException;
            }

            return _guides;
        }

        public Task<GuideMutation> CreateAsync(string profileKey, GuideWritePayload payload)
        {
            return Task.FromResult(new GuideMutation
            {
                Guides = _guides,
                ActiveGuideId = _guides.FirstOrDefault()?.Id,
                Content = payload.Content ?? "",
                PromptChanged = true,
            });
        }

        public Task<GuideMutation> UpdateAsync(string profileKey, string guideId, GuideWritePayload payload)
        {
            return Task.FromResult(new GuideMutation
            {
                Guides = _guides,
                ActiveGuideId = guideId,
                Content = payload.Content ?? "",
                PromptChanged = true,
            });
        }

        public Task<GuideMutation> ActivateAsync(string profileKey, string guideId)
        {
            ActivateCalls.Add((profileKey, guideId));
            return Task.FromResult(new GuideMutation
            {
                Guides = _guides,
                ActiveGuideId = guideId,
                Content = "",
                PromptChanged = true,
            });
        }

        public Task<GuideMutation> DeleteAsync(string profileKey, string guideId)
        {
            return Task.FromResult(new GuideMutation
            {
                Guides = _guides,
                ActiveGuideId = null,
                Content = "",
                DeletedId = guideId,
                PromptChanged = true,
            });
        }
    }
}
