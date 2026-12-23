using System.Diagnostics;
using System.IO;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Threading;
using Backseat.App.Controls.Common;
using Backseat.App.Controls.Settings;
using Backseat.App.Infrastructure;
using Backseat.App.Tests.Infrastructure;
using Backseat.App.ViewModels;
using Backseat.App.Views;
using Backseat.Core.Config;
using Backseat.Core.Contracts;
using Xunit;

namespace Backseat.App.Tests.Ui;

internal sealed class ScreenResolutionFakeConfigService : IConfigService
{
    public ScreenResolutionFakeConfigService(ConfigView view)
    {
        View = view;
    }

    public AppConfig Config { get; } = new();

    public ConfigView View { get; set; }

    public List<ConfigPatch> Patches { get; } = [];

    public Func<ConfigPatch, Task<ConfigPatchResult>>? PatchHandler { get; set; }

    public ConfigView GetView() => View;

    public Task<ConfigPatchResult> PatchAsync(ConfigPatch patch)
    {
        Patches.Add(patch);
        if (PatchHandler is not null)
        {
            return PatchHandler(patch);
        }

        FakeConfigService.ApplyPatch(View, patch);
        if (patch.Screen?.MaxWidth is int maxWidth)
        {
            View.Screen.MaxWidth = maxWidth;
        }

        var restart = new List<string>();
        if (patch.Poe2?.Enabled is not null)
        {
            restart.Add("poe2.enabled");
        }

        if (patch.Poe2?.ClientLogPath is not null)
        {
            restart.Add("poe2.client_log_path");
        }

        if (patch.Stt?.Device is not null)
        {
            restart.Add("stt.device");
        }

        if (patch.Tts?.Device is not null)
        {
            restart.Add("tts.device");
        }

        return Task.FromResult(new ConfigPatchResult { Config = View, RestartRequired = restart });
    }
}

public sealed class ScreenResolutionSettingsTests
{
    private const string SnapshotDirEnvVar = "BACKSEAT_SCREEN_RES_SNAPSHOT_DIR";

    private static (
        SettingsViewModel ViewModel,
        ScreenResolutionFakeConfigService Config,
        ToastService Toasts) CreateLoaded(Action<ConfigView>? configure = null)
    {
        ConfigView cfg = SettingsHarness.CreateConfig(configure);
        var configService = new ScreenResolutionFakeConfigService(cfg);
        var deviceService = new FakeAudioDeviceService(SettingsHarness.CreateDevices());
        ToastService toasts = SettingsHarness.CreateToasts();
        var vm = new SettingsViewModel(
            new ImmediateUiDispatcher(),
            toasts,
            configService,
            deviceService,
            autoSaveDebounceDelay: TimeSpan.Zero);
        vm.EnsureLoadedAsync().GetAwaiter().GetResult();
        return (vm, configService, toasts);
    }

    [Fact]
    public void Hydrating_default_1600_includes_default_option_alongside_all_presets_without_patching()
    {
        (SettingsViewModel vm, ScreenResolutionFakeConfigService config, ToastService toasts) = CreateLoaded();
        using (toasts)
        using (vm)
        {
            Assert.Empty(config.Patches);
            Assert.Equal(ScreenResolutionCatalog.DefaultMaxWidth, vm.ScreenMaxWidth);
            Assert.Equal("1600px (Default)", vm.ScreenResolutionSummaryText);
            Assert.Equal(
                ScreenResolutionCatalog.GuidanceForMaxWidth(ScreenResolutionCatalog.DefaultMaxWidth),
                vm.ScreenResolutionGuidance);
            Assert.False(vm.HasRestartRequired);

            Assert.Equal(
                [
                    (ScreenResolutionCatalog.Preset720pMaxWidth, "720p (1280px)"),
                    (ScreenResolutionCatalog.Preset1080pMaxWidth, "1080p (1920px)"),
                    (ScreenResolutionCatalog.Preset1440pMaxWidth, "1440p (2560px)"),
                    (ScreenResolutionCatalog.NativeMaxWidth, "Native (Monitor)"),
                    (ScreenResolutionCatalog.DefaultMaxWidth, "1600px (Default)"),
                ],
                vm.ScreenResolutionOptions.Select(o => (o.MaxWidth, o.Label)).ToArray());
        }
    }

    [Fact]
    public void Hydrating_custom_width_2048_includes_custom_option_and_replaces_default_placeholder()
    {
        (SettingsViewModel vm, ScreenResolutionFakeConfigService config, ToastService toasts) = CreateLoaded(
            cfg => cfg.Screen.MaxWidth = 2048);
        using (toasts)
        using (vm)
        {
            Assert.Empty(config.Patches);
            Assert.Equal(2048, vm.ScreenMaxWidth);
            Assert.Equal("2048px (Custom)", vm.ScreenResolutionSummaryText);
            Assert.Equal(ScreenResolutionCatalog.GuidanceForMaxWidth(2048), vm.ScreenResolutionGuidance);

            Assert.Equal(
                [1280, 1920, 2560, 0, 2048],
                vm.ScreenResolutionOptions.Select(o => o.MaxWidth).ToArray());
            Assert.Contains(
                vm.ScreenResolutionOptions,
                o => o.MaxWidth == 2048 && o.Label == "2048px (Custom)");
        }
    }

    [Fact]
    public async Task Selecting_each_preset_hot_reloads_patch_updates_guidance_and_requires_no_restart()
    {
        (SettingsViewModel vm, ScreenResolutionFakeConfigService config, ToastService toasts) = CreateLoaded();
        using (toasts)
        using (vm)
        {
            int[] sequence =
            [
                ScreenResolutionCatalog.Preset720pMaxWidth,
                ScreenResolutionCatalog.Preset1080pMaxWidth,
                ScreenResolutionCatalog.Preset1440pMaxWidth,
                ScreenResolutionCatalog.NativeMaxWidth,
            ];

            for (int i = 0; i < sequence.Length; i++)
            {
                int target = sequence[i];
                vm.ScreenMaxWidth = target;
                await vm.FlushPendingSaveAsync();

                Assert.Equal(i + 1, config.Patches.Count);
                ConfigPatch patch = config.Patches[^1];
                Assert.NotNull(patch.Screen);
                Assert.Equal(target, patch.Screen!.MaxWidth);
                Assert.Null(patch.Llm);
                Assert.Null(patch.Audio);
                Assert.Equal(target, config.View.Screen.MaxWidth);
                Assert.Equal(target, vm.ScreenMaxWidth);
                Assert.Equal(ScreenResolutionCatalog.GuidanceForMaxWidth(target), vm.ScreenResolutionGuidance);
                Assert.Equal(ScreenResolutionCatalog.DescribeMaxWidth(target), vm.ScreenResolutionSummaryText);
                Assert.Equal("Saved", vm.SaveStatusText);
                Assert.False(vm.HasRestartRequired);
                Assert.Empty(vm.RestartRequired);
            }
        }
    }

    [Fact]
    public void Reloading_with_native_zero_selects_native_monitor_cleanly()
    {
        (SettingsViewModel vm, ScreenResolutionFakeConfigService config, ToastService toasts) = CreateLoaded(
            cfg => cfg.Screen.MaxWidth = ScreenResolutionCatalog.NativeMaxWidth);
        using (toasts)
        using (vm)
        {
            Assert.Empty(config.Patches);
            Assert.Equal(ScreenResolutionCatalog.NativeMaxWidth, vm.ScreenMaxWidth);
            Assert.Equal("Native (Monitor)", vm.ScreenResolutionSummaryText);
            Assert.Equal(
                ScreenResolutionCatalog.GuidanceForMaxWidth(ScreenResolutionCatalog.NativeMaxWidth),
                vm.ScreenResolutionGuidance);
            Assert.Equal(
                [1280, 1920, 2560, 0],
                vm.ScreenResolutionOptions.Select(o => o.MaxWidth).ToArray());
            Assert.False(vm.HasRestartRequired);
        }
    }

    [Fact]
    public async Task Server_validation_error_surfaces_inline_and_clears_on_revert()
    {
        (SettingsViewModel vm, ScreenResolutionFakeConfigService config, ToastService toasts) = CreateLoaded();
        using (toasts)
        using (vm)
        {
            const string serverMessage = "screen.max_width must be 0 (native) or between 320 and 15360, got 1280";
            config.PatchHandler = _ => Task.FromException<ConfigPatchResult>(
                new ConfigValidationException(serverMessage));

            vm.ScreenMaxWidth = ScreenResolutionCatalog.Preset720pMaxWidth;
            await vm.FlushPendingSaveAsync();

            Assert.Equal(serverMessage, vm.ScreenMaxWidthError);
            Assert.True(vm.HasSaveErrorBanner);

            vm.RevertCommand.Execute(null);

            Assert.Null(vm.ScreenMaxWidthError);
            Assert.Equal(ScreenResolutionCatalog.DefaultMaxWidth, vm.ScreenMaxWidth);
            Assert.Contains(vm.ScreenResolutionOptions, o => o.MaxWidth == ScreenResolutionCatalog.DefaultMaxWidth);
        }
    }

    [Fact]
    public void SettingsView_ai_and_model_renders_screenshot_resolution_cleanly_at_1280x800_and_560x800()
    {
        StaTestApplication.RunOnSta(() =>
        {
            RunWithBindingTrace(() =>
            {
                (SettingsViewModel vm, ScreenResolutionFakeConfigService config, ToastService toasts) = CreateLoaded();
                using (toasts)
                using (vm)
                {
                    vm.Update(SettingsHarness.CreateSnapshot());
                    var view = new SettingsView { DataContext = vm };

                    // Verify Overview still has exactly 6 rows and no overflow at both widths.
                    var overview = Assert.IsType<StackPanel>(view.FindName("OverviewPanel"));
                    foreach ((int width, int height) in new[] { (1280, 800), (560, 800) })
                    {
                        VisualFixture.RenderPng(view, width, height);
                        Assert.Equal(6, FindVisualChildren<GroupedRowControl>(overview).Count());
                        AssertNoHorizontalOverflow(view, width);
                    }

                    // Open AI & Model sub-page and inspect Screenshot resolution controls.
                    vm.OpenSection(SettingsSection.AiAndModel);
                    VisualFixture.RenderPng(view, 1280, 800);

                    var row = Assert.IsType<SettingRowControl>(view.FindName("ScreenResolutionRow"));
                    var combo = FindByAutomationName<ComboBox>(row, "Screenshot resolution");
                    var guidance = FindByAutomationName<TextBlock>(row, "Screenshot resolution guidance");
                    var restartBanner = Assert.IsType<Border>(view.FindName("RestartBanner"));

                    Assert.Equal("Screenshot resolution", AutomationProperties.GetName(combo));
                    Assert.Equal("ScreenResolutionCombo", AutomationProperties.GetAutomationId(combo));
                    Assert.Equal("ScreenResolutionGuidanceText", AutomationProperties.GetAutomationId(guidance));

                    // Default 1600px state at both wide and compact widths.
                    foreach ((int width, int height) in new[] { (1280, 800), (560, 800) })
                    {
                        RenderAndMaybeSave(view, width, height, $"ai-model-screen-res-default-{width}x{height}.png");
                        AssertNoHorizontalOverflow(view, width);

                        Assert.Equal(width < 640, row.IsCompactStacked);
                        Assert.Equal(Visibility.Visible, row.Visibility);
                        Assert.Equal(Visibility.Visible, combo.Visibility);
                        Assert.Equal(Visibility.Visible, guidance.Visibility);
                        Assert.Equal(Visibility.Collapsed, restartBanner.Visibility);
                        Assert.Equal(ScreenResolutionCatalog.DefaultMaxWidth, combo.SelectedValue);
                        Assert.Equal(5, combo.Items.Count);
                        Assert.Equal(
                            ScreenResolutionCatalog.GuidanceForMaxWidth(ScreenResolutionCatalog.DefaultMaxWidth),
                            guidance.Text);

                        AssertElementVisibleAndUnclipped(view, combo, width, height);
                        AssertElementVisibleAndUnclipped(view, guidance, width, height);
                    }

                    // Interactive selection across all 4 presets via ComboBox.SelectedValue.
                    int[] presetWidths =
                    [
                        ScreenResolutionCatalog.Preset720pMaxWidth,
                        ScreenResolutionCatalog.Preset1080pMaxWidth,
                        ScreenResolutionCatalog.Preset1440pMaxWidth,
                        ScreenResolutionCatalog.NativeMaxWidth,
                    ];

                    foreach (int presetWidth in presetWidths)
                    {
                        combo.SelectedValue = presetWidth;
                        PumpUntilCompleted(view, vm.FlushPendingSaveAsync());

                        Assert.Equal(presetWidth, vm.ScreenMaxWidth);
                        Assert.Equal(presetWidth, config.View.Screen.MaxWidth);
                        Assert.Equal(presetWidth, combo.SelectedValue);
                        Assert.Equal(ScreenResolutionCatalog.GuidanceForMaxWidth(presetWidth), guidance.Text);
                        Assert.Equal(Visibility.Collapsed, restartBanner.Visibility);
                        Assert.False(vm.HasRestartRequired);
                    }

                    // Render Native (Monitor) state at both 1280x800 and 560x800.
                    foreach ((int width, int height) in new[] { (1280, 800), (560, 800) })
                    {
                        RenderAndMaybeSave(view, width, height, $"ai-model-screen-res-native-{width}x{height}.png");
                        AssertNoHorizontalOverflow(view, width);

                        Assert.Equal(ScreenResolutionCatalog.NativeMaxWidth, combo.SelectedValue);
                        Assert.Equal(
                            ScreenResolutionCatalog.GuidanceForMaxWidth(ScreenResolutionCatalog.NativeMaxWidth),
                            guidance.Text);
                        AssertElementVisibleAndUnclipped(view, combo, width, height);
                        AssertElementVisibleAndUnclipped(view, guidance, width, height);
                    }
                }
            });
        });
    }

    [Fact]
    public void SettingsView_reloading_with_native_zero_selects_native_option_with_zero_binding_errors()
    {
        StaTestApplication.RunOnSta(() =>
        {
            RunWithBindingTrace(() =>
            {
                (SettingsViewModel vm, _, ToastService toasts) = CreateLoaded(
                    cfg => cfg.Screen.MaxWidth = ScreenResolutionCatalog.NativeMaxWidth);
                using (toasts)
                using (vm)
                {
                    vm.Update(SettingsHarness.CreateSnapshot());
                    vm.OpenSection(SettingsSection.AiAndModel);

                    var view = new SettingsView { DataContext = vm };
                    VisualFixture.RenderPng(view, 1280, 800);

                    var row = Assert.IsType<SettingRowControl>(view.FindName("ScreenResolutionRow"));
                    var combo = FindByAutomationName<ComboBox>(row, "Screenshot resolution");
                    var guidance = FindByAutomationName<TextBlock>(row, "Screenshot resolution guidance");

                    Assert.Equal(ScreenResolutionCatalog.NativeMaxWidth, combo.SelectedValue);
                    Assert.Equal(4, combo.Items.Count);
                    var selected = Assert.IsType<ScreenResolutionOption>(combo.SelectedItem);
                    Assert.Equal("Native (Monitor)", selected.Label);
                    Assert.Equal(
                        ScreenResolutionCatalog.GuidanceForMaxWidth(ScreenResolutionCatalog.NativeMaxWidth),
                        guidance.Text);
                    AssertNoHorizontalOverflow(view, 1280);
                }
            });
        });
    }

    private static T FindByAutomationName<T>(DependencyObject root, string automationName)
        where T : DependencyObject =>
        FindVisualChildren<T>(root)
            .Single(element => AutomationProperties.GetName(element) == automationName);

    private static void RenderAndMaybeSave(SettingsView view, int width, int height, string fileName)
    {
        byte[] png = VisualFixture.RenderPng(view, width, height);
        Assert.NotEmpty(png);

        string? snapshotDir = Environment.GetEnvironmentVariable(SnapshotDirEnvVar);
        if (!string.IsNullOrWhiteSpace(snapshotDir))
        {
            Directory.CreateDirectory(snapshotDir);
            File.WriteAllBytes(Path.Combine(snapshotDir, fileName), png);
        }
    }

    private static void AssertElementVisibleAndUnclipped(
        SettingsView view,
        FrameworkElement element,
        int width,
        int height)
    {
        Assert.True(element.ActualWidth > 0, $"Expected {element.Name} ActualWidth > 0 at {width}x{height}.");
        Assert.True(element.ActualHeight > 0, $"Expected {element.Name} ActualHeight > 0 at {width}x{height}.");

        Rect bounds = element.TransformToAncestor(view).TransformBounds(
            new Rect(0, 0, element.ActualWidth, element.ActualHeight));
        Assert.True(
            bounds.Left >= 0 && bounds.Right <= width + 1.0,
            $"Width {width}: {element.Name} horizontal bounds [{bounds.Left:0.0}, {bounds.Right:0.0}] clipped.");
        Assert.True(
            bounds.Top >= 0 && bounds.Bottom <= height + 1.0,
            $"Height {height}: {element.Name} vertical bounds [{bounds.Top:0.0}, {bounds.Bottom:0.0}] outside viewport.");
    }

    private static void PumpUntilCompleted(UIElement element, Task task)
    {
        DateTime deadline = DateTime.UtcNow.AddSeconds(5);
        while (!task.IsCompleted && DateTime.UtcNow < deadline)
        {
            element.Dispatcher.Invoke(static () => { }, DispatcherPriority.Background);
            Thread.Sleep(5);
        }

        Assert.True(task.IsCompleted, "Timed out waiting for async operation on STA dispatcher.");
        task.GetAwaiter().GetResult();
        element.Dispatcher.Invoke(static () => { }, DispatcherPriority.Background);
        element.UpdateLayout();
    }

    private static void AssertNoHorizontalOverflow(SettingsView view, int width)
    {
        var scroll = Assert.IsType<ScrollViewer>(view.FindName("ContentScroll"));
        Assert.True(
            scroll.ExtentWidth <= scroll.ViewportWidth + 0.5,
            $"Width {width}: ScrollViewer extent {scroll.ExtentWidth} exceeded viewport {scroll.ViewportWidth}.");

        foreach (FrameworkElement child in FindVisibleVisualChildren<FrameworkElement>(view))
        {
            if (child.ActualWidth <= 0 || child.ActualHeight <= 0)
            {
                continue;
            }

            if (child is TextBlock or Button or ComboBox or Slider or ProgressBar)
            {
                Rect bounds = child.TransformToAncestor(view).TransformBounds(
                    new Rect(0, 0, child.ActualWidth, child.ActualHeight));
                Assert.True(
                    bounds.Right <= width + 1.0,
                    $"Width {width}: element {child.GetType().Name} ('{child.Name}') overflowed right edge ({bounds.Right:0.0} > {width}).");
            }
        }
    }

    private static IEnumerable<T> FindVisibleVisualChildren<T>(DependencyObject root) where T : DependencyObject
    {
        int count = VisualTreeHelper.GetChildrenCount(root);
        for (int index = 0; index < count; index++)
        {
            DependencyObject child = VisualTreeHelper.GetChild(root, index);
            if (child is UIElement ui && ui.Visibility != Visibility.Visible)
            {
                continue;
            }

            if (child is T typed)
            {
                yield return typed;
            }

            foreach (T descendant in FindVisibleVisualChildren<T>(child))
            {
                yield return descendant;
            }
        }
    }

    private static IEnumerable<T> FindVisualChildren<T>(DependencyObject root) where T : DependencyObject
    {
        int count = VisualTreeHelper.GetChildrenCount(root);
        for (int index = 0; index < count; index++)
        {
            DependencyObject child = VisualTreeHelper.GetChild(root, index);
            if (child is T typed)
            {
                yield return typed;
            }

            foreach (T descendant in FindVisualChildren<T>(child))
            {
                yield return descendant;
            }
        }
    }

    private static void RunWithBindingTrace(Action action)
    {
        var listener = new BindingErrorTraceListener();
        PresentationTraceSources.Refresh();
        PresentationTraceSources.DataBindingSource.Switch.Level = SourceLevels.Warning;
        PresentationTraceSources.DataBindingSource.Listeners.Add(listener);
        try
        {
            action();
        }
        finally
        {
            PresentationTraceSources.DataBindingSource.Listeners.Remove(listener);
        }

        Assert.True(
            listener.Errors.Count == 0,
            "WPF binding errors detected:" + Environment.NewLine + string.Join(Environment.NewLine, listener.Errors));
    }

    private sealed class BindingErrorTraceListener : TraceListener
    {
        public List<string> Errors { get; } = [];

        public override void Write(string? message)
        {
        }

        public override void WriteLine(string? message)
        {
            if (!string.IsNullOrWhiteSpace(message))
            {
                Errors.Add(message);
            }
        }
    }
}
