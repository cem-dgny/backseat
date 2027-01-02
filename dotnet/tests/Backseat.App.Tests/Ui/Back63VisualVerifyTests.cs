using System.IO;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Media;
using Backseat.App.Controls.Live;
using Backseat.App.Tests.Infrastructure;
using Backseat.App.Themes;
using Backseat.App.ViewModels;
using Backseat.App.Views;
using Backseat.Core.Contracts;
using Backseat.Core.Llm;
using Xunit;

namespace Backseat.App.Tests.Ui;

public sealed class Back63VisualVerifyTests
{
    [Fact]
    public void Back63_effort_selector_visual_verification_pngs_render_for_both_themes()
    {
        string? outputDir = Environment.GetEnvironmentVariable("BACKSEAT_BACK63_VISUAL_DIR");
        if (string.IsNullOrWhiteSpace(outputDir))
        {
            return;
        }

        StaTestApplication.RunOnSta(() =>
        {
            SettingsViewStaTests.RunWithBindingTrace(() =>
            {
                Directory.CreateDirectory(outputDir);
                string previousTheme = ThemePaletteService.CurrentThemeKey;
                try
                {
                    RenderSupported(outputDir, ThemeCatalog.CarbonCobalt, "session_effort_carbon_cobalt.png");
                    RenderSupported(outputDir, ThemeCatalog.ObsidianAzure, "session_effort_obsidian_azure.png");
                    RenderHidden(outputDir, ThemeCatalog.CarbonCobalt, "session_effort_hidden_carbon_cobalt.png");
                }
                finally
                {
                    ThemePaletteService.ApplyTheme(previousTheme);
                }
            });
        });
    }

    private static void RenderSupported(string outputDir, string theme, string fileName)
    {
        ThemePaletteService.ApplyTheme(theme);
        using var harness = new LiveHarness(providerDetector: MultiProviderDetector());
        LiveViewModel vm = harness.ViewModel;
        vm.ApplySnapshot(LiveTestData.Ready() with
        {
            TurnCount = 3,
            MaxTurns = 20,
            Engine = LiveTestData.ReadyEngine("sonnet", "high") with
            {
                LlmProvider = LlmProviderCatalog.Claude,
            },
        });
        vm.IsCompanionOpen = true;
        vm.Companion.NavigateTo(CompanionSubView.Session);
        var view = new LiveView { DataContext = vm };
        string path = Path.Combine(outputDir, fileName);
        VisualFixture.RenderPngToFile(view, 1280, 800, path);
        Flush(view);

        AssertPngExists(path);
        CompanionPanelControl panel = FindVisualChildren<CompanionPanelControl>(view)
            .First(candidate => IsEffectivelyVisible(candidate, view));
        ComboBox effortCombo = FindVisualChildren<ComboBox>(panel)
            .Single(box => AutomationProperties.GetName(box) == "Switch reasoning effort");
        Assert.True(IsEffectivelyVisible(effortCombo, panel));
        Assert.Equal("high", effortCombo.SelectedValue);
        Assert.Contains(
            FindVisualChildren<TextBlock>(effortCombo),
            block => block.Text == "High" && block.Visibility == Visibility.Visible);
        Assert.Contains("Reasoning effort", VisibleTexts(panel));
    }

    private static void RenderHidden(string outputDir, string theme, string fileName)
    {
        ThemePaletteService.ApplyTheme(theme);
        var discovery = new FakeLlmModelDiscoveryService();
        discovery.SetCached(SettingsHarness.CreateDiscoverySnapshot(
            LlmProviderCatalog.Local,
            ("llama3.2:latest", "Llama 3.2")));
        using var harness = new LiveHarness(
            providerDetector: MultiProviderDetector(),
            modelDiscovery: discovery);
        LiveViewModel vm = harness.ViewModel;
        vm.ApplySnapshot(LiveTestData.Ready() with
        {
            TurnCount = 3,
            MaxTurns = 20,
            Engine = LiveTestData.ReadyEngine("llama3.2:latest", "") with
            {
                LlmProvider = LlmProviderCatalog.Local,
            },
        });
        vm.IsCompanionOpen = true;
        vm.Companion.NavigateTo(CompanionSubView.Session);
        var view = new LiveView { DataContext = vm };
        string path = Path.Combine(outputDir, fileName);
        VisualFixture.RenderPngToFile(view, 1280, 800, path);
        Flush(view);

        AssertPngExists(path);
        CompanionPanelControl panel = FindVisualChildren<CompanionPanelControl>(view)
            .First(candidate => IsEffectivelyVisible(candidate, view));
        ComboBox effortCombo = FindVisualChildren<ComboBox>(panel)
            .Single(box => AutomationProperties.GetName(box) == "Switch reasoning effort");
        Assert.False(IsEffectivelyVisible(effortCombo, panel));
        Assert.DoesNotContain("Reasoning effort", VisibleTexts(panel));
        Assert.Contains("Llama 3.2", VisibleTexts(panel));
    }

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

    private static void Flush(FrameworkElement view)
    {
        view.Dispatcher.Invoke(() => { }, System.Windows.Threading.DispatcherPriority.ContextIdle);
        view.UpdateLayout();
    }

    private static void AssertPngExists(string path)
    {
        Assert.True(File.Exists(path), $"Expected PNG at {path}.");
        Assert.True(new FileInfo(path).Length > 1000, $"PNG at {path} looked empty.");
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
}
