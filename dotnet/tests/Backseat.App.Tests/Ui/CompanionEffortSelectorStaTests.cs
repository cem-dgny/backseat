using System.Diagnostics;
using System.Text;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Threading;
using Backseat.App.Controls.Common;
using Backseat.App.Controls.Live;
using Backseat.App.Infrastructure;
using Backseat.App.Services;
using Backseat.App.Tests.Infrastructure;
using Backseat.App.ViewModels;
using Backseat.Core.Contracts;
using Backseat.Core.Llm;
using Xunit;

namespace Backseat.App.Tests.Ui;

public sealed class CompanionEffortSelectorStaTests
{
    private const string BaseAgyModel = "gemini-pro-orchestrator";

    private static FakeProviderDetector MultiProviderDetector()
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
        return detector;
    }

    [Fact]
    public void CompanionPanel_session_renders_effort_selector_for_supported_models_and_collapses_it_cleanly()
    {
        RunWithBindingTrace(() =>
        {
            ToastService toasts = SettingsHarness.CreateToasts();
            try
            {
                var companion = new CompanionViewModel(
                    new ImmediateUiDispatcher(),
                    toasts: toasts,
                    providerDetector: MultiProviderDetector());
                companion.ApplySnapshot(LiveTestData.Ready() with
                {
                    Engine = LiveTestData.ReadyEngine(BaseAgyModel, "high"),
                });
                companion.NavigateTo(CompanionSubView.Session);
                var panel = new CompanionPanelControl { ViewModel = companion };

                foreach (int width in new[] { 232, 256, 288, 320 })
                {
                    Layout(panel, width, 700);

                    Assert.Equal(width, panel.ActualWidth, 1.0);
                    Assert.True(panel.DesiredSize.Width <= width + 0.5, $"Panel desired width overflowed at {width}.");
                    AssertNoHorizontalOverflow(panel, width);

                    ComboBox modelCombo = FindVisualChildren<ComboBox>(panel)
                        .Single(box => AutomationProperties.GetName(box) == "Switch model");
                    ComboBox effortCombo = FindVisualChildren<ComboBox>(panel)
                        .Single(box => AutomationProperties.GetName(box) == "Switch reasoning effort");
                    TextBlock effortLabel = FindVisualChildren<TextBlock>(panel)
                        .Single(block => block.Text == "Reasoning effort");

                    Assert.True(IsEffectivelyVisible(effortCombo, panel));
                    Assert.True(IsEffectivelyVisible(effortLabel, panel));
                    Assert.Same(modelCombo.Style, effortCombo.Style);
                    Assert.Equal(modelCombo.MinWidth, effortCombo.MinWidth);
                    Assert.Equal(modelCombo.HorizontalAlignment, effortCombo.HorizontalAlignment);
                    Assert.Equal("Value", effortCombo.SelectedValuePath);
                    Assert.Equal("Label", effortCombo.DisplayMemberPath);
                    Assert.Equal(7, effortCombo.Items.Count);
                    Assert.Equal("high", effortCombo.SelectedValue);
                    Assert.Equal(companion.EffortSwitcherTooltip, effortCombo.ToolTip?.ToString());
                    TextBlock selectedText = FindVisualChildren<TextBlock>(effortCombo)
                        .First(block => block.Text == "High");
                    Assert.Equal(Visibility.Visible, selectedText.Visibility);

                    Grid modelGrid = Assert.IsType<Grid>(VisualTreeHelper.GetParent(modelCombo));
                    TextBlock modelLabel = FindVisualChildren<TextBlock>(modelGrid)
                        .First(block => block.Text == "Model");
                    Assert.Same(modelLabel.Style, effortLabel.Style);
                    Assert.Equal(modelLabel.Margin, effortLabel.Margin);

                    Rect modelBounds = Bounds(modelCombo, panel);
                    Rect effortBounds = Bounds(effortCombo, panel);
                    Rect effortLabelBounds = Bounds(effortLabel, panel);
                    Assert.True(
                        effortLabelBounds.Top >= modelBounds.Bottom + 11.0,
                        $"Effort label overlapped or crowded the Model dropdown at {width}.");
                    Assert.True(
                        effortLabelBounds.Bottom <= effortBounds.Top + 0.5,
                        $"Effort label overlapped the effort dropdown at {width}.");
                    Assert.True(effortBounds.Right <= width - 16 + 1.0, $"Effort combo overflowed at {width}.");

                    GroupedSectionControl modelSection = FindVisualChildren<GroupedSectionControl>(panel)
                        .Single(section => section.Title == "Model");
                    Border card = FindNamed<Border>(modelSection, "CardBorder");
                    Rect cardBounds = Bounds(card, panel);
                    Assert.InRange(cardBounds.Bottom - effortBounds.Bottom, 10.5, 13.5);
                }

                companion.ApplySnapshot(LiveTestData.Ready() with
                {
                    Engine = LiveTestData.ReadyEngine("gemini-4-neon-high", ""),
                });
                foreach (int width in new[] { 232, 256, 288, 320 })
                {
                    Layout(panel, width, 700);
                    AssertNoHorizontalOverflow(panel, width);
                    ComboBox effortCombo = FindVisualChildren<ComboBox>(panel)
                        .Single(box => AutomationProperties.GetName(box) == "Switch reasoning effort");
                    Assert.False(IsEffectivelyVisible(effortCombo, panel));
                    Assert.DoesNotContain(
                        "Reasoning effort",
                        VisibleTexts(panel));
                    Assert.Equal(
                        Visibility.Collapsed,
                        Assert.IsType<Grid>(VisualTreeHelper.GetParent(effortCombo)).Visibility);

                    ComboBox modelCombo = FindVisualChildren<ComboBox>(panel)
                        .Single(box => AutomationProperties.GetName(box) == "Switch model");
                    GroupedSectionControl modelSection = FindVisualChildren<GroupedSectionControl>(panel)
                        .Single(section => section.Title == "Model");
                    Border card = FindNamed<Border>(modelSection, "CardBorder");
                    Assert.InRange(Bounds(card, panel).Bottom - Bounds(modelCombo, panel).Bottom, 10.5, 13.5);
                }

                companion.ApplySnapshot(LiveTestData.Ready() with
                {
                    Engine = LiveTestData.ReadyEngine("llama3.2:latest", "") with
                    {
                        LlmProvider = LlmProviderCatalog.Local,
                    },
                });
                Layout(panel, 288, 700);
                AssertNoHorizontalOverflow(panel, 288);
                Assert.DoesNotContain("Reasoning effort", VisibleTexts(panel));
                TextBlock localHint = FindVisualChildren<TextBlock>(panel)
                    .Single(block => block.Text.Contains("No local model", StringComparison.Ordinal));
                ComboBox localModelCombo = FindVisualChildren<ComboBox>(panel)
                    .Single(box => AutomationProperties.GetName(box) == "Switch model");
                Assert.True(IsEffectivelyVisible(localHint, panel));
                Assert.True(
                    Bounds(localHint, panel).Top >= Bounds(localModelCombo, panel).Bottom + 11.0,
                    "Local model hint overlapped the Model dropdown after Effort collapsed.");

                companion.ApplySnapshot(LiveTestData.Ready() with
                {
                    Engine = LiveTestData.ReadyEngine("sonnet", "medium") with
                    {
                        LlmProvider = LlmProviderCatalog.Claude,
                    },
                });
                Layout(panel, 288, 700);
                AssertNoHorizontalOverflow(panel, 288);
                ComboBox restoredCombo = FindVisualChildren<ComboBox>(panel)
                    .Single(box => AutomationProperties.GetName(box) == "Switch reasoning effort");
                Assert.True(IsEffectivelyVisible(restoredCombo, panel));
                Assert.Equal("medium", restoredCombo.SelectedValue);
                Assert.Contains(
                    FindVisualChildren<TextBlock>(restoredCombo),
                    block => block.Text == "Medium" && block.Visibility == Visibility.Visible);
            }
            finally
            {
                toasts.Dispose();
            }
        });
    }

    [Fact]
    public void CompanionPanel_effort_combo_selection_patches_config_and_rolls_back_visually_on_failure()
    {
        RunWithBindingTrace(() =>
        {
            ConfigView initial = SettingsHarness.CreateConfig(view =>
            {
                view.Llm.Provider = LlmProviderCatalog.Agy;
                view.Llm.Model = BaseAgyModel;
                view.Llm.Effort = "";
            });
            var config = new FakeConfigService(initial);
            ToastService toasts = SettingsHarness.CreateToasts();
            try
            {
                var companion = new CompanionViewModel(
                    new WpfUiDispatcher(),
                    config: config,
                    toasts: toasts,
                    providerDetector: MultiProviderDetector());
                companion.ApplySnapshot(LiveTestData.Ready() with
                {
                    Engine = LiveTestData.ReadyEngine(BaseAgyModel, ""),
                });
                companion.NavigateTo(CompanionSubView.Session);
                var panel = new CompanionPanelControl { ViewModel = companion };
                Layout(panel, 288, 700);

                ComboBox effortCombo = FindVisualChildren<ComboBox>(panel)
                    .Single(box => AutomationProperties.GetName(box) == "Switch reasoning effort");
                Assert.Equal("", effortCombo.SelectedValue);

                int highIndex = companion.EffortOptions
                    .Select(option => option.Value)
                    .ToList()
                    .IndexOf("high");
                Assert.True(highIndex >= 0);
                effortCombo.SelectedIndex = highIndex;
                FlushDispatcher();
                WaitForCompletion(companion.EffortSwitchCompletion);
                panel.UpdateLayout();

                Assert.Single(config.Patches);
                LlmConfigPatch sent = Assert.IsType<LlmConfigPatch>(config.Patches[0].Llm);
                Assert.Equal("high", sent.Effort);
                Assert.Null(sent.Provider);
                Assert.Null(sent.Model);
                Assert.Equal("high", companion.ActiveEffort);
                Assert.Equal("high", companion.SelectedEffort);
                Assert.Equal("high", effortCombo.SelectedValue);
                Assert.Contains(
                    FindVisualChildren<TextBlock>(effortCombo),
                    block => block.Text == "High" && block.Visibility == Visibility.Visible);
                Assert.Empty(toasts.Toasts);

                config.PatchHandler = _ =>
                    Task.FromException<ConfigPatchResult>(new InvalidOperationException("effort rejected"));
                int lowIndex = companion.EffortOptions
                    .Select(option => option.Value)
                    .ToList()
                    .IndexOf("low");
                Assert.True(lowIndex >= 0);
                effortCombo.SelectedIndex = lowIndex;
                FlushDispatcher();
                WaitForCompletion(companion.EffortSwitchCompletion);
                panel.UpdateLayout();

                Assert.Equal(2, config.Patches.Count);
                Assert.Equal("high", companion.ActiveEffort);
                Assert.Equal("high", companion.SelectedEffort);
                Assert.Equal("high", effortCombo.SelectedValue);
                Assert.Contains(
                    toasts.Toasts,
                    toast => toast.Message == "Could not change effort: effort rejected"
                        && toast.Kind == ToastKind.Error);
            }
            finally
            {
                toasts.Dispose();
            }
        });
    }

    private static void WaitForCompletion(Task task)
    {
        DateTime deadline = DateTime.UtcNow.AddSeconds(2);
        while (!task.IsCompleted && DateTime.UtcNow < deadline)
        {
            FlushDispatcher();
            Thread.Sleep(5);
        }

        Assert.True(task.IsCompleted, "Timed out waiting for effort switch completion.");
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

    private static Rect Bounds(FrameworkElement element, FrameworkElement root)
        => element.TransformToAncestor(root).TransformBounds(new Rect(0, 0, element.ActualWidth, element.ActualHeight));

    private static void AssertNoHorizontalOverflow(FrameworkElement root, double width)
    {
        foreach (FrameworkElement element in FindVisualChildren<FrameworkElement>(root))
        {
            if (!element.IsVisible || element.ActualWidth <= 0 || element.ActualHeight <= 0)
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

            Assert.True(
                bounds.Right <= width + 1.0,
                $"{element.GetType().Name} overflowed at width {width}: right {bounds.Right}.");
            Assert.True(
                bounds.Left >= -1.0,
                $"{element.GetType().Name} underflowed at width {width}: left {bounds.Left}.");
        }
    }

    private static string[] VisibleTexts(FrameworkElement root)
    {
        return FindVisualChildren<TextBlock>(root)
            .Where(block => IsEffectivelyVisible(block, root))
            .Select(block => block.Text)
            .ToArray();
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
