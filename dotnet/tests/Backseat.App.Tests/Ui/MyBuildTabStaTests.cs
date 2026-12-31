using System.Diagnostics;
using System.IO;
using System.Text;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Media;
using Backseat.App.Controls.Character;
using Backseat.App.Tests.Infrastructure;
using Backseat.App.Themes;
using Backseat.App.ViewModels;
using Backseat.App.Views;
using Backseat.Core.Contracts;
using Backseat.Core.Memory;
using Backseat.Core.Poe2;
using Xunit;

namespace Backseat.App.Tests.Ui;

public sealed class MyBuildTabStaTests
{
    [Fact]
    public void MyBuild_edit_links_removes_support_and_undo_restores_with_exact_rev()
    {
        RunWithBindingTrace(() =>
        {
            MemoryView memory = MyBuildViewModelTests.SparkAndWarpMemory(
                sparkSupports: ["Arcane Tempo", "Controlled Destruction"],
                warpSupports: ["Arcane Tempo", "Faster Casting"]);
            var service = new StatefulBuildMemoryService(memory);
            using var harness = new CharacterHarness(
                TestData.Snapshot(memory: memory, gearSlots: TestData.GearSlots()),
                memory: service);
            var view = new CharacterView { DataContext = harness.Vm };
            Window? window = null;
            try
            {
                window = ShowHostedView(view, 1280, 800);
                Assert.True(harness.Vm.SelectTab("mybuild"));
                VisualFixture.RenderPng(view, 1280, 800);
                List<string> initialTexts = CollectVisibleText(view);
                Assert.Contains("No PoB2 build linked yet.", initialTexts);
                Assert.Contains("Saved in My Build \u00b7 No PoB2 build linked yet", initialTexts);

                Button editLinks = RequireVisibleButton(view, "Edit links for Spark");
                editLinks.Command!.Execute(editLinks.CommandParameter);
                VisualFixture.RenderPng(view, 1280, 800);

                Button unlink = RequireVisibleButton(view, "Unlink Arcane Tempo from Spark");
                unlink.Command!.Execute(unlink.CommandParameter);
                VisualFixture.RenderPng(view, 1280, 800);

                Assert.Equal(
                    ["Controlled Destruction"],
                    service.State.Skills.Single(skill => skill.Name == "Spark").Supports.ToArray());
                Assert.Equal(
                    ["Arcane Tempo", "Faster Casting"],
                    service.State.Skills.Single(skill => skill.Name == "Lightning Warp").Supports.ToArray());
                Assert.Equal(1280, view.ActualWidth, 1.0);

                MyBuildTabControl myBuild = Assert.IsType<MyBuildTabControl>(FindVisualChild<MyBuildTabControl>(view));
                var undoBanner = Assert.IsType<Border>(myBuild.FindName("UndoBanner"));
                Assert.True(IsEffectivelyVisible(undoBanner));
                var undoText = Assert.IsType<TextBlock>(myBuild.FindName("UndoBannerText"));
                Assert.Equal(
                    "Removed Arcane Tempo from Spark (Lightning Warp unchanged)",
                    undoText.Text);
                int editRev = harness.Vm.MyBuild.UndoRev!.Value;
                Assert.Equal(service.State.Rev, editRev);

                Button undo = RequireVisibleButton(view, "Undo");
                undo.Command!.Execute(undo.CommandParameter);
                VisualFixture.RenderPng(view, 1280, 800);

                Assert.Equal(editRev, service.UndoCalls[^1].Rev);
                Assert.Equal(MemoryOrigin.Ui, service.UndoCalls[^1].Origin);
                Assert.Equal(
                    ["Arcane Tempo", "Controlled Destruction"],
                    service.State.Skills.Single(skill => skill.Name == "Spark").Supports.ToArray());
                Assert.False(IsEffectivelyVisible(myBuild.FindName("UndoBanner") as FrameworkElement));
                List<string> texts = CollectVisibleText(view);
                Assert.DoesNotContain(
                    texts,
                    text => text == "Removed Arcane Tempo from Spark (Lightning Warp unchanged)");
                Assert.DoesNotContain('\u2014', string.Join("\n", texts));
            }
            finally
            {
                CloseHostedView(window, view);
            }
        });
    }

    [Fact]
    public void Conflict_choice_buttons_render_and_use_pob2_updates_my_build()
    {
        RunWithBindingTrace(() =>
        {
            MemoryView memory = MyBuildViewModelTests.SparkAndWarpMemory(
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
            var pob2Service = new TestPob2BuildService
            {
                Snapshot = MyBuildViewModelTests.SparkSnapshot(),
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
            var snapshot = TestData.Snapshot(memory: memory, gearSlots: TestData.GearSlots()) with
            {
                ClientLog = new ClientLogState { Level = 90 },
            };
            using var harness = new CharacterHarness(snapshot, memory: service, pob2Build: pob2Vm);
            pob2Vm.ImportXmlCommand.ExecuteAsync().GetAwaiter().GetResult();
            var view = new CharacterView { DataContext = harness.Vm };
            Window? window = null;
            try
            {
                window = ShowHostedView(view, 1280, 800);
                Assert.True(harness.Vm.SelectTab("mybuild"));
                VisualFixture.RenderPng(view, 1280, 800);
                Assert.True(harness.Vm.MyBuild.HasPob2Conflicts);
                List<string> texts = CollectVisibleText(view);
                Assert.Contains(
                    "PoB2 snapshot has different supports for Spark; your Confirmed setup was kept.",
                    texts);
                Assert.True(IsEffectivelyVisible(RequireVisibleButton(view, "Keep my edit")));
                Button usePob2 = RequireVisibleButton(view, "Use PoB2");
                usePob2.Command!.Execute(usePob2.CommandParameter);
                VisualFixture.RenderPng(view, 1280, 800);

                Assert.False(harness.Vm.MyBuild.HasPob2Conflicts);
                Assert.Single(service.Applied);
                Assert.Equal("skills.upsert", service.Applied[^1].Request.Ops[0]["op"]!.GetValue<string>());
                Assert.Contains(
                    service.State.Skills.Single(skill => skill.Name == "Spark").Supports,
                    support => support == "Pierce");
                Assert.DoesNotContain(
                    CollectVisibleText(view),
                    text => text.Contains("Keep my edit", StringComparison.Ordinal));
                Assert.Contains("Applied PoB2 values for Spark.", CollectVisibleText(view));

                pob2Vm.ApplyConflicts([conflict]);
                VisualFixture.RenderPng(view, 1280, 800);
                Button keepMine = RequireVisibleButton(view, "Keep my edit");
                keepMine.Command!.Execute(keepMine.CommandParameter);
                VisualFixture.RenderPng(view, 1280, 800);
                Assert.False(harness.Vm.MyBuild.HasPob2Conflicts);
                Assert.Equal(2, service.Applied.Count);
                Assert.Equal("skills.upsert", service.Applied[^1].Request.Ops[0]["op"]!.GetValue<string>());
                Assert.Contains("Kept your edit for Spark.", CollectVisibleText(view));
            }
            finally
            {
                CloseHostedView(window, view);
            }
        });
    }

    [Fact]
    public void CharacterView_my_build_and_guide_render_in_both_themes_at_wide_and_narrow_with_responsive_stacking()
    {
        RunWithBindingTrace(() =>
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
                    Notables = [new PassiveNodeView { Name = "Pure Power" }],
                    Ascendancy = [new PassiveNodeView { Name = "Constant Gale" }],
                },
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
            GuidesViewModel guidesVm = MyBuildViewModelTests.CreateLoadedGuides(
                MyBuildViewModelTests.ComparisonGuideMarkdown);
            var pob2Service = new TestPob2BuildService
            {
                SummaryOverride = new Pob2BuildSummary
                {
                    ProfileKey = "poe2",
                    SourceKind = "xml_file",
                    SourceLabel = "spark.xml",
                    SyncedAtUtc = new DateTimeOffset(2026, 12, 16, 14, 12, 0, TimeSpan.Zero),
                    Level = 70,
                    ClassName = "Sorceress",
                    AscendClassName = "Stormweaver",
                },
            };
            var pob2Vm = new Pob2BuildViewModel(
                pob2Service,
                "poe2",
                clock: new SystemClock(),
                memory: service);
            UiSnapshot snapshot = TestData.Snapshot(memory: memory, gearSlots: TestData.GearSlots()) with
            {
                ClientLog = new ClientLogState { Level = 85 },
            };
            using var harness = new CharacterHarness(
                snapshot,
                memory: service,
                pob2Build: pob2Vm,
                guidesViewModel: guidesVm);
            var view = new CharacterView { DataContext = harness.Vm };
            Window? window = null;
            string previousTheme = ThemePaletteService.CurrentThemeKey;
            int appliedBefore = service.Applied.Count;
            try
            {
                window = ShowHostedView(view, 1280, 800);
                foreach (string theme in new[]
                         {
                             ThemeCatalog.CarbonCobalt,
                             ThemeCatalog.ObsidianAzure,
                         })
                {
                    ThemePaletteService.ApplyTheme(theme);
                    IReadOnlyDictionary<string, Color> palette = ThemePaletteService.GetPaletteColors(theme);
                    foreach ((int width, int height, bool expectStacked) in new[]
                             {
                                 (1280, 800, false),
                                 (960, 800, false),
                                 (870, 800, true),
                                 (760, 800, true),
                                 (680, 800, true),
                             })
                    {
                        window.Width = width;
                        window.Height = height;
                        window.UpdateLayout();
                        Assert.True(harness.Vm.SelectTab("mybuild"));
                        byte[] myBuildPng = VisualFixture.RenderPng(view, width, height);
                        Assert.True(myBuildPng.Length > 8);
                        // RenderPng arranges the view offscreen at the requested logical
                        // width, so wide layouts are genuinely verified even when the CI
                        // desktop clamps the hosting Window below 1280px.
                        Assert.InRange(view.ActualWidth, width - 1.0, width + 1.0);
                        AssertNoOverflowOrClip(view, width, $"MyBuild {theme}@{width}");
                        MyBuildTabControl myBuild = Assert.IsType<MyBuildTabControl>(FindVisualChild<MyBuildTabControl>(view));
                        Assert.Equal(expectStacked, myBuild.IsStackedLayout);
                        var ascendancyCard = Assert.IsType<Border>(myBuild.FindName("AscendancyCard"));
                        var passivesCard = Assert.IsType<Border>(myBuild.FindName("KeyPassivesCard"));
                        Assert.True(IsEffectivelyVisible(ascendancyCard));
                        Assert.True(IsEffectivelyVisible(passivesCard));
                        Assert.True(ascendancyCard.ActualHeight > 0);
                        Assert.True(passivesCard.ActualHeight > 0);
                        Rect ascendancyBounds = GetBounds(ascendancyCard, view);
                        Rect passivesBounds = GetBounds(passivesCard, view);
                        if (expectStacked)
                        {
                            Assert.True(
                                passivesBounds.Top >= ascendancyBounds.Bottom - 1.0,
                                $"Ascendancy/Key Passives did not stack at {width}: {ascendancyBounds} vs {passivesBounds}");
                        }
                        else
                        {
                            Assert.InRange(Math.Abs(passivesBounds.Top - ascendancyBounds.Top), 0, 1.0);
                            Assert.True(passivesBounds.Left >= ascendancyBounds.Right - 1.0);
                        }

                        var ascendancyBorder = Assert.IsAssignableFrom<SolidColorBrush>(ascendancyCard.BorderBrush);
                        Assert.Equal(palette["AscendancyTint"], ascendancyBorder.Color);
                        var canvas = Assert.IsAssignableFrom<SolidColorBrush>(view.Background);
                        Assert.Equal(palette["BgCanvas"], canvas.Color);

                        List<string> texts = CollectVisibleText(view);
                        string joined = string.Join("\n", texts);
                        Assert.Contains("PoB2 sync", texts);
                        Assert.Contains("From PoB2 \u00b7 Full passive tree unconfirmed", texts);
                        Assert.Contains("Stale - PoB2 Lv 70 vs Live Lv 85 \u00b7 Refresh when convenient.", texts);
                        Assert.Contains("Skills & supports", texts);
                        Assert.Contains("Spark", texts);
                        Assert.Contains("Controlled Destruction", texts);
                        Assert.Contains("Intentional deviation: Dropped Arcane Tempo on Spark", texts);
                        Assert.Contains("Player stated", texts);
                        Assert.Contains("Ascendancy", texts);
                        Assert.Contains("Stormweaver", joined);
                        Assert.Contains("Key passives", texts);
                        Assert.Contains("Mind Over Matter", texts);
                        Assert.Contains("Pure Power", texts);
                        Assert.Contains("Personal build notes & deviations", texts);
                        Assert.DoesNotContain('\u2014', joined);
                        Assert.DoesNotContain(".md", joined, StringComparison.OrdinalIgnoreCase);

                        Assert.True(harness.Vm.SelectTab("guides"));
                        byte[] guidePng = VisualFixture.RenderPng(view, width, height);
                        Assert.True(guidePng.Length > 8);
                        AssertNoOverflowOrClip(view, width, $"Guides {theme}@{width}");
                        var embeddedGuides = Assert.IsType<GuidesView>(view.FindName("EmbeddedGuidesView"));
                        var comparisonCard = Assert.IsType<Border>(embeddedGuides.FindName("BuildComparisonCard"));
                        Assert.True(IsEffectivelyVisible(comparisonCard));
                        Assert.Empty(FindVisualChildren<Button>(comparisonCard));
                        List<string> guideTexts = CollectVisibleText(view);
                        string guideJoined = string.Join("\n", guideTexts);
                        Assert.Contains("Build guide comparison", guideTexts);
                        Assert.Contains("Read-only", guideTexts);
                        Assert.Contains("Intentional deviation: Dropped Arcane Tempo on Spark", guideTexts);
                        Assert.Contains("Pure Power", guideTexts);
                        Assert.DoesNotContain('\u2014', guideJoined);
                        Assert.DoesNotContain(".md", guideJoined, StringComparison.OrdinalIgnoreCase);
                    }
                }

                Assert.Equal(appliedBefore, service.Applied.Count);
                Assert.Empty(service.SkillSupportMutationCalls);
            }
            finally
            {
                ThemePaletteService.ApplyTheme(previousTheme);
                CloseHostedView(window, view);
            }
        });
    }

    [Fact]
    public void MyBuild_deviation_full_skill_name_wraps_beside_remove_with_a_single_provenance_badge()
    {
        RunWithBindingTrace(() =>
        {
            const string longSkill = "Essence Drain of the Endless Hunger";
            SkillView drain = TestData.Skill(longSkill, supports: ["Controlled Destruction"], source: "pob2")
                with
                {
                    Confidence = FactConfidence.Confirmed,
                    DeviationReason = "Dropped Arcane Tempo on Spark",
                    IntentOrigin = IntentOrigin.ExplicitPlayer,
                };
            SkillView warp = TestData.Skill("Lightning Warp", supports: ["Faster Casting"], source: "pob2");
            MemoryView memory = TestData.Poe2Memory() with
            {
                Skills = [drain, warp],
                Deviations =
                [
                    new BuildDeviationView
                    {
                        Target = longSkill,
                        TargetKind = "skill",
                        Reason = "Dropped Arcane Tempo on Spark",
                        IntentOrigin = IntentOrigin.ExplicitPlayer,
                        Confidence = FactConfidence.Confirmed,
                    },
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
            var service = new StatefulBuildMemoryService(memory);
            using var harness = new CharacterHarness(
                TestData.Snapshot(memory: memory, gearSlots: TestData.GearSlots()),
                memory: service);
            var view = new CharacterView { DataContext = harness.Vm };
            string previousTheme = ThemePaletteService.CurrentThemeKey;
            string? exportDir = Environment.GetEnvironmentVariable("BACKSEAT_EXPORT_BACK60_PNGS");
            try
            {
                Assert.True(harness.Vm.SelectTab("mybuild"));
                foreach (string theme in new[]
                         {
                             ThemeCatalog.CarbonCobalt,
                             ThemeCatalog.ObsidianAzure,
                         })
                {
                    ThemePaletteService.ApplyTheme(theme);
                    foreach ((int width, int height) in new[]
                             {
                                 (560, 560),
                                 (560, 800),
                                 (1280, 800),
                             })
                    {
                        // Layout once, then scroll the personal card into view so the
                        // rendered verification captures the deviation beside Remove.
                        VisualFixture.RenderPng(view, width, height);
                        MyBuildTabControl myBuild = Assert.IsType<MyBuildTabControl>(
                            FindVisualChild<MyBuildTabControl>(view));
                        var scroll = Assert.IsType<ScrollViewer>(myBuild.Content);
                        var personalCard = Assert.IsType<Border>(myBuild.FindName("PersonalCard"));
                        double personalTop = personalCard
                            .TransformToAncestor(scroll)
                            .Transform(new Point(0, 0)).Y + scroll.VerticalOffset;
                        scroll.ScrollToVerticalOffset(Math.Max(0, personalTop - 8));
                        scroll.UpdateLayout();

                        byte[] png = VisualFixture.RenderPng(view, width, height);
                        Assert.True(png.Length > 200);
                        if (!string.IsNullOrWhiteSpace(exportDir))
                        {
                            Directory.CreateDirectory(exportDir);
                            File.WriteAllBytes(
                                Path.Combine(exportDir, $"mybuild-deviation-{theme}-{width}x{height}.png"),
                                png);
                        }

                        AssertNoOverflowOrClip(view, width, $"MyBuild deviation {theme}@{width}x{height}");
                        var deviationList = Assert.IsType<ItemsControl>(myBuild.FindName("DeviationList"));
                        Assert.True(IsEffectivelyVisible(deviationList));

                        TextBlock target = FindVisualChildren<TextBlock>(deviationList)
                            .Single(block => IsEffectivelyVisible(block)
                                && string.Equals(block.Text, longSkill, StringComparison.Ordinal));
                        Assert.Equal(TextWrapping.Wrap, target.TextWrapping);
                        Assert.Equal(TextTrimming.None, target.TextTrimming);
                        Assert.True(target.ActualWidth > 0 && target.ActualHeight > 0);

                        Button remove = FindVisualChildren<Button>(deviationList)
                            .Single(button => IsEffectivelyVisible(button)
                                && string.Equals(
                                    AutomationProperties.GetName(button),
                                    $"Remove deviation for {longSkill}",
                                    StringComparison.Ordinal));
                        Rect targetBounds = GetBounds(target, view);
                        Rect removeBounds = GetBounds(remove, view);
                        Assert.True(
                            targetBounds.Right <= removeBounds.Left + 0.5,
                            $"{theme}@{width}x{height}: target right {targetBounds.Right:F1} overlaps Remove at {removeBounds.Left:F1}.");
                        Assert.True(targetBounds.Left >= -0.5);
                        Assert.True(removeBounds.Right <= width + 0.5);
                        Assert.True(targetBounds.Top >= 0 && targetBounds.Bottom <= height + 0.5);

                        List<string> texts = CollectVisibleText(view);
                        Assert.Equal(1, texts.Count(text => string.Equals(text, "Player stated", StringComparison.Ordinal)));
                        Assert.Contains("Inferred", texts);
                        Assert.DoesNotContain(
                            texts,
                            text => text.Contains("Player stated \u00b7", StringComparison.Ordinal));
                        Assert.DoesNotContain('\u2014', string.Join("\n", texts));
                    }
                }
            }
            finally
            {
                ThemePaletteService.ApplyTheme(previousTheme);
            }
        });
    }

    private static Window ShowHostedView(FrameworkElement view, int width, int height)
    {
        var window = new Window
        {
            Content = view,
            Width = width,
            Height = height,
            WindowStyle = WindowStyle.None,
            ResizeMode = ResizeMode.NoResize,
            ShowInTaskbar = false,
            Background = Brushes.Transparent,
        };
        TestWindowPlacement.PositionOnSecondaryMonitor(window);
        window.Show();
        window.UpdateLayout();
        return window;
    }

    private static void CloseHostedView(Window? window, FrameworkElement view)
    {
        view.DataContext = null;
        if (window is not null)
        {
            window.Content = null;
            window.Close();
        }
    }

    private static Button RequireVisibleButton(DependencyObject root, string automationName)
    {
        Button? match = FindVisualChildren<Button>(root)
            .FirstOrDefault(button =>
                string.Equals(AutomationProperties.GetName(button), automationName, StringComparison.Ordinal)
                && IsEffectivelyVisible(button));
        Assert.NotNull(match);
        return match!;
    }

    private static void AssertNoOverflowOrClip(FrameworkElement root, double width, string label)
    {
        Assert.InRange(root.ActualWidth, width - 1.0, width + 1.0);
        foreach (ScrollViewer scroll in FindVisualChildren<ScrollViewer>(root))
        {
            if (!IsEffectivelyVisible(scroll))
            {
                continue;
            }

            Assert.NotEqual(Visibility.Visible, scroll.ComputedHorizontalScrollBarVisibility);
            Assert.True(
                scroll.ExtentWidth <= scroll.ViewportWidth + 1.0,
                $"{label}: ScrollViewer extent {scroll.ExtentWidth:F1} exceeds viewport {scroll.ViewportWidth:F1}.");
        }

        foreach (FrameworkElement element in FindVisualChildren<FrameworkElement>(root))
        {
            if (element is ScrollViewer || !IsEffectivelyVisible(element))
            {
                continue;
            }

            if (element.ActualWidth > width + 1.0)
            {
                string text = element is TextBlock block ? block.Text : element is TextBox box ? box.Text : "";
                Assert.Fail(
                    $"{label}: {element.GetType().Name}#{element.Name} exceeded width {width}: {element.ActualWidth:F1} text={text}");
            }
        }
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

    private static Rect GetBounds(FrameworkElement element, Visual root)
    {
        return element.TransformToAncestor(root)
            .TransformBounds(new Rect(0, 0, element.ActualWidth, element.ActualHeight));
    }

    private static bool IsEffectivelyVisible(DependencyObject? element)
    {
        if (element is null)
        {
            return false;
        }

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
