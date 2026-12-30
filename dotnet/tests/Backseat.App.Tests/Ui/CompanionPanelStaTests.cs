using System.Diagnostics;
using System.IO;
using System.Reflection;
using System.Text;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using Backseat.App.Controls.Character;
using Backseat.App.Controls.Common;
using Backseat.App.Controls.Live;
using Backseat.App.Infrastructure;
using Backseat.App.Tests.Infrastructure;
using Backseat.App.ViewModels;
using Backseat.App.Views;
using Backseat.Core.Contracts;
using Backseat.Core.Memory;
using Xunit;

namespace Backseat.App.Tests.Ui;

public sealed class CompanionPanelStaTests
{
    [Fact]
    public void CompanionPanel_overview_fits_without_vertical_scroll_at_800_and_drills_into_all_subviews()
    {
        RunWithBindingTrace(() =>
        {
            var profiles = new FakeProfileDocumentService
            {
                OnGet = key => Task.FromResult(new ProfileDocument
                {
                    Key = key,
                    DisplayName = "Path of Exile 2",
                    Content = "## Act 1\n- **Spell**: Spark\n- **Link**: https://maxroll.gg/poe2/guides/spark",
                }),
            };
            var guideCalls = 0;
            var gearCalls = new List<string>();
            var companion = new CompanionViewModel(
                new ImmediateUiDispatcher(),
                profiles,
                () => guideCalls++,
                slot => gearCalls.Add(slot),
                compactCommand: new RelayCommand(() => { }));
            companion.ApplySnapshot(LiveTestData.Ready() with
            {
                TurnCount = 4,
                MaxTurns = 20,
                ContextUsage = new ContextUsageInfo { TotalTokens = 20_000, ContextWindowTokens = 100_000 },
                ClientLog = new ClientLogState
                {
                    Connected = true,
                    Zone = "Clearfell",
                    AreaLevel = 15,
                    Character = "Mirelle",
                    Level = 14,
                    Path = "C:/Games/PoE2/Client.txt",
                },
                GearSlots =
                [
                    new GearSlotInfo { Slot = "Helmet", Occupied = true, Name = "Brimstone Crown", Rarity = "rare" },
                    new GearSlotInfo { Slot = "Ring 1", Occupied = false },
                ],
                Memory = new MemoryView
                {
                    Profile = "poe2",
                    MemoryFiles =
                    [
                        new MemoryFileEntry { RelativePath = "MEMORY.md", DisplayName = "MEMORY.md", Kind = "index" },
                    ],
                    MemoryFacts =
                    [
                        new MemoryFactLine { Date = "2026-12-19", Text = "Solo self-found" },
                    ],
                },
                Handoff = new HandoffInfo
                {
                    CreatedAt = "2026-12-17T10:05:00Z",
                    TurnsSummarized = 13,
                    Reason = CompactionReason.Manual,
                    CurrentGoal = ["Kill Act 2 boss"],
                    RecentDecisions = ["Upgraded staff"],
                    OpenQuestions = ["Check mana regen"],
                    ActiveWarnings = ["Cold res uncapped"],
                    Stale = false,
                },
            });

            var panel = new CompanionPanelControl { ViewModel = companion };
            Layout(panel, 320, 628);

            // Resting Overview: 2 grouped sections, 6 clickable rows, zero vertical scroll.
            Assert.Equal(2, FindVisualChildren<GroupedSectionControl>(panel)
                .Count(s => IsEffectivelyVisible(s, panel)));
            ScrollViewer overviewScroll = FindNamed<ScrollViewer>(panel, "OverviewScroll");
            Assert.Equal(0, overviewScroll.ScrollableHeight, 0.5);

            string[] overviewTexts = VisibleTexts(panel);
            Assert.Contains("Live context", overviewTexts);
            Assert.Contains("Notes & continuity", overviewTexts);
            Assert.Contains("4/20 \u00b7 Gemini Neon (Low)", overviewTexts);
            Assert.Contains("Clearfell \u00b7 Area 15 \u00b7 Mirelle Lv 14", overviewTexts);
            Assert.Contains("1 of 2 saved", overviewTexts);
            Assert.Contains("1 saved note", overviewTexts);
            Assert.Contains("Fresh \u00b7 13 turns", overviewTexts);

            // Drill into every sub-view and step back via SubViewHeaderControl back button.
            (CompanionSubView View, string Title, string ExpectedText)[] subViews =
            [
                (CompanionSubView.Session, "Session", "Compact now"),
                (CompanionSubView.GameStatus, "Path of Exile 2", "C:/Games/PoE2/Client.txt"),
                (CompanionSubView.BuildGuide, "Build Guide", "Open full guide"),
                (CompanionSubView.EquippedGear, "Equipped Gear", "Brimstone Crown"),
                (CompanionSubView.Memory, "Memory", "Solo self-found"),
                (CompanionSubView.Handoff, "Session Handoff", "Kill Act 2 boss"),
            ];

            foreach ((CompanionSubView view, string title, string expected) in subViews)
            {
                companion.NavigateTo(view);
                Layout(panel, 320, 628);
                Assert.True(panel.DesiredSize.Width <= 320.5, $"Overflow on {view}");

                SubViewHeaderControl header = FindNamed<SubViewHeaderControl>(panel, "CompanionSubViewHeader");
                Assert.Equal("Companion", header.ParentLabel);
                Assert.Equal(title, header.CurrentTitle);
                Assert.True(header.IsCompact);

                string[] texts = VisibleTexts(panel);
                Assert.Contains(expected, texts);

                if (view == CompanionSubView.BuildGuide)
                {
                    Assert.DoesNotContain(texts, t => t.Contains("https://", StringComparison.Ordinal));
                    Button openGuide = FindButton(header, "Open full guide");
                    openGuide.Command!.Execute(null);
                }

                if (view == CompanionSubView.EquippedGear)
                {
                    Button openGear = FindButton(header, "Open Gear in My Build");
                    openGear.Command!.Execute(null);
                }

                // Back button returns to Overview.
                Button back = FindButton(header, "Back to Companion");
                back.Command!.Execute(null);
                Layout(panel, 320, 628);
                Assert.True(companion.IsOverview);
            }

            Assert.Equal(1, guideCalls);
            Assert.Equal([string.Empty], gearCalls);
        });
    }

    [Fact]
    public void CompanionPanel_overview_empty_notes_and_trusted_sites_render_cleanly_at_320px()
    {
        RunWithBindingTrace(() =>
        {
            var companion = new CompanionViewModel(
                new ImmediateUiDispatcher(),
                new FakeProfileDocumentService(),
                compactCommand: new RelayCommand(() => { }));
            companion.ApplySnapshot(LiveTestData.Ready() with
            {
                TurnCount = 0,
                MaxTurns = 20,
                ClientLog = new ClientLogState { Connected = false },
                Memory = new MemoryView { Profile = "poe2" },
            });

            var panel = new CompanionPanelControl { ViewModel = companion };
            Layout(panel, 320, 680);

            ScrollViewer overviewScroll = FindNamed<ScrollViewer>(panel, "OverviewScroll");
            Assert.Equal(0, overviewScroll.ScrollableHeight, 0.5);
            Assert.True(panel.DesiredSize.Width <= 320.5);

            string[] texts = VisibleTexts(panel);
            Assert.Contains("Notes & continuity", texts);
            Assert.Contains("Memory", texts);
            Assert.Contains("No notes yet", texts);
            Assert.Contains("Trusted Sites", texts);
            Assert.Contains("No sites", texts);
            Assert.DoesNotContain(texts, t => t.Contains("0 files", StringComparison.Ordinal));
            Assert.DoesNotContain(texts, t => t.Contains('\u2014'));

            foreach (GroupedRowControl row in FindVisualChildren<GroupedRowControl>(panel)
                         .Where(r => IsEffectivelyVisible(r, panel)))
            {
                Rect bounds = row.TransformToAncestor(panel).TransformBounds(
                    new Rect(0, 0, row.ActualWidth, row.ActualHeight));
                Assert.True(bounds.Left >= -0.5, $"Row '{row.Title}' clipped left.");
                Assert.True(bounds.Right <= 320.5, $"Row '{row.Title}' clipped right ({bounds.Right}).");
            }
        });
    }

    [Fact]
    public void LiveView_generic_profile_companion_copy_switches_live_and_renders_cleanly_across_themes_and_widths()
    {
        RunWithBindingTrace(() =>
        {
            using var harness = new LiveHarness();
            LiveViewModel vm = harness.ViewModel;
            UiSnapshot poe2 = LiveTestData.Ready() with
            {
                ActiveProfile = "poe2",
                Profiles = [new ProfileSummary { Key = "poe2", DisplayName = "Path of Exile 2" }],
                Memory = new MemoryView { Profile = "poe2", SchemaKey = "poe2" },
            };
            UiSnapshot chess = poe2 with
            {
                ActiveProfile = "chess",
                Profiles = [new ProfileSummary { Key = "chess", DisplayName = "Chess" }],
                Memory = new MemoryView { Profile = "chess", SchemaKey = "generic" },
            };
            vm.ApplySnapshot(poe2);
            vm.IsCompanionOpen = true;
            var view = new LiveView { DataContext = vm };
            Layout(view, 1280, 800);

            CompanionPanelControl panel = FindVisualChildren<CompanionPanelControl>(view)
                .First(candidate => IsEffectivelyVisible(candidate, view));
            GroupedRowControl buildRow = FindVisualChildren<GroupedRowControl>(panel)
                .Single(row => IsEffectivelyVisible(row, panel)
                    && string.Equals(row.Title, "Build Guide", StringComparison.Ordinal));
            Assert.Contains("build advice", Assert.IsType<string>(buildRow.ToolTip), StringComparison.Ordinal);

            vm.Companion.NavigateTo(CompanionSubView.BuildGuide);
            Layout(view, 1280, 800);
            TextBlock intro = FindNamed<TextBlock>(panel, "BuildGuideIntroText");
            Assert.Contains("gem, passive, or gear questions", intro.Text, StringComparison.Ordinal);

            // Switching to Chess updates the existing bound copy live without rebuilding the view.
            vm.ApplySnapshot(chess);
            Layout(view, 1280, 800);
            panel = FindVisualChildren<CompanionPanelControl>(view)
                .First(candidate => IsEffectivelyVisible(candidate, view));
            Assert.Contains("Strategy notes", intro.Text, StringComparison.Ordinal);
            Assert.DoesNotContain("gem", intro.Text, StringComparison.OrdinalIgnoreCase);
            Assert.DoesNotContain("passive", intro.Text, StringComparison.OrdinalIgnoreCase);
            Assert.DoesNotContain("gear", intro.Text, StringComparison.OrdinalIgnoreCase);
            Button openProfileNotes = FindVisualChildren<Button>(panel)
                .Single(button => IsEffectivelyVisible(button, panel)
                    && string.Equals(button.Content?.ToString(), "Open profile notes", StringComparison.Ordinal));
            Assert.Equal("Open profile notes", openProfileNotes.ToolTip);
            Assert.DoesNotContain(
                FindVisualChildren<Button>(panel),
                button => string.Equals(button.Content?.ToString(), "Open full guide", StringComparison.Ordinal));

            vm.Companion.NavigateTo(CompanionSubView.Overview);
            Layout(view, 1280, 800);
            buildRow = FindVisualChildren<GroupedRowControl>(panel)
                .Single(row => IsEffectivelyVisible(row, panel)
                    && string.Equals(row.Title, "Build Guide", StringComparison.Ordinal));
            Assert.Contains("Strategy notes", Assert.IsType<string>(buildRow.ToolTip), StringComparison.Ordinal);
            Assert.DoesNotContain("gem", Assert.IsType<string>(buildRow.ToolTip), StringComparison.OrdinalIgnoreCase);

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
                        vm.IsCompanionOpen = true;
                        vm.Companion.NavigateTo(CompanionSubView.BuildGuide);
                        Layout(view, width, 800);
                        byte[] png = VisualFixture.RenderPng(view, width, 800);
                        Assert.NotEmpty(png);
                        if (!string.IsNullOrWhiteSpace(captureDir))
                        {
                            Directory.CreateDirectory(captureDir);
                            File.WriteAllBytes(
                                Path.Combine(captureDir, $"companion-build-{theme}-{width}.png"),
                                png);
                        }

                        Assert.True(view.ActualWidth <= width + 0.5, $"View overflowed at {width} ({theme}).");
                        Assert.True(view.DesiredSize.Width <= width + 0.5, $"Desired width overflowed at {width} ({theme}).");
                        Assert.Equal(
                            Visibility.Collapsed,
                            FindNamed<ScrollViewer>(view, "StreamScroll").ComputedHorizontalScrollBarVisibility);

                        CompanionPanelControl activePanel = FindVisualChildren<CompanionPanelControl>(view)
                            .First(candidate => IsEffectivelyVisible(candidate, view));
                        string[] texts = VisibleTexts(activePanel);
                        Assert.Contains(texts, text => text.Contains("Strategy notes", StringComparison.Ordinal));
                        Assert.DoesNotContain(texts, text => text.Contains("gem", StringComparison.OrdinalIgnoreCase));
                        Assert.DoesNotContain(texts, text => text.Contains("passive", StringComparison.OrdinalIgnoreCase));
                        Assert.DoesNotContain(texts, text => text.Contains("gear", StringComparison.OrdinalIgnoreCase));
                        Assert.DoesNotContain(texts, text => text.Contains('\u2014'));
                        Assert.True(activePanel.DesiredSize.Width <= activePanel.ActualWidth + 0.5);
                    }
                }
            }
            finally
            {
                Backseat.App.Themes.ThemePaletteService.ApplyTheme(previousTheme);
            }
        });
    }

    [Fact]
    public void CompanionPanel_memory_hosts_browser_with_responsive_breakpoint_personalize_and_undo()
    {
        RunWithBindingTrace(() =>
        {
            var memory = new FakeMemoryService
            {
                HistoryEntries =
                [
                    new MemoryHistoryEntry
                    {
                        Rev = 12,
                        Summary = "Added durable fact",
                        Kinds = [ChangeKind.Memory],
                        Undoable = true,
                    },
                ],
            };
            int interviewCalls = 0;
            var companion = new CompanionViewModel(
                new ImmediateUiDispatcher(),
                new FakeProfileDocumentService(),
                compactCommand: new RelayCommand(() => { }),
                memory: memory,
                onStartInterview: () => interviewCalls++);
            companion.ApplySnapshot(LiveTestData.Ready() with
            {
                Memory = new MemoryView
                {
                    Profile = "poe2",
                    MemoryFiles =
                    [
                        new MemoryFileEntry { RelativePath = "MEMORY.md", DisplayName = "MEMORY.md", Kind = "index", LineCount = 1 },
                        new MemoryFileEntry { RelativePath = "boss-notes.md", DisplayName = "boss-notes", Kind = "topic", LineCount = 2 },
                    ],
                    MemoryFacts =
                    [
                        new MemoryFactLine { Date = "2026-12-19", Text = "Solo self-found" },
                    ],
                },
            });

            var panel = new CompanionPanelControl { ViewModel = companion };
            companion.NavigateTo(CompanionSubView.Memory);

            // Narrow (< 440px): compact ComboBox picker, hidden duplicate header, visible Personalize & Undo last.
            Layout(panel, 320, 680);
            SubViewHeaderControl header = FindNamed<SubViewHeaderControl>(panel, "CompanionSubViewHeader");
            Button personalize = FindButton(header, "Personalize");
            Assert.Equal(Visibility.Visible, personalize.Visibility);
            Assert.Equal("Personalize", personalize.Content);
            personalize.Command!.Execute(null);
            Assert.Equal(1, interviewCalls);

            Button undo = FindNamed<Button>(panel, "UndoLastMemoryButton");
            Assert.Equal(Visibility.Visible, undo.Visibility);

            MemoryBrowserPanelControl browser = FindNamed<MemoryBrowserPanelControl>(panel, "CompanionMemoryBrowser");
            Assert.False(browser.ShowHeader);
            Assert.True(browser.IsCompactLayout);
            Assert.Equal(Visibility.Visible, FindNamed<ComboBox>(browser, "CompactPicker").Visibility);
            Assert.Equal(Visibility.Collapsed, FindNamed<ListBox>(browser, "FileList").Visibility);
            Assert.True(panel.DesiredSize.Width <= 320.5);

            // Wide (>= 440px): 2-column split inside Companion panel.
            Layout(panel, 440, 680);
            Assert.False(browser.IsCompactLayout);
            Assert.Equal(Visibility.Collapsed, FindNamed<ComboBox>(browser, "CompactPicker").Visibility);
            Assert.Equal(Visibility.Visible, FindNamed<ListBox>(browser, "FileList").Visibility);
            Assert.True(panel.DesiredSize.Width <= 440.5);
        });
    }

    [Fact]
    public void CompanionPanel_handoff_shows_four_sections_inline_clear_and_empty_compact_button()
    {
        RunWithBindingTrace(() =>
        {
            var memory = new FakeMemoryService();
            var companion = new CompanionViewModel(
                new ImmediateUiDispatcher(),
                new FakeProfileDocumentService(),
                compactCommand: new RelayCommand(() => { }),
                memory: memory);
            companion.ApplySnapshot(LiveTestData.Ready());

            var panel = new CompanionPanelControl { ViewModel = companion };
            companion.NavigateTo(CompanionSubView.Handoff);
            Layout(panel, 320, 680);

            Button emptyCompact = FindNamed<Button>(panel, "HandoffCompactNowButton");
            Assert.Equal(Visibility.Visible, emptyCompact.Visibility);
            Assert.Equal("Compact now", emptyCompact.Content);

            companion.ApplySnapshot(LiveTestData.Ready() with
            {
                Handoff = new HandoffInfo
                {
                    CreatedAt = "2026-12-17T10:05:00Z",
                    TurnsSummarized = 5,
                    Reason = CompactionReason.Manual,
                    CurrentGoal = ["Kill Act 2 boss"],
                    RecentDecisions = [],
                    OpenQuestions = ["Check mana regen"],
                    ActiveWarnings = ["Cold res uncapped"],
                    Stale = true,
                },
            });
            Layout(panel, 320, 680);
            string[] texts = VisibleTexts(panel);
            Assert.Contains("Stale", texts);
            Assert.Contains("Current goal", texts);
            Assert.Contains("Kill Act 2 boss", texts);
            Assert.Contains("Recent decisions", texts);
            Assert.Contains("None", texts);
            Assert.Contains("Open questions", texts);
            Assert.Contains("Check mana regen", texts);
            Assert.Contains("Active warnings", texts);
            Assert.Contains("Cold res uncapped", texts);
            Assert.DoesNotContain(texts, t => t.Contains("View in Character", StringComparison.Ordinal));

            Button clearBtn = FindNamed<Button>(panel, "ClearHandoffButton");
            Assert.Equal(Visibility.Visible, clearBtn.Visibility);
            clearBtn.Command!.Execute(null);
            Layout(panel, 320, 680);
            Assert.Equal(Visibility.Collapsed, clearBtn.Visibility);
            Button confirm = FindNamed<Button>(panel, "ConfirmClearHandoffButton");
            Assert.Equal(Visibility.Visible, confirm.Visibility);
            confirm.Command!.Execute(null);
            Layout(panel, 320, 680);
            Assert.Equal(("poe2", MemoryOrigin.Ui), Assert.Single(memory.ClearHandoffCalls));
            Assert.Equal(Visibility.Visible, emptyCompact.Visibility);
        });
    }

    [Fact]
    public void LiveView_splitter_keyboard_resize_and_compact_overlay_drawer_scrim_work()
    {
        RunWithBindingTrace(() =>
        {
            using var harness = new LiveHarness();
            LiveViewModel vm = harness.ViewModel;
            vm.ApplySnapshot(LiveTestData.Ready());
            var view = new LiveView { DataContext = vm };

            Layout(view, 1280, 800);
            Assert.Equal(320, vm.CompanionWidth);

            // Keyboard resizing on splitter: Left widens, Right narrows, Shift uses 4px, Home resets.
            Assert.True(view.HandleSplitterKeyDown(Key.Left, ModifierKeys.None));
            Assert.Equal(336, vm.CompanionWidth);
            Assert.True(view.HandleSplitterKeyDown(Key.Left, ModifierKeys.Shift));
            Assert.Equal(340, vm.CompanionWidth);
            Assert.True(view.HandleSplitterKeyDown(Key.Right, ModifierKeys.None));
            Assert.Equal(324, vm.CompanionWidth);
            Assert.True(view.HandleSplitterKeyDown(Key.Home, ModifierKeys.None));
            Assert.Equal(320, vm.CompanionWidth);

            // Switch to Compact 560x800: splitter collapses, toggle remains visible.
            Layout(view, 560, 800);
            Border header = FindNamed<Border>(view, "HeaderBorder");
            Button toggle = FindButton(header, "Toggle companion panel");
            Assert.Equal(Visibility.Visible, toggle.Visibility);
            Assert.Equal(Visibility.Collapsed, FindNamed<GridSplitter>(view, "CompanionSplitter").Visibility);

            vm.IsCompanionOpen = true;
            Layout(view, 560, 800);
            Border scrim = FindNamed<Border>(view, "CompanionDrawerScrim");
            Border drawer = FindNamed<Border>(view, "CompanionDrawerHost");
            Assert.Equal(Visibility.Visible, scrim.Visibility);
            Assert.Equal(Visibility.Visible, drawer.Visibility);
            Assert.Equal(340, drawer.ActualWidth, 1.0);
            Assert.True(view.ActualWidth <= 560.5);
            Assert.True(view.DesiredSize.Width <= 560.5);

            // Dismiss via scrim.
            view.DismissCompanionDrawer();
            Layout(view, 560, 800);
            Assert.False(vm.IsCompanionOpen);
            Assert.Equal(Visibility.Collapsed, drawer.Visibility);
            Assert.Equal(Visibility.Collapsed, scrim.Visibility);
        });
    }

    [Fact]
    public void CompanionPanel_all_rows_expose_tooltips_and_help_text_and_subviews_render_plain_english_intros()
    {
        RunWithBindingTrace(() =>
        {
            string tempRoot = Path.Combine(Path.GetTempPath(), $"backseat-companion-qa-{Guid.NewGuid():N}");
            Directory.CreateDirectory(tempRoot);
            try
            {
                var store = new TrustedResourceLinksStore(tempRoot);
                var profiles = new FakeProfileDocumentService
                {
                    OnGet = key => Task.FromResult(new ProfileDocument
                    {
                        Key = key,
                        DisplayName = "Path of Exile 2",
                        Content = "## Act 1\n- **Spell**: Spark",
                    }),
                };
                using var companion = new CompanionViewModel(
                    new ImmediateUiDispatcher(),
                    profiles,
                    compactCommand: new RelayCommand(() => { }),
                    resourceLinksStore: store);
                companion.ApplySnapshot(LiveTestData.Ready() with
                {
                    TurnCount = 4,
                    MaxTurns = 20,
                    ContextUsage = new ContextUsageInfo { TotalTokens = 20_000, ContextWindowTokens = 100_000 },
                    ClientLog = new ClientLogState
                    {
                        Connected = true,
                        Zone = "Clearfell",
                        AreaLevel = 15,
                        Character = "Mirelle",
                        Level = 14,
                        Path = "C:/Games/PoE2/Client.txt",
                    },
                    GearSlots =
                    [
                        new GearSlotInfo { Slot = "Helmet", Occupied = true, Name = "Brimstone Crown", Rarity = "rare" },
                        new GearSlotInfo { Slot = "Ring 1", Occupied = false },
                    ],
                    Memory = new MemoryView
                    {
                        Profile = "poe2",
                        MemoryFiles =
                        [
                            new MemoryFileEntry { RelativePath = "MEMORY.md", DisplayName = "MEMORY.md", Kind = "index" },
                        ],
                        MemoryFacts =
                        [
                            new MemoryFactLine { Date = "2026-12-19", Text = "Solo self-found" },
                        ],
                    },
                    Handoff = new HandoffInfo
                    {
                        CreatedAt = "2026-12-17T10:05:00Z",
                        TurnsSummarized = 13,
                        Reason = CompactionReason.Manual,
                        CurrentGoal = ["Kill Act 2 boss"],
                        RecentDecisions = ["Upgraded staff"],
                        OpenQuestions = ["Check mana regen"],
                        ActiveWarnings = ["Cold res uncapped"],
                        Stale = false,
                    },
                });

                var panel = new CompanionPanelControl { ViewModel = companion };
                Layout(panel, 320, 680);

                // Verify all 7 top-level rows expose plain-English ToolTip and AutomationProperties.HelpText.
                string[] expectedRows =
                [
                    "Session",
                    "Path of Exile 2",
                    "Build Guide",
                    "Equipped Gear",
                    "Memory",
                    "Session Handoff",
                    "Trusted Sites",
                ];

                List<GroupedRowControl> rows = FindVisualChildren<GroupedRowControl>(panel)
                    .Where(row => IsEffectivelyVisible(row, panel))
                    .ToList();
                Assert.Equal(expectedRows.Length, rows.Count);

                foreach (string rowTitle in expectedRows)
                {
                    GroupedRowControl row = rows.Single(r => string.Equals(r.Title, rowTitle, StringComparison.Ordinal));
                    string tooltip = Assert.IsType<string>(row.ToolTip);
                    string helpText = AutomationProperties.GetHelpText(row);
                    Assert.False(string.IsNullOrWhiteSpace(tooltip), $"Row '{rowTitle}' missing ToolTip.");
                    Assert.False(string.IsNullOrWhiteSpace(helpText), $"Row '{rowTitle}' missing HelpText.");
                    Assert.Equal(tooltip, helpText);
                    Assert.DoesNotContain('\u2014', tooltip);
                }

                // Overview stays compact with zero vertical scroll at docked height.
                ScrollViewer overviewScroll = FindNamed<ScrollViewer>(panel, "OverviewScroll");
                Assert.Equal(0, overviewScroll.ScrollableHeight, 0.5);

                Application app = Application.Current
                    ?? throw new InvalidOperationException("Application not initialized.");
                Color expectedMuted = Assert.IsType<SolidColorBrush>(app.FindResource("TextMutedBrush")).Color;
                double expectedFontSize = (double)app.FindResource("FsXs");

                (CompanionSubView View, string IntroName, string ExpectedPhrase)[] subViewIntros =
                [
                    (CompanionSubView.Session, "SessionIntroText", "Your active chat with Backseat."),
                    (CompanionSubView.GameStatus, "GameStatusIntroText", "Reads your game log automatically"),
                    (CompanionSubView.BuildGuide, "BuildGuideIntroText", "Your active leveling or endgame guide."),
                    (CompanionSubView.EquippedGear, "EquippedGearIntroText", "Your saved items so Backseat can compare drops"),
                    (CompanionSubView.Memory, "MemoryIntroText", "Long-term notes Backseat saves between play sessions"),
                    (CompanionSubView.Handoff, "HandoffIntroText", "A short summary Backseat writes when a long chat gets trimmed"),
                    (CompanionSubView.TrustedLinks, "DescriptionText", "Preferred wikis and build guide sites"),
                ];

                foreach (int width in new[] { 320, 340 })
                {
                    foreach ((CompanionSubView view, string introName, string phrase) in subViewIntros)
                    {
                        companion.NavigateTo(view);
                        Layout(panel, width, 680);

                        Assert.True(panel.DesiredSize.Width <= width + 0.5, $"Overflow on {view} at {width}px.");

                        FrameworkElement searchRoot = view == CompanionSubView.TrustedLinks
                            ? FindNamed<TrustedResourceLinksPanelControl>(panel, "CompanionTrustedLinksPanel")
                            : panel;
                        TextBlock intro = FindNamed<TextBlock>(searchRoot, introName);
                        Assert.True(IsEffectivelyVisible(intro, panel), $"Intro '{introName}' not visible for {view}.");
                        Assert.Contains(phrase, intro.Text, StringComparison.Ordinal);
                        Assert.DoesNotContain('\u2014', intro.Text);
                        Assert.Equal(TextWrapping.Wrap, intro.TextWrapping);
                        Assert.Equal(expectedFontSize, intro.FontSize);
                        Assert.Equal(expectedMuted, Assert.IsType<SolidColorBrush>(intro.Foreground).Color);

                        Rect bounds = intro.TransformToAncestor(panel).TransformBounds(
                            new Rect(0, 0, intro.ActualWidth, intro.ActualHeight));
                        Assert.True(bounds.Height > 0, $"Intro '{introName}' clipped vertically on {view}.");
                        Assert.True(bounds.Left >= -0.5, $"Intro '{introName}' clipped left on {view}.");
                        Assert.True(
                            bounds.Right <= width + 0.5,
                            $"Intro '{introName}' right {bounds.Right} exceeded width {width} on {view}.");
                    }
                }
            }
            finally
            {
                if (Directory.Exists(tempRoot))
                {
                    Directory.Delete(tempRoot, recursive: true);
                }
            }
        });
    }

    [Fact]
    public void LiveView_companion_drawer_renders_intros_at_1280_and_560_without_overflow_or_binding_errors()
    {
        RunWithBindingTrace(() =>
        {
            using var harness = new LiveHarness();
            LiveViewModel vm = harness.ViewModel;
            vm.ApplySnapshot(LiveTestData.Ready() with
            {
                ClientLog = new ClientLogState
                {
                    Connected = true,
                    Zone = "Clearfell",
                    AreaLevel = 15,
                    Character = "Mirelle",
                    Level = 14,
                    Path = "C:/Games/PoE2/Client.txt",
                },
            });
            var view = new LiveView { DataContext = vm };

            // 1280x800 docked right pane (~320px).
            Layout(view, 1280, 800);
            Assert.Equal(320, vm.CompanionWidth);
            foreach (CompanionSubView subView in new[]
                     {
                         CompanionSubView.Session,
                         CompanionSubView.GameStatus,
                         CompanionSubView.BuildGuide,
                         CompanionSubView.EquippedGear,
                         CompanionSubView.Memory,
                         CompanionSubView.Handoff,
                         CompanionSubView.TrustedLinks,
                     })
            {
                vm.Companion.NavigateTo(subView);
                Layout(view, 1280, 800);
                Assert.True(view.DesiredSize.Width <= 1280.5, $"LiveView overflowed at 1280 on {subView}.");
            }

            // 560x800 compact overlay drawer (~340px).
            vm.IsCompanionOpen = true;
            foreach (CompanionSubView subView in new[]
                     {
                         CompanionSubView.Session,
                         CompanionSubView.Memory,
                         CompanionSubView.Handoff,
                         CompanionSubView.TrustedLinks,
                     })
            {
                vm.Companion.NavigateTo(subView);
                Layout(view, 560, 800);
                Assert.True(view.DesiredSize.Width <= 560.5, $"LiveView overlay overflowed at 560 on {subView}.");
            }
        });
    }

    [Fact]
    public void Provider_picker_focus_signal_fires_only_for_switch_provider_navigation()
    {
        StaTestApplication.RunOnSta(() =>
        {
            using var harness = new LiveHarness();
            CompanionViewModel companion = harness.ViewModel.Companion;
            int requests = 0;
            companion.ProviderPickerFocusRequested += () => requests++;

            companion.NavigateTo(CompanionSubView.Session);
            companion.NavigateTo(CompanionSubView.Overview);
            companion.NavigateTo(CompanionSubView.Session);
            Assert.Equal(0, requests);
            Assert.True(companion.IsSessionSubView);

            companion.OpenProviderPicker();
            Assert.Equal(1, requests);
            Assert.True(companion.IsSessionSubView);
            Assert.True(companion.ShowProviderSwitcher);

            companion.NavigateTo(CompanionSubView.Overview);
            companion.OpenProviderPicker();
            Assert.Equal(2, requests);
            Assert.True(companion.IsSessionSubView);
        });
    }

    [Fact]
    public void CompanionPanel_unsubscribes_provider_picker_focus_requests_on_unload_and_datacontext_change()
    {
        StaTestApplication.RunOnSta(() =>
        {
            using var harness = new LiveHarness();
            CompanionViewModel companion = harness.ViewModel.Companion;
            var panel = new CompanionPanelControl { DataContext = companion };
            var window = new Window
            {
                Content = panel,
                Width = 500,
                Height = 600,
                WindowStyle = WindowStyle.None,
                ResizeMode = ResizeMode.NoResize,
                ShowInTaskbar = false,
            };
            TestWindowPlacement.PositionOnSecondaryMonitor(window, allowActivation: true);
            try
            {
                window.Show();
                window.UpdateLayout();
                Assert.Equal(1, CountProviderPickerFocusSubscribers(companion));

                panel.DataContext = null;
                Assert.Equal(0, CountProviderPickerFocusSubscribers(companion));

                panel.DataContext = companion;
                Assert.Equal(1, CountProviderPickerFocusSubscribers(companion));

                window.Close();
                FlushDispatcher();
                Assert.Equal(0, CountProviderPickerFocusSubscribers(companion));
            }
            finally
            {
                if (window.IsLoaded)
                {
                    window.Close();
                }
            }
        });
    }

    private static int CountProviderPickerFocusSubscribers(CompanionViewModel companion)
    {
        FieldInfo? field = typeof(CompanionViewModel).GetField(
            nameof(CompanionViewModel.ProviderPickerFocusRequested),
            BindingFlags.Instance | BindingFlags.NonPublic);
        return (field?.GetValue(companion) as Action)?.GetInvocationList().Length ?? 0;
    }

    private static void FlushDispatcher()
    {
        Dispatcher dispatcher = Dispatcher.CurrentDispatcher;
        var frame = new DispatcherFrame();
        dispatcher.BeginInvoke(
            DispatcherPriority.Background,
            new Action(() => frame.Continue = false));
        Dispatcher.PushFrame(frame);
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

    private static void Layout(FrameworkElement element, double width, double height)
    {
        element.Width = width;
        element.Height = height;
        element.ApplyTemplate();
        element.Measure(new Size(width, height));
        element.Arrange(new Rect(0, 0, width, height));
        element.UpdateLayout();
        element.Measure(new Size(width, height));
        element.Arrange(new Rect(0, 0, width, height));
        element.UpdateLayout();
    }

    private static T FindNamed<T>(FrameworkElement root, string name)
        where T : DependencyObject
    {
        object? found = root.FindName(name);
        if (found is T typed)
        {
            return typed;
        }

        T? visual = FindVisualChildren<T>(root).FirstOrDefault();
        return visual ?? throw new InvalidOperationException($"Named element '{name}' was not found.");
    }

    private static Button FindButton(FrameworkElement root, string automationName)
    {
        return FindVisualChildren<Button>(root)
            .FirstOrDefault(button => string.Equals(
                AutomationProperties.GetName(button),
                automationName,
                StringComparison.Ordinal))
            ?? throw new InvalidOperationException($"Button '{automationName}' was not found.");
    }

    private static string[] VisibleTexts(FrameworkElement root)
    {
        return FindVisualChildren<TextBlock>(root)
            .Where(block => IsEffectivelyVisible(block, root))
            .Select(block => block.Text)
            .ToArray();
    }

    private static IEnumerable<T> FindVisualChildren<T>(DependencyObject root)
        where T : DependencyObject
    {
        if (root is T typed)
        {
            yield return typed;
        }

        int count = VisualTreeHelper.GetChildrenCount(root);
        for (int index = 0; index < count; index++)
        {
            DependencyObject child = VisualTreeHelper.GetChild(root, index);
            foreach (T nested in FindVisualChildren<T>(child))
            {
                yield return nested;
            }
        }
    }

    private static bool IsEffectivelyVisible(DependencyObject element, FrameworkElement root)
    {
        DependencyObject? current = element;
        while (current is not null)
        {
            if (current is UIElement { Visibility: not Visibility.Visible })
            {
                return false;
            }

            if (ReferenceEquals(current, root))
            {
                return true;
            }

            current = VisualTreeHelper.GetParent(current);
        }

        return false;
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
