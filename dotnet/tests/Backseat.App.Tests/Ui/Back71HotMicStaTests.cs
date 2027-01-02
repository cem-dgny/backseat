using System.IO;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Threading;
using Backseat.App.Controls.Common;
using Backseat.App.Controls.Live;
using Backseat.App.Infrastructure;
using Backseat.App.Tests.Infrastructure;
using Backseat.App.Themes;
using Backseat.App.ViewModels;
using Backseat.App.Views;
using Backseat.Core.Config;
using Backseat.Core.Contracts;
using Xunit;

namespace Backseat.App.Tests.Ui;

public sealed class Back71HotMicStaTests
{
    [Fact]
    public void Status_dock_hot_mic_pill_shows_on_off_state_and_invokes_toggle()
    {
        StaTestApplication.RunOnSta(() =>
        {
            SettingsViewStaTests.RunWithBindingTrace(() =>
            {
                int hotMicCalls = 0;
                var dock = new StatusDockControl
                {
                    State = UiState.Ready,
                    Label = "Hands-free ready",
                    Detail = "F8 Talk \u00b7 Hold F9 + Screenshot",
                    ToggleMuteCommand = new RelayCommand(() => { }),
                    ToggleMicMuteCommand = new RelayCommand(() => { }),
                    ToggleHotMicCommand = new RelayCommand(() => hotMicCalls++),
                    StopSpeakingCommand = new RelayCommand(() => { }),
                };
                Layout(dock, 224, 120);

                Button pill = Assert.IsType<Button>(dock.FindName("HotMicButton"));
                Assert.Equal("Off", dock.HotMicTag);
                Assert.Equal("Hot Mic Off", dock.HotMicPillText);
                Assert.Equal("Turn Hot Mic on (hands-free open mic)", dock.HotMicTooltip);
                Assert.Equal("IconMicOff", dock.HotMicIcon);
                Assert.Equal(Visibility.Visible, pill.Visibility);
                Assert.Equal("Turn Hot Mic on (hands-free open mic)", AutomationProperties.GetName(pill));
                Assert.Equal("Turn Hot Mic on (hands-free open mic)", pill.ToolTip);
                Assert.Same(dock.FindResource("HotMicPillButtonStyle"), pill.Style);
                AssertBrushColor(dock, "FillKeyBrush", pill.Background);
                AssertBrushColor(dock, "TextSecondaryBrush", pill.Foreground);
                Assert.Contains(
                    FindVisualChildren<TextBlock>(pill),
                    block => string.Equals(block.Text, "Hot Mic Off", StringComparison.Ordinal));
                IconView offIcon = Assert.Single(FindVisualChildren<IconView>(pill));
                Assert.Equal("IconMicOff", offIcon.Icon);
                Assert.Equal(Visibility.Collapsed, dock.MicPauseVisibility);
                Assert.Equal(Visibility.Collapsed, FindButton(dock, "Pause open mic").Visibility);

                pill.Command!.Execute(null);
                Assert.Equal(1, hotMicCalls);

                dock.IsOpenMicMode = true;
                Layout(dock, 224, 120);

                Assert.Equal("On", dock.HotMicTag);
                Assert.Equal("Hot Mic On", dock.HotMicPillText);
                Assert.Equal("Hot Mic is on. Click to turn off.", dock.HotMicTooltip);
                Assert.Equal("IconMic", dock.HotMicIcon);
                Assert.Equal("Hot Mic is on. Click to turn off.", AutomationProperties.GetName(pill));
                Assert.Equal("Hot Mic is on. Click to turn off.", pill.ToolTip);
                AssertBrushColor(dock, "AccentCtaBrush", pill.Background);
                AssertBrushColor(dock, "AccentCtaFgBrush", pill.Foreground);
                Assert.Equal(FontWeights.SemiBold, pill.FontWeight);
                Assert.Contains(
                    FindVisualChildren<TextBlock>(pill),
                    block => string.Equals(block.Text, "Hot Mic On", StringComparison.Ordinal));
                IconView onIcon = Assert.Single(FindVisualChildren<IconView>(pill));
                Assert.Equal("IconMic", onIcon.Icon);
                Assert.Equal(Visibility.Visible, dock.MicPauseVisibility);
                Assert.Equal(Visibility.Visible, FindButton(dock, "Pause open mic").Visibility);
                Assert.NotSame(pill, FindButton(dock, "Pause open mic"));

                pill.Command!.Execute(null);
                Assert.Equal(2, hotMicCalls);

                foreach ((double width, double height) in new[] { (224.0, 120.0), (180.0, 120.0), (560.0, 96.0) })
                {
                    Layout(dock, width, height);
                    Rect pillBounds = Bounds(dock, pill);
                    Assert.True(pillBounds.Left >= -0.5, $"Hot Mic pill underflowed at width {width}.");
                    Assert.True(pillBounds.Right <= width + 0.5, $"Hot Mic pill overflowed at width {width}.");
                    AssertNoHorizontalOverflow(dock, width);
                }

                dock.IsOpenMicMode = false;
                Layout(dock, 224, 120);
                Assert.Equal("Hot Mic Off", dock.HotMicPillText);
                AssertBrushColor(dock, "FillKeyBrush", pill.Background);
            });
        });
    }

    [Fact]
    public void MainWindow_status_dock_and_tray_hot_mic_toggle_sync_and_restore_mode()
    {
        StaTestApplication.RunOnSta(() =>
        {
            SettingsViewStaTests.RunWithBindingTrace(() =>
            {
                using var harness = new MainWindowStaTests.WindowHarness();
                ShellViewModel shell = harness.Shell;
                harness.Config.Config.Audio.RecordingMode = "tap_silence";
                harness.Config.OnPatch = patch =>
                {
                    if (patch.Audio?.RecordingMode is string mode)
                    {
                        harness.Config.Config.Audio.RecordingMode = mode;
                    }

                    return new ConfigPatchResult
                    {
                        Config = ConfigService.ToView(harness.Config.Config),
                        RestartRequired = [],
                    };
                };
                var window = new MainWindow(shell);
                try
                {
                    TestWindowPlacement.PositionOnSecondaryMonitor(window);
                    window.Show();
                    window.UpdateLayout();

                    UiSnapshot initial = harness.ReadySnapshot() with
                    {
                        Ui = new UiSettingsView { RecordingMode = "tap_silence", MinimizeToTray = true },
                    };
                    shell.ApplySnapshot(initial);
                    window.UpdateLayout();

                    StatusDockControl sidebar = FindNamed<StatusDockControl>(window, "SidebarStatusDock");
                    StatusDockControl bottom = FindNamed<StatusDockControl>(window, "BottomStatusDock");
                    Assert.Same(shell.ToggleHotMicCommand, sidebar.ToggleHotMicCommand);
                    Assert.Same(shell.ToggleHotMicCommand, bottom.ToggleHotMicCommand);
                    Assert.False(sidebar.IsOpenMicMode);
                    Assert.False(bottom.IsOpenMicMode);
                    Assert.Equal("Hot Mic Off", sidebar.HotMicPillText);
                    Assert.Equal("Hot Mic Off", bottom.HotMicPillText);

                    window.ShowTrayMenu();
                    StaTestApplication.Dispatcher.Invoke(() => { }, DispatcherPriority.Loaded);
                    ContextMenu menu = window.CurrentTrayMenu
                        ?? throw new InvalidOperationException("Tray menu was not opened.");
                    MenuItem hotMicItem = FindTrayHotMicItem(menu);
                    Assert.Equal("Hot Mic: Off", hotMicItem.Header);
                    Assert.Same(shell.ToggleHotMicCommand, hotMicItem.Command);
                    Assert.True(hotMicItem.IsEnabled);

                    RunCommand(shell.ToggleHotMicCommand);
                    window.UpdateLayout();

                    Assert.True(shell.IsHotMicOn);
                    Assert.Equal("open_mic", harness.Config.Config.Audio.RecordingMode);
                    Assert.Equal("Hot Mic: On", hotMicItem.Header);
                    Assert.True(sidebar.IsOpenMicMode);
                    Assert.True(bottom.IsOpenMicMode);
                    Assert.Equal("Hot Mic On", sidebar.HotMicPillText);
                    Assert.Equal("Hot Mic On", bottom.HotMicPillText);
                    Assert.Equal("On", sidebar.HotMicTag);
                    Assert.True(FindButton(sidebar, "Pause open mic").IsVisible);
                    Assert.Equal(
                        "Hot Mic is on. Click to turn off.",
                        AutomationProperties.GetName(Assert.IsType<Button>(sidebar.FindName("HotMicButton"))));

                    window.DisposeTrayMenu();
                    window.ShowTrayMenu();
                    StaTestApplication.Dispatcher.Invoke(() => { }, DispatcherPriority.Loaded);
                    ContextMenu onMenu = window.CurrentTrayMenu
                        ?? throw new InvalidOperationException("Tray menu was not reopened.");
                    MenuItem onItem = FindTrayHotMicItem(onMenu);
                    Assert.Equal("Hot Mic: On", onItem.Header);
                    Assert.Same(shell.ToggleHotMicCommand, onItem.Command);
                    MenuItem pauseMicItem = onMenu.Items.OfType<MenuItem>()
                        .Single(item => string.Equals(item.Header as string, "Pause Open Mic", StringComparison.Ordinal));
                    Assert.Equal(Visibility.Visible, pauseMicItem.Visibility);
                    Assert.True(onMenu.Items.IndexOf(onItem) < onMenu.Items.IndexOf(pauseMicItem));

                    RunCommand(onItem.Command);
                    window.UpdateLayout();

                    Assert.False(shell.IsHotMicOn);
                    Assert.Equal("tap_silence", harness.Config.Config.Audio.RecordingMode);
                    Assert.Equal("Hot Mic: Off", onItem.Header);
                    Assert.False(sidebar.IsOpenMicMode);
                    Assert.False(bottom.IsOpenMicMode);
                    Assert.Equal("Hot Mic Off", sidebar.HotMicPillText);
                    Assert.Equal("Hot Mic Off", bottom.HotMicPillText);
                    Assert.False(FindButton(sidebar, "Pause open mic").IsVisible);
                    Assert.Equal(2, harness.Config.Patches.Count);
                    Assert.Equal("open_mic", harness.Config.Patches[0].Audio?.RecordingMode);
                    Assert.Equal("tap_silence", harness.Config.Patches[1].Audio?.RecordingMode);
                }
                finally
                {
                    window.DisposeTray();
                    window.Close();
                }
            });
        });
    }

    [Fact]
    public void Back71_status_dock_hot_mic_visual_verification_pngs_render_for_both_themes()
    {
        string? outputDir = Environment.GetEnvironmentVariable("BACKSEAT_BACK71_VISUAL_DIR");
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
                    using var harness = new LiveHarness();
                    LiveViewModel live = harness.ViewModel;
                    UiSnapshot off = LiveTestData.Ready() with
                    {
                        Ui = new UiSettingsView { RecordingMode = "hold" },
                        Detail = string.Empty,
                        IsMicMuted = false,
                        IsOpenMicActive = false,
                    };
                    live.ApplySnapshot(off);
                    var dock = new StatusDockControl
                    {
                        State = live.State,
                        Label = live.DockHeadline,
                        Detail = live.StatusDetail,
                        IsTtsMuted = live.IsTtsMuted,
                        ToggleMuteCommand = live.ToggleMuteCommand,
                        IsOpenMicMode = live.IsOpenMicMode,
                        IsMicMuted = live.IsMicMuted,
                        ToggleMicMuteCommand = live.ToggleMicMuteCommand,
                        ToggleHotMicCommand = new RelayCommand(() => { }),
                        StopSpeakingCommand = live.StopSpeakingCommand,
                        ResetSessionCommand = live.ResetSessionCommand,
                    };

                    foreach (string theme in new[] { ThemeCatalog.CarbonCobalt, ThemeCatalog.ObsidianAzure })
                    {
                        ThemePaletteService.ApplyTheme(theme);
                        string offPath = Path.Combine(outputDir, $"statusdock-hotmic-off-{theme}.png");
                        VisualFixture.RenderPngToFile(dock, 224, 120, offPath);
                        AssertPngExists(offPath);
                    }

                    UiSnapshot on = off with
                    {
                        Ui = new UiSettingsView { RecordingMode = "open_mic" },
                        IsOpenMicActive = true,
                    };
                    live.ApplySnapshot(on);
                    dock.State = live.State;
                    dock.Label = live.DockHeadline;
                    dock.Detail = live.StatusDetail;
                    dock.IsOpenMicMode = live.IsOpenMicMode;
                    dock.IsMicMuted = live.IsMicMuted;

                    foreach (string theme in new[] { ThemeCatalog.CarbonCobalt, ThemeCatalog.ObsidianAzure })
                    {
                        ThemePaletteService.ApplyTheme(theme);
                        string onPath = Path.Combine(outputDir, $"statusdock-hotmic-on-{theme}.png");
                        VisualFixture.RenderPngToFile(dock, 224, 120, onPath);
                        AssertPngExists(onPath);
                    }
                }
                finally
                {
                    ThemePaletteService.ApplyTheme(previousTheme);
                }
            });
        });
    }

    private static void RunCommand(System.Windows.Input.ICommand command)
    {
        var asyncCommand = Assert.IsType<AsyncRelayCommand>(command);
        asyncCommand.ExecuteAsync().GetAwaiter().GetResult();
    }

    private static MenuItem FindTrayHotMicItem(ContextMenu menu)
    {
        return menu.Items.OfType<MenuItem>().Single(item =>
            (item.Header as string)?.StartsWith("Hot Mic: ", StringComparison.Ordinal) == true);
    }

    private static void AssertPngExists(string path)
    {
        Assert.True(File.Exists(path), $"Expected PNG at {path}.");
        Assert.True(new FileInfo(path).Length > 1000, $"PNG at {path} looked empty.");
    }

    private static Rect Bounds(FrameworkElement ancestor, FrameworkElement element)
    {
        return element.TransformToAncestor(ancestor)
            .TransformBounds(new Rect(0, 0, element.ActualWidth, element.ActualHeight));
    }

    private static void AssertBrushColor(FrameworkElement root, string resourceKey, Brush? actual)
    {
        var expected = Assert.IsType<SolidColorBrush>(root.FindResource(resourceKey));
        var resolved = Assert.IsType<SolidColorBrush>(actual);
        Assert.Equal(expected.Color, resolved.Color);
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

    private static Button FindButton(FrameworkElement root, string automationName)
    {
        return FindVisualChildren<Button>(root)
            .FirstOrDefault(button => string.Equals(
                AutomationProperties.GetName(button),
                automationName,
                StringComparison.Ordinal))
            ?? throw new InvalidOperationException($"Button '{automationName}' was not found.");
    }

    private static T FindNamed<T>(FrameworkElement root, string name)
        where T : FrameworkElement
    {
        return FindVisualChildren<T>(root).FirstOrDefault(element => element.Name == name)
            ?? throw new InvalidOperationException($"Named element '{name}' was not found.");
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
}
