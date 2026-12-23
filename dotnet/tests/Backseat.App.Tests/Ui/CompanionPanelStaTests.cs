using System.Diagnostics;
using System.Text;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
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
            Assert.Contains("Memory & continuity", overviewTexts);
            Assert.Contains("4/20 \u00b7 Gemini Neon (Low)", overviewTexts);
            Assert.Contains("Clearfell \u00b7 Area 15 \u00b7 Mirelle Lv 14", overviewTexts);
            Assert.Contains("1 of 2 saved", overviewTexts);
            Assert.Contains("1 file", overviewTexts);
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
                    Button openGear = FindButton(header, "Open Gear in Character");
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
            Button personalize = FindButton(header, "Personalize memory");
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
