using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Media;
using Backseat.App.Controls.Settings;
using Backseat.App.Tests.Infrastructure;
using Backseat.App.ViewModels;
using Backseat.App.Views;
using Backseat.Core.Contracts;
using Xunit;

namespace Backseat.App.Tests.Ui;

public sealed class AudioTestPanelStaTests
{
    private static SettingsView CreateExpandedView(SettingsViewModel vm)
    {
        vm.OpenSection(SettingsSection.VoiceAndAudio);
        var view = new SettingsView { DataContext = vm };
        var advanced = Assert.IsType<Expander>(view.FindName("AdvancedExpander"));
        advanced.IsExpanded = true;
        return view;
    }

    [Fact]
    public void SettingsView_inline_mic_test_renders_meter_readout_marker_position_and_errors()
    {
        StaTestApplication.RunOnSta(() =>
        {
            SettingsViewStaTests.RunWithBindingTrace(() =>
            {
                var audioTest = new FakeAudioTestService();
                (SettingsViewModel vm, _, _, _) = SettingsHarness.CreateLoaded(
                    configureConfig: view =>
                    {
                        view.Audio.RecordingMode = "tap_silence";
                        view.Audio.SilenceDetector = "rms";
                        view.Audio.SilenceThresholdRms = 0.1;
                    },
                    audioTest: audioTest);
                SettingsView panel = CreateExpandedView(vm);

                byte[] png = VisualFixture.RenderPng(panel, 1280, 800);
                Assert.NotEmpty(png);

                var micButton = Assert.IsType<Button>(panel.FindName("MicTestButton"));
                var chimeButton = Assert.IsType<Button>(panel.FindName("PlayChimeButton"));
                var meterPanel = Assert.IsType<StackPanel>(panel.FindName("MicTestMeterPanel"));
                var meterBar = Assert.IsType<ProgressBar>(panel.FindName("MeterBar"));
                var meterHost = Assert.IsType<Grid>(panel.FindName("MeterHost"));
                var marker = Assert.IsType<Border>(panel.FindName("ThresholdMarker"));

                Assert.Equal("Test mic", micButton.Content);
                Assert.Equal("Test microphone", AutomationProperties.GetName(micButton));
                Assert.Equal("Test chime", chimeButton.Content);
                Assert.Equal("Play test chime", AutomationProperties.GetName(chimeButton));
                Assert.True(micButton.IsEnabled);
                Assert.True(chimeButton.IsEnabled);
                Assert.Equal(Visibility.Collapsed, meterPanel.Visibility);
                Assert.Equal(3, meterBar.Height, 1);
                Assert.Equal(0, meterBar.Minimum);
                Assert.Equal(1, meterBar.Maximum);
                Assert.Contains(FindVisualChildren<TextBlock>(panel), block => block.Text == "--");

                var track = Assert.IsType<Border>(meterBar.Template.FindName("PART_Track", meterBar));
                var indicator = Assert.IsType<Border>(meterBar.Template.FindName("PART_Indicator", meterBar));
                Assert.Same(panel.FindResource("FillTrackBrush"), track.Background);
                Assert.Same(panel.FindResource("AccentBrush"), indicator.Background);

                vm.ToggleMicTestCommand.Execute(null);
                panel.UpdateLayout();
                Assert.Equal("Stop", micButton.Content);
                Assert.Equal(Visibility.Visible, meterPanel.Visibility);
                Assert.Equal(Visibility.Visible, marker.Visibility);
                Assert.Equal(1, marker.Width, 9);
                Assert.Same(panel.FindResource("TextSecondaryBrush"), marker.Background);
                Assert.True(meterHost.ActualWidth > 0);
                Assert.Equal(0.5, vm.SilenceThresholdMarkerFraction, 9);
                Assert.Equal(MarkerLeft(meterHost, marker, 0.5), marker.Margin.Left, 0.5);

                vm.SilenceThresholdRmsText = "0.02";
                panel.UpdateLayout();
                Assert.Equal(0.1, vm.SilenceThresholdMarkerFraction, 9);
                Assert.Equal(MarkerLeft(meterHost, marker, 0.1), marker.Margin.Left, 0.5);

                double wideTrack = meterHost.ActualWidth;
                VisualFixture.RenderPng(panel, 560, 800);
                panel.UpdateLayout();
                Assert.True(meterHost.ActualWidth < wideTrack);
                Assert.Equal(MarkerLeft(meterHost, marker, 0.1), marker.Margin.Left, 0.5);
                AssertNoHorizontalOverflow(panel, 560);

                vm.RecordingMode = "hold";
                panel.UpdateLayout();
                Assert.Equal(Visibility.Collapsed, marker.Visibility);
                Assert.Equal(Visibility.Visible, meterPanel.Visibility);

                vm.RecordingMode = "tap_silence";
                panel.UpdateLayout();
                Assert.Equal(Visibility.Visible, marker.Visibility);

                Assert.Equal("0.000", vm.MicTestLevelText);
                audioTest.LevelCallback!(0.05f);
                panel.UpdateLayout();
                Assert.Equal("0.050", vm.MicTestLevelText);
                Assert.Contains(FindVisualChildren<TextBlock>(panel), block => block.Text == "0.050");
                Assert.Equal(0.25, meterBar.Value, 6);
                Assert.Equal(0.25, vm.MicTestBarFraction, 6);

                vm.StopMicTest();
                panel.UpdateLayout();
                Assert.Equal("Test mic", micButton.Content);
                Assert.Equal(Visibility.Collapsed, meterPanel.Visibility);
                Assert.Contains(FindVisualChildren<TextBlock>(panel), block => block.Text == "--");

                vm.ToggleMicTestCommand.Execute(null);
                audioTest.ErrorCallback!("No microphone found");
                panel.UpdateLayout();
                Assert.Equal("Test mic", micButton.Content);
                Assert.True(vm.HasAudioTestError);
                Assert.Equal(Visibility.Visible, meterPanel.Visibility);
                TextBlock? errorBlock = FindVisualChildren<TextBlock>(panel)
                    .FirstOrDefault(block => block.Text == "No microphone found");
                Assert.NotNull(errorBlock);
                Assert.Equal(Visibility.Visible, errorBlock!.Visibility);

                VisualFixture.RenderPng(panel, 560, 800);
                AssertNoHorizontalOverflow(panel, 560);
            });
        });
    }

    [Fact]
    public void SettingsView_inline_test_voice_button_hint_status_and_error_states()
    {
        StaTestApplication.RunOnSta(() =>
        {
            SettingsViewStaTests.RunWithBindingTrace(() =>
            {
                var preview = new FakeVoicePreviewService { CanPreview = false };
                (SettingsViewModel vm, _, _, _) = SettingsHarness.CreateLoaded(
                    voicePreview: preview,
                    voiceCatalog: new FakeVoiceCatalog());
                vm.OpenSection(SettingsSection.VoiceAndAudio);
                var panel = new SettingsView { DataContext = vm };

                byte[] png = VisualFixture.RenderPng(panel, 560, 800);
                Assert.NotEmpty(png);

                var voiceButton = Assert.IsType<Button>(panel.FindName("TestVoiceButton"));
                Grid voiceRow = Assert.IsType<Grid>(panel.FindName("TtsVoiceRow"));
                Assert.Contains(voiceButton, FindVisualChildren<Button>(voiceRow));
                Assert.Equal("Test voice", voiceButton.Content);
                Assert.Equal("Test voice", AutomationProperties.GetName(voiceButton));
                Assert.False(voiceButton.IsEnabled);
                Assert.Contains(
                    FindVisualChildren<TextBlock>(voiceRow),
                    block => block.Text == "Voice engine is still loading..." && block.Visibility == Visibility.Visible);

                preview.CanPreview = true;
                vm.Update(SettingsHarness.CreateSnapshot(engine: SettingsHarness.CreateEngine(ttsReady: true)));
                panel.UpdateLayout();
                Assert.True(voiceButton.IsEnabled);
                Assert.Equal("Test voice", voiceButton.Content);

                var pending = new TaskCompletionSource<VoicePreviewResult>(TaskCreationOptions.RunContinuationsAsynchronously);
                preview.Handler = (_, _) => pending.Task;
                _ = vm.ToggleVoicePreviewAsync();
                panel.UpdateLayout();

                Assert.Equal("Stop test", voiceButton.Content);
                TextBlock status = FindVisualChildren<TextBlock>(voiceRow)
                    .Single(block => block.Text == "Playing voice preview");
                Assert.Equal(Visibility.Visible, status.Visibility);
                Assert.Same(panel.FindResource("TextMutedBrush"), status.Foreground);

                voiceButton.Command!.Execute(null);
                panel.UpdateLayout();
                Assert.Equal("Test voice", voiceButton.Content);
                Assert.Equal(Visibility.Collapsed, status.Visibility);
                pending.SetCanceled();
                panel.UpdateLayout();

                preview.Handler = (_, _) => Task.FromResult(new VoicePreviewResult(false, false, "No voice files found."));
                _ = vm.ToggleVoicePreviewAsync();
                panel.UpdateLayout();

                Assert.Equal("Test voice", voiceButton.Content);
                TextBlock error = FindVisualChildren<TextBlock>(voiceRow)
                    .Single(block => block.Text == "No voice files found.");
                Assert.Equal(Visibility.Visible, error.Visibility);
                Assert.Same(panel.FindResource("StateErrorBrush"), error.Foreground);
                Assert.Equal(Visibility.Collapsed, status.Visibility);
                AssertNoHorizontalOverflow(panel, 560);
            });
        });
    }

    [Fact]
    public void SettingsView_inline_vad_speech_probability_meter_text_and_threshold_marker()
    {
        StaTestApplication.RunOnSta(() =>
        {
            SettingsViewStaTests.RunWithBindingTrace(() =>
            {
                var audioTest = new FakeAudioTestService();
                (SettingsViewModel vm, _, _, _) = SettingsHarness.CreateLoaded(
                    configureConfig: view => view.Audio.RecordingMode = "tap_silence",
                    audioTest: audioTest);
                SettingsView panel = CreateExpandedView(vm);

                byte[] png = VisualFixture.RenderPng(panel, 1280, 800);
                Assert.NotEmpty(png);

                var rmsMarker = Assert.IsType<Border>(panel.FindName("ThresholdMarker"));
                var speechPanel = Assert.IsType<StackPanel>(panel.FindName("SpeechProbabilityMeterPanel"));
                var speechHost = Assert.IsType<Grid>(panel.FindName("SpeechMeterHost"));
                var speechBar = Assert.IsType<ProgressBar>(panel.FindName("SpeechMeterBar"));
                var vadMarker = Assert.IsType<Border>(panel.FindName("VadThresholdMarker"));

                Assert.Equal(Visibility.Collapsed, speechPanel.Visibility);
                Assert.Equal(Visibility.Collapsed, rmsMarker.Visibility);
                Assert.Equal("Speech probability: --", vm.MicTestSpeechProbabilityText);
                Assert.Equal(0, vm.SpeechProbabilityBarFraction, 9);
                Assert.False(vm.HasMicTestSpeechProbability);
                Assert.False(vm.ShowSpeechProbabilityMeter);
                Assert.Equal(3, speechBar.Height, 1);
                Assert.Equal(0, speechBar.Minimum);
                Assert.Equal(1, speechBar.Maximum);

                vm.ToggleMicTestCommand.Execute(null);
                panel.UpdateLayout();
                Assert.Equal(Visibility.Collapsed, speechPanel.Visibility);
                Assert.Equal("Speech probability: --", vm.MicTestSpeechProbabilityText);

                audioTest.ProbabilityCallback!(0.82f);
                panel.UpdateLayout();

                Assert.True(vm.IsMicTesting);
                Assert.Equal(Visibility.Visible, speechPanel.Visibility);
                Assert.Equal(0.82, speechBar.Value, 6);
                Assert.Equal(0.82, vm.SpeechProbabilityBarFraction, 6);
                Assert.Equal("Speech probability: 82%", vm.MicTestSpeechProbabilityText);
                TextBlock readout = Assert.Single(
                    FindVisualChildren<TextBlock>(panel),
                    block => block.Text == "Speech probability: 82%");
                Assert.Equal(Visibility.Visible, readout.Visibility);
                Assert.Same(panel.FindResource("TextSecondaryBrush"), readout.Foreground);
                Assert.Contains(
                    FindVisualChildren<TextBlock>(speechPanel),
                    block => block.Text == "VAD" && block.Visibility == Visibility.Visible);

                var speechTrack = Assert.IsType<Border>(speechBar.Template.FindName("PART_Track", speechBar));
                var speechIndicator = Assert.IsType<Border>(speechBar.Template.FindName("PART_Indicator", speechBar));
                Assert.Same(panel.FindResource("FillTrackBrush"), speechTrack.Background);
                Assert.Same(panel.FindResource("AccentBrush"), speechIndicator.Background);

                Assert.Equal(Visibility.Visible, vadMarker.Visibility);
                Assert.Equal(1, vadMarker.Width, 9);
                Assert.Same(panel.FindResource("TextSecondaryBrush"), vadMarker.Background);
                Assert.True(speechHost.ActualWidth > 0);
                Assert.Equal(0.5, vm.VadThresholdMarkerFraction, 9);
                Assert.Equal(MarkerLeft(speechHost, vadMarker, 0.5), vadMarker.Margin.Left, 0.5);
                Assert.Equal(Visibility.Collapsed, rmsMarker.Visibility);

                var vadSlider = FindVisualChildren<Slider>(panel)
                    .Single(slider => AutomationProperties.GetName(slider) == "Speech probability threshold");
                Assert.Equal(0.5, vadSlider.Value, 6);
                vm.VadThresholdText = "0.8";
                panel.UpdateLayout();
                Assert.Equal(0.8, vadSlider.Value, 6);
                Assert.Equal(0.8, vm.VadThresholdMarkerFraction, 9);
                Assert.Equal("Strict", vm.VadThresholdLabel);
                Assert.Equal(MarkerLeft(speechHost, vadMarker, 0.8), vadMarker.Margin.Left, 0.5);

                vadSlider.Value = 0.2;
                panel.UpdateLayout();
                Assert.Equal("0.2", vm.VadThresholdText);
                Assert.Equal(0.2, vm.Draft!.Audio.VadThreshold, 6);
                Assert.Equal("Low", vm.VadThresholdLabel);
                Assert.Equal(0.2, vm.VadThresholdMarkerFraction, 6);

                VisualFixture.RenderPng(panel, 560, 800);
                panel.UpdateLayout();
                Assert.Equal(MarkerLeft(speechHost, vadMarker, 0.2), vadMarker.Margin.Left, 0.5);
                AssertNoHorizontalOverflow(panel, 560);

                audioTest.ProbabilityCallback!(null);
                panel.UpdateLayout();
                Assert.Equal(Visibility.Collapsed, speechPanel.Visibility);
                Assert.Equal("Speech probability: --", vm.MicTestSpeechProbabilityText);
                Assert.Equal(0, vm.SpeechProbabilityBarFraction, 9);
                Assert.False(vm.HasMicTestSpeechProbability);

                audioTest.ProbabilityCallback!(0.82f);
                panel.UpdateLayout();
                Assert.Equal(Visibility.Visible, speechPanel.Visibility);
                Assert.Equal(Visibility.Collapsed, rmsMarker.Visibility);

                vm.SilenceDetector = "rms";
                panel.UpdateLayout();
                Assert.Equal(Visibility.Collapsed, speechPanel.Visibility);
                Assert.Equal(Visibility.Visible, rmsMarker.Visibility);
                Assert.True(rmsMarker.ActualHeight > 0);

                vm.SilenceDetector = "vad";
                panel.UpdateLayout();
                Assert.Equal(Visibility.Visible, speechPanel.Visibility);
                Assert.Equal(Visibility.Collapsed, rmsMarker.Visibility);
                Assert.Equal(Visibility.Visible, vadMarker.Visibility);
                AssertNoHorizontalOverflow(panel, 560);

                vm.StopMicTest();
                panel.UpdateLayout();
                Assert.Equal(Visibility.Collapsed, speechPanel.Visibility);
                Assert.Equal("Speech probability: --", vm.MicTestSpeechProbabilityText);
            });
        });
    }

    private static double MarkerLeft(Grid meterHost, Border marker, double fraction)
    {
        return Math.Max(0, meterHost.ActualWidth - marker.Width) * fraction;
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

            Assert.True(
                bounds.Right <= width + 1.0,
                $"{element.GetType().Name} overflowed width {width}: right {bounds.Right}.");
            Assert.True(
                bounds.Left >= -1.0,
                $"{element.GetType().Name} underflowed width {width}: left {bounds.Left}.");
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
}
