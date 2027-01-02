using System.IO;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Threading;
using Backseat.App.Controls.Settings;
using Backseat.App.Infrastructure;
using Backseat.App.Tests.Infrastructure;
using Backseat.App.Themes;
using Backseat.App.ViewModels;
using Backseat.App.Views;
using Backseat.Core.Contracts;
using Xunit;

namespace Backseat.App.Tests.Ui;

public sealed class Back64VoiceTimingUnitsStaTests
{
    [Fact]
    public void Voice_timing_rows_show_visible_non_editable_ms_units_without_breaking_binding_validation_or_alignment()
    {
        StaTestApplication.RunOnSta(() =>
        {
            SettingsViewStaTests.RunWithBindingTrace(() =>
            {
                var vad = new FakeVoiceActivityDetector { IsReady = true };
                (SettingsViewModel vm, _, _, _) = SettingsHarness.CreateLoaded(
                    configureConfig: view =>
                    {
                        view.Audio.RecordingMode = "tap_silence";
                        view.Audio.SilenceDetector = "rms";
                    },
                    vad: vad);
                vm.Update(SettingsHarness.CreateSnapshot() with
                {
                    Ui = new UiSettingsView
                    {
                        RecordingMode = "tap_silence",
                        SilenceDetector = "rms",
                    },
                });
                vm.OpenSection(SettingsSection.VoiceAndAudio);
                var view = new SettingsView { DataContext = vm };
                SettingRowControl stopRow = Assert.IsType<SettingRowControl>(view.FindName("SilenceStopRow"));
                SettingRowControl rmsRow = Assert.IsType<SettingRowControl>(view.FindName("SilenceThresholdRow"));
                SettingRowControl minRow = Assert.IsType<SettingRowControl>(view.FindName("MinSpeechRow"));
                SettingRowControl timeoutRow = Assert.IsType<SettingRowControl>(view.FindName("NoSpeechTimeoutRow"));
                var scroll = Assert.IsType<ScrollViewer>(view.FindName("ContentScroll"));

                foreach ((int width, int height) in new[] { (1280, 800), (560, 800) })
                {
                    byte[] png = VisualFixture.RenderPng(view, width, height);
                    Assert.NotEmpty(png);
                    FlushDispatcher(view);
                    ComboBox recordingModeCombo = Assert.Single(
                        FindVisualChildren<ComboBox>(view),
                        box => AutomationProperties.GetName(box) == "Recording mode");

                    (TextBox stopBox, TextBlock stopUnit) = AssertUnitRow(
                        view,
                        stopRow,
                        "Silence before auto-send",
                        "ms",
                        "900");
                    (TextBox rmsBox, TextBlock rmsUnit) = AssertUnitRow(
                        view,
                        rmsRow,
                        "Silence threshold",
                        "RMS",
                        "0.015");
                    (TextBox minBox, TextBlock minUnit) = AssertUnitRow(
                        view,
                        minRow,
                        "Minimum speech",
                        "ms",
                        "250");
                    (TextBox timeoutBox, TextBlock timeoutUnit) = AssertUnitRow(
                        view,
                        timeoutRow,
                        "No speech timeout",
                        "ms",
                        "4000");

                    Rect recordingBounds = BoundsInAncestor(view, recordingModeCombo);
                    Rect stopBounds = BoundsInAncestor(view, stopBox);
                    Rect rmsBounds = BoundsInAncestor(view, rmsBox);
                    Rect minBounds = BoundsInAncestor(view, minBox);
                    Rect timeoutBounds = BoundsInAncestor(view, timeoutBox);
                    Assert.Equal(180, stopBounds.Width, 1);
                    Assert.Equal(180, rmsBounds.Width, 1);
                    Assert.Equal(180, minBounds.Width, 1);
                    Assert.Equal(180, timeoutBounds.Width, 1);
                    Assert.Equal(stopBounds.Left, rmsBounds.Left, 1);
                    Assert.Equal(stopBounds.Left, minBounds.Left, 1);
                    Assert.Equal(stopBounds.Left, timeoutBounds.Left, 1);
                    if (width < 700)
                    {
                        Assert.Equal(recordingBounds.Left, stopBounds.Left, 1);
                    }
                    else
                    {
                        Assert.Equal(recordingBounds.Right, stopBounds.Right, 1);
                        Assert.Equal(recordingBounds.Right, rmsBounds.Right, 1);
                        Assert.Equal(recordingBounds.Right, minBounds.Right, 1);
                        Assert.Equal(recordingBounds.Right, timeoutBounds.Right, 1);
                    }

                    Assert.Equal("ms", stopUnit.Text);
                    Assert.Equal("ms", minUnit.Text);
                    Assert.Equal("ms", timeoutUnit.Text);
                    Assert.Equal("RMS", rmsUnit.Text);
                    AssertNoHorizontalOverflow(view, width);
                    Assert.True(
                        scroll.ExtentWidth <= scroll.ViewportWidth + 0.5,
                        $"Width {width}: extent {scroll.ExtentWidth} exceeded viewport {scroll.ViewportWidth}.");
                }

                TextBox stopTextBox = Assert.Single(
                    FindVisualChildren<TextBox>(stopRow),
                    box => AutomationProperties.GetName(box) == "Silence before auto-send");
                TextBox minTextBox = Assert.Single(
                    FindVisualChildren<TextBox>(minRow),
                    box => AutomationProperties.GetName(box) == "Minimum speech");
                TextBox timeoutTextBox = Assert.Single(
                    FindVisualChildren<TextBox>(timeoutRow),
                    box => AutomationProperties.GetName(box) == "No speech timeout");

                stopTextBox.Text = "1200";
                minTextBox.Text = "350";
                timeoutTextBox.Text = "4500";
                FlushDispatcher(view);
                Assert.Equal("1200", vm.SilenceStopMsText);
                Assert.Equal(1200, vm.Draft!.Audio.SilenceStopMs);
                Assert.Equal("350", vm.MinSpeechMsText);
                Assert.Equal(350, vm.Draft.Audio.MinSpeechMs);
                Assert.Equal("4500", vm.NoSpeechTimeoutMsText);
                Assert.Equal(4500, vm.Draft.Audio.NoSpeechTimeoutMs);

                vm.SilenceStopMsText = "700";
                vm.MinSpeechMsText = "200";
                vm.NoSpeechTimeoutMsText = "3000";
                FlushDispatcher(view);
                Assert.Equal("700", stopTextBox.Text);
                Assert.Equal("200", minTextBox.Text);
                Assert.Equal("3000", timeoutTextBox.Text);
                Assert.Contains(
                    FindVisualChildren<TextBlock>(stopRow),
                    block => block.Text == "ms" && block.Visibility == Visibility.Visible);
                Assert.Contains(
                    FindVisualChildren<TextBlock>(minRow),
                    block => block.Text == "ms" && block.Visibility == Visibility.Visible);
                Assert.Contains(
                    FindVisualChildren<TextBlock>(timeoutRow),
                    block => block.Text == "ms" && block.Visibility == Visibility.Visible);

                stopTextBox.Text = "50";
                minTextBox.Text = "9999";
                timeoutTextBox.Text = "999";
                FlushDispatcher(view);
                Assert.Equal("50", vm.SilenceStopMsText);
                Assert.Equal("Enter milliseconds between 300 and 5000.", stopRow.Error);
                Assert.Equal("Enter milliseconds between 50 and 3000.", minRow.Error);
                Assert.Equal("Enter milliseconds between 1000 and 30000.", timeoutRow.Error);
                Assert.True(stopRow.ActualHeight > 0);
                Assert.True(minRow.ActualHeight > 0);
                Assert.True(timeoutRow.ActualHeight > 0);
                Assert.Contains(
                    FindVisualChildren<TextBlock>(stopRow),
                    block => block.Text == "ms" && block.Visibility == Visibility.Visible);
                Assert.Contains(
                    FindVisualChildren<TextBlock>(minRow),
                    block => block.Text == "ms" && block.Visibility == Visibility.Visible);
                Assert.Contains(
                    FindVisualChildren<TextBlock>(timeoutRow),
                    block => block.Text == "ms" && block.Visibility == Visibility.Visible);
                AssertNoHorizontalOverflow(view, 560);
            });
        });
    }

    [Fact]
    public void Voice_timing_ms_unit_visual_verification_pngs_render_for_both_themes()
    {
        string? outputDir = Environment.GetEnvironmentVariable("BACKSEAT_BACK64_VISUAL_DIR");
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
                    RenderVoiceTimingUnits(
                        outputDir,
                        ThemeCatalog.CarbonCobalt,
                        "voice_timing_units_carbon_cobalt.png");
                    RenderVoiceTimingUnits(
                        outputDir,
                        ThemeCatalog.ObsidianAzure,
                        "voice_timing_units_obsidian_azure.png");
                    RenderVoiceTimingUnits(
                        outputDir,
                        ThemeCatalog.CarbonCobalt,
                        "voice_timing_units_carbon_cobalt_compact_560x800.png",
                        width: 560,
                        height: 800,
                        topOffset: 200);
                    RenderVoiceTimingUnits(
                        outputDir,
                        ThemeCatalog.ObsidianAzure,
                        "voice_timing_units_obsidian_azure_compact_560x800.png",
                        width: 560,
                        height: 800,
                        topOffset: 200);
                    RenderVoiceTimingUnits(
                        outputDir,
                        ThemeCatalog.CarbonCobalt,
                        "voice_timing_units_rms_carbon_cobalt.png",
                        detector: "rms",
                        scrollToRms: true,
                        topOffset: 235);
                }
                finally
                {
                    ThemePaletteService.ApplyTheme(previousTheme);
                }
            });
        });
    }

    private static void RenderVoiceTimingUnits(
        string outputDir,
        string theme,
        string fileName,
        string detector = "vad",
        int width = 1280,
        int height = 800,
        double topOffset = 340,
        bool scrollToRms = false)
    {
        var vad = new FakeVoiceActivityDetector { IsReady = true };
        (SettingsViewModel vm, _, _, _) = SettingsHarness.CreateLoaded(
            configureConfig: view =>
            {
                view.Audio.RecordingMode = "tap_silence";
                view.Audio.SilenceDetector = detector;
            },
            vad: vad);
        vm.Update(SettingsHarness.CreateSnapshot() with
        {
            Ui = new UiSettingsView
            {
                RecordingMode = "tap_silence",
                SilenceDetector = detector,
            },
        });
        vm.OpenSection(SettingsSection.VoiceAndAudio);
        ThemePaletteService.ApplyTheme(theme);
        var view = new SettingsView { DataContext = vm };
        var scroll = Assert.IsType<ScrollViewer>(view.FindName("ContentScroll"));
        var measureGrid = Assert.IsType<Grid>(view.FindName("ContentMeasureGrid"));
        var targetRow = Assert.IsType<SettingRowControl>(
            view.FindName(scrollToRms ? "SilenceThresholdRow" : "SilenceStopRow"));

        VisualFixture.RenderPng(view, width, height);
        FlushDispatcher(view);
        Point targetPosition = targetRow.TransformToAncestor(measureGrid).Transform(new Point(0, 0));
        scroll.ScrollToVerticalOffset(Math.Max(0, targetPosition.Y - topOffset));
        FlushDispatcher(view);

        string path = Path.Combine(outputDir, fileName);
        VisualFixture.RenderPngToFile(view, width, height, path);
        FlushDispatcher(view);
        Assert.True(File.Exists(path), $"Expected PNG at {path}.");
        Assert.True(new FileInfo(path).Length > 1000, $"PNG at {path} looked empty.");
    }

    private static (TextBox Box, TextBlock Unit) AssertUnitRow(
        SettingsView view,
        SettingRowControl row,
        string automationName,
        string unitText,
        string expectedText)
    {
        Assert.Equal(Visibility.Visible, row.Visibility);
        Assert.True(row.ActualHeight > 0);

        TextBox box = Assert.Single(
            FindVisualChildren<TextBox>(row),
            candidate => AutomationProperties.GetName(candidate) == automationName);
        TextBlock unit = Assert.Single(
            FindVisualChildren<TextBlock>(row),
            candidate => candidate.Text == unitText);

        Assert.Equal(Visibility.Visible, box.Visibility);
        Assert.True(box.ActualWidth > 0);
        Assert.Equal(expectedText, box.Text);
        Assert.Equal(Visibility.Visible, unit.Visibility);
        Assert.True(IsEffectivelyVisible(unit));
        Assert.True(unit.ActualWidth > 0);
        Assert.True(unit.ActualHeight > 0);
        var mutedBrush = Assert.IsType<SolidColorBrush>(view.FindResource("TextMutedBrush"));
        var unitBrush = Assert.IsType<SolidColorBrush>(unit.Foreground);
        Assert.Equal(mutedBrush.Color, unitBrush.Color);
        Assert.Equal(13.0, unit.FontSize);
        Assert.False(unit.IsHitTestVisible);
        Assert.False(unit.Focusable);
        Assert.Equal(HorizontalAlignment.Right, unit.HorizontalAlignment);
        Assert.Equal(VerticalAlignment.Center, unit.VerticalAlignment);

        Rect boxBounds = BoundsInAncestor(row, box);
        Rect unitBounds = BoundsInAncestor(row, unit);
        Assert.True(unitBounds.Left >= boxBounds.Left - 0.5);
        Assert.True(unitBounds.Right <= boxBounds.Right + 0.5);
        Assert.True(unitBounds.Top >= boxBounds.Top - 0.5);
        Assert.True(unitBounds.Bottom <= boxBounds.Bottom + 0.5);
        Assert.True(
            box.Padding.Right >= boxBounds.Right - unitBounds.Left - 0.5,
            $"{automationName}: text padding {box.Padding.Right} did not clear the {unitText} label.");
        Assert.True(
            Math.Abs(((unitBounds.Top + unitBounds.Bottom) / 2) - ((boxBounds.Top + boxBounds.Bottom) / 2)) <= 1.0,
            $"{automationName}: {unitText} label was not vertically centered inside the input.");
        return (box, unit);
    }

    private static Rect BoundsInAncestor(FrameworkElement ancestor, FrameworkElement element)
    {
        return element.TransformToAncestor(ancestor)
            .TransformBounds(new Rect(0, 0, element.ActualWidth, element.ActualHeight));
    }

    private static void FlushDispatcher(SettingsView view)
    {
        view.Dispatcher.Invoke(() => { }, DispatcherPriority.ContextIdle);
        view.UpdateLayout();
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
}
