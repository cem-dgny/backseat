using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Shapes;
using System.Windows.Threading;
using Backseat.App.Controls.Common;
using Backseat.App.Controls.Live;
using Backseat.App.Infrastructure;
using Backseat.App.Tests.Infrastructure;
using Backseat.App.ViewModels;
using Backseat.App.Views;
using Backseat.Core.Contracts;
using Xunit;

namespace Backseat.App.Tests.Ui;

public sealed class Back3Wave2StatusDockStaTests
{
    [Fact]
    public void Status_dock_open_mic_pause_button_is_distinct_from_tts_mute_and_reflects_paused_state()
    {
        StaTestApplication.RunOnSta(() =>
        {
            SettingsViewStaTests.RunWithBindingTrace(() =>
            {
                int micCalls = 0;
                int ttsCalls = 0;
                var dock = new StatusDockControl
                {
                    State = UiState.Ready,
                    Label = "Hands-free ready",
                    Detail = "F8 Talk \u00b7 Open Mic \u00b7 F9 + Screenshot",
                    ToggleMuteCommand = new RelayCommand(() => ttsCalls++),
                    ToggleMicMuteCommand = new RelayCommand(() => micCalls++),
                    StopSpeakingCommand = new RelayCommand(() => { }),
                    ResetSessionCommand = new RelayCommand(() => { }),
                };
                Layout(dock, 224, 120);

                Assert.Equal(Visibility.Collapsed, dock.MicPauseVisibility);
                Button hiddenMic = FindButton(dock, "Pause open mic");
                Assert.Equal(Visibility.Collapsed, hiddenMic.Visibility);

                dock.IsOpenMicMode = true;
                Layout(dock, 224, 120);

                Assert.Equal(Visibility.Visible, dock.MicPauseVisibility);
                Assert.Equal(UiState.Ready, dock.DotState);
                Assert.Equal("IconMic", dock.MicPauseIcon);
                Assert.Equal("Pause open mic", dock.MicPauseTooltip);
                Button micPause = FindButton(dock, "Pause open mic");
                Assert.Same(hiddenMic, micPause);
                Assert.Equal(Visibility.Visible, micPause.Visibility);
                Assert.Equal("Pause open mic", micPause.ToolTip);
                Assert.Equal("Pause open mic", AutomationProperties.GetName(micPause));
                Assert.Equal(32, micPause.ActualWidth, 0.5);
                Assert.Equal(32, micPause.ActualHeight, 0.5);
                Assert.Same(dock.FindResource("MicPauseButtonStyle"), micPause.Style);
                AssertBrushColor(dock, "AccentTintBrush", micPause.Background);
                AssertBrushColor(dock, "AccentBrush", micPause.Foreground);
                IconView micIcon = Assert.IsType<IconView>(micPause.Content);
                Assert.Equal("IconMic", micIcon.Icon);
                Assert.Equal(14, micIcon.Width, 0.5);
                Assert.Same(
                    Application.Current!.FindResource("IconMic"),
                    Assert.IsType<Path>(micIcon.FindName("Glyph")).Data);

                Button ttsMute = FindButton(dock, "Mute voice");
                Assert.NotSame(micPause, ttsMute);
                Assert.Equal("Mute voice", ttsMute.ToolTip);
                Assert.Equal("IconSpeaker", dock.MuteIcon);
                Assert.Equal("IconSpeaker", Assert.IsType<IconView>(ttsMute.Content).Icon);
                Assert.NotEqual(
                    Assert.IsType<SolidColorBrush>(micPause.Foreground).Color,
                    Assert.IsType<SolidColorBrush>(ttsMute.Foreground).Color);
                Assert.NotEqual(
                    Assert.IsType<SolidColorBrush>(micPause.Background).Color,
                    Assert.IsType<SolidColorBrush>(ttsMute.Background).Color);

                micPause.Command!.Execute(null);
                Assert.Equal(1, micCalls);
                Assert.Equal(0, ttsCalls);
                ttsMute.Command!.Execute(null);
                Assert.Equal(1, micCalls);
                Assert.Equal(1, ttsCalls);

                dock.IsMicMuted = true;
                Layout(dock, 224, 120);

                Button micResume = FindButton(dock, "Resume open mic");
                Assert.Same(micPause, micResume);
                Assert.Equal("Resume open mic", micResume.ToolTip);
                Assert.Equal("Resume open mic", AutomationProperties.GetName(micResume));
                Assert.Equal("IconMicOff", dock.MicPauseIcon);
                Assert.Equal("Resume open mic", dock.MicPauseTooltip);
                Assert.Equal(UiState.Thinking, dock.DotState);
                IconView pausedIcon = Assert.IsType<IconView>(micResume.Content);
                Assert.Equal("IconMicOff", pausedIcon.Icon);
                Assert.Same(
                    Application.Current.FindResource("IconMicOff"),
                    Assert.IsType<Path>(pausedIcon.FindName("Glyph")).Data);
                AssertBrushColor(dock, "BgHoverBrush", micResume.Background);
                AssertBrushColor(dock, "StateThinkingBrush", micResume.Foreground);
                Assert.False(dock.IsTtsMuted);
                Assert.Equal("Mute voice", dock.MuteTooltip);
                Assert.Same(ttsMute, FindButton(dock, "Mute voice"));

                micResume.Command!.Execute(null);
                Assert.Equal(2, micCalls);
                Assert.Equal(1, ttsCalls);

                dock.IsMicMuted = false;
                dock.IsTtsMuted = true;
                Layout(dock, 224, 120);
                Assert.Equal(UiState.Ready, dock.DotState);
                Assert.Equal("Pause open mic", dock.MicPauseTooltip);
                Assert.Equal("IconMic", dock.MicPauseIcon);
                AssertBrushColor(dock, "AccentTintBrush", micPause.Background);
                Assert.Equal("Unmute voice", dock.MuteTooltip);
                Assert.Equal("IconSpeakerMuted", dock.MuteIcon);
                Assert.Same(dock.FindResource("IconButtonStyle"), ttsMute.Style);

                dock.IsMicMuted = true;
                Layout(dock, 224, 120);
                Assert.Equal("Resume open mic", dock.MicPauseTooltip);
                Assert.Equal("Unmute voice", dock.MuteTooltip);
            });
        });
    }

    [Fact]
    public void Status_dock_open_mic_pause_button_keeps_geometry_without_overflow()
    {
        StaTestApplication.RunOnSta(() =>
        {
            SettingsViewStaTests.RunWithBindingTrace(() =>
            {
                var dock = new StatusDockControl
                {
                    State = UiState.Ready,
                    Detail = "F8 Talk \u00b7 Open Mic \u00b7 F9 + Screenshot",
                    ToggleMuteCommand = new RelayCommand(() => { }),
                    ToggleMicMuteCommand = new RelayCommand(() => { }),
                    StopSpeakingCommand = new RelayCommand(() => { }),
                    ResetSessionCommand = new RelayCommand(() => { }),
                    IsOpenMicMode = true,
                };

                foreach ((double width, double height) in new[] { (224, 120), (180, 120), (560, 96) })
                {
                    Layout(dock, width, height);

                    Button mic = FindButton(dock, "Pause open mic");
                    Button mute = FindButton(dock, "Mute voice");
                    Button stop = FindButton(dock, "Stop speaking");
                    Rect micBounds = Bounds(dock, mic);
                    Rect muteBounds = Bounds(dock, mute);
                    Rect stopBounds = Bounds(dock, stop);

                    foreach (Button button in new[] { mic, mute, stop })
                    {
                        Assert.Equal(32, button.ActualWidth, 0.5);
                        Assert.Equal(32, button.ActualHeight, 0.5);
                    }

                    Assert.True(micBounds.Right <= muteBounds.Left + 0.5, $"Mic pause was not before mute at width {width}.");
                    Assert.True(muteBounds.Right <= stopBounds.Left + 0.5, $"Mute was not before stop at width {width}.");
                    Assert.True(micBounds.Left >= -0.5, $"Mic pause underflowed at width {width}.");
                    Assert.True(stopBounds.Right <= width + 0.5, $"Actions overflowed at width {width}.");
                    AssertNoHorizontalOverflow(dock, width);

                    dock.IsMicMuted = true;
                    Layout(dock, width, height);
                    Button resume = FindButton(dock, "Resume open mic");
                    Assert.Same(mic, resume);
                    Assert.Equal(micBounds, Bounds(dock, resume));
                    Assert.Equal(muteBounds, Bounds(dock, mute));
                    Assert.Equal(stopBounds, Bounds(dock, stop));
                    AssertNoHorizontalOverflow(dock, width);

                    dock.IsMicMuted = false;
                    Layout(dock, width, height);
                }
            });
        });
    }

    [Fact]
    public void Status_dock_open_mic_headlines_render_without_truncation_in_live_listening_and_paused_states()
    {
        StaTestApplication.RunOnSta(() =>
        {
            SettingsViewStaTests.RunWithBindingTrace(() =>
            {
                using var harness = new LiveHarness();
                LiveViewModel vm = harness.ViewModel;
                UiSnapshot live = LiveTestData.Ready() with
                {
                    Ui = new UiSettingsView { RecordingMode = "open_mic" },
                    Hotkeys = LiveTestData.Hotkeys() with { ToggleMicMute = "CTRL+ALT+M" },
                    IsMicMuted = false,
                    IsOpenMicActive = true,
                    Detail = string.Empty,
                };
                vm.ApplySnapshot(live);
                var dock = new StatusDockControl
                {
                    State = vm.State,
                    Label = vm.DockHeadline,
                    Detail = vm.StatusDetail,
                    IsTtsMuted = vm.IsTtsMuted,
                    ToggleMuteCommand = vm.ToggleMuteCommand,
                    IsOpenMicMode = vm.IsOpenMicMode,
                    IsMicMuted = vm.IsMicMuted,
                    ToggleMicMuteCommand = vm.ToggleMicMuteCommand,
                    StopSpeakingCommand = vm.StopSpeakingCommand,
                    ResetSessionCommand = vm.ResetSessionCommand,
                };
                TextBlock headline = Assert.IsType<TextBlock>(dock.FindName("HeadlineText"));

                foreach (double width in new[] { 224.0, 560.0 })
                {
                    Layout(dock, width, 120);
                    Assert.Equal("Open mic", dock.EffectiveLabel);
                    Assert.Equal("Open mic", headline.Text);
                    Assert.Equal(Visibility.Visible, FindButton(dock, "Pause open mic").Visibility);
                    Assert.Equal(Visibility.Visible, FindButton(dock, "Mute voice").Visibility);
                    Assert.Equal(Visibility.Visible, FindButton(dock, "Stop speaking").Visibility);
                    AssertHeadlineFitsWithoutTruncation(dock, headline, width);
                }

                vm.ApplySnapshot(live with { State = UiState.Listening, RecordingElapsedS = 3 });
                dock.State = vm.State;
                dock.Label = vm.DockHeadline;
                dock.Detail = vm.StatusDetail;
                foreach (double width in new[] { 224.0, 560.0 })
                {
                    Layout(dock, width, 120);
                    Assert.Equal("Listening", dock.EffectiveLabel);
                    Assert.Equal("Listening", headline.Text);
                    AssertHeadlineFitsWithoutTruncation(dock, headline, width);
                }

                vm.ApplySnapshot(live with
                {
                    IsMicMuted = true,
                    IsOpenMicActive = false,
                    Detail = "Microphone paused",
                });
                dock.State = vm.State;
                dock.Label = vm.DockHeadline;
                dock.Detail = vm.StatusDetail;
                dock.IsMicMuted = vm.IsMicMuted;
                foreach (double width in new[] { 224.0, 560.0 })
                {
                    Layout(dock, width, 120);
                    Assert.Equal("Paused", dock.EffectiveLabel);
                    Assert.Equal("Paused", headline.Text);
                    Assert.Equal("Press CTRL+ALT+M to resume", dock.Detail);
                    Assert.Equal(Visibility.Visible, FindButton(dock, "Resume open mic").Visibility);
                    Assert.Equal(Visibility.Visible, FindButton(dock, "Mute voice").Visibility);
                    Assert.Equal(Visibility.Visible, FindButton(dock, "Stop speaking").Visibility);
                    AssertHeadlineFitsWithoutTruncation(dock, headline, width);
                }
            });
        });
    }

    [Fact]
    public void MainWindow_binds_open_mic_pause_and_tray_item_separate_from_tts_mute()
    {
        StaTestApplication.RunOnSta(() =>
        {
            SettingsViewStaTests.RunWithBindingTrace(() =>
            {
                using var harness = new MainWindowStaTests.WindowHarness();
                ShellViewModel shell = harness.Shell;
                var window = new MainWindow(shell);
                try
                {
                    TestWindowPlacement.PositionOnSecondaryMonitor(window);
                    window.Show();
                    window.UpdateLayout();

                    UiSnapshot openMicLive = harness.ReadySnapshot() with
                    {
                        Ui = new UiSettingsView { RecordingMode = "open_mic" },
                        IsMicMuted = false,
                        IsOpenMicActive = true,
                        Detail = string.Empty,
                    };
                    shell.ApplySnapshot(openMicLive);
                    window.UpdateLayout();

                    StatusDockControl sidebar = FindNamed<StatusDockControl>(window, "SidebarStatusDock");
                    StatusDockControl bottom = FindNamed<StatusDockControl>(window, "BottomStatusDock");
                    Assert.True(sidebar.IsOpenMicMode);
                    Assert.True(bottom.IsOpenMicMode);
                    Assert.False(sidebar.IsMicMuted);
                    Assert.False(bottom.IsMicMuted);
                    Assert.Equal("Pause open mic", sidebar.MicPauseTooltip);
                    Assert.Equal("Pause open mic", bottom.MicPauseTooltip);
                    Assert.Same(shell.Live.ToggleMicMuteCommand, sidebar.ToggleMicMuteCommand);
                    Assert.Same(shell.Live.ToggleMicMuteCommand, bottom.ToggleMicMuteCommand);
                    Assert.Equal("Open mic", sidebar.EffectiveLabel);
                    Assert.Equal("F8 Talk \u00b7 Open Mic \u00b7 F9 + Screenshot", sidebar.Detail);
                    Assert.Equal("Mute voice", sidebar.MuteTooltip);
                    Assert.Equal("Mute voice", bottom.MuteTooltip);
                    Assert.Same(shell.Live.ToggleMuteCommand, sidebar.ToggleMuteCommand);
                    Assert.Same(shell.Live.ToggleMuteCommand, bottom.ToggleMuteCommand);
                    Assert.True(FindButton(sidebar, "Pause open mic").IsVisible);
                    Assert.NotSame(
                        FindButton(sidebar, "Pause open mic"),
                        FindButton(sidebar, "Mute voice"));

                    shell.Live.ToggleMicMuteCommand.ExecuteAsync().GetAwaiter().GetResult();
                    Assert.Equal(1, harness.Orchestrator.ToggleMicMuteCalls);

                    window.ShowTrayMenu();
                    StaTestApplication.Dispatcher.Invoke(() => { }, DispatcherPriority.Loaded);
                    ContextMenu menu = window.CurrentTrayMenu
                        ?? throw new InvalidOperationException("Tray menu was not opened.");
                    List<MenuItem> items = menu.Items.OfType<MenuItem>().ToList();
                    MenuItem pauseMicItem = items.Single(item =>
                        string.Equals(item.Header as string, "Pause Open Mic", StringComparison.Ordinal));
                    MenuItem muteVoiceItem = items.Single(item =>
                        string.Equals(item.Header as string, "Mute voice", StringComparison.Ordinal));
                    Assert.Same(shell.Live.ToggleMicMuteCommand, pauseMicItem.Command);
                    Assert.Same(shell.Live.ToggleMuteCommand, muteVoiceItem.Command);
                    Assert.True(pauseMicItem.IsEnabled);
                    Assert.Equal(Visibility.Visible, pauseMicItem.Visibility);
                    Assert.True(items.IndexOf(pauseMicItem) < items.IndexOf(muteVoiceItem));

                    window.DisposeTrayMenu();
                    shell.ApplySnapshot(openMicLive with
                    {
                        IsMicMuted = true,
                        IsOpenMicActive = false,
                        Detail = "Microphone paused",
                    });
                    window.UpdateLayout();

                    Assert.True(sidebar.IsMicMuted);
                    Assert.True(bottom.IsMicMuted);
                    Assert.Equal("Resume open mic", sidebar.MicPauseTooltip);
                    Assert.Equal("Resume open mic", bottom.MicPauseTooltip);
                    Assert.Equal("Paused", sidebar.EffectiveLabel);
                    Assert.Equal("Click the mic button to resume", sidebar.Detail);
                    Assert.Equal("Mute voice", sidebar.MuteTooltip);
                    Assert.True(FindButton(sidebar, "Resume open mic").IsVisible);

                    window.ShowTrayMenu();
                    StaTestApplication.Dispatcher.Invoke(() => { }, DispatcherPriority.Loaded);
                    ContextMenu pausedMenu = window.CurrentTrayMenu
                        ?? throw new InvalidOperationException("Tray menu was not reopened.");
                    MenuItem resumeMicItem = pausedMenu.Items
                        .OfType<MenuItem>()
                        .Single(item => string.Equals(item.Header as string, "Resume Open Mic", StringComparison.Ordinal));
                    Assert.Same(shell.Live.ToggleMicMuteCommand, resumeMicItem.Command);
                    Assert.True(resumeMicItem.IsEnabled);
                    Assert.Equal(Visibility.Visible, resumeMicItem.Visibility);

                    window.DisposeTrayMenu();
                    shell.ApplySnapshot(harness.ReadySnapshot() with
                    {
                        Ui = new UiSettingsView { RecordingMode = "hold" },
                    });
                    window.UpdateLayout();

                    Assert.False(sidebar.IsOpenMicMode);
                    Assert.False(bottom.IsOpenMicMode);
                    Assert.Equal(Visibility.Collapsed, sidebar.MicPauseVisibility);
                    Assert.Equal(Visibility.Collapsed, bottom.MicPauseVisibility);
                    Assert.False(FindButton(sidebar, "Pause open mic").IsVisible);
                    Assert.True(FindButton(sidebar, "Mute voice").IsVisible);

                    window.ShowTrayMenu();
                    StaTestApplication.Dispatcher.Invoke(() => { }, DispatcherPriority.Loaded);
                    ContextMenu holdMenu = window.CurrentTrayMenu
                        ?? throw new InvalidOperationException("Tray menu was not reopened.");
                    MenuItem hiddenMicItem = holdMenu.Items
                        .OfType<MenuItem>()
                        .Single(item => string.Equals(item.Header as string, "Pause Open Mic", StringComparison.Ordinal));
                    Assert.Equal(Visibility.Collapsed, hiddenMicItem.Visibility);
                    Assert.False(hiddenMicItem.IsEnabled);
                    Assert.Contains(
                        holdMenu.Items.OfType<MenuItem>(),
                        item => string.Equals(item.Header as string, "Mute voice", StringComparison.Ordinal));
                }
                finally
                {
                    window.DisposeTray();
                    window.Close();
                }
            });
        });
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

    private static void AssertHeadlineFitsWithoutTruncation(
        StatusDockControl dock,
        TextBlock headline,
        double width)
    {
        Assert.True(headline.ActualWidth > 0, "Headline has no width.");
        var probe = new TextBlock
        {
            Text = headline.Text,
            FontFamily = headline.FontFamily,
            FontSize = headline.FontSize,
            FontWeight = headline.FontWeight,
            FontStyle = headline.FontStyle,
            FontStretch = headline.FontStretch,
        };
        probe.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
        double naturalWidth = probe.DesiredSize.Width;
        Assert.True(
            headline.ActualWidth + 0.5 >= naturalWidth,
            $"Headline '{headline.Text}' needs {naturalWidth:F1}px but was only given {headline.ActualWidth:F1}px at dock width {width}.");
        Rect bounds = Bounds(dock, headline);
        Assert.True(bounds.Left >= -0.5, $"Headline underflowed at width {width}.");
        Assert.True(bounds.Right <= width + 0.5, $"Headline overflowed at width {width}: {bounds.Right}.");
        Assert.True(bounds.Width + 0.5 >= naturalWidth, $"Headline bounds clipped at width {width}.");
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
