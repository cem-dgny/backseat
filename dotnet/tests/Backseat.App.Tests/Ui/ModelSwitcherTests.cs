using System.Diagnostics;
using System.Text;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Threading;
using Backseat.App.Controls.Live;
using Backseat.App.Infrastructure;
using Backseat.App.Services;
using Backseat.App.Tests.Infrastructure;
using Backseat.App.ViewModels;
using Backseat.App.Views;
using Backseat.Core.Contracts;
using Backseat.Core.Events;
using Backseat.Core.Llm;
using Xunit;

namespace Backseat.App.Tests.Ui;

public sealed class ModelSwitcherTests
{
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

    private static ContextUsageInfo Usage() => new()
    {
        InputTokens = 50_000,
        TotalTokens = 50_000,
        ContextWindowTokens = 1_048_576,
        IsEstimatedWindow = false,
        Model = "gemini-4-neon-low",
    };

    [Fact]
    public void Ui_event_bus_model_change_updates_header_subtitle_and_context_immediately()
    {
        var bus = new UiEventBus(LiveTestData.Ready() with
        {
            TurnCount = 4,
            ContextUsage = Usage(),
        });
        using var harness = new LiveHarness();
        LiveViewModel vm = harness.ViewModel;
        vm.ApplySnapshot(bus.GetSnapshot());

        Assert.Equal("Path of Exile 2 \u00b7 gemini-4-neon-low", vm.HeaderSubtitle);
        Assert.Equal("50k \u00b7 4%", vm.HeaderContextText);
        Assert.Equal("50k / 1M (4%)", vm.Companion.ContextUsageText);

        bus.EmitLlmConfig("claude-opus-5-5-high", "high", 0, 20);
        vm.ApplySnapshot(bus.GetSnapshot());

        Assert.Equal("Path of Exile 2 \u00b7 claude-opus-5-5-high", vm.HeaderSubtitle);
        Assert.Equal("50k \u00b7 25%", vm.HeaderContextText);
        Assert.Equal("50k / 200k (25%)", vm.Companion.ContextUsageText);
        Assert.Equal("claude-opus-5-5-high", vm.Companion.ActiveModel);
        Assert.Equal("high", vm.Companion.ActiveEffort);
        Assert.Equal("Claude Opus 5.5 (High) \u00b7 effort: High", vm.Companion.ModelSwitcherTooltip);
        Assert.Equal(0, vm.TurnCount);
        Assert.Equal(20, vm.MaxTurns);

        bus.EmitLlmConfig("mystery-model", "", 0, 20);
        vm.ApplySnapshot(bus.GetSnapshot());

        Assert.Equal("Path of Exile 2 \u00b7 mystery-model", vm.HeaderSubtitle);
        Assert.Equal("50k ctx", vm.HeaderContextText);
        Assert.Equal("50k tokens", vm.Companion.ContextUsageText);
        Assert.Equal(0, vm.Companion.ContextUsagePercent);
        Assert.False(vm.Companion.ShowContextUsageBar);
    }

    [Fact]
    public void Companion_panel_renders_model_switcher_at_232_256_288_without_overflow_or_binding_errors()
    {
        RunWithBindingTrace(() =>
        {
            var profiles = new FakeProfileDocumentService
            {
                OnGet = key => Task.FromResult(new ProfileDocument
                {
                    Key = key,
                    DisplayName = "Path of Exile 2",
                    PromptFile = "C:/repo/profiles/poe2.md",
                    Content = "## Act 1\n- **Spell**: Fireball\n- **Gear**: Rare wand",
                }),
            };
            ToastService toasts = SettingsHarness.CreateToasts();
            try
            {
                var companion = new CompanionViewModel(
                    new ImmediateUiDispatcher(),
                    profiles,
                    config: new FakeConfigService(SettingsHarness.CreateConfig()),
                    toasts: toasts);
                companion.ApplySnapshot(LiveTestData.Ready() with
                {
                    Engine = LiveTestData.ReadyEngine("gemini-4-neon-low", "high"),
                    GearSlots =
                    [
                        new GearSlotInfo { Slot = "Helmet", Occupied = true, Name = "Crown", Rarity = "rare" },
                    ],
                });

                companion.NavigateTo(CompanionSubView.Session);
                var panel = new CompanionPanelControl { ViewModel = companion };
                foreach (int width in new[] { 232, 256, 288 })
                {
                    Layout(panel, width, 700);

                    Assert.Equal(width, panel.ActualWidth, 1.0);
                    Assert.True(panel.DesiredSize.Width <= width + 0.5, $"Panel desired width overflowed at {width}.");
                    AssertNoHorizontalOverflow(panel, width);

                    ComboBox combo = FindVisualChildren<ComboBox>(panel)
                        .Single(box => AutomationProperties.GetName(box) == "Switch model");
                    Assert.Equal(Visibility.Visible, combo.Visibility);
                    Assert.Equal(HorizontalAlignment.Stretch, combo.HorizontalAlignment);
                    Assert.Equal(120, combo.MinWidth);
                    Assert.True(combo.ActualWidth >= 120, $"Model combo narrower than MinWidth at {width}.");
                    Assert.Equal("Value", combo.SelectedValuePath);
                    Assert.Equal("Label", combo.DisplayMemberPath);
                    Assert.Equal("gemini-4-neon-low", combo.SelectedValue);
                    TextBlock selectedText = FindVisualChildren<TextBlock>(combo)
                        .First(block => block.Text == "Gemini Neon (Low)");
                    Assert.Equal(Visibility.Visible, selectedText.Visibility);
                    Assert.DoesNotContain(
                        FindVisualChildren<TextBlock>(combo).Select(block => block.Text),
                        text => text.Contains("SettingOption {", StringComparison.Ordinal));

                    Rect comboBounds = combo.TransformToAncestor(panel)
                        .TransformBounds(new Rect(0, 0, combo.ActualWidth, combo.ActualHeight));
                    Grid modelGrid = Assert.IsType<Grid>(VisualTreeHelper.GetParent(combo));
                    TextBlock label = FindVisualChildren<TextBlock>(modelGrid)
                        .First(block => block.Text == "Model");
                    Rect labelBounds = label.TransformToAncestor(panel)
                        .TransformBounds(new Rect(0, 0, label.ActualWidth, label.ActualHeight));
                    Assert.True(comboBounds.Right <= width - 16 + 1.0, $"Model combo overflowed at {width}.");
                    Assert.True(labelBounds.Bottom <= comboBounds.Top + 0.5, $"Model label overlapped combo at {width}.");
                    Assert.Equal("Gemini Neon (Low) \u00b7 effort: High", combo.ToolTip?.ToString());
                }
            }
            finally
            {
                toasts.Dispose();
            }
        });
    }

    [Fact]
    public void Live_header_subtitle_shows_provider_prefix_for_non_agy_at_wide_and_compact_widths()
    {
        RunWithBindingTrace(() =>
        {
            var bus = new UiEventBus(LiveTestData.Ready() with
            {
                TurnCount = 2,
                ContextUsage = Usage(),
            });
            using var harness = new LiveHarness();
            LiveViewModel vm = harness.ViewModel;
            vm.ApplySnapshot(bus.GetSnapshot());
            var view = new LiveView { DataContext = vm };

            foreach ((int width, int height) in new[] { (1280, 800), (560, 800) })
            {
                bus.EmitLlmConfig("sonnet", "low", 0, 20, "claude");
                vm.ApplySnapshot(bus.GetSnapshot());
                Layout(view, width, height);

                Assert.Equal("Path of Exile 2 \u00b7 claude/sonnet", vm.HeaderSubtitle);
                Assert.Contains(
                    FindVisualChildren<TextBlock>(view).Select(block => block.Text),
                    text => text == "Path of Exile 2 \u00b7 claude/sonnet");
                Assert.Equal(52, FindNamed<Border>(view, "HeaderBorder").ActualHeight);
                AssertNoHorizontalOverflow(view, width);

                bus.EmitLlmConfig("opencode-go/deepseek-v4.1-flash", "high", 0, 20, "pi");
                vm.ApplySnapshot(bus.GetSnapshot());
                Layout(view, width, height);

                Assert.Equal("Path of Exile 2 \u00b7 pi/opencode-go/deepseek-v4.1-flash", vm.HeaderSubtitle);
                AssertNoHorizontalOverflow(view, width);

                bus.EmitLlmConfig("", "", 0, 20, "codex");
                vm.ApplySnapshot(bus.GetSnapshot());
                Layout(view, width, height);

                Assert.Equal("Path of Exile 2 \u00b7 codex", vm.HeaderSubtitle);
                Assert.Contains(
                    FindVisualChildren<TextBlock>(view).Select(block => block.Text),
                    text => text == "Path of Exile 2 \u00b7 codex");
                AssertNoHorizontalOverflow(view, width);

                bus.EmitLlmConfig("gemini-4-neon-low", "", 0, 20);
                vm.ApplySnapshot(bus.GetSnapshot());
                Layout(view, width, height);

                Assert.Equal("Path of Exile 2 \u00b7 gemini-4-neon-low", vm.HeaderSubtitle);
                AssertNoHorizontalOverflow(view, width);
            }
        });
    }

    [Fact]
    public void Companion_provider_switcher_renders_at_232_256_288_without_overflow_or_clipping()
    {
        RunWithBindingTrace(() =>
        {
            var profiles = new FakeProfileDocumentService();
            ToastService toasts = SettingsHarness.CreateToasts();
            try
            {
                var config = new FakeConfigService(SettingsHarness.CreateConfig())
                {
                    PatchHandler = _ => Task.FromResult(new ConfigPatchResult
                    {
                        Config = SettingsHarness.CreateConfig(view =>
                        {
                            view.Llm.Provider = "claude";
                            view.Llm.Model = "sonnet";
                            view.Llm.Effort = "";
                        }),
                        RestartRequired = [],
                    }),
                };
                var companion = new CompanionViewModel(
                    new ImmediateUiDispatcher(),
                    profiles,
                    config: config,
                    toasts: toasts,
                    providerDetector: MultiProviderDetector());
                companion.ApplySnapshot(LiveTestData.Ready() with
                {
                    Engine = LiveTestData.ReadyEngine("gemini-4-neon-low", "high"),
                });

                companion.NavigateTo(CompanionSubView.Session);
                var panel = new CompanionPanelControl { ViewModel = companion };
                foreach (int width in new[] { 232, 256, 288 })
                {
                    Layout(panel, width, 700);

                    Assert.Equal(width, panel.ActualWidth, 1.0);
                    Assert.True(panel.DesiredSize.Width <= width + 0.5, $"Panel desired width overflowed at {width}.");
                    AssertNoHorizontalOverflow(panel, width);

                    ComboBox providerCombo = FindVisualChildren<ComboBox>(panel)
                        .Single(box => AutomationProperties.GetName(box) == "Switch provider");
                    Assert.Equal(Visibility.Visible, providerCombo.Visibility);
                    Assert.Equal(HorizontalAlignment.Stretch, providerCombo.HorizontalAlignment);
                    Assert.Equal(120, providerCombo.MinWidth);
                    Assert.True(providerCombo.ActualWidth >= 120, $"Provider combo narrower than MinWidth at {width}.");
                    Assert.Equal("Value", providerCombo.SelectedValuePath);
                    Assert.Equal("Label", providerCombo.DisplayMemberPath);
                    Assert.Equal("agy", providerCombo.SelectedValue);
                    Assert.Equal("Switch Backseat provider live (active: Antigravity (agy))", providerCombo.ToolTip);
                    TextBlock selectedText = FindVisualChildren<TextBlock>(providerCombo)
                        .First(block => block.Text == "Antigravity (agy)");
                    Assert.Equal(Visibility.Visible, selectedText.Visibility);

                    ComboBox modelCombo = FindVisualChildren<ComboBox>(panel)
                        .Single(box => AutomationProperties.GetName(box) == "Switch model");
                    Rect providerBounds = providerCombo.TransformToAncestor(panel)
                        .TransformBounds(new Rect(0, 0, providerCombo.ActualWidth, providerCombo.ActualHeight));
                    Rect modelBounds = modelCombo.TransformToAncestor(panel)
                        .TransformBounds(new Rect(0, 0, modelCombo.ActualWidth, modelCombo.ActualHeight));
                    Assert.True(providerBounds.Right <= width - 16 + 1.0, $"Provider combo overflowed at {width}.");
                    Assert.True(providerBounds.Bottom <= modelBounds.Top + 0.5, $"Provider row overlapped model row at {width}.");
                    TextBlock providerLabel = FindVisualChildren<TextBlock>(panel)
                        .Single(block => block.Text == "Provider");
                    Rect labelBounds = providerLabel.TransformToAncestor(panel)
                        .TransformBounds(new Rect(0, 0, providerLabel.ActualWidth, providerLabel.ActualHeight));
                    Assert.True(labelBounds.Bottom <= providerBounds.Top + 0.5, $"Provider label overlapped combo at {width}.");
                }

                companion.SelectedProvider = "claude";
                FlushDispatcher();
                foreach (int width in new[] { 232, 256, 288 })
                {
                    Layout(panel, width, 700);
                    AssertNoHorizontalOverflow(panel, width);
                    ComboBox providerCombo = FindVisualChildren<ComboBox>(panel)
                        .Single(box => AutomationProperties.GetName(box) == "Switch provider");
                    Assert.Equal("claude", providerCombo.SelectedValue);
                    TextBlock selectedProviderText = FindVisualChildren<TextBlock>(providerCombo)
                        .First(block => block.Text == "Claude Code (claude)");
                    Assert.Equal(Visibility.Visible, selectedProviderText.Visibility);
                    ComboBox modelCombo = FindVisualChildren<ComboBox>(panel)
                        .Single(box => AutomationProperties.GetName(box) == "Switch model");
                    Assert.Equal("sonnet", modelCombo.SelectedValue);
                    TextBlock selectedModelText = FindVisualChildren<TextBlock>(modelCombo)
                        .First(block => block.Text == "Sonnet (latest)");
                    Assert.Equal(Visibility.Visible, selectedModelText.Visibility);
                    Rect providerBounds = providerCombo.TransformToAncestor(panel)
                        .TransformBounds(new Rect(0, 0, providerCombo.ActualWidth, providerCombo.ActualHeight));
                    Assert.True(providerBounds.Right <= width - 16 + 1.0, $"Provider combo overflowed at {width}.");
                }
            }
            finally
            {
                toasts.Dispose();
            }
        });
    }

    [Fact]
    public void LiveView_header_subtitle_updates_in_place_without_overflow()
    {
        RunWithBindingTrace(() =>
        {
            var bus = new UiEventBus(LiveTestData.Ready() with
            {
                TurnCount = 2,
                ContextUsage = Usage(),
            });
            using var harness = new LiveHarness();
            LiveViewModel vm = harness.ViewModel;
            vm.ApplySnapshot(bus.GetSnapshot());
            var view = new LiveView { DataContext = vm };

            foreach ((int width, int height) in new[] { (1280, 800), (560, 800) })
            {
                Layout(view, width, height);
                Assert.Contains(
                    FindVisualChildren<TextBlock>(view).Select(block => block.Text),
                    text => text == "Path of Exile 2 \u00b7 gemini-4-neon-low");
                Assert.Contains(
                    FindVisualChildren<TextBlock>(view).Select(block => block.Text),
                    text => text == "50k \u00b7 4%");

                bus.EmitLlmConfig("claude-opus-5-5-high", "high", 0, 20);
                vm.ApplySnapshot(bus.GetSnapshot());
                Layout(view, width, height);

                Assert.Equal(52, FindNamed<Border>(view, "HeaderBorder").ActualHeight);
                string[] texts = FindVisualChildren<TextBlock>(view).Select(block => block.Text).ToArray();
                Assert.Contains("Path of Exile 2 \u00b7 claude-opus-5-5-high", texts);
                Assert.Contains("50k \u00b7 25%", texts);
                Assert.DoesNotContain("Path of Exile 2 \u00b7 gemini-4-neon-low", texts);
                Assert.True(view.ActualWidth <= width + 0.5, $"View overflowed at {width}.");
                Assert.True(view.DesiredSize.Width <= width + 0.5, $"Desired width overflowed at {width}.");
                AssertNoHorizontalOverflow(view, width);

                bus.EmitLlmConfig("gemini-4-neon-low", "", 0, 20);
                vm.ApplySnapshot(bus.GetSnapshot());
            }
        });
    }

    [Fact]
    public async Task Companion_switching_from_base_model_with_effort_to_suffixed_preset_clears_effort()
    {
        ConfigView updated = SettingsHarness.CreateConfig(view =>
        {
            view.Llm.Model = "gemini-4-neon-medium";
            view.Llm.Effort = "";
        });
        var profiles = new FakeProfileDocumentService();
        var config = new FakeConfigService(SettingsHarness.CreateConfig(view =>
        {
            view.Llm.Model = "gemini-4-pro";
            view.Llm.Effort = "high";
        }))
        {
            PatchHandler = patch =>
            {
                LlmConfigPatch? llm = patch.Llm;
                Assert.NotNull(llm);
                Assert.Equal("gemini-4-neon-medium", llm!.Model);
                Assert.Equal("", llm.Effort);
                return Task.FromResult(new ConfigPatchResult { Config = updated, RestartRequired = [] });
            },
        };
        ToastService toasts = SettingsHarness.CreateToasts();
        try
        {
            var vm = new CompanionViewModel(
                new ImmediateUiDispatcher(),
                profiles,
                config: config,
                toasts: toasts);
            vm.ApplySnapshot(LiveTestData.Ready() with
            {
                Engine = LiveTestData.ReadyEngine("gemini-4-pro", "high"),
            });

            vm.SelectedModel = "gemini-4-neon-medium";
            await WaitUntilAsync(() => config.Patches.Count == 1 && vm.ActiveModel == "gemini-4-neon-medium");

            Assert.Single(config.Patches);
            Assert.Equal("gemini-4-neon-medium", vm.SelectedModel);
            Assert.Equal("gemini-4-neon-medium", vm.ActiveModel);
            Assert.Equal("", vm.ActiveEffort);
            Assert.Equal(
                "Gemini Neon (Medium) \u00b7 effort: Model default",
                vm.ModelSwitcherTooltip);
            Assert.Empty(toasts.Toasts);
        }
        finally
        {
            toasts.Dispose();
        }
    }

    [Fact]
    public void Companion_provider_and_model_selectors_roll_back_visually_when_patch_fails_synchronously()
    {
        RunWithBindingTrace(() =>
        {
            var profiles = new FakeProfileDocumentService();
            var config = new FakeConfigService(SettingsHarness.CreateConfig())
            {
                PatchHandler = _ => Task.FromException<ConfigPatchResult>(
                    new InvalidOperationException("codex missing")),
            };
            ToastService toasts = SettingsHarness.CreateToasts();
            try
            {
                var companion = new CompanionViewModel(
                    new WpfUiDispatcher(),
                    profiles,
                    config: config,
                    toasts: toasts,
                    providerDetector: MultiProviderDetector());
                companion.ApplySnapshot(LiveTestData.Ready());
                var panel = new CompanionPanelControl { ViewModel = companion };
                Layout(panel, 288, 700);

                ComboBox providerCombo = FindVisualChildren<ComboBox>(panel)
                    .Single(box => AutomationProperties.GetName(box) == "Switch provider");
                Assert.Equal("agy", providerCombo.SelectedValue);

                int codexIndex = companion.ProviderOptions
                    .Select(option => option.Value)
                    .ToList()
                    .IndexOf("codex");
                Assert.True(codexIndex >= 0);
                providerCombo.SelectedIndex = codexIndex;
                FlushDispatcher();
                panel.UpdateLayout();

                Assert.Single(config.Patches);
                Assert.Equal("agy", companion.SelectedProvider);
                Assert.Equal("agy", companion.ActiveProvider);
                Assert.Equal("agy", providerCombo.SelectedValue);
                Assert.Contains(
                    toasts.Toasts,
                    toast => toast.Message == "Could not switch provider: codex missing"
                        && toast.Kind == ToastKind.Error);

                ComboBox modelCombo = FindVisualChildren<ComboBox>(panel)
                    .Single(box => AutomationProperties.GetName(box) == "Switch model");
                Assert.Equal("gemini-4-neon-low", modelCombo.SelectedValue);

                int highIndex = companion.ModelOptions
                    .Select(option => option.Value)
                    .ToList()
                    .IndexOf("gemini-4-neon-high");
                Assert.True(highIndex >= 0);
                modelCombo.SelectedIndex = highIndex;
                FlushDispatcher();
                panel.UpdateLayout();

                Assert.Equal(2, config.Patches.Count);
                Assert.Equal("gemini-4-neon-low", companion.SelectedModel);
                Assert.Equal("gemini-4-neon-low", companion.ActiveModel);
                Assert.Equal("gemini-4-neon-low", modelCombo.SelectedValue);
                Assert.Contains(
                    toasts.Toasts,
                    toast => toast.Message == "Could not switch model: codex missing"
                        && toast.Kind == ToastKind.Error);
            }
            finally
            {
                toasts.Dispose();
            }
        });
    }

    [Fact]
    public void Settings_selecting_suffixed_preset_clears_previously_set_effort()
    {
        (SettingsViewModel vm, FakeConfigService configService, _, ToastService toasts) = SettingsHarness.CreateLoaded(
            configureConfig: view =>
            {
                view.Llm.Model = "gemini-4-pro";
                view.Llm.Effort = "high";
            });
        try
        {
            Assert.Equal("high", vm.Effort);

            vm.SelectedModelPreset = "gemini-4-neon-medium";

            Assert.Equal("gemini-4-neon-medium", vm.Model);
            Assert.Equal("", vm.Effort);
            Assert.Equal("", vm.Draft!.Llm.Effort);
            Assert.Null(vm.BuildPatch());
            ConfigPatch sent = Assert.Single(configService.Patches);
            LlmConfigPatch llm = Assert.IsType<LlmConfigPatch>(sent.Llm);
            Assert.Equal("gemini-4-neon-medium", llm.Model);
            Assert.Equal("", llm.Effort);
        }
        finally
        {
            toasts.Dispose();
        }
    }

    [Fact]
    public void Companion_panel_renders_local_model_hint_at_232_256_288_without_overflow_or_new_controls()
    {
        RunWithBindingTrace(() =>
        {
            var discovery = new FakeLlmModelDiscoveryService
            {
                Handler = (provider, _, _) => Task.FromResult(new LlmModelDiscoverySnapshot(
                    provider,
                    [],
                    DateTimeOffset.UtcNow,
                    FromCache: false,
                    Stale: false,
                    Error: "Couldn't reach Local LLM at http://localhost:11434/v1: No connection could be made.")),
            };
            var config = new FakeConfigService(SettingsHarness.CreateConfig());
            ToastService toasts = SettingsHarness.CreateToasts();
            try
            {
                var companion = new CompanionViewModel(
                    new ImmediateUiDispatcher(),
                    new FakeProfileDocumentService(),
                    config: config,
                    toasts: toasts,
                    modelDiscovery: discovery,
                    providerDetector: MultiProviderDetector());
                companion.ApplySnapshot(LiveTestData.Ready());
                companion.NavigateTo(CompanionSubView.Session);
                var panel = new CompanionPanelControl { ViewModel = companion };
                Layout(panel, 288, 700);
                int baselineControls = CountVisibleInteractiveControls(panel);

                companion.SelectedProvider = "local";
                DateTime deadline = DateTime.UtcNow.AddSeconds(2);
                while (!companion.HasLocalModelHint && DateTime.UtcNow < deadline)
                {
                    FlushDispatcher();
                    Thread.Sleep(10);
                }

                Assert.True(companion.HasLocalModelHint);
                Assert.Equal("agy", companion.ActiveProvider);
                Assert.Equal("agy", companion.SelectedProvider);

                foreach (int width in new[] { 232, 256, 288 })
                {
                    Layout(panel, width, 700);
                    AssertNoHorizontalOverflow(panel, width);
                    Assert.Contains(
                        FindVisualChildren<TextBlock>(panel),
                        block => block.Visibility == Visibility.Visible
                            && block.Text.Contains("Settings -> AI & Model", StringComparison.Ordinal));
                    Assert.Equal(baselineControls, CountVisibleInteractiveControls(panel));
                }
            }
            finally
            {
                toasts.Dispose();
            }
        });
    }

    private static int CountVisibleInteractiveControls(FrameworkElement root)
    {
        int count = 0;
        foreach (Control control in FindVisualChildren<Control>(root))
        {
            if (control is not (Button or TextBox or ComboBox))
            {
                continue;
            }

            DependencyObject? current = control;
            bool visible = true;
            while (current is not null)
            {
                if (current is UIElement ui && ui.Visibility != Visibility.Visible)
                {
                    visible = false;
                    break;
                }

                if (ReferenceEquals(current, root))
                {
                    break;
                }

                current = VisualTreeHelper.GetParent(current);
            }

            if (visible)
            {
                count++;
            }
        }

        return count;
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

    private static void FlushDispatcher()
    {
        Dispatcher dispatcher = Dispatcher.CurrentDispatcher;
        var frame = new DispatcherFrame();
        dispatcher.BeginInvoke(
            DispatcherPriority.Background,
            new Action(() => frame.Continue = false));
        Dispatcher.PushFrame(frame);
    }

    private static async Task WaitUntilAsync(Func<bool> condition)
    {
        DateTime deadline = DateTime.UtcNow.AddSeconds(2);
        while (!condition() && DateTime.UtcNow < deadline)
        {
            await Task.Delay(10);
        }

        Assert.True(condition(), "Timed out waiting for expected ViewModel state.");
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
