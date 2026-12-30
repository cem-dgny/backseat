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

public sealed class PocketTtsSettingsViewStaTests
{
    private const string SnapshotDirEnvVar = "BACKSEAT_POCKET_TTS_SNAPSHOT_DIR";

    [Fact]
    public void SettingsView_voice_and_audio_renders_model_table_and_all_pocket_tts_states_cleanly()
    {
        StaTestApplication.RunOnSta(() =>
        {
            RunWithBindingTrace(() =>
            {
                var manager = new FakePocketTtsModelManager();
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
                    pocketTtsModelManager: manager);
                vm.EnsureLoadedAsync().GetAwaiter().GetResult();
                vm.Update(SettingsHarness.CreateSnapshot(
                    engine: SettingsHarness.CreateEngine(ttsReady: true, ttsVoice: "af_heart")));
                vm.OpenSection(SettingsSection.VoiceAndAudio);

                var view = new SettingsView { DataContext = vm };
                Assert.Null(view.FindName("AdvancedExpander"));
                var ttsDeviceRow = Assert.IsType<SettingRowControl>(view.FindName("TtsDeviceRow"));
                var zonosOptionsCard = Assert.IsType<StackPanel>(view.FindName("ZonosOptionsCard"));

                var tableHeader = Assert.IsType<Grid>(view.FindName("VoiceEngineTableHeader"));
                var rowsControl = Assert.IsType<ItemsControl>(view.FindName("VoiceEngineRowsItemsControl"));
                var engineUsage = Assert.IsType<TextBlock>(view.FindName("TtsEngineSystemUsageText"));
                var kokoroCombo = Assert.IsType<ComboBox>(view.FindName("KokoroVoiceCombo"));
                var kokoroHost = Assert.IsType<Grid>(kokoroCombo.Parent);
                var curatedCombo = Assert.IsType<ComboBox>(view.FindName("CuratedVoiceCombo"));
                var speedRow = Assert.IsType<SettingRowControl>(view.FindName("TtsSpeedRow"));
                var scroll = Assert.IsType<ScrollViewer>(view.FindName("ContentScroll"));

                VisualFixture.RenderPng(view, 1280, 800);
                FrameworkElement kokoroRowEl = FindEngineRowContainer(rowsControl, TtsEngineCatalog.Kokoro);
                FrameworkElement pocketRowEl = FindEngineRowContainer(rowsControl, TtsEngineCatalog.PocketTts);
                var kokoroCompactMeta = FindNamedChild<TextBlock>(kokoroRowEl, "EngineCompactMeta");
                var pocketCompactMeta = FindNamedChild<TextBlock>(pocketRowEl, "EngineCompactMeta");
                var kokoroInUse = FindNamedChild<StackPanel>(kokoroRowEl, "EngineInUseBadge");
                var useKokoroButton = FindNamedChild<Button>(kokoroRowEl, "EngineUseButton");
                var pocketInUse = FindNamedChild<StackPanel>(pocketRowEl, "EngineInUseBadge");
                var usePocketButton = FindNamedChild<Button>(pocketRowEl, "EngineUseButton");
                var downloadButton = FindNamedChild<Button>(pocketRowEl, "EngineDownloadButton");
                var cancelButton = FindNamedChild<Button>(pocketRowEl, "EngineCancelDownloadButton");
                var retryButton = FindNamedChild<Button>(pocketRowEl, "EngineRetryDownloadButton");
                var downloadingPanel = FindNamedChild<StackPanel>(pocketRowEl, "EngineDownloadingPanel");
                var readyPanel = FindNamedChild<StackPanel>(pocketRowEl, "EngineReadyPanel");
                var readyText = FindNamedChild<TextBlock>(pocketRowEl, "EngineReadyText");
                var errorText = FindNamedChild<TextBlock>(pocketRowEl, "EngineErrorText");
                var progressBar = FindNamedChild<ProgressBar>(pocketRowEl, "EngineDownloadProgressBar");

                // 1. Kokoro active + Pocket TTS NotDownloaded
                foreach ((int width, int height) in new[] { (1280, 800), (560, 800) })
                {
                    VisualFixture.RenderPng(view, width, height);
                    scroll.ScrollToVerticalOffset(width < 640 ? 270 : 210);
                    RenderAndMaybeSave(view, width, height, $"voice-audio-kokoro-{width}x{height}.png");
                    AssertNoHorizontalOverflow(view, width);

                    Assert.Equal(TtsEngineCatalog.KokoroSystemUsageSummary, engineUsage.Text);
                    Assert.Equal(width < 640 ? Visibility.Collapsed : Visibility.Visible, tableHeader.Visibility);
                    Assert.Equal(width < 640 ? Visibility.Visible : Visibility.Collapsed, kokoroCompactMeta.Visibility);
                    Assert.Equal(width < 640 ? Visibility.Visible : Visibility.Collapsed, pocketCompactMeta.Visibility);
                    Assert.Equal(Visibility.Visible, kokoroInUse.Visibility);
                    Assert.Equal(Visibility.Collapsed, useKokoroButton.Visibility);
                    Assert.Equal(Visibility.Visible, downloadButton.Visibility);
                    Assert.Equal(Visibility.Collapsed, pocketInUse.Visibility);
                    Assert.Equal(Visibility.Collapsed, usePocketButton.Visibility);
                    Assert.Equal(Visibility.Visible, kokoroHost.Visibility);
                    Assert.Equal(Visibility.Collapsed, curatedCombo.Visibility);
                    Assert.True(FindSliderByName(view, "TTS speed").IsEnabled);
                    Assert.Equal(Visibility.Visible, ttsDeviceRow.Visibility);
                    Assert.Equal(Visibility.Collapsed, zonosOptionsCard.Visibility);
                    Assert.True(FindComboByName(view, "Text-to-speech device").IsEnabled);
                }

                // 2. Pocket TTS selected while NotDownloaded
                vm.TtsEngine = TtsEngineCatalog.PocketTts;
                PumpUntilCompleted(view, vm.FlushPendingSaveAsync());

                foreach ((int width, int height) in new[] { (1280, 800), (560, 800) })
                {
                    VisualFixture.RenderPng(view, width, height);
                    scroll.ScrollToVerticalOffset(width < 640 ? 270 : 210);
                    RenderAndMaybeSave(view, width, height, $"voice-audio-pocket-not-downloaded-{width}x{height}.png");
                    AssertNoHorizontalOverflow(view, width);

                    Assert.Equal(TtsEngineCatalog.PocketSystemUsageSummary, engineUsage.Text);
                    Assert.Equal(Visibility.Collapsed, kokoroInUse.Visibility);
                    Assert.Equal(Visibility.Visible, useKokoroButton.Visibility);
                    Assert.Equal(Visibility.Visible, downloadButton.Visibility);
                    Assert.Equal(Visibility.Collapsed, downloadingPanel.Visibility);
                    Assert.Equal(Visibility.Collapsed, readyPanel.Visibility);
                    Assert.Equal(Visibility.Collapsed, errorText.Visibility);
                    Assert.Equal(Visibility.Collapsed, kokoroHost.Visibility);
                    Assert.Equal(Visibility.Visible, curatedCombo.Visibility);
                    Assert.Equal(10, curatedCombo.Items.Count);
                    Assert.False(FindSliderByName(view, "TTS speed").IsEnabled);
                    Assert.Equal(
                        "Applies to Kokoro-82M, Supertonic 3, and ZONOS3-Mini only. Pocket TTS uses natural voice pacing.",
                        speedRow.Description);
                    Assert.Equal(Visibility.Collapsed, ttsDeviceRow.Visibility);
                    Assert.Equal(Visibility.Collapsed, zonosOptionsCard.Visibility);

                    scroll.ScrollToEnd();
                    RenderAndMaybeSave(view, width, height, $"voice-audio-pocket-advanced-{width}x{height}.png");
                    AssertNoHorizontalOverflow(view, width);
                }

                // 3. Pocket TTS Downloading (42%)
                var downloadGate = new TaskCompletionSource<PocketTtsModelStatus>(
                    TaskCreationOptions.RunContinuationsAsynchronously);
                IProgress<double>? capturedProgress = null;
                manager.EnsureCoreHandler = (progress, ct) =>
                {
                    capturedProgress = progress;
                    ct.Register(() => downloadGate.TrySetCanceled(ct));
                    return downloadGate.Task;
                };

                Task inFlight = vm.DownloadPocketTtsCommand.ExecuteAsync();
                capturedProgress!.Report(0.42);
                FlushDispatcher(view);

                foreach ((int width, int height) in new[] { (1280, 800), (560, 800) })
                {
                    VisualFixture.RenderPng(view, width, height);
                    scroll.ScrollToVerticalOffset(width < 640 ? 270 : 210);
                    RenderAndMaybeSave(view, width, height, $"voice-audio-pocket-downloading-{width}x{height}.png");
                    AssertNoHorizontalOverflow(view, width);

                    Assert.Equal(Visibility.Visible, downloadingPanel.Visibility);
                    Assert.Equal(Visibility.Visible, cancelButton.Visibility);
                    Assert.Equal(Visibility.Collapsed, downloadButton.Visibility);
                    Assert.Equal(Visibility.Collapsed, readyPanel.Visibility);
                    Assert.Equal(Visibility.Collapsed, errorText.Visibility);
                    Assert.Equal(0.42, progressBar.Value, 3);
                }

                // 4. Pocket TTS Ready + In use
                var readyStatus = new PocketTtsModelStatus(
                    PocketTtsDownloadState.Ready,
                    true,
                    FakePocketTtsModelManager.TotalCoreBytes,
                    FakePocketTtsModelManager.TotalCoreBytes,
                    1.0,
                    ["alba"]);
                manager.Status = readyStatus;
                downloadGate.SetResult(readyStatus);
                PumpUntilCompleted(view, inFlight);

                foreach ((int width, int height) in new[] { (1280, 800), (560, 800) })
                {
                    VisualFixture.RenderPng(view, width, height);
                    scroll.ScrollToVerticalOffset(width < 640 ? 270 : 210);
                    RenderAndMaybeSave(view, width, height, $"voice-audio-pocket-ready-{width}x{height}.png");
                    AssertNoHorizontalOverflow(view, width);

                    Assert.Equal(Visibility.Visible, pocketInUse.Visibility);
                    Assert.Equal(Visibility.Visible, readyPanel.Visibility);
                    Assert.Equal(Visibility.Collapsed, downloadButton.Visibility);
                    Assert.Equal(Visibility.Collapsed, cancelButton.Visibility);
                    Assert.Equal(Visibility.Collapsed, downloadingPanel.Visibility);
                    Assert.Equal("Ready \u00B7 CPU, 0 MB VRAM", readyText.Text);
                    Assert.True(Assert.IsType<Button>(view.FindName("TestVoiceButton")).IsEnabled);
                }

                // 5. Pocket TTS Error state
                manager.Status = new PocketTtsModelStatus(
                    PocketTtsDownloadState.Error,
                    false,
                    0,
                    FakePocketTtsModelManager.TotalCoreBytes,
                    0.0,
                    [],
                    "Connection timed out while downloading Pocket TTS.");
                vm.RefreshPocketTtsModelStatus();
                FlushDispatcher(view);

                foreach ((int width, int height) in new[] { (1280, 800), (560, 800) })
                {
                    VisualFixture.RenderPng(view, width, height);
                    scroll.ScrollToVerticalOffset(width < 640 ? 270 : 210);
                    RenderAndMaybeSave(view, width, height, $"voice-audio-pocket-error-{width}x{height}.png");
                    AssertNoHorizontalOverflow(view, width);

                    Assert.Equal(Visibility.Visible, retryButton.Visibility);
                    Assert.Equal(Visibility.Visible, errorText.Visibility);
                    Assert.Equal(Visibility.Collapsed, downloadingPanel.Visibility);
                    Assert.Equal(Visibility.Collapsed, readyPanel.Visibility);
                    Assert.Equal("Connection timed out while downloading Pocket TTS.", errorText.Text);
                }
            });
        });
    }

    [Fact]
    public void SettingsView_switching_engines_via_model_table_preserves_voices_without_restart()
    {
        StaTestApplication.RunOnSta(() =>
        {
            RunWithBindingTrace(() =>
            {
                var manager = new FakePocketTtsModelManager
                {
                    Status = new PocketTtsModelStatus(
                        PocketTtsDownloadState.Ready,
                        true,
                        FakePocketTtsModelManager.TotalCoreBytes,
                        FakePocketTtsModelManager.TotalCoreBytes,
                        1.0,
                        ["alba", "marius"]),
                };
                var config = new PocketTtsFakeConfigService(SettingsHarness.CreateConfig(view =>
                {
                    view.Tts.Engine = TtsEngineCatalog.Kokoro;
                    view.Tts.Voice = "af_bella";
                    view.Tts.PocketVoice = "alba";
                }));
                var devices = new FakeAudioDeviceService(SettingsHarness.CreateDevices());
                using ToastService toasts = SettingsHarness.CreateToasts();
                using var vm = new SettingsViewModel(
                    new ImmediateUiDispatcher(),
                    toasts,
                    config,
                    devices,
                    voiceCatalog: new FakeVoiceCatalog(),
                    autoSaveDebounceDelay: TimeSpan.Zero,
                    pocketTtsModelManager: manager);
                vm.EnsureLoadedAsync().GetAwaiter().GetResult();
                vm.Update(SettingsHarness.CreateSnapshot());
                vm.OpenSection(SettingsSection.VoiceAndAudio);

                var view = new SettingsView { DataContext = vm };
                VisualFixture.RenderPng(view, 1280, 800);

                var rowsControl = Assert.IsType<ItemsControl>(view.FindName("VoiceEngineRowsItemsControl"));
                FrameworkElement kokoroRowEl = FindEngineRowContainer(rowsControl, TtsEngineCatalog.Kokoro);
                FrameworkElement pocketRowEl = FindEngineRowContainer(rowsControl, TtsEngineCatalog.PocketTts);
                var usePocketButton = FindNamedChild<Button>(pocketRowEl, "EngineUseButton");
                var useKokoroButton = FindNamedChild<Button>(kokoroRowEl, "EngineUseButton");
                var kokoroCombo = Assert.IsType<ComboBox>(view.FindName("KokoroVoiceCombo"));
                var curatedCombo = Assert.IsType<ComboBox>(view.FindName("CuratedVoiceCombo"));
                var restartBanner = Assert.IsType<Border>(view.FindName("RestartBanner"));

                Assert.Equal(Visibility.Visible, usePocketButton.Visibility);
                Assert.Equal("af_bella", vm.TtsVoice);

                usePocketButton.Command!.Execute(null);
                PumpUntilCompleted(view, vm.FlushPendingSaveAsync());

                Assert.Equal(TtsEngineCatalog.PocketTts, vm.TtsEngine);
                Assert.Equal("af_bella", vm.Draft!.Tts.Voice);
                Assert.Equal("alba", curatedCombo.SelectedValue);
                Assert.Equal(Visibility.Collapsed, restartBanner.Visibility);

                curatedCombo.SelectedValue = "marius";
                PumpUntilCompleted(view, vm.FlushPendingSaveAsync());

                Assert.Equal("marius", vm.PocketTtsVoice);
                Assert.Equal("af_bella", vm.Draft.Tts.Voice);

                useKokoroButton.Command!.Execute(null);
                PumpUntilCompleted(view, vm.FlushPendingSaveAsync());

                Assert.Equal(TtsEngineCatalog.Kokoro, vm.TtsEngine);
                Assert.Equal("af_bella", vm.TtsVoice);
                Assert.Equal("af_bella", kokoroCombo.Text);
                Assert.Equal("marius", vm.PocketTtsVoice);
                Assert.Equal(Visibility.Collapsed, restartBanner.Visibility);
            });
        });
    }

    [Fact]
    public void SettingsView_system_and_health_engine_status_card_renders_pocket_tts_cpu()
    {
        StaTestApplication.RunOnSta(() =>
        {
            RunWithBindingTrace(() =>
            {
                var config = new PocketTtsFakeConfigService(SettingsHarness.CreateConfig(view =>
                {
                    view.Tts.Engine = TtsEngineCatalog.PocketTts;
                    view.Tts.PocketVoice = "alba";
                }));
                var devices = new FakeAudioDeviceService(SettingsHarness.CreateDevices());
                using ToastService toasts = SettingsHarness.CreateToasts();
                using var vm = new SettingsViewModel(
                    new ImmediateUiDispatcher(),
                    toasts,
                    config,
                    devices,
                    autoSaveDebounceDelay: TimeSpan.Zero,
                    pocketTtsModelManager: new FakePocketTtsModelManager());
                vm.EnsureLoadedAsync().GetAwaiter().GetResult();
                vm.Update(SettingsHarness.CreateSnapshot(
                    engine: SettingsHarness.CreateEngine(ttsReady: true, ttsVoice: "alba") with
                    {
                        TtsEngine = TtsEngineCatalog.PocketTts,
                        TtsDevice = "cpu",
                    }));
                vm.OpenSection(SettingsSection.SystemAndHealth);

                var view = new SettingsView { DataContext = vm };
                foreach ((int width, int height) in new[] { (1280, 800), (560, 800) })
                {
                    RenderAndMaybeSave(view, width, height, $"system-health-pocket-tts-{width}x{height}.png");
                    AssertNoHorizontalOverflow(view, width);
                }

                EngineStatusCard card = Assert.Single(FindVisualChildren<EngineStatusCard>(view));
                List<string> cardTexts = FindVisualChildren<TextBlock>(card)
                    .Where(block => block.Visibility == Visibility.Visible)
                    .Select(block => block.Text)
                    .ToList();
                Assert.Contains("Kyutai Pocket TTS \u00B7 CPU", cardTexts);
                Assert.Contains("alba", cardTexts);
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

    private static T FindNamedChild<T>(DependencyObject root, string name) where T : FrameworkElement
    {
        return FindVisualChildren<T>(root)
            .First(element => string.Equals(element.Name, name, StringComparison.Ordinal));
    }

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
