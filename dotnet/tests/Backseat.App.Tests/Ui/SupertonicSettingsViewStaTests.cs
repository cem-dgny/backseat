using System.Diagnostics;
using System.IO;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Threading;
using Backseat.App.Controls.Settings;
using Backseat.App.Infrastructure;
using Backseat.App.Tests.Infrastructure;
using Backseat.App.ViewModels;
using Backseat.App.Views;
using Backseat.Core.Contracts;
using Xunit;

namespace Backseat.App.Tests.Ui;

public sealed class SupertonicSettingsViewStaTests
{
    private const string SnapshotDirEnvVar = "BACKSEAT_SUPERTONIC_SNAPSHOT_DIR";

    [Fact]
    public void SettingsView_voice_and_audio_renders_all_supertonic_states_at_wide_and_compact_without_overflow_or_binding_errors()
    {
        StaTestApplication.RunOnSta(() =>
        {
            RunWithBindingTrace(() =>
            {
                var pocketManager = new FakePocketTtsModelManager();
                var supertonicManager = new FakeSupertonicModelManager();
                var preview = new FakeVoicePreviewService();
                var config = new PocketTtsFakeConfigService(SettingsHarness.CreateConfig());
                var devices = new FakeAudioDeviceService(SettingsHarness.CreateDevices());
                using ToastService toasts = SettingsHarness.CreateToasts();
                using var vm = new SettingsViewModel(
                    new ImmediateUiDispatcher(),
                    toasts,
                    config,
                    devices,
                    voicePreview: preview,
                    voiceCatalog: new FakeVoiceCatalog(),
                    autoSaveDebounceDelay: TimeSpan.Zero,
                    pocketTtsModelManager: pocketManager,
                    supertonicModelManager: supertonicManager);
                vm.EnsureLoadedAsync().GetAwaiter().GetResult();
                vm.Update(SettingsHarness.CreateSnapshot(
                    engine: SettingsHarness.CreateEngine(ttsReady: true, ttsVoice: "af_heart")));
                vm.OpenSection(SettingsSection.VoiceAndAudio);

                var view = new SettingsView { DataContext = vm };
                Assert.Null(view.FindName("AdvancedExpander"));
                var ttsDeviceRow = Assert.IsType<SettingRowControl>(view.FindName("TtsDeviceRow"));
                var zonosOptionsCard = Assert.IsType<StackPanel>(view.FindName("ZonosOptionsCard"));

                var rowsControl = Assert.IsType<ItemsControl>(view.FindName("VoiceEngineRowsItemsControl"));
                var engineUsage = Assert.IsType<TextBlock>(view.FindName("TtsEngineSystemUsageText"));
                var curatedCombo = Assert.IsType<ComboBox>(view.FindName("CuratedVoiceCombo"));
                var stepsRow = Assert.IsType<SettingRowControl>(view.FindName("SupertonicStepsRow"));
                var speedRow = Assert.IsType<SettingRowControl>(view.FindName("TtsSpeedRow"));
                var scroll = Assert.IsType<ScrollViewer>(view.FindName("ContentScroll"));

                VisualFixture.RenderPng(view, 1280, 800);
                Assert.Equal(4, rowsControl.Items.Count);
                FrameworkElement supertonicRowEl = FindEngineRowContainer(rowsControl, TtsEngineCatalog.Supertonic);
                var inUseBadge = FindNamedChild<StackPanel>(supertonicRowEl, "EngineInUseBadge");
                var useButton = FindNamedChild<Button>(supertonicRowEl, "EngineUseButton");
                var downloadButton = FindNamedChild<Button>(supertonicRowEl, "EngineDownloadButton");
                var cancelButton = FindNamedChild<Button>(supertonicRowEl, "EngineCancelDownloadButton");
                var retryButton = FindNamedChild<Button>(supertonicRowEl, "EngineRetryDownloadButton");
                var downloadingPanel = FindNamedChild<StackPanel>(supertonicRowEl, "EngineDownloadingPanel");
                var readyPanel = FindNamedChild<StackPanel>(supertonicRowEl, "EngineReadyPanel");
                var readyText = FindNamedChild<TextBlock>(supertonicRowEl, "EngineReadyText");
                var errorText = FindNamedChild<TextBlock>(supertonicRowEl, "EngineErrorText");
                var progressBar = FindNamedChild<ProgressBar>(supertonicRowEl, "EngineDownloadProgressBar");

                // 1. Not downloaded (selected)
                vm.TtsEngine = TtsEngineCatalog.Supertonic;
                PumpUntilCompleted(view, vm.FlushPendingSaveAsync());

                foreach ((int width, int height) in new[] { (1280, 800), (560, 800) })
                {
                    VisualFixture.RenderPng(view, width, height);
                    scroll.ScrollToVerticalOffset(width < 640 ? 290 : 210);
                    RenderAndMaybeSave(view, width, height, $"supertonic-not-downloaded-{width}x{height}.png");
                    AssertNoHorizontalOverflowOrClipping(view, width);

                    Assert.Equal(TtsEngineCatalog.SupertonicSystemUsageSummary, engineUsage.Text);
                    Assert.Equal(Visibility.Visible, downloadButton.Visibility);
                    Assert.Equal(Visibility.Collapsed, inUseBadge.Visibility);
                    Assert.Equal(Visibility.Collapsed, useButton.Visibility);
                    Assert.Equal(Visibility.Collapsed, downloadingPanel.Visibility);
                    Assert.Equal(Visibility.Collapsed, readyPanel.Visibility);
                    Assert.Equal(Visibility.Collapsed, errorText.Visibility);
                    Assert.Equal(Visibility.Visible, curatedCombo.Visibility);
                    Assert.Equal(10, curatedCombo.Items.Count);
                    Assert.Equal("F1", curatedCombo.SelectedValue);
                    Assert.True(FindSliderByName(view, "TTS speed").IsEnabled);
                    Assert.Equal("Adjusts speaking pace for Kokoro-82M, Supertonic 3, and ZONOS3-Mini.", speedRow.Description);
                    Assert.Equal(Visibility.Collapsed, ttsDeviceRow.Visibility);
                    Assert.Equal(Visibility.Collapsed, zonosOptionsCard.Visibility);
                    Assert.Equal(Visibility.Visible, stepsRow.Visibility);
                    Assert.Equal(3, FindComboByName(view, "Supertonic quality").Items.Count);

                    scroll.ScrollToEnd();
                    RenderAndMaybeSave(view, width, height, $"supertonic-advanced-{width}x{height}.png");
                    AssertNoHorizontalOverflowOrClipping(view, width);
                }

                // 2. Downloading (42%)
                var downloadGate = new TaskCompletionSource<TtsEngineDownloadStatus>(
                    TaskCreationOptions.RunContinuationsAsynchronously);
                IProgress<double>? capturedProgress = null;
                supertonicManager.EnsureCoreHandler = (progress, ct) =>
                {
                    capturedProgress = progress;
                    ct.Register(() => downloadGate.TrySetCanceled(ct));
                    return downloadGate.Task;
                };

                Task inFlight = vm.DownloadSupertonicCommand.ExecuteAsync();
                capturedProgress!.Report(0.42);
                FlushDispatcher(view);

                foreach ((int width, int height) in new[] { (1280, 800), (560, 800) })
                {
                    VisualFixture.RenderPng(view, width, height);
                    scroll.ScrollToVerticalOffset(width < 640 ? 290 : 210);
                    RenderAndMaybeSave(view, width, height, $"supertonic-downloading-{width}x{height}.png");
                    AssertNoHorizontalOverflowOrClipping(view, width);

                    Assert.Equal(Visibility.Visible, downloadingPanel.Visibility);
                    Assert.Equal(Visibility.Visible, cancelButton.Visibility);
                    Assert.Equal(Visibility.Collapsed, downloadButton.Visibility);
                    Assert.Equal(0.42, progressBar.Value, 3);
                }

                // 3. Ready + In use
                var readyStatus = new TtsEngineDownloadStatus(
                    TtsEngineDownloadState.Ready,
                    true,
                    FakeSupertonicModelManager.TotalCoreBytes,
                    FakeSupertonicModelManager.TotalCoreBytes,
                    1.0,
                    ["F1"]);
                supertonicManager.Status = readyStatus;
                downloadGate.SetResult(readyStatus);
                PumpUntilCompleted(view, inFlight);

                foreach ((int width, int height) in new[] { (1280, 800), (560, 800) })
                {
                    VisualFixture.RenderPng(view, width, height);
                    scroll.ScrollToVerticalOffset(width < 640 ? 290 : 210);
                    RenderAndMaybeSave(view, width, height, $"supertonic-ready-{width}x{height}.png");
                    AssertNoHorizontalOverflowOrClipping(view, width);

                    Assert.Equal(Visibility.Visible, inUseBadge.Visibility);
                    Assert.Equal(Visibility.Visible, readyPanel.Visibility);
                    Assert.Equal(Visibility.Collapsed, downloadButton.Visibility);
                    Assert.Equal(Visibility.Collapsed, cancelButton.Visibility);
                    Assert.Equal("Ready \u00B7 CPU, 0 MB VRAM, 44.1 kHz", readyText.Text);
                    Assert.DoesNotContain("OpenRAIL-M", readyText.Text, StringComparison.Ordinal);
                    Assert.True(Assert.IsType<Button>(view.FindName("TestVoiceButton")).IsEnabled);
                }

                // 4. Error state
                supertonicManager.Status = new TtsEngineDownloadStatus(
                    TtsEngineDownloadState.Error,
                    false,
                    0,
                    FakeSupertonicModelManager.TotalCoreBytes,
                    0.0,
                    [],
                    "Connection timed out while downloading Supertonic 3.");
                vm.RefreshSupertonicModelStatus();
                FlushDispatcher(view);

                foreach ((int width, int height) in new[] { (1280, 800), (560, 800) })
                {
                    VisualFixture.RenderPng(view, width, height);
                    scroll.ScrollToVerticalOffset(width < 640 ? 290 : 210);
                    RenderAndMaybeSave(view, width, height, $"supertonic-error-{width}x{height}.png");
                    AssertNoHorizontalOverflowOrClipping(view, width);

                    Assert.Equal(Visibility.Visible, retryButton.Visibility);
                    Assert.Equal(Visibility.Visible, errorText.Visibility);
                    Assert.Equal("Connection timed out while downloading Supertonic 3.", errorText.Text);
                }
            });
        });
    }

    [Fact]
    public void SettingsView_system_and_health_engine_status_card_renders_supertonic_cpu_cleanly()
    {
        StaTestApplication.RunOnSta(() =>
        {
            RunWithBindingTrace(() =>
            {
                var config = new PocketTtsFakeConfigService(SettingsHarness.CreateConfig(view =>
                {
                    view.Tts.Engine = TtsEngineCatalog.Supertonic;
                    view.Tts.SupertonicVoice = "F1";
                }));
                var devices = new FakeAudioDeviceService(SettingsHarness.CreateDevices());
                using ToastService toasts = SettingsHarness.CreateToasts();
                using var vm = new SettingsViewModel(
                    new ImmediateUiDispatcher(),
                    toasts,
                    config,
                    devices,
                    autoSaveDebounceDelay: TimeSpan.Zero,
                    pocketTtsModelManager: new FakePocketTtsModelManager(),
                    supertonicModelManager: new FakeSupertonicModelManager());
                vm.EnsureLoadedAsync().GetAwaiter().GetResult();
                vm.Update(SettingsHarness.CreateSnapshot(
                    engine: SettingsHarness.CreateEngine(ttsReady: true, ttsVoice: "F1") with
                    {
                        TtsEngine = TtsEngineCatalog.Supertonic,
                        TtsDevice = "cpu",
                    }));
                vm.OpenSection(SettingsSection.SystemAndHealth);

                var view = new SettingsView { DataContext = vm };
                foreach ((int width, int height) in new[] { (1280, 800), (560, 800) })
                {
                    RenderAndMaybeSave(view, width, height, $"system-health-supertonic-{width}x{height}.png");
                    AssertNoHorizontalOverflowOrClipping(view, width);
                }

                EngineStatusCard card = Assert.Single(FindVisualChildren<EngineStatusCard>(view));
                List<string> cardTexts = FindVisualChildren<TextBlock>(card)
                    .Where(block => block.Visibility == Visibility.Visible)
                    .Select(block => block.Text)
                    .ToList();
                Assert.Contains("Supertonic 3 \u00B7 CPU", cardTexts);
                Assert.Contains("F1", cardTexts);
                Assert.Contains("Ready", cardTexts);
                Assert.Contains("STT: CUDA \u00B7 TTS: CPU", cardTexts);
            });
        });
    }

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

    private static FrameworkElement FindEngineRowContainer(ItemsControl rowsControl, string engineKey)
    {
        for (int index = 0; index < rowsControl.Items.Count; index++)
        {
            if (rowsControl.Items[index] is TtsEngineRowViewModel row
                && string.Equals(row.EngineKey, engineKey, StringComparison.Ordinal))
            {
                return Assert.IsAssignableFrom<FrameworkElement>(
                    rowsControl.ItemContainerGenerator.ContainerFromIndex(index));
            }
        }

        throw new InvalidOperationException($"Engine row container not found for '{engineKey}'.");
    }

    private static T FindNamedChild<T>(DependencyObject root, string name) where T : FrameworkElement =>
        FindVisualChildren<T>(root)
            .First(element => string.Equals(element.Name, name, StringComparison.Ordinal));

    private static Slider FindSliderByName(DependencyObject root, string automationName) =>
        FindVisualChildren<Slider>(root)
            .Single(slider => AutomationProperties.GetName(slider) == automationName);

    private static ComboBox FindComboByName(DependencyObject root, string automationName) =>
        FindVisualChildren<ComboBox>(root)
            .Single(combo => AutomationProperties.GetName(combo) == automationName);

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
        FlushDispatcher(element);
    }

    private static void FlushDispatcher(UIElement element)
    {
        element.Dispatcher.Invoke(static () => { }, DispatcherPriority.Background);
        element.UpdateLayout();
    }

    private static void AssertNoHorizontalOverflowOrClipping(SettingsView view, int width)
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

                if (child is Button button)
                {
                    double desiredInnerWidth = Math.Max(0, button.DesiredSize.Width - button.Margin.Left - button.Margin.Right);
                    Assert.True(
                        button.ActualWidth + 1.0 >= desiredInnerWidth,
                        $"Width {width}: button '{button.Name}' clipped ({button.ActualWidth:0.0} < {desiredInnerWidth:0.0}).");
                }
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
