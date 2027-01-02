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
using Backseat.Core.Contracts;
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
            var vm = new CompanionViewModel(
                new ImmediateUiDispatcher(),
                providerDetector: detector);
            vm.ApplySnapshot(LiveTestData.Ready() with
            {
                ClientLog = new ClientLogState { Connected = false },
            });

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
            var vm = new CompanionViewModel(
                new ImmediateUiDispatcher(),
                providerDetector: detector,
                onNavigateCharacterHandoff: () => handoffCalls++);
            vm.ApplySnapshot(LiveTestData.Ready() with
            {
                ClientLog = new ClientLogState { Connected = false },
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
                ClientLog = new ClientLogState { Connected = false },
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
            var vm = new CompanionViewModel(
                new ImmediateUiDispatcher(),
                onNavigateCharacterGearSlot: slot => gearCalls.Add(slot));
            vm.ApplySnapshot(LiveTestData.Ready());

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
}
