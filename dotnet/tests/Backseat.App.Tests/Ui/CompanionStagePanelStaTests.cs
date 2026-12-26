using System.Diagnostics;
using System.Text;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Media;
using System.Windows.Threading;
using Backseat.App.Controls.Common;
using Backseat.App.Controls.Live;
using Backseat.App.Infrastructure;
using Backseat.App.Tests.Infrastructure;
using Backseat.App.ViewModels;
using Backseat.App.Views;
using Backseat.Core.Contracts;
using Backseat.Core.Guides;
using Backseat.Core.Llm;
using Xunit;

namespace Backseat.App.Tests.Ui;

internal static class CompanionStaUi
{
    public static void RunWithBindingTrace(Action action)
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

    public static void Layout(FrameworkElement element, double width, double height)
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

    public static T FindNamed<T>(FrameworkElement root, string name)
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

    public static Button FindButton(FrameworkElement root, string automationName)
    {
        return FindVisualChildren<Button>(root)
            .FirstOrDefault(button => string.Equals(
                AutomationProperties.GetName(button),
                automationName,
                StringComparison.Ordinal))
            ?? throw new InvalidOperationException($"Button '{automationName}' was not found.");
    }

    public static IEnumerable<T> FindVisualChildren<T>(DependencyObject root)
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

    public static bool IsEffectivelyVisible(DependencyObject element)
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

    public static string InlineText(TextBlock block)
    {
        if (block.Inlines.Count == 0)
        {
            return block.Text;
        }

        var builder = new StringBuilder();
        foreach (Inline inline in block.Inlines)
        {
            builder.Append(inline switch
            {
                Run run => run.Text,
                LineBreak => "\n",
                _ => string.Empty,
            });
        }

        return builder.ToString();
    }

    public static void WaitFor(Task task)
    {
        if (!task.IsCompleted)
        {
            Dispatcher dispatcher = Dispatcher.CurrentDispatcher;
            var frame = new DispatcherFrame();
            task.ContinueWith(
                _ => dispatcher.BeginInvoke(
                    DispatcherPriority.Send,
                    new Action(() => frame.Continue = false)),
                CancellationToken.None,
                TaskContinuationOptions.ExecuteSynchronously,
                TaskScheduler.Default);
            Dispatcher.PushFrame(frame);
        }

        task.GetAwaiter().GetResult();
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

public sealed class CompanionStagePanelStaTests
{
    private const string GuideMarkdown = """
        ## Act 1
        - **Act 1 Spell**: Fireball

        ## Act 2
        - **Spell**: Fireball
        - **Gear**: Cap
        """;

    private static CompanionViewModel CreateViewModel(
        IBuildStageMatcher matcher,
        ClientLogState clientLog,
        ICliProviderDetector? providerDetector = null,
        Action? onNavigateCharacterHandoff = null)
    {
        var profiles = new FakeProfileDocumentService
        {
            OnGet = _ => Task.FromResult(new ProfileDocument
            {
                Key = "poe2",
                DisplayName = "Path of Exile 2",
                PromptFile = "C:/repo/profiles/poe2.md",
                Content = GuideMarkdown,
            }),
        };
        var vm = new CompanionViewModel(
            new ImmediateUiDispatcher(),
            profiles,
            stageMatcher: matcher,
            providerDetector: providerDetector,
            onNavigateCharacterHandoff: onNavigateCharacterHandoff);
        vm.ApplySnapshot(LiveTestData.Ready() with { ClientLog = clientLog });
        CompanionStaUi.WaitFor(vm.BuildNotesLoadTask);
        return vm;
    }

    [Fact]
    public void Matched_stage_renders_accent_pill_highlights_and_next_line_without_fallback()
    {
        CompanionStaUi.RunWithBindingTrace(() =>
        {
            var matcher = new StaticStageMatcher
            {
                Result = new ActiveBuildStageInfo
                {
                    StageId = "act2",
                    StageTitle = "Act 2",
                    Bucket = "act2",
                    MatchReason = "Act 2 · Area 21",
                    Highlights = ["Essence Drain (lvl 6+): Swift Affliction, Chain", "Gear: Cap"],
                    NextMilestone = "Act 3",
                },
            };
            CompanionViewModel vm = CreateViewModel(matcher, new ClientLogState
            {
                Connected = true,
                Zone = "Traitor's Passage",
                AreaLevel = 21,
            });
            vm.NavigateTo(CompanionSubView.BuildGuide);
            var panel = new CompanionPanelControl { DataContext = vm };
            CompanionStaUi.Layout(panel, 320, 800);

            List<TextBlock> allBlocks = CompanionStaUi.FindVisualChildren<TextBlock>(panel).ToList();
            string[] visibleTexts = allBlocks
                .Where(CompanionStaUi.IsEffectivelyVisible)
                .Select(block => block.Text)
                .ToArray();

            Assert.Contains("Build Guide", visibleTexts);
            Assert.Contains("Current · Act 2", visibleTexts);
            Assert.Contains("Act 2 · Area 21", visibleTexts);
            Assert.Contains("Essence Drain (lvl 6+): Swift Affliction, Chain", visibleTexts);
            Assert.Contains("Gear: Cap", visibleTexts);
            Assert.Contains("Up next: Act 3", visibleTexts);
            Assert.DoesNotContain("Act 1", visibleTexts);
            Assert.DoesNotContain("Act 1 Spell: Fireball", visibleTexts);
            Assert.DoesNotContain(visibleTexts, text => text.Contains('\u2014'));

            Button openGuide = CompanionStaUi.FindButton(panel, "Open full guide");
            Assert.Equal("Open full guide", openGuide.Content);
            Assert.True(CompanionStaUi.IsEffectivelyVisible(openGuide));

            Application app = Application.Current
                ?? throw new InvalidOperationException("Application not initialised.");
            TextBlock badge = allBlocks.First(block => block.Text == "Current · Act 2");
            Assert.Same(app.FindResource("AccentInkBrush"), badge.Foreground);
            Assert.Equal((double)app.FindResource("FsXs"), badge.FontSize);
            Assert.Equal(FontWeights.SemiBold, badge.FontWeight);

            Border? pill = null;
            DependencyObject? parent = VisualTreeHelper.GetParent(badge);
            while (parent is not null)
            {
                if (parent is Border border)
                {
                    pill = border;
                    break;
                }

                parent = VisualTreeHelper.GetParent(parent);
            }

            Assert.NotNull(pill);
            Assert.Same(app.FindResource("AccentTintBrush"), pill!.Background);
            Assert.Equal((CornerRadius)app.FindResource("RXl"), pill.CornerRadius);
            Assert.Equal((Thickness)app.FindResource("PadPill"), pill.Padding);

            TextBlock next = allBlocks.First(block => block.Text == "Up next: Act 3");
            // MutedTextStyle clones the unfrozen theme-bound brush while keeping its live Color binding.
            Assert.Equal(
                Assert.IsType<SolidColorBrush>(app.FindResource("TextMutedBrush")).Color,
                Assert.IsType<SolidColorBrush>(next.Foreground).Color);
            Assert.Equal((double)app.FindResource("FsXs"), next.FontSize);

            int firstHighlight = visibleTexts.ToList().IndexOf("Essence Drain (lvl 6+): Swift Affliction, Chain");
            int secondHighlight = visibleTexts.ToList().IndexOf("Gear: Cap");
            Assert.True(firstHighlight >= 0 && secondHighlight > firstHighlight);
            Assert.False(vm.ShowFallbackHighlights);
        });
    }

    [Fact]
    public void Stage_match_reason_wraps_and_keeps_full_tooltip_in_narrow_panel()
    {
        CompanionStaUi.RunWithBindingTrace(() =>
        {
            const string matchReason = "Endgame \u00b7 Area 70";
            var matcher = new StaticStageMatcher
            {
                Result = new ActiveBuildStageInfo
                {
                    StageId = "endgame",
                    StageTitle = "Endgame",
                    Bucket = "endgame",
                    MatchReason = matchReason,
                    Highlights = ["Gear: Cap"],
                    NextMilestone = "Tier 16",
                },
            };
            CompanionViewModel vm = CreateViewModel(matcher, new ClientLogState
            {
                Connected = true,
                Zone = "The Savant's Stand",
                AreaLevel = 70,
            });
            vm.NavigateTo(CompanionSubView.BuildGuide);
            var panel = new CompanionPanelControl { DataContext = vm };
            CompanionStaUi.Layout(panel, 320, 800);

            TextBlock reason = CompanionStaUi.FindVisualChildren<TextBlock>(panel)
                .First(block => block.Text == matchReason);
            Assert.Equal(TextWrapping.Wrap, reason.TextWrapping);
            Assert.Equal(TextTrimming.None, reason.TextTrimming);
            Assert.Equal(matchReason, reason.ToolTip);
            Assert.Equal(Visibility.Visible, reason.Visibility);

            StackPanel stageLayout = Assert.IsType<StackPanel>(VisualTreeHelper.GetParent(reason));
            Assert.True(stageLayout.ActualHeight > reason.ActualHeight);

            Rect bounds = reason.TransformToAncestor(panel).TransformBounds(
                new Rect(0, 0, reason.ActualWidth, reason.ActualHeight));
            Assert.True(
                bounds.Right <= panel.ActualWidth + 1.0,
                $"Stage match reason right {bounds.Right} exceeded panel width {panel.ActualWidth}.");
            Assert.True(reason.ActualHeight > 0);
        });
    }

    [Fact]
    public void Provider_combo_hides_when_one_provider_installed_while_model_stays_visible()
    {
        CompanionStaUi.RunWithBindingTrace(() =>
        {
            var detector = new FakeProviderDetector();
            detector.Map[LlmProviderCatalog.Agy] = new ProviderAvailability(
                LlmProviderCatalog.Agy,
                "Antigravity (agy)",
                true,
                "agy.exe",
                "Installed");
            var matcher = new StaticStageMatcher { Result = null };
            CompanionViewModel vm = CreateViewModel(
                matcher,
                new ClientLogState { Connected = false },
                providerDetector: detector);

            vm.NavigateTo(CompanionSubView.Session);
            var panel = new CompanionPanelControl { DataContext = vm };
            CompanionStaUi.Layout(panel, 320, 800);

            Assert.False(vm.ShowProviderSwitcher);
            ComboBox providerCombo = CompanionStaUi.FindVisualChildren<ComboBox>(panel)
                .Single(box => AutomationProperties.GetName(box) == "Switch provider");
            Assert.False(CompanionStaUi.IsEffectivelyVisible(providerCombo));
            ComboBox modelCombo = CompanionStaUi.FindVisualChildren<ComboBox>(panel)
                .Single(box => AutomationProperties.GetName(box) == "Switch model");
            Assert.True(CompanionStaUi.IsEffectivelyVisible(modelCombo));
            Assert.DoesNotContain(
                CompanionStaUi.FindVisualChildren<TextBlock>(panel)
                    .Where(CompanionStaUi.IsEffectivelyVisible)
                    .Select(block => block.Text),
                text => text == "Provider");
        });
    }

    [Fact]
    public void Companion_panel_omits_profile_path_and_full_handoff_and_shows_stale_link_only_when_stale()
    {
        CompanionStaUi.RunWithBindingTrace(() =>
        {
            var detector = new FakeProviderDetector();
            detector.Map[LlmProviderCatalog.Agy] = new ProviderAvailability(
                LlmProviderCatalog.Agy,
                "Antigravity (agy)",
                true,
                "agy.exe",
                "Installed");
            detector.Map[LlmProviderCatalog.Claude] = new ProviderAvailability(
                LlmProviderCatalog.Claude,
                "Claude Code (claude)",
                true,
                "claude.exe",
                "Installed");
            int handoffCalls = 0;
            var matcher = new StaticStageMatcher { Result = null };
            CompanionViewModel vm = CreateViewModel(
                matcher,
                new ClientLogState { Connected = false },
                providerDetector: detector,
                onNavigateCharacterHandoff: () => handoffCalls++);
            vm.ApplySnapshot(LiveTestData.Ready() with
            {
                Handoff = new HandoffInfo
                {
                    Profile = "poe2",
                    TurnsSummarized = 2,
                    Reason = CompactionReason.Manual,
                    CurrentGoal = ["Upgrade the wand"],
                    Stale = false,
                },
            });
            var panel = new CompanionPanelControl { DataContext = vm };
            CompanionStaUi.Layout(panel, 320, 800);

            string[] visible = CompanionStaUi.FindVisualChildren<TextBlock>(panel)
                .Where(CompanionStaUi.IsEffectivelyVisible)
                .Select(block => block.Text)
                .ToArray();
            Assert.DoesNotContain(visible, text => text.Contains("profiles/", StringComparison.Ordinal));
            Assert.DoesNotContain("Active Handoff", visible);
            Assert.DoesNotContain("Upgrade the wand", visible);

            vm.NavigateTo(CompanionSubView.Handoff);
            CompanionStaUi.Layout(panel, 320, 800);
            Assert.Null(CompanionStaUi.FindVisualChildren<Button>(panel)
                .FirstOrDefault(button => string.Equals(
                    System.Windows.Automation.AutomationProperties.GetName(button),
                    "Open stale handoff in Character",
                    StringComparison.Ordinal)));
            string[] freshHandoffTexts = CompanionStaUi.FindVisualChildren<TextBlock>(panel)
                .Where(CompanionStaUi.IsEffectivelyVisible)
                .Select(block => block.Text)
                .ToArray();
            Assert.DoesNotContain("Stale", freshHandoffTexts);
            Assert.Contains("Upgrade the wand", freshHandoffTexts);

            vm.ApplySnapshot(LiveTestData.Ready() with
            {
                Handoff = new HandoffInfo
                {
                    Profile = "poe2",
                    TurnsSummarized = 2,
                    Reason = CompactionReason.Manual,
                    CurrentGoal = ["Upgrade the wand"],
                    Stale = true,
                },
            });
            CompanionStaUi.Layout(panel, 320, 800);
            string[] staleHandoffTexts = CompanionStaUi.FindVisualChildren<TextBlock>(panel)
                .Where(CompanionStaUi.IsEffectivelyVisible)
                .Select(block => block.Text)
                .ToArray();
            Assert.Contains("Stale", staleHandoffTexts);
            Assert.Contains("Upgrade the wand", staleHandoffTexts);
            Assert.DoesNotContain(staleHandoffTexts, text => text.Contains("View in Character", StringComparison.Ordinal));
            Assert.Equal(0, handoffCalls);
        });
    }

    [Fact]
    public void Companion_panel_empty_gear_shows_single_link_without_keycaps()
    {
        CompanionStaUi.RunWithBindingTrace(() =>
        {
            var gearCalls = new List<string>();
            var profiles = new FakeProfileDocumentService
            {
                OnGet = _ => Task.FromResult(new ProfileDocument
                {
                    Key = "poe2",
                    DisplayName = "Path of Exile 2",
                    PromptFile = "C:/repo/profiles/poe2.md",
                    Content = GuideMarkdown,
                }),
            };
            var vm = new CompanionViewModel(
                new ImmediateUiDispatcher(),
                profiles,
                onNavigateCharacterGearSlot: slot => gearCalls.Add(slot));
            vm.ApplySnapshot(LiveTestData.Ready());
            CompanionStaUi.WaitFor(vm.BuildNotesLoadTask);

            vm.NavigateTo(CompanionSubView.EquippedGear);
            var panel = new CompanionPanelControl { DataContext = vm };
            CompanionStaUi.Layout(panel, 320, 700);

            Assert.Empty(CompanionStaUi.FindVisualChildren<KeycapBadge>(panel));
            Button link = CompanionStaUi.FindVisualChildren<Button>(panel)
                .Single(button => Equals(button.Content, "No gear saved yet"));
            Assert.Equal("No gear saved yet", link.Content);
            Assert.True(CompanionStaUi.IsEffectivelyVisible(link));
            Assert.DoesNotContain(
                CompanionStaUi.FindVisualChildren<TextBlock>(panel)
                    .Where(CompanionStaUi.IsEffectivelyVisible)
                    .Select(block => block.Text),
                text => text.Contains("Ctrl+C", StringComparison.Ordinal)
                    || text.Contains("Ctrl+Shift+G", StringComparison.Ordinal));
            link.Command!.Execute(null);
            Assert.Equal([string.Empty], gearCalls);
        });
    }

    [Fact]
    public void LiveView_with_matched_stage_has_no_overflow_at_1280_and_560()
    {
        CompanionStaUi.RunWithBindingTrace(() =>
        {
            var matcher = new StaticStageMatcher
            {
                Result = new ActiveBuildStageInfo
                {
                    StageId = "act2",
                    StageTitle = "Act 2",
                    Bucket = "act2",
                    MatchReason = "Act 2 · Area 21",
                    Highlights = ["Essence Drain (lvl 6+): Swift Affliction, Chain", "Gear: Cap"],
                    NextMilestone = "Act 3",
                },
            };
            var dispatcher = new ImmediateUiDispatcher();
            using var toasts = new ToastService(dispatcher, timerFactory: (_, _) => new NoopDisposable());
            var profiles = new FakeProfileDocumentService
            {
                OnGet = _ => Task.FromResult(new ProfileDocument
                {
                    Key = "poe2",
                    DisplayName = "Path of Exile 2",
                    PromptFile = "C:/repo/profiles/poe2.md",
                    Content = GuideMarkdown,
                }),
            };
            var vm = new LiveViewModel(
                dispatcher,
                toasts,
                new LiveFakeOrchestrator(),
                null,
                new LiveFakeClipboard(),
                profileDocuments: profiles,
                stageMatcher: matcher);
            vm.ApplySnapshot(LiveTestData.Ready() with
            {
                ClientLog = new ClientLogState { Connected = true, Zone = "Traitor's Passage", AreaLevel = 21 },
            });
            CompanionStaUi.WaitFor(vm.Companion.BuildNotesLoadTask);
            var view = new LiveView { DataContext = vm };

            foreach ((int width, int height, bool companionVisible) in new[]
                     {
                         (1280, 800, true),
                         (560, 800, false),
                     })
            {
                CompanionStaUi.Layout(view, width, height);
                Assert.True(view.ActualWidth <= width + 0.5, $"View overflowed at {width}.");
                Assert.True(view.DesiredSize.Width <= width + 0.5, $"Desired width overflowed at {width}.");
                Assert.Equal(
                    Visibility.Collapsed,
                    CompanionStaUi.FindNamed<ScrollViewer>(view, "StreamScroll")
                        .ComputedHorizontalScrollBarVisibility);
                Border host = CompanionStaUi.FindNamed<Border>(view, "CompanionHost");
                Assert.Equal(companionVisible ? Visibility.Visible : Visibility.Collapsed, host.Visibility);
            }

            vm.Companion.NavigateTo(CompanionSubView.BuildGuide);
            CompanionStaUi.Layout(view, 1280, 800);
            string[] visibleTexts = CompanionStaUi.FindVisualChildren<TextBlock>(view)
                .Where(CompanionStaUi.IsEffectivelyVisible)
                .Select(block => block.Text)
                .ToArray();
            Assert.Contains("Current · Act 2", visibleTexts);
            Assert.Contains("Up next: Act 3", visibleTexts);
            Assert.Contains("Essence Drain (lvl 6+): Swift Affliction, Chain", visibleTexts);
        });
    }

    private sealed class NoopDisposable : IDisposable
    {
        public void Dispose()
        {
        }
    }

    [Fact]
    public void Fallback_without_match_renders_existing_highlights_and_no_stage_badge()
    {
        CompanionStaUi.RunWithBindingTrace(() =>
        {
            var matcher = new StaticStageMatcher { Result = null };
            CompanionViewModel vm = CreateViewModel(matcher, new ClientLogState
            {
                Connected = false,
                Zone = "Clearfell",
                AreaLevel = 4,
            });
            vm.NavigateTo(CompanionSubView.BuildGuide);
            var panel = new CompanionPanelControl { DataContext = vm };
            CompanionStaUi.Layout(panel, 320, 800);

            string[] visibleTexts = CompanionStaUi.FindVisualChildren<TextBlock>(panel)
                .Where(CompanionStaUi.IsEffectivelyVisible)
                .Select(block => block.Text)
                .ToArray();

            Assert.Contains("Build Guide", visibleTexts);
            Assert.Contains("Act 1", visibleTexts);
            Assert.Contains("Act 1 Spell: Fireball", visibleTexts);
            Assert.DoesNotContain(visibleTexts, text => text.StartsWith("Current ·", StringComparison.Ordinal));
            Assert.DoesNotContain(visibleTexts, text => text.StartsWith("Up next:", StringComparison.Ordinal));
            Assert.DoesNotContain(visibleTexts, text => text.Contains('\u2014'));

            Button openGuide = CompanionStaUi.FindButton(panel, "Open full guide");
            Assert.Equal("Open full guide", openGuide.Content);
            Assert.True(vm.ShowFallbackHighlights);
        });
    }

    private sealed class StaticStageMatcher : IBuildStageMatcher
    {
        public ActiveBuildStageInfo? Result { get; set; }

        public ActiveBuildStageInfo? Match(string? markdown, ClientLogState? live)
        {
            return markdown is null || live is not { Connected: true } ? null : Result;
        }
    }
}
