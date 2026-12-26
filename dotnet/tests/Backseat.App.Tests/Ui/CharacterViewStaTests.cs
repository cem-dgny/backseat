using System.Diagnostics;
using System.Text;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Media;
using Backseat.App.Controls.Character;
using Backseat.App.Tests.Infrastructure;
using Backseat.App.ViewModels;
using Backseat.App.Views;
using Backseat.Core.Contracts;
using Backseat.Core.Poe2;
using Xunit;

namespace Backseat.App.Tests.Ui;

public sealed class CharacterViewStaTests
{
    [Fact]
    public void Populated_poe2_renders_wide_and_compact_with_zero_binding_errors_and_no_overflow()
    {
        RunWithBindingTrace(() =>
        {
            using var harness = new CharacterHarness(TestData.Snapshot(
                memory: PopulatedMemory(),
                handoff: TestData.Handoff(),
                gearSlots: TestData.GearSlots()));
            var view = new CharacterView { DataContext = harness.Vm };
            try
            {
                RenderAndAssert(view, VisualFixture.WideWidth, VisualFixture.WideHeight);
                AssertHeaderHeight(view, 52);
                GearTabControl? gearControl = FindVisualChild<GearTabControl>(view);
                Assert.NotNull(gearControl);
                Assert.False(gearControl.IsCompactLayout);
                Button? historyButton = view.FindName("HistoryButton") as Button;
                Assert.NotNull(historyButton);
                Assert.Equal("History", AutomationProperties.GetName(historyButton));

                RenderAndAssert(view, VisualFixture.CompactWidth, VisualFixture.CompactHeight);
                AssertHeaderHeight(view, 52);
                Assert.True(gearControl.IsCompactLayout);

                List<string> texts = CollectText(view);
                Assert.Contains("Character", texts);
                Assert.Contains("Brimstone Weaver", texts);
                Assert.DoesNotContain('\u2014', string.Join("\n", texts));

                Assert.True(harness.Vm.SelectGearSlot("Weapon Swap"));
                harness.Vm.Gear.ToggleRawCommand.Execute(null);
                RenderAndAssert(view, VisualFixture.CompactWidth, VisualFixture.CompactHeight);
                List<string> detailTexts = CollectText(view);
                Assert.Contains("Withered Wand", detailTexts);
                Assert.Contains("Wands · Weapon Swap", detailTexts);
                Assert.Contains("+2 to Level of all Chaos Spell Skills", detailTexts);
            }
            finally
            {
                view.DataContext = null;
            }
        });
    }

    [Fact]
    public void Every_poe2_tab_renders_at_both_widths_with_zero_binding_errors()
    {
        RunWithBindingTrace(() =>
        {
            using var harness = new CharacterHarness(TestData.Snapshot(
                memory: PopulatedMemory(),
                handoff: TestData.Handoff(),
                gearSlots: TestData.GearSlots()));
            var view = new CharacterView { DataContext = harness.Vm };
            try
            {
                Assert.Equal(
                    ["Gear", "Skills & gems", "Passives", "Build Guide"],
                    harness.Vm.Tabs.Select(tab => tab.Label).ToArray());

                Assert.True(harness.Vm.SelectTab("skills"));
                RenderAndAssert(view, VisualFixture.WideWidth, VisualFixture.WideHeight);
                SkillsTabControl? skillsControl = FindVisualChild<SkillsTabControl>(view);
                Assert.NotNull(skillsControl);
                ScrollViewer? skillsScroll = FindVisualChild<ScrollViewer>(skillsControl!);
                Assert.NotNull(skillsScroll);
                var skillsStack = Assert.IsType<StackPanel>(skillsScroll!.Content);
                Assert.Equal(780, skillsStack.MaxWidth);
                Assert.Equal(HorizontalAlignment.Stretch, skillsStack.HorizontalAlignment);

                RenderAndAssert(view, VisualFixture.CompactWidth, VisualFixture.CompactHeight);
                List<string> skillTexts = CollectText(view);
                Assert.Contains("Skills & gems", skillTexts);
                Assert.Contains("Essence Drain", skillTexts);
                Assert.Contains("Swift Affliction II · Chain II", skillTexts);

                Assert.True(harness.Vm.SelectTab("passives"));
                RenderAndAssert(view, VisualFixture.WideWidth, VisualFixture.WideHeight);
                PassivesTabControl? passivesControl = FindVisualChild<PassivesTabControl>(view);
                Assert.NotNull(passivesControl);
                ScrollViewer? passivesScroll = FindVisualChild<ScrollViewer>(passivesControl!);
                Assert.NotNull(passivesScroll);
                var passivesStack = Assert.IsType<StackPanel>(passivesScroll!.Content);
                Assert.Equal(780, passivesStack.MaxWidth);
                Assert.Equal(HorizontalAlignment.Stretch, passivesStack.HorizontalAlignment);

                RenderAndAssert(view, VisualFixture.CompactWidth, VisualFixture.CompactHeight);
                List<string> passiveTexts = CollectText(view);
                Assert.Contains("Keystones", passiveTexts);
                Assert.Contains("Notables", passiveTexts);
                Assert.Contains("Ascendancy", passiveTexts);
                Assert.Contains("Whispers of Doom", passiveTexts);

                Assert.True(harness.Vm.SelectTab("guides"));
                RenderAndAssert(view, VisualFixture.WideWidth, VisualFixture.WideHeight);
                RenderAndAssert(view, VisualFixture.CompactWidth, VisualFixture.CompactHeight);
                GuidesView? embeddedGuides = view.FindName("EmbeddedGuidesView") as GuidesView;
                Assert.NotNull(embeddedGuides);
                Assert.False(embeddedGuides!.ShowHeader);
                Assert.True(IsEffectivelyVisible(embeddedGuides));

                List<string> allTexts = CollectVisibleText(view);
                Assert.DoesNotContain("Notes", allTexts);
                Assert.DoesNotContain("Soul", allTexts);
                Assert.DoesNotContain("Memory", allTexts);
                Assert.DoesNotContain("Session handoff", allTexts);
                Assert.DoesNotContain("Session Handoff", allTexts);

                Assert.True(harness.Vm.SelectTab("gear"));
                harness.Vm.SkillForm.OpenAddCommand.Execute(null);
                Assert.True(harness.Vm.SelectTab("skills"));
                RenderAndAssert(view, VisualFixture.CompactWidth, VisualFixture.CompactHeight);
                Assert.Contains("Skill name", CollectText(view));
            }
            finally
            {
                view.DataContext = null;
            }
        });
    }

    [Fact]
    public void Empty_states_and_generic_profile_render_cleanly()
    {
        RunWithBindingTrace(() =>
        {
            MemoryView emptyPoe2 = TestData.Poe2Memory();
            using var poe2 = new CharacterHarness(TestData.Snapshot(
                memory: emptyPoe2,
                handoff: null,
                gearSlots: []));
            var poe2View = new CharacterView { DataContext = poe2.Vm };
            try
            {
                RenderAndAssert(poe2View, VisualFixture.WideWidth, VisualFixture.WideHeight);
                RenderAndAssert(poe2View, VisualFixture.CompactWidth, VisualFixture.CompactHeight);
                List<string> texts = CollectText(poe2View);
                Assert.Contains("No gear saved yet", texts);
                string joined = string.Join("\n", texts);
                Assert.DoesNotContain("Ctrl+Shift+G", joined, StringComparison.OrdinalIgnoreCase);
                Assert.Contains("Option A: Quick clipboard save", joined);
                Assert.Contains("Option B: Update via Backseat chat", joined);
                Assert.Contains("Save from clipboard", joined);
                Assert.Contains("Auto-equip on Ctrl+C", joined);
                Assert.Contains("Update my gear with this copied item.", joined);
                Assert.Contains(GearViewModel.ToolbarHelperText, texts);
                Assert.DoesNotContain('\u2014', joined);

                Assert.True(poe2.Vm.SelectTab("skills"));
                RenderAndAssert(poe2View, VisualFixture.CompactWidth, VisualFixture.CompactHeight);
                Assert.Contains(
                    "No skills saved yet. Open your Skills panel (G), hold F9, and say 'save my skills'.",
                    CollectText(poe2View));

                Assert.True(poe2.Vm.SelectTab("passives"));
                RenderAndAssert(poe2View, VisualFixture.WideWidth, VisualFixture.WideHeight);
                Assert.Contains("No passives saved yet", CollectText(poe2View));

                Assert.True(poe2.Vm.SelectTab("guides"));
                RenderAndAssert(poe2View, VisualFixture.CompactWidth, VisualFixture.CompactHeight);
                Assert.DoesNotContain("Notes", CollectVisibleText(poe2View));
            }
            finally
            {
                poe2View.DataContext = null;
            }

            MemoryView generic = TestData.GenericMemory() with
            {
                Loadout = [new LoadoutEntryView { Label = "Bow", Value = "Glass Longbow" }],
            };
            using var general = new CharacterHarness(TestData.Snapshot(
                memory: generic,
                activeProfile: "general",
                gearSlots: []));
            var genericView = new CharacterView { DataContext = general.Vm };
            try
            {
                RenderAndAssert(genericView, VisualFixture.WideWidth, VisualFixture.WideHeight);
                RenderAndAssert(genericView, VisualFixture.CompactWidth, VisualFixture.CompactHeight);
                List<string> genericTexts = CollectText(genericView);
                Assert.Contains("Loadout", genericTexts);
                Assert.Contains("Glass Longbow", genericTexts);
                Assert.DoesNotContain("Notes", CollectVisibleText(genericView));
                Assert.DoesNotContain("Session handoff", CollectVisibleText(genericView));
            }
            finally
            {
                genericView.DataContext = null;
            }
        });
    }

    [Fact]
    public void Pob2_build_card_is_hidden_and_takes_zero_height_for_poe2()
    {
        RunWithBindingTrace(() =>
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
                TestData.Snapshot(
                    memory: PopulatedMemory(),
                    handoff: TestData.Handoff(),
                    gearSlots: TestData.GearSlots()),
                pob2Build: pob2Vm);
            var view = new CharacterView { DataContext = harness.Vm };
            try
            {
                foreach ((int width, int height) in new[]
                {
                    (VisualFixture.WideWidth, VisualFixture.WideHeight),
                    (VisualFixture.CompactWidth, VisualFixture.CompactHeight),
                })
                {
                    RenderAndAssert(view, width, height);
                    Assert.True(harness.Vm.IsPoe2);
                    Assert.False(harness.Vm.ShowPob2BuildCard);
                    FrameworkElement? host = view.FindName("Pob2BuildHost") as FrameworkElement;
                    Assert.NotNull(host);
                    Assert.Equal(Visibility.Collapsed, host!.Visibility);
                    Assert.Equal(0, host.ActualHeight);
                    Pob2BuildCardControl? card = view.FindName("Pob2BuildCard") as Pob2BuildCardControl;
                    Assert.NotNull(card);
                    Assert.Same(pob2Vm, card!.DataContext);
                    Assert.False(IsEffectivelyVisible(card));
                }
            }
            finally
            {
                view.DataContext = null;
            }
        });
    }

    [Fact]
    public void Loading_corrupt_and_history_states_render_and_escape_closes_drawer()
    {
        RunWithBindingTrace(() =>
        {
            using var loading = new CharacterHarness(TestData.Snapshot(
                state: UiState.Starting,
                memory: null,
                gearSlots: []));
            var loadingView = new CharacterView { DataContext = loading.Vm };
            try
            {
                RenderAndAssert(loadingView, VisualFixture.WideWidth, VisualFixture.WideHeight);
                RenderAndAssert(loadingView, VisualFixture.CompactWidth, VisualFixture.CompactHeight);
                Assert.Contains("Loading character memory", CollectText(loadingView));
            }
            finally
            {
                loadingView.DataContext = null;
            }

            UiErrorInfo error = new()
            {
                Code = "corrupt_character",
                Title = "Character memory could not be read",
                Message = "Character memory file was corrupt and was set aside.",
                Hint = "Restore the last saved version or start fresh.",
            };
            MemoryView corrupt = TestData.Poe2Memory() with { LoadError = error };
            using var corruptHarness = new CharacterHarness(TestData.Snapshot(
                memory: corrupt,
                gearSlots: TestData.GearSlots()));
            var corruptView = new CharacterView { DataContext = corruptHarness.Vm };
            try
            {
                RenderAndAssert(corruptView, VisualFixture.WideWidth, VisualFixture.WideHeight);
                RenderAndAssert(corruptView, VisualFixture.CompactWidth, VisualFixture.CompactHeight);
                CorruptRecoveryCard? card = FindVisualChild<CorruptRecoveryCard>(corruptView);
                Assert.NotNull(card);
                Assert.Equal(Visibility.Visible, card.Visibility);
                Assert.Equal("Character memory could not be read", card.Title);
                Assert.Contains("Restore last saved version", CollectText(corruptView));
                Assert.Contains("Character memory file was corrupt and was set aside.", CollectText(corruptView));
                corruptHarness.Vm.RestoreLastSavedVersionCommand.Execute(null);
                Assert.Single(corruptHarness.Memory.UndoCalls);
            }
            finally
            {
                corruptView.DataContext = null;
            }
        });

        RunWithBindingTrace(() =>
        {
            using var harness = new CharacterHarness(TestData.Snapshot(
                memory: PopulatedMemory(),
                handoff: TestData.Handoff(),
                gearSlots: TestData.GearSlots()));
            harness.Memory.HistoryEntries =
            [
                TestData.HistoryEntry(15, MemoryOrigin.Agent, "Updated Weapon -> Brimstone Weaver", [ChangeKind.Gear]),
                TestData.HistoryEntry(14, MemoryOrigin.Ui, "Added note", [ChangeKind.Notes], undone: true),
                TestData.HistoryEntry(13, MemoryOrigin.Compaction, "Saved session handoff", [ChangeKind.Handoff], undoable: false),
            ];
            var view = new CharacterView { DataContext = harness.Vm };
            try
            {
                harness.Vm.ToggleHistoryCommand.Execute(null);
                Assert.True(harness.Vm.IsHistoryOpen);
                RenderAndAssert(view, VisualFixture.WideWidth, VisualFixture.WideHeight);
                HistoryDrawerControl? drawer = view.FindName("HistoryDrawer") as HistoryDrawerControl;
                Assert.NotNull(drawer);
                Assert.Equal(Visibility.Visible, drawer.Visibility);
                Assert.False(drawer.IsCompact);
                Assert.InRange(drawer.ActualWidth, 355, 365);
                List<string> drawerTexts = CollectText(view);
                Assert.Contains("History", drawerTexts);
                Assert.Contains("Last 3 changes", drawerTexts);
                Assert.Contains("Updated Weapon -> Brimstone Weaver", drawerTexts);
                Assert.Contains("Backseat in chat", drawerTexts);
                Assert.DoesNotContain(drawerTexts, text => text.Contains("rev 15", StringComparison.OrdinalIgnoreCase));
                Assert.Contains("Undone", drawerTexts);

                RenderAndAssert(view, VisualFixture.CompactWidth, VisualFixture.CompactHeight);
                Assert.True(drawer.IsCompact);
                Assert.InRange(drawer.ActualWidth, 355, 365);
                Assert.Equal(360, HistoryDrawerControl.ClampWidth(560));
                Assert.Equal(308, HistoryDrawerControl.ClampWidth(340));
                Assert.Equal(260, HistoryDrawerControl.ClampWidth(280));
                Assert.Equal(260, HistoryDrawerControl.ClampWidth(200));

                Assert.True(harness.Vm.HandleEscape());
                Assert.False(harness.Vm.IsHistoryOpen);
                view.UpdateLayout();
                Assert.Equal(Visibility.Collapsed, drawer.Visibility);

                harness.Vm.ToggleHistoryCommand.Execute(null);
                Assert.True(harness.Vm.IsHistoryOpen);
                RenderAndAssert(view, VisualFixture.WideWidth, VisualFixture.WideHeight);
                Assert.True(view.HandleEscape());
                Assert.False(harness.Vm.IsHistoryOpen);
                Assert.False(view.HandleEscape());
            }
            finally
            {
                view.DataContext = null;
            }
        });
    }

    [Fact]
    public void Gear_and_character_controls_have_descriptive_tooltips_and_omit_ctrl_shift_g()
    {
        RunWithBindingTrace(() =>
        {
            using var harness = new CharacterHarness(TestData.Snapshot(
                memory: PopulatedMemory(),
                handoff: TestData.Handoff(),
                gearSlots: TestData.GearSlots()));
            var view = new CharacterView { DataContext = harness.Vm };
            try
            {
                RenderAndAssert(view, VisualFixture.WideWidth, VisualFixture.WideHeight);

                Button? historyButton = view.FindName("HistoryButton") as Button;
                Assert.NotNull(historyButton);
                AssertDescriptiveToolTip(historyButton!);

                GearTabControl? gearControl = FindVisualChild<GearTabControl>(view);
                Assert.NotNull(gearControl);

                foreach (string name in new[]
                         {
                             "AutoCaptureToggle",
                             "SaveFromClipboardButton",
                             "ClearAllButton",
                             "AskAboutItemButton",
                             "CopyRawButton",
                             "DeleteSlotButton",
                             "ToggleRawButton",
                         })
                {
                    FrameworkElement? control = gearControl!.FindName(name) as FrameworkElement;
                    Assert.NotNull(control);
                    AssertDescriptiveToolTip(control!);
                }

                // Switch to an empty slot to verify onboarding omits Ctrl+Shift+G and explains both options.
                Assert.True(harness.Vm.SelectGearSlot("Weapon"));
                RenderAndAssert(view, VisualFixture.WideWidth, VisualFixture.WideHeight);
                RenderAndAssert(view, VisualFixture.CompactWidth, VisualFixture.CompactHeight);
                string onboardingText = string.Join("\n", CollectVisibleText(gearControl!));
                Assert.DoesNotContain("Ctrl+Shift+G", onboardingText, StringComparison.OrdinalIgnoreCase);
                Assert.Contains("Option A: Quick clipboard save", onboardingText);
                Assert.Contains("Option B: Update via Backseat chat", onboardingText);
                Assert.Contains("Save from clipboard", onboardingText);
                Assert.Contains("Auto-equip on Ctrl+C", onboardingText);
                Assert.Contains("Update my gear with this copied item.", onboardingText);
                Assert.Contains(GearViewModel.ToolbarHelperText, onboardingText);
                Assert.DoesNotContain('\u2014', onboardingText);

                // Verify KeycapBadges inside the onboarding panel do not contain Ctrl+Shift+G.
                Assert.DoesNotContain(
                    FindVisualChildren<Backseat.App.Controls.Common.KeycapBadge>(gearControl),
                    badge => string.Equals(badge.Text, "Ctrl+Shift+G", StringComparison.OrdinalIgnoreCase));
            }
            finally
            {
                view.DataContext = null;
            }
        });
    }

    [Fact]
    public void CharacterView_centers_header_tabs_and_content_within_page_and_lane_bounds_on_wide_displays()
    {
        RunWithBindingTrace(() =>
        {
            double pageMaxWidth = (double)Application.Current!.FindResource("PageMaxWidth");
            double laneMaxWidth = (double)Application.Current!.FindResource("LaneMaxWidth");
            Assert.Equal(1080, pageMaxWidth);
            Assert.Equal(780, laneMaxWidth);

            using var harness = new CharacterHarness(TestData.Snapshot(
                memory: PopulatedMemory(),
                handoff: TestData.Handoff(),
                gearSlots: TestData.GearSlots()));
            var view = new CharacterView { DataContext = harness.Vm };
            try
            {
                foreach ((int width, int height) in new[] { (2560, 1440), (1600, 900), (1280, 800), (560, 800) })
                {
                    Assert.True(harness.Vm.SelectTab("gear"));
                    RenderAndAssert(view, width, height);

                    var headerBorder = Assert.IsType<Border>(view.FindName("HeaderBorder"));
                    var headerContent = Assert.IsType<Border>(view.FindName("HeaderContent"));
                    var bodyGrid = Assert.IsType<Grid>(view.FindName("BodyGrid"));
                    var historyButton = Assert.IsType<Button>(view.FindName("HistoryButton"));
                    var gearControl = FindVisualChild<GearTabControl>(view);
                    Assert.NotNull(gearControl);

                    Assert.Equal(width, headerBorder.ActualWidth, 1.0);
                    Assert.Equal(52, headerBorder.ActualHeight, 1.0);

                    Rect headerContentBounds = GetBounds(headerContent, view);
                    Rect bodyBounds = GetBounds(bodyGrid, view);
                    Rect historyBounds = GetBounds(historyButton, view);

                    Assert.True(headerContentBounds.Width <= pageMaxWidth + 1.0, $"Gear@{width}: HeaderContent width {headerContentBounds.Width:F1} > {pageMaxWidth}.");
                    Assert.True(bodyBounds.Width <= pageMaxWidth + 1.0, $"Gear@{width}: BodyGrid width {bodyBounds.Width:F1} > {pageMaxWidth}.");
                    AssertCentered(headerContentBounds, width, 2.0, $"Gear@{width}: HeaderContent");
                    AssertCentered(bodyBounds, width, 2.0, $"Gear@{width}: BodyGrid");
                    Assert.InRange(historyBounds.Right, headerContentBounds.Left, headerContentBounds.Right + 1.0);

                    if (width > pageMaxWidth)
                    {
                        double expectedSideMargin = (width - pageMaxWidth) / 2.0;
                        Assert.True(
                            width - historyBounds.Right >= expectedSideMargin - 1.0,
                            $"Gear@{width}: HistoryButton stranded near right edge (right={historyBounds.Right:F1}).");
                    }

                    var autoCapture = Assert.IsType<CheckBox>(gearControl!.FindName("AutoCaptureToggle"));
                    var saveClipboard = Assert.IsType<Button>(gearControl.FindName("SaveFromClipboardButton"));
                    var clearAll = Assert.IsType<Button>(gearControl.FindName("ClearAllButton"));
                    foreach (FrameworkElement button in new FrameworkElement[] { autoCapture, saveClipboard, clearAll })
                    {
                        Rect buttonBounds = GetBounds(button, view);
                        Assert.InRange(buttonBounds.Left, bodyBounds.Left - 0.5, bodyBounds.Right + 0.5);
                        Assert.InRange(buttonBounds.Right, bodyBounds.Left - 0.5, bodyBounds.Right + 0.5);
                        if (width > pageMaxWidth)
                        {
                            Assert.True(
                                width - buttonBounds.Right >= (width - pageMaxWidth) / 2.0 - 1.0,
                                $"Gear@{width}: {button.Name} stranded near right edge (right={buttonBounds.Right:F1}).");
                        }
                    }

                    Rect clearAllBounds = GetBounds(clearAll, view);
                    if (!gearControl.IsCompactLayout)
                    {
                        Assert.True(
                            Math.Abs(historyBounds.Right - clearAllBounds.Right) <= 4.0,
                            $"Gear@{width}: History right ({historyBounds.Right:F1}) did not align with ClearAll right ({clearAllBounds.Right:F1}).");
                    }

                    // Tab strip left edge aligns with BodyGrid + 24px margin.
                    var tabList = Assert.IsType<ListBox>(view.FindName("TabList"));
                    Rect tabBounds = GetBounds(tabList, view);
                    Assert.InRange(tabBounds.Left, bodyBounds.Left, bodyBounds.Left + 26.0);

                    // Skills tab centered at LaneMaxWidth (780).
                    Assert.True(harness.Vm.SelectTab("skills"));
                    RenderAndAssert(view, width, height);
                    SkillsTabControl? skillsControl = FindVisualChild<SkillsTabControl>(view);
                    Assert.NotNull(skillsControl);
                    var skillsScroll = FindVisualChild<ScrollViewer>(skillsControl!);
                    Assert.NotNull(skillsScroll);
                    var skillsStack = Assert.IsType<StackPanel>(skillsScroll!.Content);
                    Rect skillsBounds = GetBounds(skillsStack, view);
                    Assert.True(skillsBounds.Width <= laneMaxWidth + 1.0, $"Skills@{width}: width {skillsBounds.Width:F1} > {laneMaxWidth}.");
                    AssertCentered(skillsBounds, width, 12.0, $"Skills@{width}: StackPanel");

                    // Passives tab centered at LaneMaxWidth (780).
                    Assert.True(harness.Vm.SelectTab("passives"));
                    RenderAndAssert(view, width, height);
                    PassivesTabControl? passivesControl = FindVisualChild<PassivesTabControl>(view);
                    Assert.NotNull(passivesControl);
                    var passivesScroll = FindVisualChild<ScrollViewer>(passivesControl!);
                    Assert.NotNull(passivesScroll);
                    var passivesStack = Assert.IsType<StackPanel>(passivesScroll!.Content);
                    Rect passivesBounds = GetBounds(passivesStack, view);
                    Assert.True(passivesBounds.Width <= laneMaxWidth + 1.0, $"Passives@{width}: width {passivesBounds.Width:F1} > {laneMaxWidth}.");
                    AssertCentered(passivesBounds, width, 12.0, $"Passives@{width}: StackPanel");

                    // Embedded Build Guide tab centered lane & aligned header actions.
                    Assert.True(harness.Vm.SelectTab("guides"));
                    RenderAndAssert(view, width, height);
                    var embeddedGuides = Assert.IsType<GuidesView>(view.FindName("EmbeddedGuidesView"));
                    var embeddedLane = Assert.IsType<Grid>(embeddedGuides.FindName("PreviewLaneHost"));
                    Rect embeddedLaneBounds = GetBounds(embeddedLane, view);
                    Assert.True(embeddedLaneBounds.Width <= laneMaxWidth + 1.0, $"GuidesTab@{width}: PreviewLaneHost width {embeddedLaneBounds.Width:F1} > {laneMaxWidth}.");
                    AssertCentered(embeddedLaneBounds, width, 12.0, $"GuidesTab@{width}: PreviewLaneHost");
                    var embeddedActions = Assert.IsType<StackPanel>(embeddedGuides.FindName("HeaderActionsPanel"));
                    if (embeddedActions.ActualWidth > 0)
                    {
                        Rect actionsBounds = GetBounds(embeddedActions, view);
                        Assert.InRange(actionsBounds.Right, bodyBounds.Left, bodyBounds.Right + 1.0);
                        Assert.True(
                            Math.Abs(historyBounds.Right - actionsBounds.Right) <= 4.0,
                            $"GuidesTab@{width}: History right ({historyBounds.Right:F1}) did not align with Guides actions right ({actionsBounds.Right:F1}).");
                    }
                }
            }
            finally
            {
                view.DataContext = null;
            }

            // Verify Loadout tab and Pob2BuildCard width bounds on non-PoE2 profile.
            MemoryView generic = TestData.GenericMemory() with
            {
                Loadout = [new LoadoutEntryView { Label = "Bow", Value = "Glass Longbow" }],
            };
            var pob2Vm = new Pob2BuildViewModel(profileKey: "general");
            using var general = new CharacterHarness(
                TestData.Snapshot(memory: generic, activeProfile: "general", gearSlots: []),
                pob2Build: pob2Vm);
            var generalView = new CharacterView { DataContext = general.Vm };
            try
            {
                foreach ((int width, int height) in new[] { (2560, 1440), (1600, 900), (1280, 800), (560, 800) })
                {
                    RenderAndAssert(generalView, width, height);
                    var bodyGrid = Assert.IsType<Grid>(generalView.FindName("BodyGrid"));
                    Rect bodyBounds = GetBounds(bodyGrid, generalView);
                    Assert.True(bodyBounds.Width <= pageMaxWidth + 1.0, $"General@{width}: BodyGrid width {bodyBounds.Width:F1} > {pageMaxWidth}.");

                    var pob2Host = Assert.IsType<Grid>(generalView.FindName("Pob2BuildHost"));
                    if (IsEffectivelyVisible(pob2Host))
                    {
                        Rect pob2Bounds = GetBounds(pob2Host, generalView);
                        Assert.True(pob2Bounds.Width <= pageMaxWidth + 1.0, $"General@{width}: Pob2BuildHost width {pob2Bounds.Width:F1} > {pageMaxWidth}.");
                        AssertCentered(pob2Bounds, width, 2.0, $"General@{width}: Pob2BuildHost");
                    }

                    LoadoutTabControl? loadoutControl = FindVisualChild<LoadoutTabControl>(generalView);
                    if (loadoutControl is not null && IsEffectivelyVisible(loadoutControl))
                    {
                        var loadoutScroll = FindVisualChild<ScrollViewer>(loadoutControl);
                        Assert.NotNull(loadoutScroll);
                        var loadoutStack = Assert.IsType<StackPanel>(loadoutScroll!.Content);
                        Rect loadoutBounds = GetBounds(loadoutStack, generalView);
                        Assert.True(loadoutBounds.Width <= laneMaxWidth + 1.0, $"Loadout@{width}: width {loadoutBounds.Width:F1} > {laneMaxWidth}.");
                        AssertCentered(loadoutBounds, width, 12.0, $"Loadout@{width}: StackPanel");
                    }
                }
            }
            finally
            {
                generalView.DataContext = null;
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

    private static void AssertDescriptiveToolTip(FrameworkElement element)
    {
        var tip = element.ToolTip as string;
        Assert.False(string.IsNullOrWhiteSpace(tip), $"{element.Name} should have a non-empty ToolTip.");
        Assert.True(tip!.Length >= 20, $"{element.Name} ToolTip is too terse: '{tip}'");
        Assert.DoesNotContain("Ctrl+Shift+G", tip, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain('\u2014', tip);
    }

    private static MemoryView PopulatedMemory()
    {
        return TestData.Poe2Memory() with
        {
            Skills =
            [
                TestData.Skill("Essence Drain", level: 14, supports: ["Swift Affliction II", "Chain II"]),
                TestData.Skill("Aura", kind: "meta", level: null, supports: []),
            ],
            Passives = new PassivesView
            {
                Keystones = [new PassiveNodeView { Name = "Whispers of Doom" }],
                Notables =
                [
                    new PassiveNodeView { Name = "General Notable", WeaponSet = null },
                    new PassiveNodeView { Name = "Set One Notable", WeaponSet = 1 },
                ],
                Ascendancy = [new PassiveNodeView { Name = "Lich Node" }],
            },
            Goals =
            [
                new GoalView { Id = "g-1", Text = "Reach level 45", Done = false },
                new GoalView { Id = "g-2", Text = "Cap chaos resistance", Done = true },
            ],
            Notes = [new NoteView { Id = "n-1", Text = "Swap to the staff for bosses" }],
        };
    }

    private static void RenderAndAssert(FrameworkElement view, int width, int height)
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

            if (element.ActualWidth > width + 1)
            {
                DependencyObject? parent = VisualTreeHelper.GetParent(element);
                string parentInfo = parent is FrameworkElement pe ? $"{pe.GetType().Name}#{pe.Name}:{pe.ActualWidth}" : parent?.GetType().Name ?? "none";
                string text = element is TextBlock tb ? tb.Text : element is TextBox tx ? tx.Text : "";
                Assert.Fail($"{element.GetType().Name}#{element.Name} dc={element.DataContext?.GetType().Name} parent={parentInfo} exceeded width {width}: {element.ActualWidth} text={text}");
            }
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

    private static void AssertHeaderHeight(CharacterView view, double expected)
    {
        Border? header = view.FindName("HeaderBorder") as Border;
        Assert.NotNull(header);
        Assert.InRange(header.ActualHeight, expected - 0.5, expected + 0.5);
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

            if (element is TextBlock textBlock && !string.IsNullOrEmpty(textBlock.Text))
            {
                texts.Add(textBlock.Text);
            }
            else if (element is TextBox textBox && !string.IsNullOrEmpty(textBox.Text))
            {
                texts.Add(textBox.Text);
            }
        }

        return texts;
    }

    private static List<string> CollectText(DependencyObject root)
    {
        var texts = new List<string>();
        foreach (DependencyObject child in FindVisualChildren<DependencyObject>(root))
        {
            if (child is TextBlock textBlock && !string.IsNullOrEmpty(textBlock.Text))
            {
                texts.Add(textBlock.Text);
            }
            else if (child is TextBox textBox && !string.IsNullOrEmpty(textBox.Text))
            {
                texts.Add(textBox.Text);
            }
        }

        return texts;
    }

    private static T? FindVisualChild<T>(DependencyObject root)
        where T : DependencyObject
    {
        return FindVisualChildren<T>(root).FirstOrDefault();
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
}
