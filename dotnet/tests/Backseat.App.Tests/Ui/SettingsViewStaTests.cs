using System.Diagnostics;
using System.IO;
using System.Text;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using Backseat.App.Controls.Character;
using Backseat.App.Controls.Common;
using Backseat.App.Controls.Settings;
using Backseat.App.Infrastructure;
using Backseat.App.Tests.Infrastructure;
using Backseat.App.Themes;
using Backseat.App.ViewModels;
using Backseat.App.Views;
using Backseat.Core.Config;
using Backseat.Core.Contracts;
using Backseat.Core.Llm;
using Backseat.Core.Memory;
using Xunit;

namespace Backseat.App.Tests.Ui;

public sealed class SettingsViewStaTests
{
    [Fact]
    public void SettingsView_renders_legacy_rows_and_layout_at_wide_and_compact_widths()
    {
        StaTestApplication.RunOnSta(() =>
        {
            RunWithBindingTrace(() =>
            {
                (SettingsViewModel vm, _, _, _) = SettingsHarness.CreateLoaded();
                vm.Update(SettingsHarness.CreateSnapshot());
                vm.OpenSection(SettingsSection.AiAndModel);
                var view = new SettingsView { DataContext = vm };
                var maxDivider = Assert.IsType<Border>(view.FindName("MaxTurnsDivider"));
                var idleDivider = Assert.IsType<Border>(view.FindName("IdleResetDivider"));
                var maxRow = Assert.IsType<SettingRowControl>(view.FindName("MaxTurnsRow"));
                var idleRow = Assert.IsType<SettingRowControl>(view.FindName("IdleResetRow"));
                var compactAtDivider = Assert.IsType<Border>(view.FindName("CompactAtTurnsDivider"));
                var compactIdleDivider = Assert.IsType<Border>(view.FindName("CompactIdleDivider"));
                var compactAtRow = Assert.IsType<SettingRowControl>(view.FindName("CompactAtTurnsRow"));
                var compactIdleRow = Assert.IsType<SettingRowControl>(view.FindName("CompactIdleRow"));
                var subHeader = Assert.IsType<SubViewHeaderControl>(view.FindName("SubPageHeader"));
                var scroll = Assert.IsType<ScrollViewer>(view.FindName("ContentScroll"));
                Assert.Null(view.FindName("SaveChangesButton"));

                foreach ((int width, int height) in new[] { (1280, 800), (560, 800) })
                {
                    byte[] png = VisualFixture.RenderPng(view, width, height);
                    Assert.NotEmpty(png);

                    Assert.Equal(52, subHeader.ActualHeight, 1);
                    Assert.Equal(Visibility.Visible, scroll.Visibility);

                    Assert.True(vm.AutoCompact);
                    Assert.Equal(Visibility.Collapsed, maxDivider.Visibility);
                    Assert.Equal(Visibility.Collapsed, idleDivider.Visibility);
                    Assert.Equal(Visibility.Collapsed, maxRow.Visibility);
                    Assert.Equal(Visibility.Collapsed, idleRow.Visibility);
                    Assert.Equal(0, maxRow.ActualHeight);
                    Assert.Equal(0, idleRow.ActualHeight);
                    Assert.Equal(0, maxRow.DesiredSize.Height);
                    Assert.Equal(Visibility.Visible, compactAtDivider.Visibility);
                    Assert.Equal(Visibility.Visible, compactIdleDivider.Visibility);
                    Assert.Equal(Visibility.Visible, compactAtRow.Visibility);
                    Assert.Equal(Visibility.Visible, compactIdleRow.Visibility);
                    Assert.True(compactAtRow.ActualHeight > 0);
                    Assert.True(compactIdleRow.ActualHeight > 0);

                    AssertNoHorizontalOverflow(view, width);
                    Assert.True(
                        scroll.ExtentWidth <= scroll.ViewportWidth + 0.5,
                        $"Width {width}: extent {scroll.ExtentWidth} exceeded viewport {scroll.ViewportWidth}.");

                    vm.AutoCompact = false;
                    view.UpdateLayout();

                    Assert.Equal(Visibility.Visible, maxDivider.Visibility);
                    Assert.Equal(Visibility.Visible, idleDivider.Visibility);
                    Assert.Equal(Visibility.Visible, maxRow.Visibility);
                    Assert.Equal(Visibility.Visible, idleRow.Visibility);
                    Assert.True(maxRow.ActualHeight > 0);
                    Assert.True(idleRow.ActualHeight > 0);
                    Assert.Equal(Visibility.Collapsed, compactAtDivider.Visibility);
                    Assert.Equal(Visibility.Collapsed, compactIdleDivider.Visibility);
                    Assert.Equal(Visibility.Collapsed, compactAtRow.Visibility);
                    Assert.Equal(Visibility.Collapsed, compactIdleRow.Visibility);
                    Assert.Equal(0, compactAtRow.ActualHeight);
                    Assert.Equal(0, compactIdleRow.ActualHeight);
                    AssertNoHorizontalOverflow(view, width);
                    Assert.True(
                        scroll.ExtentWidth <= scroll.ViewportWidth + 0.5,
                        $"Width {width} (auto-compact off): extent {scroll.ExtentWidth} exceeded viewport {scroll.ViewportWidth}.");

                    vm.AutoCompact = true;
                    view.UpdateLayout();

                    Assert.Equal(Visibility.Collapsed, maxDivider.Visibility);
                    Assert.Equal(Visibility.Collapsed, idleDivider.Visibility);
                    Assert.Equal(Visibility.Collapsed, maxRow.Visibility);
                    Assert.Equal(Visibility.Collapsed, idleRow.Visibility);
                    Assert.Equal(Visibility.Visible, compactAtDivider.Visibility);
                    Assert.Equal(Visibility.Visible, compactIdleDivider.Visibility);
                    Assert.Equal(Visibility.Visible, compactAtRow.Visibility);
                    Assert.Equal(Visibility.Visible, compactIdleRow.Visibility);
                }
            });
        });
    }

    [Fact]
    public void SettingsView_shows_save_status_for_clean_pending_validation_and_immediate_changes()
    {
        StaTestApplication.RunOnSta(() =>
        {
            RunWithBindingTrace(() =>
            {
                (SettingsViewModel vm, FakeConfigService configService, _, _) = SettingsHarness.CreateLoaded(
                    autoSaveDebounceDelay: TimeSpan.FromHours(1));
                vm.Update(SettingsHarness.CreateSnapshot());
                var view = new SettingsView { DataContext = vm };
                VisualFixture.RenderPng(view, 1280, 800);

                Assert.Null(view.FindName("SaveChangesButton"));
                var status = Assert.IsType<TextBlock>(view.FindName("SaveStatusText"));
                var saveErrorBanner = Assert.IsType<ErrorBanner>(view.FindName("SaveErrorBanner"));
                Assert.Equal("Changes save automatically", status.Text);
                Assert.Equal(Visibility.Collapsed, saveErrorBanner.Visibility);

                vm.OpenSection(SettingsSection.VoiceAndAudio);
                vm.ChimesEnabled = false;
                FlushDispatcher(view);
                Assert.Equal("Saved", vm.SaveStatusText);
                Assert.Single(configService.Patches);

                vm.TtsSpeedText = "3.0";
                FlushDispatcher(view);
                Assert.Equal("Not saved", vm.SaveStatusText);
                Assert.Equal(Visibility.Visible, saveErrorBanner.Visibility);
                Assert.Equal("Changes not saved", saveErrorBanner.Title);
                Assert.Contains("0.5 and 2.0", saveErrorBanner.Message);
                Assert.Equal("Revert", saveErrorBanner.SecondaryActionText);
                var speedRow = FindVisibleSettingRow(view, "TTS speed");
                Assert.Contains("0.5 and 2.0", speedRow.Error);

                saveErrorBanner.SecondaryActionCommand!.Execute(null);
                FlushDispatcher(view);
                Assert.Equal("1.08", vm.TtsSpeedText);
                Assert.Equal("Saved", vm.SaveStatusText);
                Assert.Equal(Visibility.Collapsed, saveErrorBanner.Visibility);
                Assert.Null(speedRow.Error);
            });
        });
    }

    [Fact]
    public void SettingsView_shows_load_error_then_recovers_after_retry()
    {
        StaTestApplication.RunOnSta(() =>
        {
            RunWithBindingTrace(() =>
            {
                var configService = new FakeConfigService(SettingsHarness.CreateConfig());
                var deviceService = new FakeAudioDeviceService(SettingsHarness.CreateDevices())
                {
                    Handler = () => throw new InvalidOperationException("Server offline"),
                };
                using ToastService toasts = SettingsHarness.CreateToasts();
                var vm = new SettingsViewModel(new ImmediateUiDispatcher(), toasts, configService, deviceService);
                var view = new SettingsView { DataContext = vm };
                vm.EnsureLoadedAsync().GetAwaiter().GetResult();
                VisualFixture.RenderPng(view, 1280, 800);

                ErrorBanner? loadError = FindVisualChildren<ErrorBanner>(view)
                    .FirstOrDefault(banner => banner.Title == "Could not load settings");
                Assert.NotNull(loadError);
                Assert.Equal("Server offline", loadError!.Message);
                Assert.Contains("Retry", FindVisualChildren<Button>(loadError).Select(button => button.Content?.ToString()));
                var loadErrorPanel = Assert.IsType<StackPanel>(view.FindName("LoadErrorPanel"));
                Assert.Equal(Visibility.Visible, loadErrorPanel.Visibility);
                var scroll = Assert.IsType<ScrollViewer>(view.FindName("ContentScroll"));
                Assert.Equal(Visibility.Collapsed, scroll.Visibility);

                deviceService.Handler = null;
                vm.RetryCommand.ExecuteAsync().GetAwaiter().GetResult();
                VisualFixture.RenderPng(view, 1280, 800);

                Assert.Equal(Visibility.Collapsed, loadErrorPanel.Visibility);
                Assert.Equal(Visibility.Visible, scroll.Visibility);
            });
        });
    }

    [Fact]
    public void SettingsView_shows_save_error_banner_then_restart_banner()
    {
        StaTestApplication.RunOnSta(() =>
        {
            RunWithBindingTrace(() =>
            {
                (SettingsViewModel vm, FakeConfigService configService, _, _) = SettingsHarness.CreateLoaded();
                vm.Update(SettingsHarness.CreateSnapshot());
                var view = new SettingsView { DataContext = vm };
                VisualFixture.RenderPng(view, 1280, 800);

                var restartBanner = Assert.IsType<Border>(view.FindName("RestartBanner"));
                var saveErrorBanner = Assert.IsType<ErrorBanner>(view.FindName("SaveErrorBanner"));
                Assert.Equal(Visibility.Collapsed, restartBanner.Visibility);
                Assert.Equal(Visibility.Collapsed, saveErrorBanner.Visibility);

                const string message = "tts.speed must be between 0.5 and 2.0, got 9";
                configService.PatchHandler = _ => Task.FromException<ConfigPatchResult>(new ConfigValidationException(message));
                vm.TtsSpeedText = "1.5";
                vm.SaveCommand.ExecuteAsync().GetAwaiter().GetResult();
                view.UpdateLayout();

                Assert.Equal(Visibility.Visible, saveErrorBanner.Visibility);
                Assert.Equal("Could not save settings", saveErrorBanner.Title);
                Assert.Equal(message, saveErrorBanner.Message);
                Assert.Equal(Visibility.Collapsed, restartBanner.Visibility);
                Assert.Equal(message, vm.TtsSpeedError);

                ConfigView updated = SettingsHarness.CreateConfig(view2 => view2.Tts.Speed = 1.5);
                configService.PatchHandler = _ => Task.FromResult(new ConfigPatchResult
                {
                    Config = updated,
                    RestartRequired = ["poe2.enabled"],
                });
                vm.SaveCommand.ExecuteAsync().GetAwaiter().GetResult();
                view.UpdateLayout();

                Assert.Equal(Visibility.Collapsed, saveErrorBanner.Visibility);
                Assert.Equal(Visibility.Visible, restartBanner.Visibility);
                Assert.Contains(
                    FindVisualChildren<TextBlock>(restartBanner).Select(block => block.Text),
                    text => text.Contains("Path of Exile 2", StringComparison.Ordinal));
                var restartNow = Assert.IsType<Button>(view.FindName("RestartNowButton"));
                Assert.Equal("Restart now", restartNow.Content);
                Assert.Equal(Visibility.Visible, restartNow.Visibility);
            });
        });
    }

    [Fact]
    public void SettingsView_switches_silence_rows_and_inline_audio_controls_at_wide_and_compact_widths()
    {
        StaTestApplication.RunOnSta(() =>
        {
            RunWithBindingTrace(() =>
            {
                var audioTest = new FakeAudioTestService();
                var launcher = new FakeHotkeyDiagnosticsLauncher();
                (SettingsViewModel vm, _, _, _) = SettingsHarness.CreateLoaded(
                    audioTest: audioTest,
                    hotkeyDiagnostics: launcher);
                vm.Update(SettingsHarness.CreateSnapshot());
                vm.OpenSection(SettingsSection.VoiceAndAudio);
                var view = new SettingsView { DataContext = vm };
                Assert.Null(view.FindName("AdvancedExpander"));
                SettingRowControl silenceStopRow = Assert.IsType<SettingRowControl>(view.FindName("SilenceStopRow"));
                SettingRowControl silenceThresholdRow = Assert.IsType<SettingRowControl>(view.FindName("SilenceThresholdRow"));
                SettingRowControl minSpeechRow = Assert.IsType<SettingRowControl>(view.FindName("MinSpeechRow"));
                SettingRowControl noSpeechTimeoutRow = Assert.IsType<SettingRowControl>(view.FindName("NoSpeechTimeoutRow"));
                FrameworkElement silenceDetectorRow = Assert.IsType<Grid>(view.FindName("SilenceDetectorRow"));
                FrameworkElement vadThresholdRow = Assert.IsType<Grid>(view.FindName("VadThresholdRow"));
                FrameworkElement[] sharedRows = [silenceStopRow, minSpeechRow, noSpeechTimeoutRow];
                FrameworkElement[] detectorRows = [silenceDetectorRow, vadThresholdRow];
                var micButton = Assert.IsType<Button>(view.FindName("MicTestButton"));
                var chimeButton = Assert.IsType<Button>(view.FindName("PlayChimeButton"));
                var meterPanel = Assert.IsType<StackPanel>(view.FindName("MicTestMeterPanel"));
                var meterBar = Assert.IsType<ProgressBar>(view.FindName("MeterBar"));
                var meterHost = Assert.IsType<Grid>(view.FindName("MeterHost"));
                var marker = Assert.IsType<Border>(view.FindName("ThresholdMarker"));
                VisualFixture.RenderPng(view, 1280, 800);
                Assert.Equal("Test mic", micButton.Content);
                Assert.Equal("Test chime", chimeButton.Content);
                Assert.Equal("Test microphone", AutomationProperties.GetName(micButton));
                Assert.Equal("Play test chime", AutomationProperties.GetName(chimeButton));
                Assert.Single(FindVisualChildren<Button>(view), button => AutomationProperties.GetName(button) == "Test microphone");
                Assert.Single(FindVisualChildren<Button>(view), button => AutomationProperties.GetName(button) == "Play test chime");
                Assert.Single(FindVisualChildren<Button>(view), button => AutomationProperties.GetName(button) == "Test voice");

                foreach ((int width, int height) in new[] { (1280, 800), (560, 800) })
                {
                    byte[] png = VisualFixture.RenderPng(view, width, height);
                    Assert.NotEmpty(png);

                    Assert.NotNull(FindVisibleSettingRow(view, "Speak typed replies"));
                    Assert.Equal(Visibility.Collapsed, meterPanel.Visibility);
                    Assert.Equal(3, meterBar.Height, 1);

                    foreach (FrameworkElement row in sharedRows.Concat(detectorRows).Append(silenceThresholdRow))
                    {
                        Assert.Equal(Visibility.Collapsed, row.Visibility);
                        Assert.Equal(0, row.ActualHeight);
                    }

                    AssertNoHorizontalOverflow(view, width);
                    var scroll = Assert.IsType<ScrollViewer>(view.FindName("ContentScroll"));
                    Assert.True(
                        scroll.ExtentWidth <= scroll.ViewportWidth + 0.5,
                        $"Width {width} (hold): extent {scroll.ExtentWidth} exceeded viewport {scroll.ViewportWidth}.");

                    vm.RecordingMode = "tap_silence";
                    view.UpdateLayout();

                    foreach (FrameworkElement row in sharedRows.Concat(detectorRows))
                    {
                        Assert.Equal(Visibility.Visible, row.Visibility);
                        Assert.True(row.ActualHeight > 0);
                    }

                    Assert.Equal(Visibility.Collapsed, silenceThresholdRow.Visibility);
                    Assert.Equal(0, silenceThresholdRow.ActualHeight);
                    Assert.Equal(Visibility.Collapsed, meterPanel.Visibility);
                    AssertNoHorizontalOverflow(view, width);
                    Assert.True(
                        scroll.ExtentWidth <= scroll.ViewportWidth + 0.5,
                        $"Width {width} (tap vad): extent {scroll.ExtentWidth} exceeded viewport {scroll.ViewportWidth}.");

                    vm.SilenceDetector = "rms";
                    view.UpdateLayout();
                    Assert.Equal(Visibility.Visible, silenceThresholdRow.Visibility);
                    Assert.True(silenceThresholdRow.ActualHeight > 0);
                    Assert.Equal(Visibility.Collapsed, vadThresholdRow.Visibility);
                    Assert.Equal(Visibility.Visible, silenceDetectorRow.Visibility);
                    Assert.Equal(Visibility.Collapsed, meterPanel.Visibility);
                    AssertNoHorizontalOverflow(view, width);
                    Assert.True(
                        scroll.ExtentWidth <= scroll.ViewportWidth + 0.5,
                        $"Width {width} (tap rms): extent {scroll.ExtentWidth} exceeded viewport {scroll.ViewportWidth}.");

                    vm.SilenceThresholdRmsText = "0.015";
                    vm.ToggleMicTestCommand.Execute(null);
                    view.UpdateLayout();
                    Assert.Equal("Stop", micButton.Content);
                    Assert.Equal(Visibility.Visible, meterPanel.Visibility);
                    Assert.Equal(Visibility.Visible, marker.Visibility);
                    Assert.True(meterHost.ActualWidth > 0);
                    double expectedLeft = Math.Max(0, meterHost.ActualWidth - marker.Width) * vm.SilenceThresholdMarkerFraction;
                    Assert.Equal(expectedLeft, marker.Margin.Left, 0.5);
                    audioTest.LevelCallback!(0.05f);
                    view.UpdateLayout();
                    Assert.Equal("0.050", vm.MicTestLevelText);
                    Assert.Contains(FindVisualChildren<TextBlock>(view), block => block.Text == "0.050");
                    Assert.Equal(0.25, vm.MicTestBarFraction, 6);
                    Assert.Equal(0.25, meterBar.Value, 6);
                    vm.StopMicTest();
                    view.UpdateLayout();
                    Assert.Equal("Test mic", micButton.Content);
                    Assert.Equal(Visibility.Collapsed, meterPanel.Visibility);
                    Assert.Contains(FindVisualChildren<TextBlock>(view), block => block.Text == "--");

                    vm.SilenceDetector = "vad";
                    vm.RecordingMode = "hold";
                    view.UpdateLayout();
                    foreach (FrameworkElement row in sharedRows.Concat(detectorRows).Append(silenceThresholdRow))
                    {
                        Assert.Equal(Visibility.Collapsed, row.Visibility);
                        Assert.Equal(0, row.ActualHeight);
                    }

                    Assert.Equal(Visibility.Collapsed, meterPanel.Visibility);
                    AssertNoHorizontalOverflow(view, width);
                }

                vm.OpenSection(SettingsSection.SystemAndHealth);
                VisualFixture.RenderPng(view, 1280, 800);
                SettingRowControl minimizeRow = FindVisibleSettingRow(view, "Minimize to tray");
                SettingRowControl closeRow = FindVisibleSettingRow(view, "Close to tray");
                Assert.True(minimizeRow.ActualHeight > 0);
                Assert.True(closeRow.ActualHeight > 0);

                vm.OpenSection(SettingsSection.Hotkeys);
                VisualFixture.RenderPng(view, 1280, 800);
                var testHotkeys = Assert.IsType<Button>(view.FindName("TestHotkeysButton"));
                Assert.Equal(Visibility.Visible, testHotkeys.Visibility);
                Assert.True(testHotkeys.IsEnabled);
                Assert.Equal("Test hotkeys", testHotkeys.Content);
            });
        });
    }

    [Fact]
    public void SettingsView_renders_vad_rows_and_readiness_label_without_binding_errors_or_overflow()
    {
        StaTestApplication.RunOnSta(() =>
        {
            RunWithBindingTrace(() =>
            {
                var vad = new FakeVoiceActivityDetector { IsReady = true };
                (SettingsViewModel vm, _, _, _) = SettingsHarness.CreateLoaded(
                    configureConfig: view => view.Audio.RecordingMode = "tap_silence",
                    vad: vad);
                vm.OpenSection(SettingsSection.VoiceAndAudio);
                var view = new SettingsView { DataContext = vm };
                Assert.Null(view.FindName("AdvancedExpander"));
                var detectorRow = Assert.IsType<Grid>(view.FindName("SilenceDetectorRow"));
                var vadRow = Assert.IsType<Grid>(view.FindName("VadThresholdRow"));
                var vadErrorText = Assert.IsType<TextBlock>(view.FindName("VadThresholdErrorText"));
                var rmsRow = Assert.IsType<SettingRowControl>(view.FindName("SilenceThresholdRow"));
                var scroll = Assert.IsType<ScrollViewer>(view.FindName("ContentScroll"));

                foreach ((int width, int height) in new[] { (1280, 800), (560, 800) })
                {
                    byte[] png = VisualFixture.RenderPng(view, width, height);
                    Assert.NotEmpty(png);

                    ComboBox detectorCombo = FindVisualChildren<ComboBox>(view)
                        .Single(box => AutomationProperties.GetName(box) == "Voice detector");
                    AssertSelectedComboText(view, "Voice detector", "Silero VAD (ignores keyboard noise)");
                    Assert.Contains(
                        "Silero VAD (ignores keyboard noise)",
                        detectorCombo.ToolTip?.ToString() ?? string.Empty,
                        StringComparison.Ordinal);
                    AssertComboSelectionNotClipped(detectorCombo);
                    Slider vadSlider = FindVisualChildren<Slider>(view)
                        .Single(slider => AutomationProperties.GetName(slider) == "Speech probability threshold");
                    Assert.Equal(0.10, vadSlider.Minimum, 9);
                    Assert.Equal(0.95, vadSlider.Maximum, 9);
                    Assert.Equal(0.05, vadSlider.TickFrequency, 9);
                    Assert.True(vadSlider.IsSnapToTickEnabled);
                    Assert.Contains(
                        FindVisualChildren<TextBlock>(vadRow),
                        block => block.Text == vm.VadThresholdLabel && block.Visibility == Visibility.Visible);

                    Assert.Equal(Visibility.Visible, detectorRow.Visibility);
                    Assert.True(detectorRow.ActualHeight > 0);
                    Assert.Equal(Visibility.Visible, vadRow.Visibility);
                    Assert.True(vadRow.ActualHeight > 0);
                    Assert.Equal(Visibility.Collapsed, rmsRow.Visibility);
                    Assert.Equal(0, rmsRow.ActualHeight);
                    TextBlock readiness = Assert.Single(
                        FindVisualChildren<TextBlock>(vadRow),
                        block => block.Text == "Silero VAD ready");
                    Assert.Equal(Visibility.Visible, readiness.Visibility);
                    Assert.Same(view.FindResource("TextMutedBrush"), readiness.Foreground);
                    AssertNoHorizontalOverflow(view, width);
                    Assert.True(
                        scroll.ExtentWidth <= scroll.ViewportWidth + 0.5,
                        $"Width {width} (tap vad): extent {scroll.ExtentWidth} exceeded viewport {scroll.ViewportWidth}.");
                }

                vm.VadThresholdText = "0.99";
                foreach ((int width, int height) in new[] { (1280, 800), (560, 800) })
                {
                    VisualFixture.RenderPng(view, width, height);
                    Assert.Equal("Enter probability between 0.1 and 0.95.", vadErrorText.Text);
                    Assert.Equal(Visibility.Visible, vadErrorText.Visibility);
                    Assert.True(vadRow.ActualHeight > 0);
                    AssertNoHorizontalOverflow(view, width);
                    Assert.True(
                        scroll.ExtentWidth <= scroll.ViewportWidth + 0.5,
                        $"Width {width} (vad error): extent {scroll.ExtentWidth} exceeded viewport {scroll.ViewportWidth}.");
                }

                vm.VadThresholdText = "0.5";
                vm.SilenceDetector = "rms";
                foreach ((int width, int height) in new[] { (1280, 800), (560, 800) })
                {
                    VisualFixture.RenderPng(view, width, height);
                    Assert.Equal(Visibility.Visible, detectorRow.Visibility);
                    Assert.Equal(Visibility.Visible, rmsRow.Visibility);
                    Assert.True(rmsRow.ActualHeight > 0);
                    Assert.Equal(Visibility.Collapsed, vadRow.Visibility);
                    Assert.Equal(0, vadRow.ActualHeight);
                    AssertNoHorizontalOverflow(view, width);
                    Assert.True(
                        scroll.ExtentWidth <= scroll.ViewportWidth + 0.5,
                        $"Width {width} (tap rms): extent {scroll.ExtentWidth} exceeded viewport {scroll.ViewportWidth}.");
                }
            });
        });
    }

    [Fact]
    public async Task SettingsViewModel_Dispose_cancels_and_disposes_in_flight_vad_warmup()
    {
        var started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var canceled = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var vad = new CancellationAwareVoiceActivityDetector(started, canceled);
        (SettingsViewModel vm, _, _, _) = SettingsHarness.CreateLoaded(vad: vad);

        vm.RecordingMode = "tap_silence";
        await started.Task.WaitAsync(TimeSpan.FromSeconds(5));

        vm.Dispose();

        await canceled.Task.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.Equal(1, vad.EnsureReadyCalls);
        Assert.False(vad.IsReady);
        vm.Dispose();
    }

    [Fact]
    public void SettingsView_combo_selected_text_shows_friendly_labels_never_record_syntax()
    {
        StaTestApplication.RunOnSta(() =>
        {
            RunWithBindingTrace(() =>
            {
                (SettingsViewModel vm, _, _, _) = SettingsHarness.CreateLoaded();
                vm.Update(SettingsHarness.CreateSnapshot());
                vm.OpenSection(SettingsSection.VoiceAndAudio);
                var view = new SettingsView { DataContext = vm };

                foreach ((int width, int height) in new[] { (1280, 800), (560, 800) })
                {
                    vm.OpenSection(SettingsSection.VoiceAndAudio);
                    vm.RecordingMode = "hold";
                    vm.SelectedInputDevice = SettingsViewModel.DefaultDeviceSentinel;
                    vm.SelectedOutputDevice = SettingsViewModel.DefaultDeviceSentinel;
                    VisualFixture.RenderPng(view, width, height);

                    AssertSelectedComboText(view, "Input microphone", "Default");
                    AssertSelectedComboText(view, "Output headset", "Default");
                    AssertSelectedComboText(view, "Recording mode", "Hold to talk");

                    vm.OpenSection(SettingsSection.AiAndModel);
                    vm.Model = "gemini-4-neon-low";
                    vm.Effort = "";
                    VisualFixture.RenderPng(view, width, height);
                    AssertSelectedComboText(view, "Model", "Gemini Neon (Low)");
                    AssertSelectedComboText(view, "Reasoning effort", "Model default");

                    vm.Model = "gemini-pro-orchestrator-neon";
                    vm.Effort = "high";
                    view.UpdateLayout();
                    AssertSelectedComboText(view, "Reasoning effort", "High");

                    vm.OpenSection(SettingsSection.VoiceAndAudio);
                    vm.RecordingMode = "tap_silence";
                    vm.SelectedInputDevice = "Yeti Nano";
                    vm.SelectedOutputDevice = "Arctis Nova 7";
                    VisualFixture.RenderPng(view, width, height);

                    AssertSelectedComboText(view, "Input microphone", "Yeti Nano");
                    AssertSelectedComboText(view, "Output headset", "Arctis Nova 7");
                    AssertSelectedComboText(view, "Recording mode", "Tap to talk");
                    Assert.Equal("Yeti Nano", vm.Draft!.Audio.InputDevice);
                    Assert.Equal("Arctis Nova 7", vm.Draft.Audio.OutputDevice);

                    vm.SelectedInputDevice = SettingsViewModel.DefaultDeviceSentinel;
                    vm.SelectedOutputDevice = SettingsViewModel.DefaultDeviceSentinel;
                    view.UpdateLayout();
                    AssertSelectedComboText(view, "Input microphone", "Default");
                    AssertSelectedComboText(view, "Output headset", "Default");
                    Assert.Equal("", vm.Draft.Audio.InputDevice);
                    Assert.Equal("", vm.Draft.Audio.OutputDevice);
                }
            });
        });
    }

    [Fact]
    public void SettingsView_device_combos_keep_selection_and_label_after_save()
    {
        StaTestApplication.RunOnSta(() =>
        {
            RunWithBindingTrace(() =>
            {
                (SettingsViewModel vm, FakeConfigService configService, _, _) = SettingsHarness.CreateLoaded();
                vm.Update(SettingsHarness.CreateSnapshot());
                configService.PatchHandler = patch =>
                {
                    FakeConfigService.ApplyPatch(configService.View, patch);
                    return Task.FromResult(new ConfigPatchResult
                    {
                        Config = configService.View,
                        RestartRequired = [],
                    });
                };
                var view = new SettingsView { DataContext = vm };
                vm.OpenSection(SettingsSection.VoiceAndAudio);
                VisualFixture.RenderPng(view, 1280, 800);
                AssertDeviceCombo(view, "Output headset", "Default");

                vm.MinimizeToTray = true;
                vm.SaveCommand.ExecuteAsync().GetAwaiter().GetResult();
                FlushDispatcher(view);

                AssertDeviceCombo(view, "Input microphone", "Default");
                AssertDeviceCombo(view, "Output headset", "Default");
                Assert.Equal(SettingsViewModel.DefaultDeviceSentinel, vm.SelectedInputDevice);
                Assert.Equal(SettingsViewModel.DefaultDeviceSentinel, vm.SelectedOutputDevice);

                vm.SelectedInputDevice = "Yeti Nano";
                vm.SelectedOutputDevice = "Arctis Nova 7";
                view.UpdateLayout();
                AssertDeviceCombo(view, "Input microphone", "Yeti Nano");
                AssertDeviceCombo(view, "Output headset", "Arctis Nova 7");

                vm.MinimizeToTray = false;
                vm.SaveCommand.ExecuteAsync().GetAwaiter().GetResult();
                FlushDispatcher(view);

                AssertDeviceCombo(view, "Input microphone", "Yeti Nano");
                AssertDeviceCombo(view, "Output headset", "Arctis Nova 7");
                Assert.Equal("Yeti Nano", vm.InputDevice);
                Assert.Equal("Arctis Nova 7", vm.OutputDevice);

                vm.SelectedInputDevice = SettingsViewModel.DefaultDeviceSentinel;
                vm.SelectedOutputDevice = SettingsViewModel.DefaultDeviceSentinel;
                view.UpdateLayout();
                vm.MinimizeToTray = true;
                vm.SaveCommand.ExecuteAsync().GetAwaiter().GetResult();
                FlushDispatcher(view);

                AssertDeviceCombo(view, "Input microphone", "Default");
                AssertDeviceCombo(view, "Output headset", "Default");
                Assert.Equal("", vm.InputDevice);
                Assert.Equal("", vm.OutputDevice);
            });
        });
    }

    private static void AssertDeviceCombo(SettingsView view, string automationName, string expectedLabel)
    {
        ComboBox combo = FindVisualChildren<ComboBox>(view)
            .Single(box => AutomationProperties.GetName(box) == automationName);
        Assert.True(combo.SelectedIndex >= 0, $"{automationName} SelectedIndex was {combo.SelectedIndex}.");
        DeviceOption selected = Assert.IsType<DeviceOption>(combo.SelectedItem);
        Assert.Equal(expectedLabel, selected.Label);
        AssertSelectedComboText(view, automationName, expectedLabel);
    }

    private static void FlushDispatcher(SettingsView view)
    {
        view.Dispatcher.Invoke(() => { }, DispatcherPriority.ContextIdle);
        view.UpdateLayout();
    }

    private static void AssertSelectedComboText(SettingsView view, string automationName, string expectedLabel)
    {
        ComboBox combo = FindVisualChildren<ComboBox>(view)
            .Single(box => AutomationProperties.GetName(box) == automationName);
        string[] texts = FindVisualChildren<TextBlock>(combo)
            .Where(block => block.Visibility == Visibility.Visible)
            .Select(block => block.Text)
            .ToArray();
        Assert.Contains(expectedLabel, texts);
        Assert.DoesNotContain(texts, text => text.Contains("SettingOption {", StringComparison.Ordinal));
        Assert.DoesNotContain(texts, text => text.Contains("DeviceOption {", StringComparison.Ordinal));
    }

    [Fact]
    public void SettingsView_shows_effort_row_and_presets_without_restart_banner_after_model_and_effort_save()
    {
        StaTestApplication.RunOnSta(() =>
        {
            RunWithBindingTrace(() =>
            {
                (SettingsViewModel vm, FakeConfigService configService, _, _) = SettingsHarness.CreateLoaded();
                vm.Update(SettingsHarness.CreateSnapshot());
                vm.OpenSection(SettingsSection.AiAndModel);
                var view = new SettingsView { DataContext = vm };
                var effortRow = Assert.IsType<SettingRowControl>(view.FindName("EffortRow"));
                var scroll = Assert.IsType<ScrollViewer>(view.FindName("ContentScroll"));
                var restartBanner = Assert.IsType<Border>(view.FindName("RestartBanner"));

                foreach ((int width, int height) in new[] { (1280, 800), (560, 800) })
                {
                    VisualFixture.RenderPng(view, width, height);

                    Assert.Equal(Visibility.Visible, effortRow.Visibility);
                    Assert.True(effortRow.ActualHeight > 0);
                    AssertNoHorizontalOverflow(view, width);
                    Assert.True(
                        scroll.ExtentWidth <= scroll.ViewportWidth + 0.5,
                        $"Width {width}: extent {scroll.ExtentWidth} exceeded viewport {scroll.ViewportWidth}.");
                }

                ComboBox modelCombo = Assert.IsType<ComboBox>(view.FindName("ModelCombo"));
                Assert.True(modelCombo.IsEditable);
                Assert.False(modelCombo.IsTextSearchEnabled);
                Assert.Equal("Value", TextSearch.GetTextPath(modelCombo));
                Assert.Equal("Value", modelCombo.SelectedValuePath);
                Assert.Equal(23, modelCombo.Items.Count);
                Assert.Equal("gemini-4-neon-low", modelCombo.Text);
                AssertSelectedComboText(view, "Model", "Gemini Neon (Low)");
                ComboBox effortCombo = FindVisualChildren<ComboBox>(view)
                    .Single(combo => AutomationProperties.GetName(combo) == "Reasoning effort");
                Assert.Equal("Value", effortCombo.SelectedValuePath);
                Assert.Equal("Label", effortCombo.DisplayMemberPath);
                Assert.Equal(7, effortCombo.Items.Count);
                Assert.Equal(string.Empty, effortCombo.SelectedValue);

                vm.Model = "gemini-pro-orchestrator-neon";
                vm.Effort = "high";
                configService.PatchHandler = patch =>
                {
                    LlmConfigPatch llm = Assert.IsType<LlmConfigPatch>(patch.Llm);
                    Assert.Equal("gemini-pro-orchestrator-neon", llm.Model);
                    Assert.Equal("high", llm.Effort);
                    ConfigView updated = SettingsHarness.CreateConfig(view2 =>
                    {
                        view2.Llm.Model = "gemini-pro-orchestrator-neon";
                        view2.Llm.Effort = "high";
                    });
                    return Task.FromResult(new ConfigPatchResult { Config = updated, RestartRequired = [] });
                };

                vm.SaveCommand.ExecuteAsync().GetAwaiter().GetResult();
                view.UpdateLayout();

                Assert.Equal(Visibility.Collapsed, restartBanner.Visibility);
                Assert.False(vm.HasRestartRequired);
                Assert.Equal("gemini-pro-orchestrator-neon", vm.Model);
                Assert.Equal("high", vm.Effort);
                VisualFixture.RenderPng(view, 560, 800);
                AssertNoHorizontalOverflow(view, 560);
            });
        });
    }

    [Fact]
    public void SettingsView_stops_mic_test_when_hidden_unloaded_or_window_closed()
    {
        StaTestApplication.RunOnSta(() =>
        {
            RunWithBindingTrace(() =>
            {
                var audioTest = new FakeAudioTestService();
                (SettingsViewModel vm, _, _, _) = SettingsHarness.CreateLoaded(audioTest: audioTest);
                var view = new SettingsView { DataContext = vm };
                var window = new Window
                {
                    Content = view,
                    Width = 900,
                    Height = 700,
                };
                TestWindowPlacement.PositionOnSecondaryMonitor(window);

                try
                {
                    window.Show();
                    window.UpdateLayout();
                    vm.ToggleMicTestCommand.Execute(null);
                    Assert.True(vm.IsMicTesting);
                    int before = audioTest.StopCalls;
                    window.Hide();
                    window.UpdateLayout();
                    Assert.False(vm.IsMicTesting);
                    Assert.True(audioTest.StopCalls > before);

                    window.Show();
                    window.UpdateLayout();
                    vm.ToggleMicTestCommand.Execute(null);
                    Assert.True(vm.IsMicTesting);
                    before = audioTest.StopCalls;
                    window.Content = null;
                    Assert.False(vm.IsMicTesting);
                    Assert.True(audioTest.StopCalls > before);

                    window.Content = view;
                    window.UpdateLayout();
                    vm.ToggleMicTestCommand.Execute(null);
                    Assert.True(vm.IsMicTesting);
                    before = audioTest.StopCalls;
                    window.Close();
                    Assert.False(vm.IsMicTesting);
                    Assert.True(audioTest.StopCalls > before);
                }
                finally
                {
                    if (window.IsLoaded)
                    {
                        window.Close();
                    }
                }
            });
        });
    }

    [Fact]
    public void SettingsView_voice_picker_is_editable_selects_voice_ids_and_types_custom_ids_cleanly()
    {
        StaTestApplication.RunOnSta(() =>
        {
            RunWithBindingTrace(() =>
            {
                var catalog = new FakeVoiceCatalog();
                (SettingsViewModel vm, _, _, _) = SettingsHarness.CreateLoaded(
                    configureConfig: view => view.Tts.Voice = "configured_custom",
                    voiceCatalog: catalog);
                vm.Update(SettingsHarness.CreateSnapshot());
                vm.OpenSection(SettingsSection.VoiceAndAudio);
                var view = new SettingsView { DataContext = vm };

                foreach ((int width, int height) in new[] { (1280, 800), (560, 800) })
                {
                    VisualFixture.RenderPng(view, width, height);
                    AssertNoHorizontalOverflow(view, width);
                }

                ComboBox combo = FindVisualChildren<ComboBox>(view)
                    .Single(box => AutomationProperties.GetName(box) == "TTS voice");
                Assert.True(combo.IsEditable);
                Assert.False(combo.IsTextSearchEnabled);
                Assert.Equal("Id", TextSearch.GetTextPath(combo));
                Assert.Same(vm.VoiceOptions, combo.ItemsSource);
                Assert.Equal(4, combo.Items.Count);
                TextBox editor = FindVisualChildren<TextBox>(combo).Single();
                Assert.Equal("configured_custom", editor.Text);
                Assert.False(editor.Text.Contains("VoiceOption {", StringComparison.Ordinal));

                VoiceOption bella = vm.VoiceOptions.Single(option => option.Id == "af_bella");
                combo.SelectedItem = bella;
                view.UpdateLayout();

                Assert.Equal("af_bella", vm.TtsVoice);
                Assert.Equal("af_bella", editor.Text);
                Assert.False(editor.Text.Contains("VoiceOption {", StringComparison.Ordinal));

                editor.Text = "brand_new_voice";
                view.UpdateLayout();

                Assert.Equal("brand_new_voice", vm.TtsVoice);
                Assert.Equal("brand_new_voice", vm.Draft!.Tts.Voice);
                Assert.Contains(
                    vm.VoiceOptions,
                    option => option.Id == "brand_new_voice" && option.Label == "brand_new_voice (Custom voice)");
                Assert.Equal("brand_new_voice", editor.Text);
                Assert.False(editor.Text.Contains("VoiceOption {", StringComparison.Ordinal));
                AssertNoHorizontalOverflow(view, ViewWidth(view));
            });
        });
    }

    [Fact]
    public void SettingsView_shows_mute_toggle_and_binds_inline_test_voice_button_label_and_status()
    {
        StaTestApplication.RunOnSta(() =>
        {
            RunWithBindingTrace(() =>
            {
                var preview = new FakeVoicePreviewService();
                (SettingsViewModel vm, _, _, _) = SettingsHarness.CreateLoaded(
                    voicePreview: preview,
                    voiceCatalog: new FakeVoiceCatalog());
                vm.Update(SettingsHarness.CreateSnapshot(engine: SettingsHarness.CreateEngine(ttsReady: true)));
                vm.OpenSection(SettingsSection.VoiceAndAudio);
                var view = new SettingsView { DataContext = vm };
                VisualFixture.RenderPng(view, 1280, 800);

                Assert.Contains(
                    FindVisualChildren<CheckBox>(view),
                    box => AutomationProperties.GetName(box) == "Mute voice replies");
                Assert.Contains(
                    FindVisualChildren<SettingRowControl>(view),
                    row => row.Title == "Mute voice replies");

                Button testVoice = Assert.IsType<Button>(view.FindName("TestVoiceButton"));
                Assert.Equal("Test voice", testVoice.Content);
                Assert.Equal("Test voice", AutomationProperties.GetName(testVoice));
                Assert.True(testVoice.IsEnabled);

                preview.Handler = (_, ct) =>
                {
                    var tcs = new TaskCompletionSource<VoicePreviewResult>(
                        TaskCreationOptions.RunContinuationsAsynchronously);
                    ct.Register(() => tcs.TrySetCanceled(ct));
                    return tcs.Task;
                };
                _ = vm.ToggleVoicePreviewAsync();
                view.UpdateLayout();

                Assert.Equal("Stop test", testVoice.Content);
                TextBlock[] statusBlocks = FindVisualChildren<TextBlock>(view)
                    .Where(block => block.Text == "Playing voice preview")
                    .ToArray();
                Assert.NotEmpty(statusBlocks);
                Assert.All(statusBlocks, block => Assert.Equal(Visibility.Visible, block.Visibility));

                testVoice.Command!.Execute(null);
                view.UpdateLayout();

                Assert.Equal("Test voice", testVoice.Content);
                Assert.All(statusBlocks, block => Assert.Equal(Visibility.Collapsed, block.Visibility));
                VisualFixture.RenderPng(view, 560, 800);
                AssertNoHorizontalOverflow(view, 560);
            });
        });
    }

    [Fact]
    public void SettingsView_stops_voice_preview_when_hidden_unloaded_context_changed_or_window_closed()
    {
        StaTestApplication.RunOnSta(() =>
        {
            RunWithBindingTrace(() =>
            {
                var preview = new FakeVoicePreviewService();
                (SettingsViewModel vm, _, _, _) = SettingsHarness.CreateLoaded(
                    voicePreview: preview,
                    voiceCatalog: new FakeVoiceCatalog());
                var view = new SettingsView { DataContext = vm };
                var window = new Window
                {
                    Content = view,
                    Width = 900,
                    Height = 700,
                };
                TestWindowPlacement.PositionOnSecondaryMonitor(window);

                void StartPending()
                {
                    preview.Handler = (_, ct) =>
                    {
                        var tcs = new TaskCompletionSource<VoicePreviewResult>(
                            TaskCreationOptions.RunContinuationsAsynchronously);
                        ct.Register(() => tcs.TrySetCanceled(ct));
                        return tcs.Task;
                    };
                    _ = vm.ToggleVoicePreviewAsync();
                    Assert.True(vm.IsTestingVoice);
                }

                try
                {
                    window.Show();
                    window.UpdateLayout();
                    StartPending();
                    int before = preview.StopCalls;
                    window.Hide();
                    window.UpdateLayout();
                    Assert.False(vm.IsTestingVoice);
                    Assert.True(preview.StopCalls > before);

                    window.Show();
                    window.UpdateLayout();
                    StartPending();
                    before = preview.StopCalls;
                    window.Content = null;
                    Assert.False(vm.IsTestingVoice);
                    Assert.True(preview.StopCalls > before);

                    window.Content = view;
                    window.UpdateLayout();
                    StartPending();
                    before = preview.StopCalls;
                    window.Close();
                    Assert.False(vm.IsTestingVoice);
                    Assert.True(preview.StopCalls > before);
                }
                finally
                {
                    if (window.IsLoaded)
                    {
                        window.Close();
                    }
                }

                var preview2 = new FakeVoicePreviewService();
                (SettingsViewModel vm2, _, _, _) = SettingsHarness.CreateLoaded(
                    voicePreview: preview2,
                    voiceCatalog: new FakeVoiceCatalog());
                StartPending();
                int beforeContext = preview.StopCalls;
                view.DataContext = vm2;

                Assert.False(vm.IsTestingVoice);
                Assert.True(preview.StopCalls > beforeContext);
                Assert.Equal(0, preview2.StopCalls);
            });
        });
    }

    private static void AssertComboSelectionNotClipped(ComboBox combo)
    {
        var contentSite = Assert.IsType<ContentPresenter>(
            combo.Template.FindName("ContentSite", combo));
        TextBlock text = FindVisualChildren<TextBlock>(contentSite)
            .Single(block => block.Visibility == Visibility.Visible);
        var probe = new TextBlock
        {
            Text = text.Text,
            FontFamily = text.FontFamily,
            FontSize = text.FontSize,
            FontStyle = text.FontStyle,
            FontWeight = text.FontWeight,
            FontStretch = text.FontStretch,
        };
        probe.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
        Assert.True(
            contentSite.ActualWidth + 0.5 >= probe.DesiredSize.Width,
            $"Selection '{text.Text}' needs {probe.DesiredSize.Width:F1} px but ContentSite was {contentSite.ActualWidth:F1} px.");
    }

    private static double ViewWidth(FrameworkElement element) => element.ActualWidth > 0 ? element.ActualWidth : 560;

    [Fact]
    public void SettingsView_provider_row_renders_above_model_with_badge_tokens_and_no_overflow()
    {
        StaTestApplication.RunOnSta(() =>
        {
            RunWithBindingTrace(() =>
            {
                var detector = new FakeProviderDetector();
                detector.Map[LlmProviderCatalog.Agy] = new ProviderAvailability(
                    "agy",
                    "Antigravity (agy)",
                    true,
                    "C:\\bin\\agy.exe",
                    "Installed");
                detector.Map[LlmProviderCatalog.Claude] = new ProviderAvailability(
                    "claude",
                    "Claude Code (claude)",
                    false,
                    "",
                    "Not found on PATH");
                (SettingsViewModel vm, _, _, _) = SettingsHarness.CreateLoaded(providerDetector: detector);
                vm.Update(SettingsHarness.CreateSnapshot());
                vm.OpenSection(SettingsSection.AiAndModel);
                var view = new SettingsView { DataContext = vm };
                var providerRow = Assert.IsType<SettingRowControl>(view.FindName("ProviderRow"));

                foreach ((int width, int height) in new[] { (1280, 800), (560, 800) })
                {
                    VisualFixture.RenderPng(view, width, height);
                    FrameworkElement modelRow = Assert.IsType<Grid>(view.FindName("ModelRow"));
                    Assert.Equal(Visibility.Visible, providerRow.Visibility);
                    Assert.True(providerRow.ActualHeight > 0);
                    Rect providerBounds = providerRow.TransformToAncestor(view)
                        .TransformBounds(new Rect(0, 0, providerRow.ActualWidth, providerRow.ActualHeight));
                    Rect modelBounds = modelRow.TransformToAncestor(view)
                        .TransformBounds(new Rect(0, 0, modelRow.ActualWidth, modelRow.ActualHeight));
                    Assert.True(providerBounds.Bottom <= modelBounds.Top + 0.5, $"Provider row overlapped model row at {width}.");
                    Assert.Contains("Subscription CLI backend", providerRow.Description, StringComparison.Ordinal);
                    Assert.Contains("No API key needed", providerRow.Description, StringComparison.Ordinal);
                    AssertNoHorizontalOverflow(view, width);
                }

                ComboBox providerCombo = FindVisualChildren<ComboBox>(view)
                    .Single(combo => AutomationProperties.GetName(combo) == "Provider");
                Assert.Equal("Value", providerCombo.SelectedValuePath);
                Assert.Equal("Label", providerCombo.DisplayMemberPath);
                Assert.Equal(8, providerCombo.Items.Count);
                Assert.Equal("agy", providerCombo.SelectedValue);
                Assert.Equal("Choose your AI provider", providerCombo.ToolTip);

                TextBlock installedBadge = FindVisualChildren<TextBlock>(view)
                    .Single(block => block.Text == "Installed" && block.Visibility == Visibility.Visible);
                Assert.Equal(
                    ((SolidColorBrush)Application.Current.FindResource("StateReadyBrush")).Color,
                    Assert.IsType<SolidColorBrush>(installedBadge.Foreground).Color);
                Assert.Equal("Installed", AutomationProperties.GetItemStatus(installedBadge));

                vm.Provider = "claude";
                VisualFixture.RenderPng(view, 1280, 800);

                TextBlock missingBadge = FindVisualChildren<TextBlock>(view)
                    .Single(block => block.Text == "Not found on PATH" && block.Visibility == Visibility.Visible);
                Assert.Equal(
                    ((SolidColorBrush)Application.Current.FindResource("TextMutedBrush")).Color,
                    Assert.IsType<SolidColorBrush>(missingBadge.Foreground).Color);
                Assert.Equal("Not found on PATH", AutomationProperties.GetItemStatus(missingBadge));
                Assert.Equal("claude", providerCombo.SelectedValue);
                Assert.DoesNotContain(
                    FindVisualChildren<TextBlock>(view),
                    block => block.Text == "Installed" && block.Visibility == Visibility.Visible);
                AssertNoHorizontalOverflow(view, 1280);
                VisualFixture.RenderPng(view, 560, 800);
                AssertNoHorizontalOverflow(view, 560);
            });
        });
    }

    [Fact]
    public void SettingsView_provider_and_model_roll_back_and_save_disables_when_save_fails_after_cli_error()
    {
        StaTestApplication.RunOnSta(() =>
        {
            RunWithBindingTrace(() =>
            {
                var detector = new FakeProviderDetector();
                detector.Map[LlmProviderCatalog.Agy] = new ProviderAvailability(
                    "agy",
                    "Antigravity (agy)",
                    true,
                    "C:\\bin\\agy.exe",
                    "Installed");
                detector.Map[LlmProviderCatalog.Codex] = new ProviderAvailability(
                    "codex",
                    "Codex CLI (codex)",
                    false,
                    "",
                    "Not found on PATH");
                (SettingsViewModel vm, FakeConfigService configService, _, ToastService toasts) =
                    SettingsHarness.CreateLoaded(providerDetector: detector);
                try
                {
                    vm.Update(SettingsHarness.CreateSnapshot());
                    vm.OpenSection(SettingsSection.AiAndModel);
                    var view = new SettingsView { DataContext = vm };
                    VisualFixture.RenderPng(view, 1280, 800);

                    ComboBox providerCombo = FindVisualChildren<ComboBox>(view)
                        .Single(combo => AutomationProperties.GetName(combo) == "Provider");
                    ComboBox modelCombo = Assert.IsType<ComboBox>(view.FindName("ModelCombo"));
                    Assert.Null(view.FindName("SaveChangesButton"));
                    var saveStatus = Assert.IsType<TextBlock>(view.FindName("SaveStatusText"));
                    var saveErrorBanner = Assert.IsType<ErrorBanner>(view.FindName("SaveErrorBanner"));
                    Assert.Equal("agy", providerCombo.SelectedValue);
                    Assert.Equal("gemini-4-neon-low", modelCombo.Text);
                    Assert.Equal(Visibility.Collapsed, saveErrorBanner.Visibility);

                    const string message = "codex missing";
                    configService.PatchHandler = _ => Task.FromException<ConfigPatchResult>(
                        new InvalidOperationException(message));
                    vm.Provider = "codex";
                    FlushDispatcher(view);

                    Assert.Equal("agy", vm.Provider);
                    Assert.Equal("gemini-4-neon-low", vm.Model);
                    Assert.Equal("", vm.Effort);
                    Assert.False(vm.IsDirty);
                    Assert.False(vm.CanSave);
                    Assert.Equal("agy", providerCombo.SelectedValue);
                    Assert.Equal("gemini-4-neon-low", modelCombo.Text);
                    AssertSelectedComboText(view, "Model", "Gemini Neon (Low)");
                    Assert.Equal("Installed", vm.SelectedProviderStatusText);
                    Assert.Equal("Not saved", saveStatus.Text);
                    Assert.Equal(Visibility.Visible, saveErrorBanner.Visibility);
                    Assert.Equal(message, saveErrorBanner.Message);
                    Assert.Equal("Retry", saveErrorBanner.ActionText);
                    Assert.Equal("Revert", saveErrorBanner.SecondaryActionText);
                    Assert.Contains(
                        toasts.Toasts,
                        toast => toast.Message == "Could not save settings: " + message
                            && toast.Kind == ToastKind.Error);
                    AssertNoHorizontalOverflow(view, 1280);
                }
                finally
                {
                    toasts.Dispose();
                }
            });
        });
    }

    [Fact]
    public void SettingsView_model_and_effort_rows_are_provider_neutral()
    {
        StaTestApplication.RunOnSta(() =>
        {
            RunWithBindingTrace(() =>
            {
                (SettingsViewModel vm, _, _, _) = SettingsHarness.CreateLoaded();
                vm.Update(SettingsHarness.CreateSnapshot());
                vm.OpenSection(SettingsSection.AiAndModel);
                var view = new SettingsView { DataContext = vm };
                VisualFixture.RenderPng(view, 1280, 800);

                FrameworkElement modelRow = Assert.IsType<Grid>(view.FindName("ModelRow"));
                Assert.Contains(
                    FindVisualChildren<TextBlock>(modelRow),
                    block => block.Text == "Runs through your subscription CLI. No API key needed.");
                ComboBox modelCombo = Assert.IsType<ComboBox>(view.FindName("ModelCombo"));
                Assert.True(modelCombo.IsEditable);
                Assert.Equal("Pick a discovered model or type a custom model ID", modelCombo.ToolTip);
                Assert.Contains(
                    FindVisualChildren<TextBlock>(view),
                    block => block.Text == vm.ModelDisplayText && block.Visibility == Visibility.Visible);

                SettingRowControl effortRow = Assert.IsType<SettingRowControl>(view.FindName("EffortRow"));
                Assert.Equal(
                    "Optional reasoning effort override passed to the selected provider CLI. Leave on Model default when the model ID already includes an effort suffix.",
                    effortRow.Description);
                ComboBox effortCombo = FindVisualChildren<ComboBox>(view)
                    .Single(combo => AutomationProperties.GetName(combo) == "Reasoning effort");
                Assert.Equal("Pass effort to the selected provider when supported; Model default omits the flag", effortCombo.ToolTip);

                vm.Provider = "claude";
                FlushDispatcher(view);
                VisualFixture.RenderPng(view, 1280, 800);
                FlushDispatcher(view);

                Assert.Equal(3, modelCombo.Items.Count);
                Assert.Equal("sonnet", modelCombo.Text);
                Assert.Equal(
                    "Sonnet (latest)",
                    vm.ModelPresetOptions.Single(option => option.Value == "sonnet").Label);
                AssertSelectedComboText(view, "Model", "Sonnet (latest)");
            });
        });
    }

    [Fact]
    public void SettingsView_shows_model_discovery_refresh_status_and_effort_lock_state()
    {
        StaTestApplication.RunOnSta(() =>
        {
            RunWithBindingTrace(() =>
            {
                var discovery = new FakeLlmModelDiscoveryService();
                discovery.Handler = (provider, _, _) => Task.FromResult(SettingsHarness.CreateDiscoverySnapshot(
                    provider,
                    ("gemini-5-live", "Gemini 5 Live"),
                    ("gemini-5-live-mini", "Gemini 5 Live Mini")));
                (SettingsViewModel vm, _, _, _) = SettingsHarness.CreateLoaded(modelDiscovery: discovery);
                vm.Update(SettingsHarness.CreateSnapshot());
                vm.OpenSection(SettingsSection.AiAndModel);
                var view = new SettingsView { DataContext = vm };

                foreach ((int width, int height) in new[] { (1280, 800), (560, 800) })
                {
                    VisualFixture.RenderPng(view, width, height);
                    AssertNoHorizontalOverflow(view, width);
                }

                FrameworkElement modelRow = Assert.IsType<Grid>(view.FindName("ModelRow"));
                Button refreshButton = FindVisualChildren<Button>(modelRow)
                    .Single(button => AutomationProperties.GetName(button) == "Refresh models");
                Assert.Equal("Refresh", refreshButton.Content);
                Assert.True(refreshButton.IsEnabled);
                TextBlock statusText = FindVisualChildren<TextBlock>(modelRow)
                    .Single(block => AutomationProperties.GetName(block) == "Model discovery status");
                Assert.Equal("Live \u00b7 2 models", statusText.Text);
                Assert.Equal(Visibility.Visible, statusText.Visibility);
                discovery.RefreshCalls.Clear();
                refreshButton.Command!.Execute(null);
                Assert.Contains((LlmProviderCatalog.Agy, true), discovery.RefreshCalls);

                SettingRowControl effortRow = FindVisibleSettingRow(view, "Reasoning effort");
                ComboBox effortCombo = FindVisualChildren<ComboBox>(view)
                    .Single(combo => AutomationProperties.GetName(combo) == "Reasoning effort");
                Assert.False(effortCombo.IsEnabled);
                Assert.Null(effortRow.Error);
                Assert.Contains(
                    FindVisualChildren<TextBlock>(effortRow),
                    block => block.Text == "Built into selected model" && block.Visibility == Visibility.Visible);

                vm.Model = "gemini-4-pro";
                view.UpdateLayout();

                Assert.True(effortCombo.IsEnabled);
                Assert.DoesNotContain(
                    FindVisualChildren<TextBlock>(effortRow),
                    block => block.Text == "Built into selected model" && block.Visibility == Visibility.Visible);

                vm.Model = "gemini-4-neon-low";
                vm.Draft!.Llm.Effort = "high";
                vm.MinimizeToTray = true;
                view.UpdateLayout();

                Assert.NotNull(effortRow.Error);
                Assert.Contains(
                    FindVisualChildren<TextBlock>(effortRow),
                    block => block.Text == effortRow.Error && block.Visibility == Visibility.Visible);
            });
        });
    }

    [Fact]
    public void SettingsView_inline_voice_preview_button_hint_and_status_beside_tts_voice()
    {
        StaTestApplication.RunOnSta(() =>
        {
            RunWithBindingTrace(() =>
            {
                var preview = new FakeVoicePreviewService { CanPreview = false };
                (SettingsViewModel vm, _, _, _) = SettingsHarness.CreateLoaded(
                    voicePreview: preview,
                    voiceCatalog: new FakeVoiceCatalog());
                vm.OpenSection(SettingsSection.VoiceAndAudio);
                var view = new SettingsView { DataContext = vm };

                foreach ((int width, int height) in new[] { (1280, 800), (560, 800) })
                {
                    VisualFixture.RenderPng(view, width, height);
                    AssertNoHorizontalOverflow(view, width);
                }

                FrameworkElement voiceRow = Assert.IsType<Grid>(view.FindName("TtsVoiceRow"));
                Button previewButton = Assert.IsType<Button>(view.FindName("TestVoiceButton"));
                Assert.Contains(previewButton, FindVisualChildren<Button>(voiceRow));
                Assert.Equal("Test voice", AutomationProperties.GetName(previewButton));
                Assert.Same(vm.ToggleVoiceTestCommand, previewButton.Command);
                Assert.Equal("Test voice", previewButton.Content);
                TextBlock hint = FindVisualChildren<TextBlock>(voiceRow)
                    .Single(block => block.Text == "Voice engine is still loading...");
                Assert.Equal(Visibility.Visible, hint.Visibility);

                preview.CanPreview = true;
                vm.Update(SettingsHarness.CreateSnapshot(engine: SettingsHarness.CreateEngine(ttsReady: true)));
                FlushDispatcher(view);

                Assert.Equal(Visibility.Collapsed, hint.Visibility);
                Assert.True(previewButton.IsEnabled);

                preview.Handler = (_, ct) =>
                {
                    var tcs = new TaskCompletionSource<VoicePreviewResult>(
                        TaskCreationOptions.RunContinuationsAsynchronously);
                    ct.Register(() => tcs.TrySetCanceled(ct));
                    return tcs.Task;
                };
                previewButton.Command!.Execute(null);
                FlushDispatcher(view);

                Assert.True(vm.IsTestingVoice);
                Assert.Equal("Stop test", previewButton.Content);
                TextBlock status = FindVisualChildren<TextBlock>(voiceRow)
                    .Single(block => block.Text == "Playing voice preview");
                Assert.Equal(Visibility.Visible, status.Visibility);

                previewButton.Command!.Execute(null);
                FlushDispatcher(view);

                Assert.Equal("Test voice", previewButton.Content);
                Assert.Equal(Visibility.Collapsed, status.Visibility);
            });
        });
    }

    [Fact]
    public void SettingsView_model_combo_selects_catalog_values_and_accepts_custom_ids()
    {
        StaTestApplication.RunOnSta(() =>
        {
            RunWithBindingTrace(() =>
            {
                (SettingsViewModel vm, _, _, _) = SettingsHarness.CreateLoaded();
                vm.Update(SettingsHarness.CreateSnapshot());
                vm.OpenSection(SettingsSection.AiAndModel);
                var view = new SettingsView { DataContext = vm };
                VisualFixture.RenderPng(view, 1280, 800);

                ComboBox modelCombo = Assert.IsType<ComboBox>(view.FindName("ModelCombo"));
                Assert.True(modelCombo.IsEditable);
                Assert.Equal(23, modelCombo.Items.Count);

                SettingOption target = vm.ModelPresetOptions.Single(option => option.Value == "gemini-pro-orchestrator-neon");
                modelCombo.SelectedItem = target;
                view.UpdateLayout();

                Assert.Equal("gemini-pro-orchestrator-neon", vm.Model);
                Assert.Equal("gemini-pro-orchestrator-neon", modelCombo.Text);
                Assert.Equal(target.Label, vm.ModelDisplayText);
                AssertSelectedComboText(view, "Model", target.Label);
                Assert.False(vm.IsDirty);
                Assert.Equal("Saved", vm.SaveStatusText);

                TextBox editor = FindVisualChildren<TextBox>(modelCombo).Single();
                editor.Text = "custom-typed-model";
                view.UpdateLayout();

                Assert.Equal("custom-typed-model", vm.Model);
                Assert.True(vm.IsDirty);
                Assert.Equal("custom-typed-model", vm.Draft!.Llm.Model);
                Assert.Equal("custom-typed-model", vm.ModelDisplayText);
                Assert.Null(vm.SelectedModelPreset);
                VisualFixture.RenderPng(view, 560, 800);
                AssertNoHorizontalOverflow(view, 560);
            });
        });
    }

    [Fact]
    public void SettingsView_flushes_pending_debounce_on_focus_loss_and_unloaded()
    {
        StaTestApplication.RunOnSta(() =>
        {
            RunWithBindingTrace(() =>
            {
                (SettingsViewModel vm, FakeConfigService configService, _, _) = SettingsHarness.CreateLoaded(
                    autoSaveDebounceDelay: TimeSpan.FromHours(1));
                configService.PatchHandler = patch =>
                {
                    FakeConfigService.ApplyPatch(configService.View, patch);
                    return Task.FromResult(new ConfigPatchResult
                    {
                        Config = configService.View,
                        RestartRequired = [],
                    });
                };
                var view = new SettingsView { DataContext = vm };
                var window = new Window
                {
                    Content = view,
                    Width = 900,
                    Height = 700,
                };
                TestWindowPlacement.PositionOnSecondaryMonitor(window);

                try
                {
                    window.Show();
                    window.UpdateLayout();
                    vm.TtsSpeedText = "1.25";
                    Assert.Empty(configService.Patches);
                    Assert.True(vm.HasPendingDebouncedSave);

                    view.RaiseEvent(new KeyboardFocusChangedEventArgs(
                        Keyboard.PrimaryDevice,
                        0,
                        view,
                        null)
                    {
                        RoutedEvent = Keyboard.LostKeyboardFocusEvent,
                    });
                    Assert.Single(configService.Patches);
                    Assert.Equal(1.25, configService.Patches[0].Tts!.Speed!.Value, 9);
                    Assert.False(vm.HasPendingDebouncedSave);

                    vm.ClientLogPath = "C:\\Game\\Client.txt";
                    Assert.Single(configService.Patches);
                    window.Content = null;
                    window.UpdateLayout();
                    Assert.Equal(2, configService.Patches.Count);
                    Assert.Equal("C:\\Game\\Client.txt", configService.Patches[^1].Poe2!.ClientLogPath);
                }
                finally
                {
                    if (window.IsLoaded)
                    {
                        window.Close();
                    }
                }
            });
        });
    }

    [Fact]
    public void SettingsView_restart_now_hidden_for_hot_reloadable_keys_and_visible_only_for_poe2_keys()
    {
        StaTestApplication.RunOnSta(() =>
        {
            RunWithBindingTrace(() =>
            {
                int restarts = 0;
                (SettingsViewModel vm, FakeConfigService configService, _, _) = SettingsHarness.CreateLoaded(
                    restartAction: () => restarts++,
                    autoSaveDebounceDelay: TimeSpan.FromHours(1));
                vm.Update(SettingsHarness.CreateSnapshot());
                var view = new SettingsView { DataContext = vm };
                VisualFixture.RenderPng(view, 1280, 800);

                var restartBanner = Assert.IsType<Border>(view.FindName("RestartBanner"));
                var restartNow = Assert.IsType<Button>(view.FindName("RestartNowButton"));
                Assert.Equal(Visibility.Collapsed, restartBanner.Visibility);

                configService.PatchHandler = patch =>
                {
                    FakeConfigService.ApplyPatch(configService.View, patch);
                    return Task.FromResult(new ConfigPatchResult
                    {
                        Config = configService.View,
                        RestartRequired =
                        [
                            "audio.input_device",
                            "audio.output_device",
                            "llm.model",
                            "llm.effort",
                            "tts.voice",
                            "hotkeys.ptt_vision",
                        ],
                    });
                };
                vm.SelectedInputDevice = "Yeti Nano";
                FlushDispatcher(view);
                Assert.Equal(Visibility.Collapsed, restartBanner.Visibility);
                Assert.Equal("Saved", vm.SaveStatusText);

                configService.PatchHandler = patch =>
                {
                    FakeConfigService.ApplyPatch(configService.View, patch);
                    return Task.FromResult(new ConfigPatchResult
                    {
                        Config = configService.View,
                        RestartRequired = ["poe2.enabled"],
                    });
                };
                vm.Poe2Enabled = false;
                FlushDispatcher(view);

                Assert.Equal(Visibility.Visible, restartBanner.Visibility);
                Assert.Equal(Visibility.Visible, restartNow.Visibility);
                Assert.Equal("Restart needed", vm.SaveStatusText);
                Assert.Equal("Restart now", AutomationProperties.GetName(restartNow));

                vm.RestartAppCommand.ExecuteAsync().GetAwaiter().GetResult();
                Assert.Equal(1, restarts);
            });
        });
    }

    [Fact]
    public void SettingsView_collapses_advanced_and_more_hotkeys_by_default_and_voice_detector_fits_wide_and_compact()
    {
        StaTestApplication.RunOnSta(() =>
        {
            RunWithBindingTrace(() =>
            {
                (SettingsViewModel vm, _, _, _) = SettingsHarness.CreateLoaded(
                    configureConfig: view => view.Audio.RecordingMode = "tap_silence",
                    hotkeyDiagnostics: new FakeHotkeyDiagnosticsLauncher());
                vm.Update(SettingsHarness.CreateSnapshot() with
                {
                    Ui = new UiSettingsView { RecordingMode = "tap_silence" },
                });
                var view = new SettingsView { DataContext = vm };
                Assert.Null(view.FindName("AdvancedExpander"));
                var moreHotkeys = Assert.IsType<Expander>(view.FindName("MoreHotkeysExpander"));

                VisualFixture.RenderPng(view, 1280, 800);

                Assert.False(moreHotkeys.IsExpanded);
                Assert.Equal(3, vm.CoreHotkeyRows.Count);
                Assert.Equal(9, vm.MoreHotkeyRows.Count);
                Assert.Equal(12, vm.HotkeyRows.Count);
                Assert.Equal(
                    ["conversation", "ptt_vision", "stop_speaking"],
                    vm.CoreHotkeyRows.Select(row => row.Field));
                Assert.Equal(
                    [
                        "ptt_clipboard",
                        "toggle_mic_mute",
                        "ptt_voice_only",
                        "snap_vision",
                        "snap_clipboard",
                        "save_gear",
                        "switch_profile",
                        "reset_memory",
                        "compact_session",
                    ],
                    vm.MoreHotkeyRows.Select(row => row.Field));
                Assert.Equal(12, vm.HotkeyRows.Select(row => row.Field).Distinct(StringComparer.Ordinal).Count());
                Assert.Contains(FindVisualChildren<TextBlock>(view), block => block.Text == "Voice & Audio");
                Assert.Contains(FindVisualChildren<TextBlock>(view), block => block.Text == "AI & Model");
                Assert.Contains(FindVisualChildren<TextBlock>(view), block => block.Text == "Hotkeys");
                Assert.Contains(FindVisualChildren<TextBlock>(view), block => block.Text == "Games & Profiles");
                Assert.Contains(FindVisualChildren<TextBlock>(view), block => block.Text == "System & Health");
                Assert.Contains(FindVisualChildren<TextBlock>(view), block => block.Text == "Soul");

                vm.OpenSection(SettingsSection.VoiceAndAudio);
                FlushDispatcher(view);
                foreach ((int width, int height) in new[] { (1280, 800), (560, 800) })
                {
                    VisualFixture.RenderPng(view, width, height);
                    FlushDispatcher(view);

                    ComboBox detectorCombo = FindVisualChildren<ComboBox>(view)
                        .Single(box => AutomationProperties.GetName(box) == "Voice detector");
                    AssertSelectedComboText(view, "Voice detector", "Silero VAD (ignores keyboard noise)");
                    AssertComboSelectionNotClipped(detectorCombo);
                    AssertNoHorizontalOverflow(view, width);
                    var scroll = Assert.IsType<ScrollViewer>(view.FindName("ContentScroll"));
                    Assert.True(
                        scroll.ExtentWidth <= scroll.ViewportWidth + 0.5,
                        $"Width {width} (advanced): extent {scroll.ExtentWidth} exceeded viewport {scroll.ViewportWidth}.");
                }

                vm.OpenSection(SettingsSection.Hotkeys);
                moreHotkeys.IsExpanded = true;
                VisualFixture.RenderPng(view, 560, 800);

                var testHotkeys = Assert.IsType<Button>(view.FindName("TestHotkeysButton"));
                Assert.Equal(Visibility.Visible, testHotkeys.Visibility);
                Assert.True(testHotkeys.IsEnabled);
                Assert.True(testHotkeys.ActualHeight > 0);
                AssertNoHorizontalOverflow(view, 560);

                vm.OpenSection(SettingsSection.SystemAndHealth);
                VisualFixture.RenderPng(view, 560, 800);
                Assert.Contains(
                    FindVisualChildren<EngineStatusCard>(view),
                    card => card.Visibility == Visibility.Visible && card.ActualHeight > 0);
                AssertNoHorizontalOverflow(view, 560);
            });
        });
    }

    [Fact]
    public void SettingsView_advanced_exposes_compact_now_and_inline_clear_chat_confirmation_without_overflow()
    {
        StaTestApplication.RunOnSta(() =>
        {
            RunWithBindingTrace(() =>
            {
                (SettingsViewModel vm, _, _, _) = SettingsHarness.CreateLoaded();
                vm.Update(SettingsHarness.CreateSnapshot());
                vm.OpenSection(SettingsSection.AiAndModel);
                var view = new SettingsView { DataContext = vm };
                int windowsBefore = Application.Current.Windows.Count;

                VisualFixture.RenderPng(view, 1280, 800);

                var compactRow = Assert.IsType<SettingRowControl>(view.FindName("CompactNowRow"));
                var historyRow = Assert.IsType<SettingRowControl>(view.FindName("ChatHistoryRow"));
                Button compactButton = FindVisualChildren<Button>(compactRow)
                    .Single(button => AutomationProperties.GetName(button) == "Compact now");
                Button clearButton = FindVisualChildren<Button>(historyRow)
                    .Single(button => AutomationProperties.GetName(button) == "Clear chat history");
                Button cancelButton = FindVisualChildren<Button>(historyRow)
                    .Single(button => AutomationProperties.GetName(button) == "Cancel clear chat");
                Button confirmButton = FindVisualChildren<Button>(historyRow)
                    .Single(button => AutomationProperties.GetName(button) == "Confirm clear chat");
                TextBlock prompt = FindVisualChildren<TextBlock>(historyRow)
                    .Single(block => block.Text == "Clear this profile's chat?");
                StackPanel confirmPanel = Assert.IsType<StackPanel>(VisualTreeHelper.GetParent(prompt));
                Assert.Equal("Compact now", compactButton.Content);
                Assert.Equal("Clear chat history", clearButton.Content);
                Assert.Equal("Cancel", cancelButton.Content);
                Assert.Equal("Confirm clear", confirmButton.Content);

                Assert.False(compactButton.IsEnabled);
                Assert.False(clearButton.IsEnabled);
                Assert.Equal(Visibility.Visible, clearButton.Visibility);
                Assert.Equal(Visibility.Collapsed, confirmPanel.Visibility);

                int compactCalls = 0;
                int clearCalls = 0;
                vm.CompactNowCommand = new RelayCommand(() => compactCalls++);
                vm.ClearChatCommand = new RelayCommand(() => clearCalls++);
                FlushDispatcher(view);

                Assert.True(compactButton.IsEnabled);
                Assert.True(clearButton.IsEnabled);

                foreach ((int width, int height) in new[] { (1280, 800), (560, 800) })
                {
                    compactCalls = 0;
                    clearCalls = 0;
                    VisualFixture.RenderPng(view, width, height);
                    AssertNoHorizontalOverflow(view, width);

                    compactButton.Command!.Execute(null);
                    Assert.Equal(1, compactCalls);

                    clearButton.Command!.Execute(null);
                    FlushDispatcher(view);
                    Assert.True(vm.IsConfirmingClearChat);
                    Assert.Equal(Visibility.Collapsed, clearButton.Visibility);
                    Assert.Equal(Visibility.Visible, confirmPanel.Visibility);
                    Assert.True(confirmPanel.ActualWidth > 0);
                    Assert.Equal(0, clearCalls);
                    AssertNoHorizontalOverflow(view, width);
                    var scroll = Assert.IsType<ScrollViewer>(view.FindName("ContentScroll"));
                    Assert.True(
                        scroll.ExtentWidth <= scroll.ViewportWidth + 0.5,
                        $"Width {width} (confirming): extent {scroll.ExtentWidth} exceeded viewport {scroll.ViewportWidth}.");

                    cancelButton.Command!.Execute(null);
                    FlushDispatcher(view);
                    Assert.False(vm.IsConfirmingClearChat);
                    Assert.Equal(Visibility.Visible, clearButton.Visibility);
                    Assert.Equal(Visibility.Collapsed, confirmPanel.Visibility);
                    Assert.Equal(0, clearCalls);
                    AssertNoHorizontalOverflow(view, width);

                    clearButton.Command!.Execute(null);
                    FlushDispatcher(view);
                    Assert.True(vm.IsConfirmingClearChat);
                    confirmButton.Command!.Execute(null);
                    FlushDispatcher(view);
                    Assert.False(vm.IsConfirmingClearChat);
                    Assert.Equal(1, clearCalls);
                    Assert.Equal(Visibility.Visible, clearButton.Visibility);
                    Assert.Equal(Visibility.Collapsed, confirmPanel.Visibility);
                    AssertNoHorizontalOverflow(view, width);
                }

                Assert.Equal(windowsBefore, Application.Current.Windows.Count);
            });
        });
    }

    [Fact]
    public void SettingsView_stacks_tts_voice_and_chimes_rows_at_compact_width()
    {
        StaTestApplication.RunOnSta(() =>
        {
            RunWithBindingTrace(() =>
            {
                (SettingsViewModel vm, _, _, _) = SettingsHarness.CreateLoaded();
                vm.Update(SettingsHarness.CreateSnapshot());
                vm.OpenSection(SettingsSection.VoiceAndAudio);
                var view = new SettingsView { DataContext = vm };

                VisualFixture.RenderPng(view, 1280, 800);
                StackPanel voiceHeader = Assert.IsType<StackPanel>(view.FindName("TtsVoiceHeader"));
                StackPanel voiceControls = Assert.IsType<StackPanel>(view.FindName("TtsVoiceControls"));
                StackPanel chimesHeader = Assert.IsType<StackPanel>(view.FindName("ChimesHeader"));
                StackPanel chimesControls = Assert.IsType<StackPanel>(view.FindName("ChimesControls"));
                TextBlock voiceDescription = FindVisualChildren<TextBlock>(voiceHeader)
                    .Single(block => block.Text.StartsWith("Kokoro voice.", StringComparison.Ordinal));
                TextBlock chimesDescription = FindVisualChildren<TextBlock>(chimesHeader)
                    .Single(block => block.Text.StartsWith("Short sounds", StringComparison.Ordinal));

                Assert.Equal(0, Grid.GetRow(voiceControls));
                Assert.Equal(1, Grid.GetColumn(voiceControls));
                Assert.Equal(0, Grid.GetRow(chimesControls));
                Assert.Equal(1, Grid.GetColumn(chimesControls));
                AssertNoHorizontalOverflow(view, 1280);

                VisualFixture.RenderPng(view, 560, 800);
                Assert.Equal(1, Grid.GetRow(voiceControls));
                Assert.Equal(0, Grid.GetColumn(voiceControls));
                Assert.Equal(2, Grid.GetColumnSpan(voiceControls));
                Assert.Equal(1, Grid.GetRow(chimesControls));
                Assert.Equal(0, Grid.GetColumn(chimesControls));
                Assert.Equal(2, Grid.GetColumnSpan(chimesControls));
                Assert.True(
                    voiceDescription.ActualHeight <= voiceDescription.LineHeight * 2 + 1,
                    $"TTS voice description wrapped to {voiceDescription.ActualHeight / voiceDescription.LineHeight:0.0} lines at 560px.");
                Assert.True(
                    chimesDescription.ActualHeight <= chimesDescription.LineHeight * 2 + 1,
                    $"Chimes description wrapped to {chimesDescription.ActualHeight / chimesDescription.LineHeight:0.0} lines at 560px.");
                AssertNoHorizontalOverflow(view, 560);

                VisualFixture.RenderPng(view, 1280, 800);
                Assert.Equal(0, Grid.GetRow(voiceControls));
                Assert.Equal(1, Grid.GetColumn(voiceControls));
                Assert.Equal(0, Grid.GetRow(chimesControls));
                Assert.Equal(1, Grid.GetColumn(chimesControls));
                AssertNoHorizontalOverflow(view, 1280);
            });
        });
    }

    [Fact]
    public void SettingsView_overview_has_six_grouped_rows_zero_scroll_at_800px_and_no_config_toml_jargon()
    {
        StaTestApplication.RunOnSta(() =>
        {
            RunWithBindingTrace(() =>
            {
                (SettingsViewModel vm, _, _, ToastService toasts) = SettingsHarness.CreateLoaded();
                using (toasts)
                {
                    vm.Update(SettingsHarness.CreateSnapshot());
                    var view = new SettingsView { DataContext = vm };
                    var scroll = Assert.IsType<ScrollViewer>(view.FindName("ContentScroll"));
                    var overview = Assert.IsType<StackPanel>(view.FindName("OverviewPanel"));
                    var header = Assert.IsType<Border>(view.FindName("HeaderBorder"));
                    var subHeader = Assert.IsType<SubViewHeaderControl>(view.FindName("SubPageHeader"));
                    var status = Assert.IsType<TextBlock>(view.FindName("SaveStatusText"));

                    foreach ((int width, int height) in new[] { (1280, 800), (560, 800) })
                    {
                        byte[] png = VisualFixture.RenderPng(view, width, height);
                        Assert.NotEmpty(png);

                        Assert.Equal(Visibility.Visible, header.Visibility);
                        Assert.Equal(Visibility.Collapsed, subHeader.Visibility);
                        Assert.Equal(52, header.ActualHeight, 1);
                        Assert.Equal("Changes save automatically", status.Text);
                        Assert.Equal(Visibility.Visible, overview.Visibility);

                        List<GroupedSectionControl> sections = FindVisualChildren<GroupedSectionControl>(overview).ToList();
                        Assert.Equal(3, sections.Count);
                        List<GroupedRowControl> rows = FindVisualChildren<GroupedRowControl>(overview).ToList();
                        Assert.Equal(6, rows.Count);

                        Assert.True(
                            scroll.ScrollableHeight <= 0.5,
                            $"Overview scrolled vertically at {width}x{height}: ScrollableHeight={scroll.ScrollableHeight:F1}");
                        AssertNoHorizontalOverflow(view, width);
                        Assert.True(
                            scroll.ExtentWidth <= scroll.ViewportWidth + 0.5,
                            $"Width {width}: extent {scroll.ExtentWidth} exceeded viewport {scroll.ViewportWidth}.");
                    }

                    Assert.DoesNotContain(
                        FindVisualChildren<TextBlock>(view),
                        block => block.Text.Contains("config.toml", StringComparison.OrdinalIgnoreCase));
                }
            });
        });
    }

    [Fact]
    public void SettingsView_drills_into_all_six_subpages_and_returns_via_back_and_escape()
    {
        StaTestApplication.RunOnSta(() =>
        {
            RunWithBindingTrace(() =>
            {
                (SettingsViewModel vm, _, _, ToastService toasts) = SettingsHarness.CreateLoaded(
                    configureConfig: view => view.Audio.RecordingMode = "tap_silence");
                using (toasts)
                {
                    vm.Update(SettingsHarness.CreateSnapshot());
                    var view = new SettingsView { DataContext = vm };
                    var scroll = Assert.IsType<ScrollViewer>(view.FindName("ContentScroll"));
                    var subHeader = Assert.IsType<SubViewHeaderControl>(view.FindName("SubPageHeader"));
                    Assert.Null(view.FindName("AdvancedExpander"));

                    foreach ((SettingsSection section, string expectedTitle) in new[]
                    {
                        (SettingsSection.AiAndModel, "AI & Model"),
                        (SettingsSection.Soul, "Soul"),
                        (SettingsSection.VoiceAndAudio, "Voice & Audio"),
                        (SettingsSection.Hotkeys, "Hotkeys"),
                        (SettingsSection.GamesAndProfiles, "Games & Profiles"),
                        (SettingsSection.SystemAndHealth, "System & Health"),
                    })
                    {
                        vm.OpenSectionCommand.Execute(section);
                        foreach ((int width, int height) in new[] { (1280, 800), (560, 800) })
                        {
                            byte[] png = VisualFixture.RenderPng(view, width, height);
                            Assert.NotEmpty(png);
                            Assert.Equal(Visibility.Visible, subHeader.Visibility);
                            Assert.Equal(52, subHeader.ActualHeight, 1);
                            Assert.Equal("Settings", subHeader.ParentLabel);
                            Assert.Equal(expectedTitle, subHeader.CurrentTitle);
                            AssertNoHorizontalOverflow(view, width);
                            Assert.True(
                                scroll.ExtentWidth <= scroll.ViewportWidth + 0.5,
                                $"Section {section} at {width}: extent {scroll.ExtentWidth} exceeded viewport {scroll.ViewportWidth}.");
                        }

                        Assert.True(vm.HandleEscape());
                        Assert.Equal(SettingsSection.Overview, vm.ActiveSection);
                    }

                    vm.OpenSection(SettingsSection.Hotkeys);
                    subHeader.BackCommand!.Execute(null);
                    Assert.Equal(SettingsSection.Overview, vm.ActiveSection);
                }
            });
        });
    }

    [Fact]
    public void SettingsView_soul_subpage_hosts_soul_editor_and_saves_and_resets_soul_md()
    {
        StaTestApplication.RunOnSta(() =>
        {
            RunWithBindingTrace(() =>
            {
                string tempDir = Path.Combine(Path.GetTempPath(), "backseat-soul-sta-" + Guid.NewGuid().ToString("N"));
                Directory.CreateDirectory(tempDir);
                try
                {
                    string soulPath = Path.Combine(tempDir, "SOUL.md");
                    var store = new SoulStore(soulPath);
                    store.EnsureSeeded();

                    (SettingsViewModel vm, FakeConfigService config, _, ToastService toasts) = SettingsHarness.CreateLoaded(soulStore: store);
                    using (toasts)
                    {
                        vm.Update(SettingsHarness.CreateSnapshot());
                        vm.OpenSection(SettingsSection.Soul);
                        var view = new SettingsView { DataContext = vm };

                        foreach ((int width, int height) in new[] { (1280, 800), (560, 800) })
                        {
                            byte[] png = VisualFixture.RenderPng(view, width, height);
                            Assert.NotEmpty(png);
                            AssertNoHorizontalOverflow(view, width);
                        }

                        SoulEditorPanelControl editor = Assert.Single(FindVisualChildren<SoulEditorPanelControl>(view));
                        Assert.Equal(Visibility.Visible, editor.Visibility);
                        Assert.True(editor.ActualHeight > 0);
                        Assert.Equal("Soul", vm.ActiveSectionTitle);
                        Assert.Equal("Calm & direct \u00B7 Short voice", vm.SoulEditor.GlobalSoulSummaryText);

                        // Global Personality card omits Spoiler guard, Coaching focus, and Custom instructions.
                        var globalCard = Assert.IsType<StackPanel>(editor.FindName("GlobalSoulCard"));
                        string[] globalTexts = FindVisualChildren<TextBlock>(globalCard)
                            .Where(IsEffectivelyVisible)
                            .Select(t => t.Text)
                            .ToArray();
                        Assert.Contains("Global personality", globalTexts);
                        Assert.Contains("Tone", globalTexts);
                        Assert.Contains("Reply length", globalTexts);
                        Assert.DoesNotContain("Spoiler guard", globalTexts);
                        Assert.DoesNotContain("Coaching focus", globalTexts);
                        Assert.DoesNotContain("Custom instructions", globalTexts);
                        Assert.DoesNotContain(globalTexts, t => t.Contains("SOUL.md", StringComparison.OrdinalIgnoreCase));

                        // Active Game Coaching card shows PoE2 title, Spoiler guard, Focus chips, and Custom instructions.
                        var coachingCard = Assert.IsType<StackPanel>(editor.FindName("GameCoachingCard"));
                        var focusSection = Assert.IsType<StackPanel>(editor.FindName("CoachingFocusSection"));
                        Assert.Equal(Visibility.Visible, focusSection.Visibility);
                        string[] poe2Texts = FindVisualChildren<TextBlock>(coachingCard)
                            .Where(IsEffectivelyVisible)
                            .Select(t => t.Text)
                            .ToArray();
                        Assert.Contains("Game coaching", poe2Texts);
                        Assert.Contains("Path of Exile 2", poe2Texts);
                        Assert.Contains("Spoiler guard", poe2Texts);
                        Assert.Contains("Coaching focus", poe2Texts);
                        Assert.Contains("Custom instructions", poe2Texts);
                        Assert.DoesNotContain(poe2Texts, t => t.Contains("coaching.md", StringComparison.OrdinalIgnoreCase));

                        // Switch from PoE2 to a generic game profile: focus row collapses and placeholder turns neutral.
                        config.Config.ActiveProfileKey = "general";
                        vm.Update(SettingsHarness.CreateSnapshot() with { ActiveProfile = "general" });
                        FlushDispatcher(view);
                        Assert.Equal(Visibility.Collapsed, focusSection.Visibility);
                        string[] generalTexts = FindVisualChildren<TextBlock>(coachingCard)
                            .Where(IsEffectivelyVisible)
                            .Select(t => t.Text)
                            .ToArray();
                        Assert.Contains("General Gaming", generalTexts);
                        Assert.Contains("Coaching settings for General Gaming", generalTexts);
                        Assert.DoesNotContain("Coaching focus", generalTexts);
                        var placeholder = Assert.IsType<TextBlock>(editor.FindName("CoachingCustomInstructionsPlaceholderText"));
                        Assert.DoesNotContain("chaos resistance", placeholder.Text, StringComparison.OrdinalIgnoreCase);

                        // Switch back to PoE2 to verify independent Global save & reset flow.
                        config.Config.ActiveProfileKey = "poe2";
                        vm.Update(SettingsHarness.CreateSnapshot() with { ActiveProfile = "poe2" });
                        FlushDispatcher(view);
                        Assert.Equal(Visibility.Visible, focusSection.Visibility);

                        // Structured views are shown by default with zero raw filenames.
                        Assert.Equal(Visibility.Visible, Assert.IsType<StackPanel>(editor.FindName("VisualGlobalSoulEditorPanel")).Visibility);
                        Assert.Equal(Visibility.Collapsed, Assert.IsType<StackPanel>(editor.FindName("RawGlobalSoulEditorPanel")).Visibility);
                        Assert.Equal(Visibility.Visible, Assert.IsType<StackPanel>(editor.FindName("VisualGameCoachingEditorPanel")).Visibility);
                        Assert.Equal(Visibility.Collapsed, Assert.IsType<StackPanel>(editor.FindName("RawGameCoachingEditorPanel")).Visibility);
                        Assert.DoesNotContain(
                            FindVisualChildren<TextBlock>(editor).Where(t => t.IsVisible),
                            t => t.Text.Contains("SOUL.md", StringComparison.OrdinalIgnoreCase)
                                || t.Text.Contains("coaching.md", StringComparison.OrdinalIgnoreCase));

                        // Switch Global card to raw text editor to test raw save and reset flow.
                        Button toggleRaw = Assert.IsType<Button>(editor.FindName("ToggleRawGlobalSoulButton"));
                        toggleRaw.Command!.Execute(null);
                        FlushDispatcher(view);
                        Assert.Equal(Visibility.Visible, Assert.IsType<StackPanel>(editor.FindName("RawGlobalSoulEditorPanel")).Visibility);

                        TextBox textBox = Assert.IsType<TextBox>(editor.FindName("GlobalSoulEditorTextBox"));
                        Button saveButton = Assert.IsType<Button>(editor.FindName("SaveGlobalSoulButton"));
                        Button resetButton = Assert.IsType<Button>(editor.FindName("ResetGlobalSoulButton"));
                        Button confirmReset = Assert.IsType<Button>(editor.FindName("ConfirmResetGlobalSoulButton"));

                        textBox.Text = "# Direct Coach\nKeep guidance short.\n";
                        saveButton.Command!.Execute(null);
                        FlushDispatcher(view);
                        Assert.Equal("# Direct Coach\nKeep guidance short.\n", File.ReadAllText(soulPath));

                        resetButton.Command!.Execute(null);
                        FlushDispatcher(view);
                        Assert.Equal(Visibility.Visible, confirmReset.Visibility);
                        confirmReset.Command!.Execute(null);
                        FlushDispatcher(view);
                        Assert.Equal(SoulStore.LoadDefaultTemplate(), File.ReadAllText(soulPath));
                    }
                }
                finally
                {
                    if (Directory.Exists(tempDir))
                    {
                        Directory.Delete(tempDir, recursive: true);
                    }
                }
            });
        });
    }

    [Fact]
    public void SettingsView_soul_split_renders_both_dark_themes_for_poe2_and_generic_game_on_secondary_monitor()
    {
        StaTestApplication.RunOnSta(() =>
        {
            RunWithBindingTrace(() =>
            {
                string tempDir = Path.Combine(Path.GetTempPath(), "backseat-soul-qa-data-" + Guid.NewGuid().ToString("N"));
                string? captureOverride = Environment.GetEnvironmentVariable("BACKSEAT_QA_CAPTURE_DIR");
                bool ownsCaptureDir = string.IsNullOrWhiteSpace(captureOverride);
                string captureDir = ownsCaptureDir
                    ? Path.Combine(Path.GetTempPath(), "backseat-soul-qa-" + Guid.NewGuid().ToString("N"))
                    : captureOverride!;
                Directory.CreateDirectory(tempDir);
                Directory.CreateDirectory(captureDir);
                try
                {
                    string soulPath = Path.Combine(tempDir, "SOUL.md");
                    var store = new SoulStore(soulPath);
                    store.EnsureSeeded();

                    (SettingsViewModel vm, FakeConfigService config, _, ToastService toasts) =
                        SettingsHarness.CreateLoaded(soulStore: store);
                    using (toasts)
                    {
                        vm.Update(SettingsHarness.CreateSnapshot() with { ActiveProfile = "poe2" });
                        vm.OpenSection(SettingsSection.Soul);
                        var view = new SettingsView { DataContext = vm };
                        var window = new Window
                        {
                            Title = "Item 133 Wave 2 Soul Split QA",
                            Background = (Brush)Application.Current.FindResource("BgCanvasBrush"),
                            Content = view,
                        };
                        TestWindowPlacement.PositionOnSecondaryMonitor(window);
                        try
                        {
                            (string ThemeKey, string FileTag)[] themes =
                            [
                                (ThemeCatalog.DefaultTheme, "carbon-cobalt"),
                                (ThemeCatalog.ObsidianAzure, "obsidian-azure"),
                            ];
                            (int Width, int Height, string SizeTag)[] sizes =
                            [
                                (1280, 820, "wide"),
                                (760, 800, "narrow"),
                            ];
                            (string ProfileKey, string ProfileTag, bool ExpectFocus)[] profiles =
                            [
                                ("poe2", "poe2", true),
                                ("general", "generic", false),
                            ];

                            window.Show();
                            foreach ((string themeKey, string fileTag) in themes)
                            {
                                ThemePaletteService.ApplyTheme(themeKey);
                                window.Background = (Brush)Application.Current.FindResource("BgCanvasBrush");
                                foreach ((string profileKey, string profileTag, bool expectFocus) in profiles)
                                {
                                    config.Config.ActiveProfileKey = profileKey;
                                    vm.Update(SettingsHarness.CreateSnapshot() with { ActiveProfile = profileKey });
                                    FlushDispatcher(view);

                                    SoulEditorPanelControl editor = Assert.Single(FindVisualChildren<SoulEditorPanelControl>(view));
                                    var focusSection = Assert.IsType<StackPanel>(editor.FindName("CoachingFocusSection"));
                                    Assert.Equal(expectFocus ? Visibility.Visible : Visibility.Collapsed, focusSection.Visibility);

                                    foreach ((int width, int height, string sizeTag) in sizes)
                                    {
                                        window.Width = width;
                                        window.Height = height;
                                        window.UpdateLayout();
                                        view.UpdateLayout();

                                        AssertNoHorizontalOverflow(view, width);
                                        var scroll = Assert.IsType<ScrollViewer>(view.FindName("ContentScroll"));
                                        Assert.NotEqual(Visibility.Visible, scroll.ComputedHorizontalScrollBarVisibility);

                                        string[] visibleTexts = FindVisualChildren<TextBlock>(editor)
                                            .Where(IsEffectivelyVisible)
                                            .Select(t => t.Text)
                                            .ToArray();
                                        Assert.DoesNotContain(visibleTexts, t => t.Contains("\u2014", StringComparison.Ordinal));
                                        Assert.DoesNotContain(visibleTexts, t => t.Contains("SOUL.md", StringComparison.OrdinalIgnoreCase));
                                        Assert.DoesNotContain(visibleTexts, t => t.Contains("coaching.md", StringComparison.OrdinalIgnoreCase));

                                        string pngPath = Path.Combine(captureDir, $"soul-split-{profileTag}-{fileTag}-{sizeTag}.png");
                                        view.Measure(new Size(width, height));
                                        view.Arrange(new Rect(0, 0, width, height));
                                        view.UpdateLayout();
                                        var rtb = new System.Windows.Media.Imaging.RenderTargetBitmap(
                                            width,
                                            height,
                                            96,
                                            96,
                                            PixelFormats.Pbgra32);
                                        rtb.Render(view);
                                        var encoder = new System.Windows.Media.Imaging.PngBitmapEncoder();
                                        encoder.Frames.Add(System.Windows.Media.Imaging.BitmapFrame.Create(rtb));
                                        using FileStream fs = File.Create(pngPath);
                                        encoder.Save(fs);
                                        Assert.True(new FileInfo(pngPath).Length > 1000);
                                    }
                                }
                            }
                        }
                        finally
                        {
                            window.Close();
                            ThemePaletteService.ApplyTheme(ThemeCatalog.DefaultTheme);
                        }
                    }
                }
                finally
                {
                    if (ownsCaptureDir && Directory.Exists(captureDir))
                    {
                        Directory.Delete(captureDir, recursive: true);
                    }

                    if (Directory.Exists(tempDir))
                    {
                        Directory.Delete(tempDir, recursive: true);
                    }
                }
            });
        });
    }

    [Fact]
    public void SettingsView_voice_advanced_compute_device_selectors_patch_and_show_restart_banner()
    {
        StaTestApplication.RunOnSta(() =>
        {
            RunWithBindingTrace(() =>
            {
                (SettingsViewModel vm, FakeConfigService configService, _, ToastService toasts) = SettingsHarness.CreateLoaded(
                    autoSaveDebounceDelay: TimeSpan.FromHours(1));
                using (toasts)
                {
                    vm.Update(SettingsHarness.CreateSnapshot());
                    vm.OpenSection(SettingsSection.VoiceAndAudio);
                    var view = new SettingsView { DataContext = vm };
                    Assert.Null(view.FindName("AdvancedExpander"));
                    var restartBanner = Assert.IsType<Border>(view.FindName("RestartBanner"));

                    foreach ((int width, int height) in new[] { (1280, 800), (560, 800) })
                    {
                        VisualFixture.RenderPng(view, width, height);
                        AssertNoHorizontalOverflow(view, width);
                    }

                    ComboBox sttCombo = FindVisualChildren<ComboBox>(view)
                        .Single(box => AutomationProperties.GetName(box) == "Speech-to-text device");
                    ComboBox ttsCombo = FindVisualChildren<ComboBox>(view)
                        .Single(box => AutomationProperties.GetName(box) == "Text-to-speech device");
                    Assert.Equal("cuda", sttCombo.SelectedValue);
                    Assert.Equal("cuda", ttsCombo.SelectedValue);
                    Assert.Equal(Visibility.Collapsed, restartBanner.Visibility);

                    sttCombo.SelectedValue = "cpu";
                    FlushDispatcher(view);
                    Assert.Single(configService.Patches);
                    Assert.Equal("cpu", configService.Patches[0].Stt!.Device);
                    Assert.Equal(Visibility.Visible, restartBanner.Visibility);
                    Assert.Contains("Speech-to-text device", vm.RestartRequiredText, StringComparison.Ordinal);

                    ttsCombo.SelectedValue = "cpu";
                    FlushDispatcher(view);
                    Assert.Equal(2, configService.Patches.Count);
                    Assert.Equal("cpu", configService.Patches[1].Tts!.Device);
                    Assert.Contains("Text-to-speech device", vm.RestartRequiredText, StringComparison.Ordinal);
                }
            });
        });
    }

    [Fact]
    public void SettingsView_games_and_profiles_hides_parked_pob2_xml_row_and_engine_card_shows_real_provider()
    {
        StaTestApplication.RunOnSta(() =>
        {
            RunWithBindingTrace(() =>
            {
                (SettingsViewModel vm, _, _, ToastService toasts) = SettingsHarness.CreateLoaded();
                using (toasts)
                {
                    vm.Update(SettingsHarness.CreateSnapshot(
                        engine: SettingsHarness.CreateEngine(llmModel: "sonnet") with { LlmProvider = "claude" }));
                    vm.OpenSection(SettingsSection.GamesAndProfiles);
                    var view = new SettingsView { DataContext = vm };

                    VisualFixture.RenderPng(view, 1280, 800);
                    Assert.Null(view.FindName("Pob2BuildPathRow"));
                    Assert.DoesNotContain(
                        FindVisualChildren<TextBlock>(view),
                        block => block.Text.Contains("PoB2 build XML", StringComparison.OrdinalIgnoreCase));
                    Assert.IsType<SettingRowControl>(view.FindName("AutoStageRow"));
                    var requireF10Row = Assert.IsType<SettingRowControl>(view.FindName("RequirePoe2ItemOnF10Row"));
                    Assert.Equal("Require copied PoE2 item when holding F10", requireF10Row.Title);
                    CheckBox requireF10Toggle = Assert.IsType<CheckBox>(
                        FindVisualChildren<CheckBox>(requireF10Row)
                            .Single(cb => AutomationProperties.GetName(cb) == "Require copied PoE2 item when holding F10"));
                    Assert.True(requireF10Toggle.IsChecked);
                    Assert.True(requireF10Toggle.IsEnabled);
                    requireF10Toggle.IsChecked = false;
                    FlushDispatcher(view);
                    Assert.False(vm.RequirePoe2ItemOnF10);
                    vm.Poe2Enabled = false;
                    FlushDispatcher(view);
                    Assert.False(requireF10Toggle.IsEnabled);
                    vm.Poe2Enabled = true;
                    FlushDispatcher(view);
                    Assert.True(requireF10Toggle.IsEnabled);
                    Assert.IsType<SettingRowControl>(view.FindName("ClientLogPathRow"));
                    AssertNoHorizontalOverflow(view, 1280);

                    vm.OpenSection(SettingsSection.SystemAndHealth);
                    VisualFixture.RenderPng(view, 1280, 800);
                    EngineStatusCard card = Assert.Single(FindVisualChildren<EngineStatusCard>(view));
                    List<string> cardTexts = FindVisualChildren<TextBlock>(card)
                        .Where(block => block.Visibility == Visibility.Visible)
                        .Select(block => block.Text)
                        .ToList();
                    Assert.DoesNotContain(
                        cardTexts,
                        text => text.Contains("agy subscription model", StringComparison.OrdinalIgnoreCase));
                    Assert.Contains("Claude Code CLI", cardTexts);
                    Assert.Contains("STT: CUDA \u00B7 TTS: CUDA", cardTexts);
                    AssertNoHorizontalOverflow(view, 1280);
                    VisualFixture.RenderPng(view, 560, 800);
                    AssertNoHorizontalOverflow(view, 560);
                }
            });
        });
    }

    [Fact]
    public void SettingsView_soul_subpage_hides_duplicate_inner_header()
    {
        StaTestApplication.RunOnSta(() =>
        {
            RunWithBindingTrace(() =>
            {
                (SettingsViewModel vm, _, _, ToastService toasts) = SettingsHarness.CreateLoaded();
                using (toasts)
                {
                    vm.OpenSection(SettingsSection.Soul);
                    var view = new SettingsView { DataContext = vm };
                    VisualFixture.RenderPng(view, 1280, 800);

                    var soulPanel = FindVisualChildren<Backseat.App.Controls.Character.SoulEditorPanelControl>(view).Single();
                    Assert.False(soulPanel.ShowHeader);
                    var innerHeader = Assert.IsType<Grid>(soulPanel.FindName("HeaderGrid"));
                    Assert.Equal(Visibility.Collapsed, innerHeader.Visibility);
                }
            });
        });
    }

    [Fact]
    public void SettingsView_restart_banner_stays_pinned_outside_scrollviewer_and_rows_stack_compactly()
    {
        StaTestApplication.RunOnSta(() =>
        {
            RunWithBindingTrace(() =>
            {
                (SettingsViewModel vm, _, _, ToastService toasts) = SettingsHarness.CreateLoaded();
                using (toasts)
                {
                    vm.OpenSection(SettingsSection.VoiceAndAudio);
                    var view = new SettingsView { DataContext = vm };
                    VisualFixture.RenderPng(view, 1280, 800);

                    vm.TtsDevice = "cpu";
                    vm.FlushPendingSaveAsync().GetAwaiter().GetResult();
                    Assert.True(vm.HasRestartRequired);

                    var scroll = Assert.IsType<ScrollViewer>(view.FindName("ContentScroll"));
                    var restartBanner = Assert.IsType<Border>(view.FindName("RestartBanner"));
                    scroll.ScrollToBottom();
                    view.UpdateLayout();

                    DependencyObject? parent = VisualTreeHelper.GetParent(restartBanner);
                    while (parent is not null)
                    {
                        Assert.NotSame(scroll, parent);
                        parent = VisualTreeHelper.GetParent(parent);
                    }

                    Rect bannerBounds = restartBanner.TransformToAncestor(view).TransformBounds(
                        new Rect(0, 0, restartBanner.ActualWidth, restartBanner.ActualHeight));
                    Assert.True(bannerBounds.Top >= 50 && bannerBounds.Bottom <= 800,
                        $"RestartBanner should stay pinned inside viewport, got top={bannerBounds.Top}, bottom={bannerBounds.Bottom}.");

                    VisualFixture.RenderPng(view, 560, 800);
                    AssertNoHorizontalOverflow(view, 560);

                    var recordingModeRow = Assert.IsType<SettingRowControl>(view.FindName("RecordingModeRow"));
                    var sttDeviceRow = Assert.IsType<SettingRowControl>(view.FindName("SttDeviceRow"));
                    var ttsSpeedRow = Assert.IsType<SettingRowControl>(view.FindName("TtsSpeedRow"));
                    Assert.True(recordingModeRow.IsCompactStacked);
                    Assert.True(sttDeviceRow.IsCompactStacked);
                    Assert.True(ttsSpeedRow.IsCompactStacked);

                    var contentHost = Assert.IsType<ContentPresenter>(recordingModeRow.FindName("ContentHost"));
                    Assert.Equal(1, Grid.GetRow(contentHost));
                }
            });
        });
    }

    [Fact]
    public void SettingsView_hotkeys_renders_f8_talk_f9_screenshot_and_unbound_voice_with_clipboard_under_more()
    {
        StaTestApplication.RunOnSta(() =>
        {
            RunWithBindingTrace(() =>
            {
                (SettingsViewModel vm, _, _, _) = SettingsHarness.CreateLoaded(
                    hotkeyDiagnostics: new FakeHotkeyDiagnosticsLauncher());
                vm.OpenSection(SettingsSection.Hotkeys);
                var view = new SettingsView { DataContext = vm };
                var moreHotkeys = Assert.IsType<Expander>(view.FindName("MoreHotkeysExpander"));
                moreHotkeys.IsExpanded = true;
                FlushDispatcher(view);

                Assert.Equal(
                    ["conversation", "ptt_vision", "stop_speaking"],
                    vm.CoreHotkeyRows.Select(row => row.Field));
                Assert.Equal("Talk", vm.CoreHotkeyRows[0].Label);
                Assert.Equal("F8", vm.CoreHotkeyRows[0].Binding);
                Assert.Equal("Talk + Screenshot", vm.CoreHotkeyRows[1].Label);
                Assert.Equal("F9", vm.CoreHotkeyRows[1].Binding);

                KeybindFieldViewModel clipboard = Assert.Single(
                    vm.MoreHotkeyRows,
                    row => row.Field == "ptt_clipboard");
                Assert.Equal("Voice + Clipboard", clipboard.Label);
                Assert.Contains("F8 Talk", clipboard.Description, StringComparison.Ordinal);
                Assert.Contains("staged items", clipboard.Description, StringComparison.Ordinal);
                Assert.Equal(string.Empty, clipboard.Binding);
                Assert.Equal("Not set", clipboard.DisplayText);
                Assert.Equal(0, vm.CoreHotkeyRows.Count(row => row.Field == "ptt_clipboard"));

                foreach ((int width, int height) in new[] { (1280, 800), (560, 800) })
                {
                    byte[] png = VisualFixture.RenderPng(view, width, height);
                    Assert.NotEmpty(png);
                    FlushDispatcher(view);
                    AssertNoHorizontalOverflow(view, width);
                    var scroll = Assert.IsType<ScrollViewer>(view.FindName("ContentScroll"));
                    Assert.True(
                        scroll.ExtentWidth <= scroll.ViewportWidth + 0.5,
                        $"Width {width} (hotkeys): extent {scroll.ExtentWidth} exceeded viewport {scroll.ViewportWidth}.");
                }

                string[] texts = FindVisualChildren<TextBlock>(view)
                    .Where(block => block.Visibility == Visibility.Visible)
                    .Select(block => block.Text)
                    .ToArray();
                Assert.Contains("Talk", texts);
                Assert.Contains("Talk + Screenshot", texts);
                Assert.Contains("Voice + Clipboard", texts);
                Assert.Contains("Not set", texts);
                Assert.Contains(
                    texts,
                    text => text.Contains("F8 Talk", StringComparison.Ordinal)
                        && text.Contains("staged items", StringComparison.Ordinal));
            });
        });
    }

    [Fact]
    public void SettingsView_centers_header_and_content_within_page_and_lane_bounds_on_wide_displays()
    {
        StaTestApplication.RunOnSta(() =>
        {
            RunWithBindingTrace(() =>
            {
                double pageMaxWidth = (double)Application.Current!.FindResource("PageMaxWidth");
                double laneMaxWidth = (double)Application.Current!.FindResource("LaneMaxWidth");
                Assert.Equal(1080, pageMaxWidth);
                Assert.Equal(780, laneMaxWidth);

                (SettingsViewModel vm, FakeConfigService configService, _, ToastService toasts) = SettingsHarness.CreateLoaded();
                using (toasts)
                {
                    vm.Update(SettingsHarness.CreateSnapshot());
                    configService.PatchHandler = _ => Task.FromResult(new ConfigPatchResult
                    {
                        Config = SettingsHarness.CreateConfig(c => c.Poe2.Enabled = false),
                        RestartRequired = ["poe2.enabled"],
                    });
                    vm.Poe2Enabled = false;
                    vm.SaveCommand.ExecuteAsync().GetAwaiter().GetResult();

                    var view = new SettingsView { DataContext = vm };
                    var header = Assert.IsType<Border>(view.FindName("HeaderBorder"));
                    var status = Assert.IsType<TextBlock>(view.FindName("SaveStatusText"));
                    var subHeaderHost = Assert.IsType<Grid>(view.FindName("SubPageHeaderHost"));
                    var subHeader = Assert.IsType<SubViewHeaderControl>(view.FindName("SubPageHeader"));
                    var pinnedBanners = Assert.IsType<Grid>(view.FindName("PinnedBannerGrid"));
                    var contentGrid = Assert.IsType<Grid>(view.FindName("ContentMeasureGrid"));
                    var scroll = Assert.IsType<ScrollViewer>(view.FindName("ContentScroll"));

                    foreach ((int width, int height) in new[] { (2560, 1440), (1600, 900), (1280, 800), (560, 800) })
                    {
                        double expectedHeaderHalf = Math.Min(width, pageMaxWidth) / 2.0;
                        double expectedHeaderLeft = (width / 2.0) - expectedHeaderHalf;
                        double expectedHeaderRight = (width / 2.0) + expectedHeaderHalf;

                        // Overview mode
                        vm.BackToOverviewCommand.Execute(null);
                        byte[] overviewPng = VisualFixture.RenderPng(view, width, height);
                        Assert.NotEmpty(overviewPng);
                        FlushDispatcher(view);

                        Assert.Equal(width, header.ActualWidth, 1.0);
                        Assert.Equal(52, header.ActualHeight, 1.0);

                        Rect statusBounds = status.TransformToAncestor(view).TransformBounds(
                            new Rect(0, 0, status.ActualWidth, status.ActualHeight));
                        Assert.InRange(statusBounds.Right, expectedHeaderLeft, expectedHeaderRight + 1.0);
                        if (width > pageMaxWidth)
                        {
                            Assert.True(
                                width - statusBounds.Right >= (width - pageMaxWidth) / 2.0 - 1.0,
                                $"Overview@{width}: SaveStatusText stranded near right edge (right={statusBounds.Right:F1}).");
                        }

                        Rect bannerBounds = pinnedBanners.TransformToAncestor(view).TransformBounds(
                            new Rect(0, 0, pinnedBanners.ActualWidth, pinnedBanners.ActualHeight));
                        Assert.True(bannerBounds.Width <= laneMaxWidth + 1.0, $"Overview@{width}: PinnedBannerGrid width {bannerBounds.Width:F1} > {laneMaxWidth}.");
                        Assert.True(Math.Abs((bannerBounds.Left + bannerBounds.Width / 2.0) - (width / 2.0)) <= 2.0, $"Overview@{width}: PinnedBannerGrid not centered.");

                        Rect contentBounds = contentGrid.TransformToAncestor(view).TransformBounds(
                            new Rect(0, 0, contentGrid.ActualWidth, contentGrid.ActualHeight));
                        Assert.True(contentBounds.Width <= laneMaxWidth + 1.0, $"Overview@{width}: ContentMeasureGrid width {contentBounds.Width:F1} > {laneMaxWidth}.");
                        Assert.True(Math.Abs((contentBounds.Left + contentBounds.Width / 2.0) - (width / 2.0)) <= 12.0, $"Overview@{width}: ContentMeasureGrid not centered (left={contentBounds.Left:F1}, right={contentBounds.Right:F1}).");
                        AssertNoHorizontalOverflow(view, width);
                        Assert.True(scroll.ExtentWidth <= scroll.ViewportWidth + 0.5, $"Overview@{width}: horizontal overflow.");

                        // Sub-page mode (Voice & Audio with Reset to defaults footer)
                        vm.OpenSection(SettingsSection.VoiceAndAudio);
                        byte[] subPng = VisualFixture.RenderPng(view, width, height);
                        Assert.NotEmpty(subPng);
                        FlushDispatcher(view);

                        Assert.Equal(width, subHeaderHost.ActualWidth, 1.0);
                        Assert.Equal(52, subHeaderHost.ActualHeight, 1.0);
                        Assert.Equal(52, subHeader.ActualHeight, 1.0);

                        Rect subHeaderBounds = subHeader.TransformToAncestor(view).TransformBounds(
                            new Rect(0, 0, subHeader.ActualWidth, subHeader.ActualHeight));
                        Assert.True(subHeaderBounds.Width <= pageMaxWidth + 1.0, $"Voice@{width}: SubPageHeader width {subHeaderBounds.Width:F1} > {pageMaxWidth}.");
                        Assert.True(Math.Abs((subHeaderBounds.Left + subHeaderBounds.Width / 2.0) - (width / 2.0)) <= 2.0, $"Voice@{width}: SubPageHeader not centered.");

                        var subStatus = FindVisualChildren<TextBlock>(subHeader)
                            .Single(block => AutomationProperties.GetName(block) == "Sub-page save status");
                        Rect subStatusBounds = subStatus.TransformToAncestor(view).TransformBounds(
                            new Rect(0, 0, subStatus.ActualWidth, subStatus.ActualHeight));
                        Assert.InRange(subStatusBounds.Right, expectedHeaderLeft, expectedHeaderRight + 1.0);

                        var resetButton = Assert.IsType<Button>(view.FindName("ResetVoiceAudioDefaultsButton"));
                        Rect resetBounds = resetButton.TransformToAncestor(view).TransformBounds(
                            new Rect(0, 0, resetButton.ActualWidth, resetButton.ActualHeight));
                        Rect subContentBounds = contentGrid.TransformToAncestor(view).TransformBounds(
                            new Rect(0, 0, contentGrid.ActualWidth, contentGrid.ActualHeight));
                        Assert.True(subContentBounds.Width <= laneMaxWidth + 1.0, $"Voice@{width}: ContentMeasureGrid width {subContentBounds.Width:F1} > {laneMaxWidth}.");
                        Assert.InRange(resetBounds.Right, subContentBounds.Left, subContentBounds.Right + 1.0);
                        if (width > laneMaxWidth + 48)
                        {
                            Assert.True(
                                width - resetBounds.Right >= (width - laneMaxWidth) / 2.0 - 20.0,
                                $"Voice@{width}: Reset button stranded near right edge (right={resetBounds.Right:F1}).");
                        }

                        AssertNoHorizontalOverflow(view, width);
                        Assert.True(scroll.ExtentWidth <= scroll.ViewportWidth + 0.5, $"Voice@{width}: horizontal overflow.");

                        // System & Health (Theme cards)
                        vm.OpenSection(SettingsSection.SystemAndHealth);
                        byte[] sysPng = VisualFixture.RenderPng(view, width, height);
                        Assert.NotEmpty(sysPng);
                        FlushDispatcher(view);

                        var sysResetButton = Assert.IsType<Button>(view.FindName("ResetSystemHealthDefaultsButton"));
                        Rect sysResetBounds = sysResetButton.TransformToAncestor(view).TransformBounds(
                            new Rect(0, 0, sysResetButton.ActualWidth, sysResetButton.ActualHeight));
                        Rect sysContentBounds = contentGrid.TransformToAncestor(view).TransformBounds(
                            new Rect(0, 0, contentGrid.ActualWidth, contentGrid.ActualHeight));
                        Assert.True(sysContentBounds.Width <= laneMaxWidth + 1.0, $"System@{width}: ContentMeasureGrid width {sysContentBounds.Width:F1} > {laneMaxWidth}.");
                        Assert.InRange(sysResetBounds.Right, sysContentBounds.Left, sysContentBounds.Right + 1.0);
                        AssertNoHorizontalOverflow(view, width);
                        Assert.True(scroll.ExtentWidth <= scroll.ViewportWidth + 0.5, $"System@{width}: horizontal overflow.");
                    }
                }
            });
        });
    }

    [Fact]
    public void SettingsView_system_health_shows_full_setup_wizard_button_when_available()
    {
        StaTestApplication.RunOnSta(() =>
        {
            RunWithBindingTrace(() =>
            {
                bool launched = false;
                var configService = new FakeConfigService(SettingsHarness.CreateConfig());
                var deviceService = new FakeAudioDeviceService(SettingsHarness.CreateDevices());
                using ToastService toasts = SettingsHarness.CreateToasts();
                var vm = new SettingsViewModel(
                    new ImmediateUiDispatcher(),
                    toasts,
                    configService,
                    deviceService,
                    openFullOnboarding: () => launched = true);
                vm.EnsureLoadedAsync().GetAwaiter().GetResult();
                vm.Update(SettingsHarness.CreateSnapshot());
                vm.OpenSection(SettingsSection.SystemAndHealth);

                var view = new SettingsView { DataContext = vm };
                VisualFixture.RenderPng(view, 1280, 800);
                FlushDispatcher(view);

                Assert.True(vm.CanRunFullOnboarding);
                var button = FindVisualChildren<Button>(view)
                    .Single(b => AutomationProperties.GetAutomationId(b) == "SettingsRunFullSetupWizardButton");
                Assert.Equal(Visibility.Visible, button.Visibility);
                Assert.Equal("Run setup wizard", button.Content);
                Assert.Same(vm.RunFullOnboardingCommand, button.Command);

                button.Command.Execute(null);
                Assert.True(launched);
            });
        });
    }

    [Fact]
    public void SettingsView_voice_volume_slider_binds_twoway_updates_label_and_previews_draft_volume()
    {
        StaTestApplication.RunOnSta(() =>
        {
            string previousTheme = ThemePaletteService.CurrentThemeKey;
            string? dumpDir = Environment.GetEnvironmentVariable("BACKSEAT_TTS_VOLUME_QA_DIR");
            try
            {
                RunWithBindingTrace(() =>
                {
                    var preview = new FakeVoicePreviewService();
                    (SettingsViewModel vm, FakeConfigService configService, _, _) = SettingsHarness.CreateLoaded(
                        voicePreview: preview,
                        voiceCatalog: new FakeVoiceCatalog(),
                        autoSaveDebounceDelay: TimeSpan.FromHours(1));
                    configService.PatchHandler = patch =>
                    {
                        FakeConfigService.ApplyPatch(configService.View, patch);
                        return Task.FromResult(new ConfigPatchResult
                        {
                            Config = configService.View,
                            RestartRequired = [],
                        });
                    };
                    vm.Update(SettingsHarness.CreateSnapshot());
                    vm.OpenSection(SettingsSection.VoiceAndAudio);

                    var view = new SettingsView { DataContext = vm };
                    VisualFixture.RenderPng(view, 1280, 820);
                    FlushDispatcher(view);

                    var volumeRow = Assert.IsType<Grid>(view.FindName("TtsVolumeRow"));
                    var volumeTitleText = Assert.IsType<TextBlock>(view.FindName("TtsVolumeTitleText"));
                    var volumeDescriptionText = Assert.IsType<TextBlock>(view.FindName("TtsVolumeDescriptionText"));
                    var volumeControls = Assert.IsType<StackPanel>(view.FindName("TtsVolumeControls"));
                    var volumeSlider = Assert.IsType<Slider>(view.FindName("TtsVolumeSlider"));
                    var volumeValueText = Assert.IsType<TextBlock>(view.FindName("TtsVolumeValueText"));
                    var testVoiceButton = Assert.IsType<Button>(view.FindName("TestVoiceButton"));
                    var scroll = Assert.IsType<ScrollViewer>(view.FindName("ContentScroll"));

                    Assert.Equal("Voice volume", volumeTitleText.Text);
                    Assert.DoesNotContain("\u2014", volumeDescriptionText.Text, StringComparison.Ordinal);
                    Assert.Equal("Voice volume", AutomationProperties.GetName(volumeSlider));
                    Assert.Equal(0, volumeSlider.Minimum, 9);
                    Assert.Equal(200, volumeSlider.Maximum, 9);
                    Assert.Equal(5, volumeSlider.TickFrequency, 9);
                    Assert.True(volumeSlider.IsSnapToTickEnabled);
                    Assert.Equal(100, volumeSlider.Value, 9);
                    Assert.Equal("100%", volumeValueText.Text);
                    Assert.Equal(0, Grid.GetRow(volumeControls));
                    Assert.Equal(1, Grid.GetColumn(volumeControls));
                    Assert.Equal(Visibility.Visible, volumeRow.Visibility);

                    volumeSlider.Value = 160;
                    FlushDispatcher(view);
                    Assert.Equal(160, vm.TtsVolumePercent, 9);
                    Assert.Equal("160% (Boost)", vm.TtsVolumeLabel);
                    Assert.Equal("160% (Boost)", volumeValueText.Text);
                    Assert.Equal(1.6, vm.Draft!.Tts.Volume, 9);

                    Assert.True(testVoiceButton.IsEnabled);
                    vm.ToggleVoicePreviewAsync().GetAwaiter().GetResult();
                    Assert.Equal(1, preview.PlayCalls);
                    Assert.NotNull(preview.LastRequest);
                    Assert.Equal(1.6, preview.LastRequest!.Volume, 9);

                    volumeSlider.Value = 0;
                    FlushDispatcher(view);
                    Assert.Equal(0, vm.TtsVolumePercent, 9);
                    Assert.Equal("Muted (0%)", volumeValueText.Text);

                    vm.TtsVolumePercent = 150;
                    FlushDispatcher(view);
                    Assert.Equal(150, volumeSlider.Value, 9);
                    Assert.Equal("150% (Boost)", volumeValueText.Text);

                    foreach ((int width, int height) in new[] { (1280, 820), (760, 800), (560, 800) })
                    {
                        VisualFixture.RenderPng(view, width, height);
                        FlushDispatcher(view);
                        AssertNoHorizontalOverflow(view, width);
                        Assert.True(
                            scroll.ExtentWidth <= scroll.ViewportWidth + 0.5,
                            $"Voice volume at {width}: extent {scroll.ExtentWidth} exceeded viewport {scroll.ViewportWidth}.");
                    }

                    Assert.Equal(1, Grid.GetRow(volumeControls));
                    Assert.Equal(0, Grid.GetColumn(volumeControls));
                    Assert.Equal(2, Grid.GetColumnSpan(volumeControls));

                    if (!string.IsNullOrWhiteSpace(dumpDir))
                    {
                        Directory.CreateDirectory(dumpDir);
                        foreach (string themeKey in new[] { ThemeCatalog.CarbonCobalt, ThemeCatalog.ObsidianAzure })
                        {
                            ThemePaletteService.ApplyTheme(themeKey);
                            foreach ((int width, int height) in new[] { (1280, 820), (760, 800) })
                            {
                                var captureView = new SettingsView { DataContext = vm };
                                var host = new Window
                                {
                                    Content = captureView,
                                    Width = width,
                                    Height = height,
                                    WindowStyle = WindowStyle.None,
                                    ResizeMode = ResizeMode.NoResize,
                                    Background = (Brush)Application.Current!.FindResource("BgCanvasBrush"),
                                };
                                TestWindowPlacement.PositionOnSecondaryMonitor(host);
                                try
                                {
                                    host.Show();
                                    FlushDispatcher(captureView);
                                    captureView.UpdateLayout();
                                    var captureScroll = Assert.IsType<ScrollViewer>(captureView.FindName("ContentScroll"));
                                    var captureVoiceHeader = FindVisualChildren<TextBlock>(captureView)
                                        .First(tb => string.Equals(tb.Text, "Voice replies & chimes", StringComparison.Ordinal));
                                    var scrollContent = Assert.IsAssignableFrom<Visual>(captureScroll.Content);
                                    Point headerPos = captureVoiceHeader.TransformToAncestor(scrollContent).Transform(new Point(0, 0));
                                    captureScroll.ScrollToVerticalOffset(Math.Max(0, headerPos.Y - 16));
                                    FlushDispatcher(captureView);
                                    captureView.UpdateLayout();

                                    AssertNoHorizontalOverflow(captureView, width);
                                    Assert.True(
                                        captureScroll.ExtentWidth <= captureScroll.ViewportWidth + 0.5,
                                        $"QA {themeKey} {width}x{height}: extent {captureScroll.ExtentWidth} exceeded viewport {captureScroll.ViewportWidth}.");

                                    string path = Path.Combine(dumpDir, $"voice-volume-{themeKey}-{width}x{height}.png");
                                    VisualFixture.RenderPngToFile(host, width, height, path);
                                }
                                finally
                                {
                                    host.Close();
                                }
                            }
                        }
                    }
                });
            }
            finally
            {
                ThemePaletteService.ApplyTheme(previousTheme);
            }
        });
    }

    private static SettingRowControl FindVisibleSettingRow(DependencyObject root, string title)
    {
        foreach (SettingRowControl row in FindVisualChildren<SettingRowControl>(root))
        {
            if (string.Equals(row.Title, title, StringComparison.Ordinal))
            {
                return row;
            }
        }

        throw new InvalidOperationException($"Setting row '{title}' not found.");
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
                bounds = element.TransformToAncestor(root).TransformBounds(new Rect(0, 0, element.ActualWidth, element.ActualHeight));
            }
            catch (InvalidOperationException)
            {
                continue;
            }

            string detail = element is TextBlock textBlock ? $" text='{textBlock.Text}'" : string.Empty;
            Assert.True(
                bounds.Right <= width + 1.0,
                $"{element.GetType().Name}{detail} (parent {VisualTreeHelper.GetParent(element)?.GetType().Name}) overflowed at width {width}: left {bounds.Left}, right {bounds.Right}.");
            Assert.True(
                bounds.Left >= -1.0,
                $"{element.GetType().Name} underflowed at width {width}: left {bounds.Left}.");
        }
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

    internal static void RunWithBindingTrace(Action action)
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
    }

    private sealed class CancellationAwareVoiceActivityDetector(
        TaskCompletionSource started,
        TaskCompletionSource canceled) : IVoiceActivityDetector
    {
        private int _ensureReadyCalls;

        public int EnsureReadyCalls => Volatile.Read(ref _ensureReadyCalls);

        public bool IsReady { get; private set; }

        public string ActiveEngine => IsReady ? "silero_vad" : "rms";

        public float? EvaluateFrame(ReadOnlySpan<short> pcm16k) => null;

        public void Reset()
        {
        }

        public async Task<bool> EnsureReadyAsync(
            IProgress<double>? progress = null,
            CancellationToken ct = default)
        {
            Interlocked.Increment(ref _ensureReadyCalls);
            started.TrySetResult();
            try
            {
                await Task.Delay(Timeout.InfiniteTimeSpan, ct).ConfigureAwait(false);
                return true;
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested)
            {
                canceled.TrySetResult();
                return false;
            }
        }
    }

    private static bool IsEffectivelyVisible(DependencyObject element)
    {
        DependencyObject? current = element;
        while (current is not null)
        {
            if (current is UIElement { Visibility: not Visibility.Visible })
            {
                return false;
            }

            current = VisualTreeHelper.GetParent(current);
        }

        return true;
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
