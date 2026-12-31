using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Threading;
using Backseat.App.Controls.Live;
using Backseat.App.Controls.Settings;
using Backseat.App.Tests.Infrastructure;
using Backseat.App.Themes;
using Backseat.App.ViewModels;
using Backseat.App.Views;
using Backseat.Core.Contracts;
using Xunit;

namespace Backseat.App.Tests.Ui;

public sealed class Back3Wave2VisualVerifyTests
{
    [Fact]
    public void Back3_wave2_visual_verification_pngs_render_for_both_themes()
    {
        string? outputDir = Environment.GetEnvironmentVariable("BACKSEAT_BACK3_WAVE2_VISUAL_DIR");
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
                    RenderSettingsOpenMic(outputDir);
                    RenderSettingsHotkeysMicMute(outputDir);
                    RenderStatusDockOpenMic(outputDir);
                }
                finally
                {
                    ThemePaletteService.ApplyTheme(previousTheme);
                }
            });
        });
    }

    private static void RenderSettingsOpenMic(string outputDir)
    {
        var vad = new FakeVoiceActivityDetector();
        var orchestrator = new LiveFakeOrchestrator
        {
            LastError = "Voice detector download was interrupted. Check your connection and retry.",
        };
        (SettingsViewModel vm, _, _, _) = SettingsHarness.CreateLoaded(
            configureConfig: view =>
            {
                view.Audio.RecordingMode = "open_mic";
                view.Audio.VadThreshold = 0.55;
            },
            vad: vad,
            orchestrator: orchestrator);
        vm.Update(SettingsHarness.CreateSnapshot() with
        {
            Ui = new UiSettingsView { RecordingMode = "open_mic", VadThreshold = 0.55 },
        });
        vm.OpenSection(SettingsSection.VoiceAndAudio);

        foreach (string theme in new[] { ThemeCatalog.CarbonCobalt, ThemeCatalog.ObsidianAzure })
        {
            ThemePaletteService.ApplyTheme(theme);
            var view = new SettingsView { DataContext = vm };
            string widePath = Path.Combine(outputDir, $"settings-openmic-{theme}-1280x800.png");
            VisualFixture.RenderPngToFile(view, 1280, 800, widePath);
            Flush(view);
            AssertPngExists(widePath);

            var scroll = Assert.IsType<ScrollViewer>(view.FindName("ContentScroll"));
            var measureGrid = Assert.IsType<Grid>(view.FindName("ContentMeasureGrid"));
            var recordingRow = Assert.IsType<SettingRowControl>(view.FindName("RecordingModeRow"));
            var vadRow = Assert.IsType<Grid>(view.FindName("VadThresholdRow"));
            VisualFixture.RenderPng(view, 560, 560);
            view.UpdateLayout();
            Point recordingPos = recordingRow.TransformToAncestor(measureGrid).Transform(new Point(0, 0));
            scroll.ScrollToVerticalOffset(Math.Max(0, recordingPos.Y));
            Flush(view);

            string compactPath = Path.Combine(outputDir, $"settings-openmic-{theme}-560x560.png");
            VisualFixture.RenderPngToFile(view, 560, 560, compactPath);
            Flush(view);
            AssertPngExists(compactPath);
            Assert.True(vadRow.ActualHeight > 0);
        }
    }

    private static void RenderSettingsHotkeysMicMute(string outputDir)
    {
        (SettingsViewModel vm, _, _, _) = SettingsHarness.CreateLoaded();
        vm.Update(SettingsHarness.CreateSnapshot());
        vm.OpenSection(SettingsSection.Hotkeys);

        foreach (string theme in new[] { ThemeCatalog.CarbonCobalt, ThemeCatalog.ObsidianAzure })
        {
            ThemePaletteService.ApplyTheme(theme);
            var view = new SettingsView { DataContext = vm };
            var moreHotkeys = Assert.IsType<Expander>(view.FindName("MoreHotkeysExpander"));
            moreHotkeys.IsExpanded = true;
            Flush(view);

            var scroll = Assert.IsType<ScrollViewer>(view.FindName("ContentScroll"));
            var measureGrid = Assert.IsType<Grid>(view.FindName("ContentMeasureGrid"));
            VisualFixture.RenderPng(view, 560, 560);
            Flush(view);
            TextBlock pauseLabel = FindVisualChildren<TextBlock>(view)
                .First(block => string.Equals(block.Text, "Pause open mic", StringComparison.Ordinal));
            Point pausePos = pauseLabel.TransformToAncestor(measureGrid).Transform(new Point(0, 0));
            scroll.ScrollToVerticalOffset(Math.Max(0, pausePos.Y - 140));
            Flush(view);

            string path = Path.Combine(outputDir, $"settings-hotkeys-micmute-{theme}-560x560.png");
            VisualFixture.RenderPngToFile(view, 560, 560, path);
            Flush(view);
            AssertPngExists(path);
        }
    }

    private static void RenderStatusDockOpenMic(string outputDir)
    {
        using var harness = new LiveHarness();
        LiveViewModel liveVm = harness.ViewModel;
        UiSnapshot openMic = LiveTestData.Ready() with
        {
            Ui = new UiSettingsView { RecordingMode = "open_mic" },
            Hotkeys = LiveTestData.Hotkeys() with { ToggleMicMute = "CTRL+ALT+M" },
            IsMicMuted = false,
            IsOpenMicActive = true,
            Detail = string.Empty,
        };
        liveVm.ApplySnapshot(openMic);

        var dock = new StatusDockControl
        {
            State = liveVm.State,
            Label = liveVm.DockHeadline,
            Detail = liveVm.StatusDetail,
            IsTtsMuted = liveVm.IsTtsMuted,
            ToggleMuteCommand = liveVm.ToggleMuteCommand,
            IsOpenMicMode = liveVm.IsOpenMicMode,
            IsMicMuted = liveVm.IsMicMuted,
            ToggleMicMuteCommand = liveVm.ToggleMicMuteCommand,
            StopSpeakingCommand = liveVm.StopSpeakingCommand,
            ResetSessionCommand = liveVm.ResetSessionCommand,
        };

        foreach (string theme in new[] { ThemeCatalog.CarbonCobalt, ThemeCatalog.ObsidianAzure })
        {
            ThemePaletteService.ApplyTheme(theme);
            string livePath = Path.Combine(outputDir, $"statusdock-openmic-live-{theme}.png");
            VisualFixture.RenderPngToFile(dock, 224, 104, livePath);
            AssertPngExists(livePath);
        }

        liveVm.ApplySnapshot(openMic with
        {
            IsMicMuted = true,
            IsOpenMicActive = false,
            Detail = "Microphone paused",
        });
        dock.State = liveVm.State;
        dock.Label = liveVm.DockHeadline;
        dock.Detail = liveVm.StatusDetail;
        dock.IsMicMuted = liveVm.IsMicMuted;

        foreach (string theme in new[] { ThemeCatalog.CarbonCobalt, ThemeCatalog.ObsidianAzure })
        {
            ThemePaletteService.ApplyTheme(theme);
            string pausedPath = Path.Combine(outputDir, $"statusdock-openmic-paused-{theme}.png");
            VisualFixture.RenderPngToFile(dock, 224, 104, pausedPath);
            AssertPngExists(pausedPath);
        }
    }

    private static void Flush(SettingsView view)
    {
        view.Dispatcher.Invoke(() => { }, DispatcherPriority.ContextIdle);
        view.UpdateLayout();
    }

    private static void AssertPngExists(string path)
    {
        Assert.True(File.Exists(path), $"Expected PNG at {path}.");
        Assert.True(new FileInfo(path).Length > 1000, $"PNG at {path} looked empty.");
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
