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
                Assert.Equal(760, skillsStack.MaxWidth);
                Assert.Equal(HorizontalAlignment.Left, skillsStack.HorizontalAlignment);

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
                Assert.Equal(760, passivesStack.MaxWidth);
                Assert.Equal(HorizontalAlignment.Left, passivesStack.HorizontalAlignment);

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
                Assert.Contains("Hover equipped item in PoE2", texts);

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
                Assert.Contains("Backseat in chat · rev 15", drawerTexts);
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
